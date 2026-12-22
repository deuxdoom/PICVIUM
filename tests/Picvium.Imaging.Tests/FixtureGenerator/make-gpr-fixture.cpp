// Test-fixture tool (T1-FMT-C3c): encodes an independent CFA DNG fixture as a VC-5 GPR with the GoPro GPR SDK writer.
// Built and run only by make-gpr-fixtures.ps1 in the dev temp; never shipped.
#include "gpr.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>

int main(int argc, char** argv) {
    if (argc != 3) return 2;
    FILE* file = std::fopen(argv[1], "rb");
    if (!file) return 3;
    std::fseek(file, 0, SEEK_END);
    long size = std::ftell(file);
    std::rewind(file);
    gpr_buffer input = {std::malloc(size), static_cast<size_t>(size)}, output = {};
    if (!input.buffer || std::fread(input.buffer, 1, size, file) != static_cast<size_t>(size)) return 4;
    std::fclose(file);
    gpr_allocator allocator = {std::malloc, std::free};
    gpr_parameters parameters;
    gpr_parameters_set_defaults(&parameters);
    if (!gpr_parse_metadata(&allocator, &input, &parameters)) return 5;
    // The writer always stores ColorMatrix2; the fixture has one matrix, and a zero matrix is unreadable DNG.
    std::memcpy(&parameters.profile_info.color_matrix_2, &parameters.profile_info.color_matrix_1,
        sizeof(parameters.profile_info.color_matrix_1));
    if (!gpr_convert_dng_to_gpr(&allocator, &parameters, &input, &output)) return 6;
    file = std::fopen(argv[2], "wb");
    if (!file || std::fwrite(output.buffer, 1, output.size, file) != output.size) return 7;
    std::fclose(file);
    std::printf("%ux%u -> %zu bytes\n", parameters.input_width, parameters.input_height, static_cast<size_t>(output.size));
    return 0;
}
