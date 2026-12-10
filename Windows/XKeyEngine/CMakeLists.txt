cmake_minimum_required(VERSION 3.20)
project(XKeyEngine LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

set(ENGINE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../Sources/Engine")

add_library(XKeyEngine SHARED
    "${ENGINE_DIR}/Engine.cpp"
    "${ENGINE_DIR}/Vietnamese.cpp"
    "${ENGINE_DIR}/Macro.cpp"
    "${ENGINE_DIR}/SmartSwitchKey.cpp"
    "${ENGINE_DIR}/ConvertTool.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/XKeyWinHook.cpp"
)

target_include_directories(XKeyEngine PRIVATE
    "${ENGINE_DIR}"
    "${CMAKE_CURRENT_SOURCE_DIR}"
)

target_compile_definitions(XKeyEngine PRIVATE
    XKEY_ENGINE_EXPORTS
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
    _CRT_SECURE_NO_WARNINGS
)

if(MSVC)
    target_compile_options(XKeyEngine PRIVATE /utf-8 /W3 /wd4244 /wd4267 /wd4018)
endif()

target_link_libraries(XKeyEngine PRIVATE user32)

set_target_properties(XKeyEngine PROPERTIES
    OUTPUT_NAME "XKeyEngine"
    PREFIX ""
    MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>"
)
