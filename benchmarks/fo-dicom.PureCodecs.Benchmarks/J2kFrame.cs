using System.Buffers.Binary;
using System.Security.Cryptography;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal sealed record J2kFrame(int Length, int TailBytes, bool HasValidPadding, string Sha256, string Sha256WithoutComments)
{
    public static J2kFrame Inspect(byte[] payload)
    {
        ReadOnlySpan<byte> bytes = payload;
        if (bytes.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(bytes) != 0xFF4F)
        {
            throw new InvalidDataException("JPEG 2000 frame is missing SOC.");
        }

        using var normalized = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var copyFrom = 0;
        int? tileEnd = null;
        var offset = 2;
        while (offset <= bytes.Length - 2)
        {
            var marker = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            switch (marker)
            {
                case 0xFFD9:
                    var end = offset + 2;
                    var tail = bytes.Length - end;
                    var validPadding = tail == (end & 1) && (tail == 0 || bytes[end] == 0);
                    normalized.AppendData(bytes[copyFrom..end]);
                    return new J2kFrame(end, tail, validPadding, Convert.ToHexString(SHA256.HashData(bytes[..end])),
                        Convert.ToHexString(normalized.GetHashAndReset()));
                case 0xFF93:
                    if (tileEnd is null)
                    {
                        throw new InvalidDataException("JPEG 2000 SOD has no preceding SOT.");
                    }

                    if (tileEnd == 0)
                    {
                        var eoc = bytes[(offset + 2)..].IndexOf(new byte[] { 0xFF, 0xD9 });
                        if (eoc < 0)
                        {
                            throw new InvalidDataException("JPEG 2000 final tile-part has no EOC.");
                        }

                        tileEnd = offset + 2 + eoc;
                    }

                    if (tileEnd < offset + 2)
                    {
                        throw new InvalidDataException("JPEG 2000 tile-part ends before packet data.");
                    }

                    offset = tileEnd.Value;
                    tileEnd = null;
                    continue;
            }

            if ((marker & 0xFF00) != 0xFF00 || offset > bytes.Length - 4)
            {
                break;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 2)..]);
            if (length < 2 || length > bytes.Length - offset - 2)
            {
                break;
            }

            var next = offset + 2 + length;
            if (marker == 0xFF90 && length == 10)
            {
                var tileLength = BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 6)..]);
                if (tileLength > bytes.Length - offset)
                {
                    throw new InvalidDataException("JPEG 2000 tile-part exceeds the frame.");
                }

                tileEnd = tileLength == 0 ? 0 : offset + (int)tileLength;
            }
            else if (marker == 0xFF64 && tileEnd is null)
            {
                normalized.AppendData(bytes[copyFrom..offset]);
                copyFrom = next;
            }

            offset = next;
        }

        throw new InvalidDataException("JPEG 2000 frame has no structural EOC.");
    }
}
