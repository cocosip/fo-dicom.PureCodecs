cmake_minimum_required(VERSION 3.16)
project(PureCodecsReference LANGUAGES C CXX)

set(BUILD_SHARED_LIBS OFF CACHE BOOL "")
set(BUILD_STATIC_LIBS ON CACHE BOOL "")
set(CHARLS_BUILD_TESTS OFF CACHE BOOL "")
set(CHARLS_BUILD_FUZZ_TEST OFF CACHE BOOL "")
set(CHARLS_BUILD_SAMPLES OFF CACHE BOOL "")
set(BUILD_CODEC OFF CACHE BOOL "")
set(OJPH_ENABLE_TIFF_SUPPORT OFF CACHE BOOL "")
set(OJPH_BUILD_EXECUTABLES OFF CACHE BOOL "")

add_subdirectory("${CHARLS_SOURCE}" charls EXCLUDE_FROM_ALL)
add_subdirectory("${OPENJPEG_SOURCE}" openjpeg EXCLUDE_FROM_ALL)
add_subdirectory("${OPENJPH_SOURCE}" openjph EXCLUDE_FROM_ALL)

add_executable(native-bench native.cpp)
set_target_properties(native-bench PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}")
target_compile_features(native-bench PRIVATE cxx_std_17)
target_include_directories(native-bench PRIVATE "${JPEG_SOURCE}/src" "${JPEG_SOURCE}"
    "${OPENJPEG_SOURCE}/src/lib/openjp2" "${CMAKE_CURRENT_BINARY_DIR}/openjpeg/src/lib/openjp2")
target_link_libraries(native-bench PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/jpeg/turbojpeg-static.lib"
    charls openjp2 openjph)
