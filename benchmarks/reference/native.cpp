#include <algorithm>
#include <cstdint>
#include <cstring>
#include <chrono>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <iterator>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>
#include <fcntl.h>
#include <io.h>

#include "openjpeg.h"
#include "turbojpeg.h"
#include "charls/charls.h"
#include "ojph_arch.h"
#include "ojph_codestream.h"
#include "ojph_file.h"
#include "ojph_mem.h"
#include "ojph_params.h"

struct Frame {
    uint32_t width, height, stored, storage, samples, is_signed, rgb;
};

struct Stream {
    const uint8_t* input;
    uint8_t* output;
    size_t size;
    size_t offset = 0;
};

static OPJ_SIZE_T read(void* dst, OPJ_SIZE_T count, void* opaque) {
    auto& stream = *static_cast<Stream*>(opaque);
    count = std::min(count, stream.size - stream.offset);
    if (!count) return static_cast<OPJ_SIZE_T>(-1);
    std::memcpy(dst, stream.input + stream.offset, count);
    stream.offset += count;
    return count;
}

static OPJ_SIZE_T write(void* src, OPJ_SIZE_T count, void* opaque) {
    auto& stream = *static_cast<Stream*>(opaque);
    if (count > stream.size - stream.offset) return static_cast<OPJ_SIZE_T>(-1);
    std::memcpy(stream.output + stream.offset, src, count);
    stream.offset += count;
    return count;
}

static OPJ_BOOL seek(OPJ_OFF_T offset, void* opaque) {
    auto& stream = *static_cast<Stream*>(opaque);
    if (offset < 0 || uint64_t(offset) > stream.size) return OPJ_FALSE;
    stream.offset = size_t(offset);
    return OPJ_TRUE;
}

static OPJ_OFF_T skip(OPJ_OFF_T offset, void* opaque) {
    auto& stream = *static_cast<Stream*>(opaque);
    return seek(OPJ_OFF_T(stream.offset) + offset, opaque) ? offset : -1;
}

static size_t openjpeg(const Frame& f, unsigned syntax, bool encode,
                       const uint8_t* input, size_t input_size, uint8_t* output, size_t capacity) {
    Stream buffer{input, output, encode ? capacity : input_size};
    auto stream = std::unique_ptr<opj_stream_t, decltype(&opj_stream_destroy)>(
        opj_stream_default_create(encode ? OPJ_FALSE : OPJ_TRUE), opj_stream_destroy);
    auto codec = std::unique_ptr<opj_codec_t, decltype(&opj_destroy_codec)>(
        encode ? opj_create_compress(OPJ_CODEC_J2K) : opj_create_decompress(OPJ_CODEC_J2K),
        opj_destroy_codec);
    if (!stream || !codec) return 0;
    opj_stream_set_user_data(stream.get(), &buffer, nullptr);
    opj_stream_set_user_data_length(stream.get(), buffer.size);
    opj_stream_set_seek_function(stream.get(), seek);
    opj_stream_set_skip_function(stream.get(), skip);
    const auto count = size_t(f.width) * f.height;
    const auto bytes = count * f.samples * f.storage;
    if (encode) {
        if (input_size != bytes) return 0;
        opj_stream_set_write_function(stream.get(), write);
        opj_image_cmptparm_t component[3]{};
        for (unsigned c = 0; c < f.samples; ++c) {
            component[c].dx = component[c].dy = 1;
            component[c].w = f.width;
            component[c].h = f.height;
            component[c].prec = f.stored;
            component[c].sgnd = f.is_signed;
        }
        auto image = std::unique_ptr<opj_image_t, decltype(&opj_image_destroy)>(
            opj_image_create(f.samples, component, f.rgb ? OPJ_CLRSPC_SRGB : OPJ_CLRSPC_GRAY),
            opj_image_destroy);
        if (!image) return 0;
        image->x1 = f.width;
        image->y1 = f.height;
        for (size_t i = 0; i < count; ++i) {
            for (unsigned c = 0; c < f.samples; ++c) {
                const auto* sample = input + (i * f.samples + c) * f.storage;
                uint32_t value = sample[0];
                if (f.storage == 2) value |= uint32_t(sample[1]) << 8;
                const auto sign = f.is_signed ? 1u << (f.stored - 1) : 0u;
                image->comps[c].data[i] = int((value & ((1u << f.stored) - 1)) ^ sign) - int(sign);
            }
        }
        opj_cparameters_t params;
        opj_set_default_encoder_parameters(&params);
        params.tcp_numlayers = 1;
        params.cp_disto_alloc = 1;
        params.tcp_rates[0] = syntax == 91 ? 16 : 0;
        params.irreversible = syntax == 91;
        params.tcp_mct = f.rgb;
        if (!opj_setup_encoder(codec.get(), &params, image.get())
            || !opj_codec_set_threads(codec.get(), 1)
            || !opj_start_compress(codec.get(), image.get(), stream.get())
            || !opj_encode(codec.get(), stream.get())
            || !opj_end_compress(codec.get(), stream.get())) return 0;
        return buffer.offset;
    }
    if (capacity < bytes) return 0;
    opj_stream_set_read_function(stream.get(), read);
    opj_dparameters_t params;
    opj_set_default_decoder_parameters(&params);
    if (!opj_setup_decoder(codec.get(), &params) || !opj_codec_set_threads(codec.get(), 1)) return 0;
    opj_image_t* ptr = nullptr;
    const auto header = opj_read_header(stream.get(), codec.get(), &ptr);
    auto image = std::unique_ptr<opj_image_t, decltype(&opj_image_destroy)>(ptr, opj_image_destroy);
    if (!header || !image || image->numcomps != f.samples) return 0;
    for (unsigned c = 0; c < f.samples; ++c)
        if (image->comps[c].w != f.width || image->comps[c].h != f.height) return 0;
    if (!opj_decode(codec.get(), stream.get(), image.get())
        || !opj_end_decompress(codec.get(), stream.get())) return 0;
    for (size_t i = 0; i < count; ++i) {
        for (unsigned c = 0; c < f.samples; ++c) {
            const auto sample = uint16_t(image->comps[c].data[i]);
            auto* dst = output + (i * f.samples + c) * f.storage;
            dst[0] = uint8_t(sample);
            if (f.storage == 2) dst[1] = uint8_t(sample >> 8);
        }
    }
    return bytes;
}

static size_t jpeg(const Frame& f, unsigned syntax, bool encode,
                   const uint8_t* input, size_t input_size, uint8_t* output, size_t capacity) {
    auto handle = std::unique_ptr<void, decltype(&tj3Destroy)>(
        tj3Init(encode ? TJINIT_COMPRESS : TJINIT_DECOMPRESS), tj3Destroy);
    if (!handle) return 0;
    const auto format = f.samples == 1 ? TJPF_GRAY : TJPF_RGB;
    if (encode) {
        const bool lossless = syntax >= 57;
        const auto subsampling = f.samples == 1 ? TJSAMP_GRAY : lossless ? TJSAMP_444 : TJSAMP_422;
        const auto precision = f.stored <= 8 ? 8 : f.stored <= 12 ? 12 : 16;
        if (capacity < tj3JPEGBufSize(f.width, f.height, subsampling)
            || tj3Set(handle.get(), TJPARAM_NOREALLOC, 1)
            || tj3Set(handle.get(), TJPARAM_QUALITY, 90)
            || tj3Set(handle.get(), TJPARAM_SUBSAMP, subsampling)
            || tj3Set(handle.get(), TJPARAM_PRECISION, precision)
            || tj3Set(handle.get(), TJPARAM_COLORSPACE, f.samples == 1 ? TJCS_GRAY : lossless ? TJCS_RGB : TJCS_YCbCr)
            || tj3Set(handle.get(), TJPARAM_LOSSLESS, lossless)
            || (lossless && tj3Set(handle.get(), TJPARAM_LOSSLESSPSV, syntax == 57 ? 2 : 1))) return 0;
        size_t length = capacity;
        auto* destination = output;
        const auto result = precision == 8
            ? tj3Compress8(handle.get(), input, f.width, 0, f.height, format, &destination, &length)
            : precision == 12
            ? tj3Compress12(handle.get(), reinterpret_cast<const short*>(input), f.width, 0, f.height, format, &destination, &length)
            : tj3Compress16(handle.get(), reinterpret_cast<const unsigned short*>(input), f.width, 0, f.height, format, &destination, &length);
        return result == 0 && length <= capacity ? length : 0;
    }
    if (tj3DecompressHeader(handle.get(), input, input_size)
        || tj3Get(handle.get(), TJPARAM_JPEGWIDTH) != int(f.width)
        || tj3Get(handle.get(), TJPARAM_JPEGHEIGHT) != int(f.height)
        || (tj3Get(handle.get(), TJPARAM_SUBSAMP) == TJSAMP_GRAY ? 1u : 3u) != f.samples) return 0;
    const auto precision = tj3Get(handle.get(), TJPARAM_PRECISION);
    const auto bytes = size_t(f.width) * f.height * f.storage * f.samples;
    if (capacity < bytes || unsigned((precision + 7) / 8) != f.storage) return 0;
    const auto result = precision <= 8
        ? tj3Decompress8(handle.get(), input, input_size, output, 0, format)
        : precision <= 12
        ? tj3Decompress12(handle.get(), input, input_size, reinterpret_cast<short*>(output), 0, format)
        : tj3Decompress16(handle.get(), input, input_size, reinterpret_cast<unsigned short*>(output), 0, format);
    return result == 0 ? bytes : 0;
}

static size_t jpeg_ls(const Frame& f, unsigned syntax, bool encode, const uint8_t* input,
                     size_t input_size, uint8_t* output, size_t capacity) {
    size_t bytes = 0;
    if (encode) {
        auto handle = std::unique_ptr<charls_jpegls_encoder, decltype(&charls_jpegls_encoder_destroy)>(
            charls_jpegls_encoder_create(), charls_jpegls_encoder_destroy);
        charls_frame_info frame{f.width, f.height, int32_t(f.stored), int32_t(f.samples)};
        if (!handle || charls_jpegls_encoder_set_frame_info(handle.get(), &frame) != charls_jpegls_errc::success
            || charls_jpegls_encoder_set_near_lossless(handle.get(), syntax == 81 ? 3 : 0) != charls_jpegls_errc::success
            || charls_jpegls_encoder_set_interleave_mode(handle.get(), f.samples == 1 ? charls::interleave_mode::none : charls::interleave_mode::sample) != charls_jpegls_errc::success
            || charls_jpegls_encoder_set_destination_buffer(handle.get(), output, capacity) != charls_jpegls_errc::success
            || charls_jpegls_encoder_encode_from_buffer(handle.get(), input, input_size, 0) != charls_jpegls_errc::success
            || charls_jpegls_encoder_get_bytes_written(handle.get(), &bytes) != charls_jpegls_errc::success) return 0;
    } else {
        auto handle = std::unique_ptr<charls_jpegls_decoder, decltype(&charls_jpegls_decoder_destroy)>(
            charls_jpegls_decoder_create(), charls_jpegls_decoder_destroy);
        if (!handle || charls_jpegls_decoder_set_source_buffer(handle.get(), input, input_size) != charls_jpegls_errc::success
            || charls_jpegls_decoder_read_header(handle.get()) != charls_jpegls_errc::success
            || charls_jpegls_decoder_get_destination_size(handle.get(), 0, &bytes) != charls_jpegls_errc::success
            || bytes > capacity
            || charls_jpegls_decoder_decode_to_buffer(handle.get(), output, capacity, 0) != charls_jpegls_errc::success) return 0;
    }
    return bytes;
}

static size_t openjph(const Frame& f, unsigned syntax, bool encode,
                      const uint8_t* input, size_t input_size, uint8_t* output, size_t capacity) {
    ojph::codestream codec;
    size_t rows[3]{};
    if (encode) {
        ojph::mem_outfile stream;
        stream.open();
        auto siz = codec.access_siz();
        siz.set_image_extent(ojph::point(f.width, f.height));
        siz.set_num_components(f.samples);
        for (unsigned c = 0; c < f.samples; ++c) {
            siz.set_component(c, ojph::point(1, 1), f.stored, f.is_signed != 0);
        }
        auto cod = codec.access_cod();
        cod.set_num_decomposition(5);
        cod.set_block_dims(64, 64);
        cod.set_progression_order("RPCL");
        cod.set_color_transform(f.rgb != 0);
        cod.set_reversible(syntax != 203);
        if (syntax == 203) codec.access_qcd().set_irrev_quant(-1.0f);
        codec.set_tilepart_divisions(true, false);
        codec.request_tlm_marker(true);
        codec.set_planar(!f.rgb);
        codec.write_headers(&stream);
        ojph::ui32 component;
        auto* line = codec.exchange(nullptr, component);
        for (size_t i = 0; i < size_t(f.height) * f.samples; ++i) {
            const auto y = rows[component]++;
            for (size_t x = 0; x < f.width; ++x) {
                const auto* src = input + ((y * f.width + x) * f.samples + component) * f.storage;
                const unsigned bits = f.storage == 1 ? src[0] : src[0] | (unsigned(src[1]) << 8);
                const unsigned sign = f.is_signed ? 1u << (f.stored - 1) : 0;
                line->i32[x] = int((bits & ((1u << f.stored) - 1)) ^ sign) - int(sign);
            }
            line = codec.exchange(line, component);
        }
        codec.flush();
        const auto length = stream.get_used_size();
        if (length <= capacity) std::memcpy(output, stream.get_data(), length);
        codec.close();
        return length <= capacity ? length : 0;
    }

    ojph::mem_infile stream;
    stream.open(input, input_size);
    codec.read_headers(&stream);
    auto siz = codec.access_siz();
    const auto bytes = size_t(f.width) * f.height * f.samples * f.storage;
    if (bytes > capacity || siz.get_num_components() != f.samples) return 0;
    for (unsigned c = 0; c < f.samples; ++c) {
        if (siz.get_recon_width(c) != f.width || siz.get_recon_height(c) != f.height
            || siz.get_bit_depth(c) > f.storage * 8) return 0;
    }
    codec.set_planar(!codec.access_cod().is_using_color_transform());
    codec.create();
    for (size_t i = 0; i < size_t(f.height) * f.samples; ++i) {
        ojph::ui32 component;
        const auto* line = codec.pull(component);
        const auto y = rows[component]++;
        const unsigned precision = siz.get_bit_depth(component);
        const int sign = siz.is_signed(component) ? 1 << (precision - 1) : 0;
        const int maximum = (1 << precision) - 1 - sign;
        for (size_t x = 0; x < f.width; ++x) {
            auto* dst = output + ((y * f.width + x) * f.samples + component) * f.storage;
            const auto value = uint16_t(std::clamp(line->i32[x], -sign, maximum));
            dst[0] = uint8_t(value);
            if (f.storage == 2) dst[1] = uint8_t(value >> 8);
        }
    }
    codec.close();
    return bytes;
}

static size_t benchmark_frame(
    const Frame* frame, unsigned syntax, unsigned encode, const uint8_t* input,
    size_t input_size, uint8_t* output, size_t capacity) {
    if (!frame || !frame->width || !frame->height || (frame->samples != 1 && frame->samples != 3)
        || (frame->storage != 1 && frame->storage != 2) || !frame->stored
        || frame->stored > frame->storage * 8) return 0;
    switch (syntax) {
    case 50: case 51: case 57: case 70:
        return jpeg(*frame, syntax, encode != 0, input, input_size, output, capacity);
    case 80: case 81:
        return jpeg_ls(*frame, syntax, encode != 0, input, input_size, output, capacity);
    case 90: case 91:
        return openjpeg(*frame, syntax, encode != 0, input, input_size, output, capacity);
    case 201: case 202: case 203:
        return openjph(*frame, syntax, encode != 0, input, input_size, output, capacity);
    default:
        return 0;
    }
}

struct Measurement {
    double median_ms;
    std::vector<uint8_t> output;
};

static Measurement measure(const Frame& frame, unsigned syntax, bool encode, unsigned runs,
                           const std::vector<uint8_t>& input) {
    if (runs == 0 || runs > 100000 || frame.width > 65535 || frame.height > 65535
        || frame.samples > 3 || frame.storage > 2
        || size_t(frame.width) * frame.height * frame.samples * frame.storage > 256 * 1024 * 1024) {
        throw std::runtime_error("run count or frame layout out of range");
    }
    const auto raw_size = size_t(frame.width) * frame.height * frame.samples * frame.storage;
    if (encode && input.size() != raw_size) throw std::runtime_error("incorrect native frame length");
    std::vector<uint8_t> output(encode ? raw_size * 8 + 65536 : raw_size);
    const auto operation = [&] {
        return benchmark_frame(&frame, syntax, encode, input.data(), input.size(),
            output.data(), output.size());
    };
    const auto length = operation();
    if (!length || length > output.size()) throw std::runtime_error("native codec failed");
    std::vector<double> timings;
    timings.reserve(runs);
    for (unsigned i = 0; i < runs; ++i) {
        const auto start = std::chrono::steady_clock::now();
        const auto size = operation();
        const auto stop = std::chrono::steady_clock::now();
        if (size != length) throw std::runtime_error("native codec returned a different length");
        timings.push_back(std::chrono::duration<double, std::milli>(stop - start).count());
    }
    std::sort(timings.begin(), timings.end());
    output.resize(length);
    return {(timings[(runs - 1) / 2] + timings[runs / 2]) / 2, std::move(output)};
}

static void serve() {
    _setmode(_fileno(stdin), _O_BINARY);
    _setmode(_fileno(stdout), _O_BINARY);
    std::cin.tie(nullptr);
    uint32_t request[11];
    while (std::cin.read(reinterpret_cast<char*>(request), sizeof(request))) {
        const auto size = request[10];
        if (size > 256 * 1024 * 1024) throw std::runtime_error("input frame exceeds pipe limit");
        std::vector<uint8_t> input(size);
        if (!std::cin.read(reinterpret_cast<char*>(input.data()), size)) {
            throw std::runtime_error("incomplete input frame");
        }
        const Frame frame{request[3], request[4], request[5], request[6], request[7], request[8], request[9]};
        Measurement result{};
        try {
            result = measure(frame, request[0], request[1] != 0, request[2], input);
        } catch (const std::exception& error) {
            std::cerr << error.what() << '\n';
        }
        const auto length = static_cast<uint32_t>(result.output.size());
        std::cout.write(reinterpret_cast<const char*>(&length), sizeof(length));
        std::cout.write(reinterpret_cast<const char*>(&result.median_ms), sizeof(result.median_ms));
        if (length) std::cout.write(reinterpret_cast<const char*>(result.output.data()), length);
        std::cout.flush();
        if (!std::cout) throw std::runtime_error("cannot write response");
    }
    if (std::cin.gcount()) throw std::runtime_error("incomplete benchmark request");
}

int main(int argc, char** argv) try {
    if (argc == 2 && std::strcmp(argv[1], "serve") == 0) {
        serve();
        return 0;
    }
    if (argc != 13) {
        throw std::runtime_error("usage: INPUT OUTPUT SYNTAX encode|decode RUNS WIDTH HEIGHT STORED STORAGE SAMPLES SIGNED RGB");
    }
    std::ifstream file(argv[1], std::ios::binary);
    if (!file) throw std::runtime_error("cannot open frame input");
    const std::vector<uint8_t> input((std::istreambuf_iterator<char>(file)), {});
    const auto number = [&](int i) { return static_cast<unsigned>(std::stoul(argv[i])); };
    const Frame frame{number(6), number(7), number(8), number(9), number(10), number(11), number(12)};
    const bool encode = std::strcmp(argv[4], "encode") == 0;
    if (!encode && std::strcmp(argv[4], "decode") != 0)
        throw std::runtime_error("expected encode or decode");
    const auto output = measure(frame, number(3), encode, number(5), input);
    std::ofstream result(argv[2], std::ios::binary);
    result.write(reinterpret_cast<const char*>(output.output.data()), output.output.size());
    if (!result) throw std::runtime_error("cannot write frame output");
    std::cout << std::fixed << std::setprecision(6)
              << output.median_ms << '\n';
    return 0;
} catch (const std::exception& error) {
    std::cerr << error.what() << '\n';
    return 1;
}
