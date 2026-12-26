cmake_minimum_required(VERSION 3.30)
project(LucentPathReblur LANGUAGES CXX)

set(UNITY_EDITOR_ROOT "" CACHE PATH "Unity Editor directory containing Data/PluginAPI")
set(NRD_ROOT "" CACHE PATH "Built NVIDIA NRD v4.18.0 checkout")
set(NRI_ROOT "${NRD_ROOT}/build/_deps/nri-src" CACHE PATH "NRI source used to build NRD")
set(NRD_LIBRARY_DIR "${NRD_ROOT}/_Bin/Release" CACHE PATH "Directory containing the static NRD and NRI libraries")

add_library(LucentPathReblur SHARED LucentPathReblur.cpp)
set_target_properties(LucentPathReblur PROPERTIES OUTPUT_NAME LucentPathReblurV2)
target_compile_features(LucentPathReblur PRIVATE cxx_std_17)
target_compile_definitions(LucentPathReblur PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN)
target_include_directories(LucentPathReblur PRIVATE
    "${UNITY_EDITOR_ROOT}/Data/PluginAPI"
    "${NRD_ROOT}/Include"
    "${NRD_ROOT}/Integration"
    "${NRI_ROOT}/Include")
target_link_libraries(LucentPathReblur PRIVATE
    "${NRD_LIBRARY_DIR}/NRD.lib"
    "${NRD_LIBRARY_DIR}/NRI.lib"
    "${NRD_ROOT}/build/_deps/nri-build/Release/NRI_D3D12.lib"
    "${NRD_ROOT}/build/_deps/nri-build/Release/NRI_Validation.lib"
    "${NRD_ROOT}/build/_deps/nri-build/Release/NRI_Shared.lib"
    "${NRD_ROOT}/build/_deps/shadermake-build/Release/ShaderMakeBlob.lib"
    d3d12 dxgi dxguid)
