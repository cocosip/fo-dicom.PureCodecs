using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.PureCodecs.Jpeg.Internal;
using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

public sealed class JpegEntropyTests
{
    [Fact]
    public void Bit_reader_reads_bits_most_significant_bit_first()
    {
        var reader = new JpegEntropyBitReader(new byte[] { 0b1010_0101, 0b1100_0000 });

        Assert.Equal(0b101, reader.ReadBits(3));
        Assert.Equal(0b00101, reader.ReadBits(5));
        Assert.Equal(0b11, reader.ReadBits(2));
    }

    [Fact]
    public void Bit_reader_unstuffs_ff_zero_sequence()
    {
        var reader = new JpegEntropyBitReader(new byte[] { 0xFF, 0x00, 0x80 });

        Assert.Equal(0xFF, reader.ReadBits(8));
        Assert.Equal(1, reader.ReadBit());
    }

    [Fact]
    public void Bit_reader_respects_entropy_segment_boundaries()
    {
        var bytes = new byte[] { 0x01, 0xFF, 0x00, 0x80, 0xFF, JpegMarker.RST0 };
        var reader = new JpegEntropyBitReader(new System.ArraySegment<byte>(bytes, 1, 3));

        Assert.Equal(0xFF80, reader.ReadBits(16));
        Assert.True(reader.EndOfData);
        Assert.Throws<DicomCodecException>(() => reader.ReadBit());
        Assert.Throws<DicomCodecException>(() => reader.ReadRestartMarker());
    }

    [Fact]
    public void Read_ahead_preserves_stuffing_and_marker_boundaries()
    {
        var bytes = new byte[] { 0x77, 0x12, 0x34, 0x56, 0xFF, 0, 0x9A, 0xFF, JpegMarker.RST0 };
        var reader = new JpegEntropyBitReader(new System.ArraySegment<byte>(bytes, 1, 8), readAhead: true);

        Assert.True(reader.TryPeekBits(10, out var prefix));
        Assert.Equal(0x48, prefix);
        Assert.Equal(0x1234, reader.ReadBits(16));
        Assert.Equal(0x56FF, reader.ReadBits(16));
        Assert.False(reader.TryPeekBits(10, out _));
        Assert.Equal(0x9A, reader.ReadBits(8));
        Assert.Equal(JpegMarker.RST0, reader.ReadRestartMarker());
    }

    [Fact]
    public void Bit_reader_stops_before_restart_marker()
    {
        var reader = new JpegEntropyBitReader(new byte[] { 0b1010_0000, 0xFF, JpegMarker.RST0 });

        Assert.Equal(0b1010, reader.ReadBits(4));
        Assert.Equal(JpegMarker.RST0, reader.ReadRestartMarker());
        Assert.True(reader.EndOfData);
    }

    [Fact]
    public void Bit_reader_rejects_unexpected_marker_inside_entropy_data()
    {
        var reader = new JpegEntropyBitReader(new byte[] { 0xFF, JpegMarker.EOI });

        var exception = Assert.Throws<DicomCodecException>(() => reader.ReadBit());

        Assert.Contains("JPEG", exception.Message);
        Assert.Contains("marker", exception.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Bit_writer_writes_bits_most_significant_bit_first()
    {
        var writer = new JpegEntropyBitWriter();

        writer.WriteBits(0b101, 3);
        writer.WriteBits(0b00101, 5);
        writer.WriteBits(0b11, 2);

        Assert.Equal(new byte[] { 0b1010_0101, 0xff, 0x00 }, writer.ToArray());
    }

    [Fact]
    public void Bit_writer_stuffs_zero_after_ff_byte()
    {
        var writer = new JpegEntropyBitWriter();

        writer.WriteBits(0xFF, 8);

        Assert.Equal(new byte[] { 0xFF, 0x00 }, writer.ToArray());
    }

    [Fact]
    public void Bit_writer_stuffs_full_words_and_padded_tail()
    {
        var writer = new JpegEntropyBitWriter();
        writer.WriteBits(0x12FF, 16);
        writer.WriteBits(0xFF34, 16);
        writer.WriteBit(1);

        Assert.Equal(new byte[] { 0x12, 0xFF, 0, 0xFF, 0, 0x34, 0xFF, 0 }, writer.ToArray());
        writer.WriteBits(0, 7);
        writer.Flush();
        Assert.Equal(new byte[] { 0x12, 0xFF, 0, 0xFF, 0, 0x34, 0x80 }, writer.ToArray());
    }

    [Fact]
    public void Huffman_decode_table_decodes_canonical_codes()
    {
        var table = JpegHuffmanTable.Build(new byte[] { 0, 2, 1 }, new byte[] { 10, 11, 12 });
        var reader = new JpegEntropyBitReader(new byte[] { 0b0001_1000 });

        Assert.Equal(10, table.Decode(reader));
        Assert.Equal(11, table.Decode(reader));
        Assert.Equal(12, table.Decode(reader));
    }

    [Theory]
    [InlineData(0x01, 62, true)]
    [InlineData(0x01, 63, false)]
    [InlineData(0xA1, 52, true)]
    [InlineData(0xA1, 53, false)]
    public void Sequential_ac_lookahead_stops_at_last_coefficient(int symbol, int index, bool includesEob)
    {
        var ac = JpegHuffmanTable.Build(new byte[] { 1, 1 }, new byte[] { (byte)symbol, 0 });
        var reader = new JpegEntropyBitReader(new byte[] { 0b0110_0000, 0xAC });
        Assert.True(reader.TryPeekBits(16, out _));
        var bits = reader.BufferedBits;
        var available = reader.BufferedBitCount;

        // 01 is the first coefficient. The following 10 is EOB only if this block has room.
        var entry = ac.DecodeSequentialAc(reader, ac.GetSequentialAc(), index, ref bits, ref available, out var next);

        Assert.Equal((1 << 8) | symbol, entry);
        Assert.Equal(includesEob ? 2 : 0, next);
        Assert.Equal(includesEob ? 12 : 14, available);
        reader.SetBufferedBits(bits, available);
        Assert.Equal(includesEob ? 0 : 2, reader.ReadBits(2));
    }

    [Fact]
    public void Sequential_dc_and_eob_leave_the_next_block_bits_unread()
    {
        var dc = JpegHuffmanTable.Build(new byte[] { 1 }, new byte[] { 2 });
        var ac = JpegHuffmanTable.Build(new byte[] { 1 }, new byte[] { 0 });
        var reader = new JpegEntropyBitReader(new byte[] { 0b0110_1011, 0, 0 });

        var difference = dc.DecodeSequentialDc(reader, dc.GetLosslessDifferences(8)!, ac.GetSequentialAc(), out var firstAc);

        Assert.Equal(3, difference);
        Assert.Equal(0, firstAc);
        Assert.Equal(0b1011, reader.ReadBits(4));
    }

    [Theory]
    [InlineData(0x555, -2730)]
    [InlineData(0xAAA, 2730)]
    public void Sequential_ac_reads_long_amplitude_from_buffered_bits(int amplitude, int expected)
    {
        var ac = JpegHuffmanTable.Build(new byte[] { 1 }, new byte[] { 12 });
        var writer = new JpegEntropyBitWriter();
        writer.WriteBit(0);
        writer.WriteBits(amplitude, 12);
        writer.WriteBits(5, 3);
        var reader = new JpegEntropyBitReader(writer.ToArray());
        Assert.True(reader.TryPeekBits(16, out _));
        var bits = reader.BufferedBits;
        var available = reader.BufferedBitCount;

        var entry = ac.DecodeSequentialAc(reader, ac.GetSequentialAc(), 1, ref bits, ref available, out var next);

        Assert.Equal((expected << 8) | 12, entry);
        Assert.Equal(0, next);
        reader.SetBufferedBits(bits, available);
        Assert.Equal(5, reader.ReadBits(3));
    }

    [Fact]
    public void Huffman_encode_table_writes_canonical_codes()
    {
        var table = JpegHuffmanTable.Build(new byte[] { 0, 2, 1 }, new byte[] { 10, 11, 12 });
        var writer = new JpegEntropyBitWriter();

        table.Encode(writer, 10);
        table.Encode(writer, 11);
        table.Encode(writer, 12);

        Assert.Equal(new byte[] { 0b0001_1001 }, writer.ToArray());
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    public void Buffered_lossless_differences_preserve_stuffed_bytes_and_short_tail(int precision)
    {
        var table = JpegHuffmanTable.Build(new byte[] { 1, 1, 1, 1 }, new byte[] { 0, 1, 8, 16 });
        var differences = new[] { 0, 1, -1 }.Concat(Enumerable.Repeat(255, 8)).Concat(new[] { -255, 0, 1 }).ToArray();
        var writer = new JpegEntropyBitWriter();
        foreach (var difference in differences)
        {
            var category = difference == 0 ? 0 : Math.Abs(difference) == 1 ? 1 : 8;
            table.Encode(writer, category);
            writer.WriteBits(difference < 0 ? difference + (1 << category) - 1 : difference, category);
        }

        if (precision == 16)
        {
            table.Encode(writer, 16);
        }

        var data = writer.ToArray();
        Assert.Contains((byte)0xFF, data);
        var reader = new JpegEntropyBitReader(new ArraySegment<byte>(data), readAhead: true);
        var bits = reader.BufferedBits;
        var available = reader.BufferedBitCount;
        var lookup = table.GetLosslessDifferences(precision);
        foreach (var difference in differences)
        {
            Assert.Equal(difference, table.DecodeLosslessDifference(reader, lookup, precision, ref bits, ref available));
        }

        if (precision == 16)
        {
            Assert.Equal(32768, table.DecodeLosslessDifference(reader, lookup, precision, ref bits, ref available));
        }

        reader.SetBufferedBits(bits, available);
        Assert.Throws<DicomCodecException>(() => reader.ReadBits(16));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public void Buffered_lossless_difference_rejects_category_above_precision(int available)
    {
        var table = JpegHuffmanTable.Build(new byte[] { 1 }, new byte[] { 10 });
        var reader = new JpegEntropyBitReader(new byte[4]);
        var bits = 0UL;
        Assert.Throws<DicomCodecException>(() =>
            table.DecodeLosslessDifference(reader, table.GetLosslessDifferences(8), 8, ref bits, ref available));
    }
}
