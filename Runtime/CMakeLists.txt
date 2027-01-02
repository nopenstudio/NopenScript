cmake_minimum_required(VERSION 3.20)
project(NopenRuntime LANGUAGES C)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_C_EXTENSIONS OFF)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

option(NOPEN_BUILD_CLI "Build nopen-runtime CLI executable" ON)
option(NOPEN_ENABLE_SANITIZERS "Enable ASan/UBSan on GCC/Clang" OFF)

if(ANDROID)
    # Android NDK builds primarily consume libnopen_runtime.so & libnopen_std_native.so via JNI.
    set(NOPEN_BUILD_CLI OFF CACHE BOOL "Build nopen-runtime CLI executable" FORCE)
endif()

set(NOPEN_CORE_SOURCES
    src/napp_loader.c
    src/napp_verifier.c
    src/napp_native.c
    src/napp_vm.c
    src/napp_disasm.c
)

function(nopen_apply_warnings target_name)
    if(MSVC)
        target_compile_options(${target_name} PRIVATE /W4 /fp:precise)
        target_compile_definitions(${target_name} PRIVATE _CRT_SECURE_NO_WARNINGS)
    else()
        target_compile_options(${target_name} PRIVATE
            -Wall -Wextra -Werror -fno-fast-math -ffp-contract=off)
        if(NOPEN_ENABLE_SANITIZERS AND NOT ARGV1 STREQUAL "provider")
            target_compile_options(${target_name} PRIVATE -fsanitize=address,undefined -fno-omit-frame-pointer)
            target_link_options(${target_name} PRIVATE -fsanitize=address,undefined)
        endif()
    endif()
endfunction()

function(nopen_link_platform_libs target_name)
    if(WIN32)
        target_link_libraries(${target_name} PRIVATE kernel32)
    elseif(ANDROID)
        target_link_libraries(${target_name} PRIVATE m dl)
    else()
        target_link_libraries(${target_name} PRIVATE m dl pthread)
    endif()
endfunction()

# Static core library shared by CLI, embeddable shared library, and tests
add_library(nopen_runtime_core STATIC ${NOPEN_CORE_SOURCES})
target_include_directories(nopen_runtime_core PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}/include
    ${CMAKE_CURRENT_SOURCE_DIR}/src
)
nopen_apply_warnings(nopen_runtime_core)
nopen_link_platform_libs(nopen_runtime_core)

# Embeddable shared runtime library (Linux: libnopen_runtime.so, Windows: nopen_runtime.dll, Android: arm64-v8a/libnopen_runtime.so)
add_library(nopen_runtime SHARED
    ${NOPEN_CORE_SOURCES}
    src/nopen_embed.c
    src/nopen_std_native.c
)
set_target_properties(nopen_runtime PROPERTIES OUTPUT_NAME "nopen_runtime")
target_compile_definitions(nopen_runtime PRIVATE NOPEN_EMBED_BUILDING_DLL)
target_include_directories(nopen_runtime PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}/include
    PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/src
)
nopen_apply_warnings(nopen_runtime)
nopen_link_platform_libs(nopen_runtime)

# Standard native provider shared library (libnopen_std_native.so / nopen_std_native.dll)
add_library(nopen_std_native SHARED src/nopen_std_native.c)
set_target_properties(nopen_std_native PROPERTIES OUTPUT_NAME "nopen_std_native")
target_include_directories(nopen_std_native PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/src)
if(CMAKE_SYSTEM_NAME STREQUAL "Linux" OR ANDROID)
    nopen_apply_warnings(nopen_std_native provider)
    target_link_options(nopen_std_native PRIVATE -nostartfiles -Wl,-z,relro,-z,now,-z,noexecstack)
else()
    nopen_apply_warnings(nopen_std_native)
endif()

# Desktop CLI executable (nopen-runtime / nopen-runtime.exe)
if(NOPEN_BUILD_CLI)
    add_executable(nopen-runtime src/main.c)
    target_link_libraries(nopen-runtime PRIVATE nopen_runtime_core)
    nopen_apply_warnings(nopen-runtime)
endif()

include(CTest)
if(BUILD_TESTING AND NOT CMAKE_CROSSCOMPILING AND NOPEN_BUILD_CLI)
    add_test(NAME runtime-version COMMAND nopen-runtime --version)
    set_tests_properties(runtime-version PROPERTIES
        PASS_REGULAR_EXPRESSION "Nopen Runtime 0[.]0[.]0-foundation")

    add_test(NAME runtime-rejects-unsupported-args COMMAND nopen-runtime --unsupported)
    set_tests_properties(runtime-rejects-unsupported-args PROPERTIES WILL_FAIL TRUE)

    add_test(NAME runtime-verify-fixture
        COMMAND nopen-runtime verify ${CMAKE_CURRENT_SOURCE_DIR}/fixtures/01_arith_tut.app)
    set_tests_properties(runtime-verify-fixture PROPERTIES
        PASS_REGULAR_EXPRESSION "VERIFY_OK:.*mvp_admitted=true")

    add_test(NAME runtime-run-fixture
        COMMAND nopen-runtime run ${CMAKE_CURRENT_SOURCE_DIR}/fixtures/01_arith_tut.app)
    set_tests_properties(runtime-run-fixture PROPERTIES
        PASS_REGULAR_EXPRESSION "ROOT_OUTGOING: \\[8\\]")

    add_executable(test_embed test/test_embed.c src/nopen_embed.c src/nopen_std_native.c)
    target_link_libraries(test_embed PRIVATE nopen_runtime_core)
    nopen_apply_warnings(test_embed)
    add_dependencies(test_embed nopen_std_native)
    # Place libnopen_std_native.so where test_embed expects relative build/ path if built via CMake
    add_custom_command(TARGET test_embed POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E make_directory ${CMAKE_CURRENT_BINARY_DIR}/build
        COMMAND ${CMAKE_COMMAND} -E copy_if_different
            $<TARGET_FILE:nopen_std_native>
            ${CMAKE_CURRENT_BINARY_DIR}/build/$<TARGET_FILE_NAME:nopen_std_native>
        COMMAND ${CMAKE_COMMAND} -E copy_directory
            ${CMAKE_CURRENT_SOURCE_DIR}/fixtures
            ${CMAKE_CURRENT_BINARY_DIR}/fixtures
    )
    add_test(NAME runtime-test-embed COMMAND test_embed WORKING_DIRECTORY ${CMAKE_CURRENT_BINARY_DIR})
    set_tests_properties(runtime-test-embed PROPERTIES
        PASS_REGULAR_EXPRESSION "EMBED_SUMMARY: PASS=6 FAIL=0 TOTAL=6")

    if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
        add_library(nopen_test_echo SHARED test/echo_native.c)
        target_include_directories(nopen_test_echo PRIVATE src)
        nopen_apply_warnings(nopen_test_echo provider)
        target_link_options(nopen_test_echo PRIVATE -nostartfiles -Wl,-z,relro,-z,now,-z,noexecstack)
        add_executable(test_mvp test/test_mvp.c)
        target_link_libraries(test_mvp PRIVATE nopen_runtime_core)
        nopen_apply_warnings(test_mvp)
        add_dependencies(test_mvp test_embed nopen_test_echo)
        add_custom_command(TARGET test_mvp POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E copy_if_different $<TARGET_FILE:nopen_test_echo>
                ${CMAKE_CURRENT_BINARY_DIR}/build/$<TARGET_FILE_NAME:nopen_test_echo>)
        add_test(NAME runtime-test-mvp COMMAND test_mvp WORKING_DIRECTORY ${CMAKE_CURRENT_BINARY_DIR})
    endif()
endif()
