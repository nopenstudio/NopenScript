cmake_minimum_required(VERSION 3.20)
project(NopenRuntime LANGUAGES C)

add_executable(nopen-runtime src/main.c)
target_compile_features(nopen-runtime PRIVATE c_std_11)

if(MSVC)
    target_compile_options(nopen-runtime PRIVATE /W4)
else()
    target_compile_options(nopen-runtime PRIVATE -Wall -Wextra -Wpedantic)
endif()

include(CTest)
if(BUILD_TESTING)
    add_test(NAME runtime-version COMMAND nopen-runtime --version)
    set_tests_properties(runtime-version PROPERTIES
        PASS_REGULAR_EXPRESSION "Nopen Runtime 0[.]0[.]0-foundation")

    add_test(NAME runtime-rejects-unsupported-args COMMAND nopen-runtime --unsupported)
    set_tests_properties(runtime-rejects-unsupported-args PROPERTIES WILL_FAIL TRUE)
endif()
