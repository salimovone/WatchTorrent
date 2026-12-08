cmake_minimum_required(VERSION 3.25)
project(VoiceConnection LANGUAGES CXX)
if(NOT WIN32 AND NOT (UNIX AND NOT APPLE))
  message(FATAL_ERROR "Use the Android AAR for Android. This bridge builds the Windows and Linux adapters.")
endif()
set(VOICE_NATIVE_PACKAGE "" CACHE PATH "Extracted NTgCalls 3.0.7 shared package")
if(NOT EXISTS "${VOICE_NATIVE_PACKAGE}/include/ntgcalls.h")
  message(FATAL_ERROR "Set VOICE_NATIVE_PACKAGE to the extracted, pinned NTgCalls shared package.")
endif()
add_library(ntgcalls SHARED IMPORTED)
if(WIN32)
  set_target_properties(ntgcalls PROPERTIES
    IMPORTED_IMPLIB "${VOICE_NATIVE_PACKAGE}/lib/ntgcalls.lib"
    IMPORTED_LOCATION "${VOICE_NATIVE_PACKAGE}/lib/ntgcalls.dll"
    INTERFACE_INCLUDE_DIRECTORIES "${VOICE_NATIVE_PACKAGE}/include")
else()
  find_library(NTGCALLS_LIB NAMES ntgcalls PATHS "${VOICE_NATIVE_PACKAGE}/lib" NO_DEFAULT_PATH REQUIRED)
  set_target_properties(ntgcalls PROPERTIES
    IMPORTED_LOCATION "${NTGCALLS_LIB}"
    INTERFACE_INCLUDE_DIRECTORIES "${VOICE_NATIVE_PACKAGE}/include")
endif()
add_library(voiceconnection_native SHARED bridge.cpp bridge.h)
target_compile_features(voiceconnection_native PRIVATE cxx_std_20)
target_link_libraries(voiceconnection_native PRIVATE ntgcalls)
if(UNIX AND NOT APPLE)
  set_target_properties(voiceconnection_native PROPERTIES
    BUILD_WITH_INSTALL_RPATH TRUE
    INSTALL_RPATH "$ORIGIN")
  file(GLOB NTGCALLS_RUNTIME_LIBS "${VOICE_NATIVE_PACKAGE}/lib/libntgcalls.so*")
  foreach(_lib IN LISTS NTGCALLS_RUNTIME_LIBS)
    add_custom_command(TARGET voiceconnection_native POST_BUILD
      COMMAND "${CMAKE_COMMAND}" -E copy_if_different "${_lib}" "$<TARGET_FILE_DIR:voiceconnection_native>"
      VERBATIM)
  endforeach()
else()
  add_custom_command(TARGET voiceconnection_native POST_BUILD
    COMMAND "${CMAKE_COMMAND}" -E copy_if_different "$<TARGET_FILE:ntgcalls>" "$<TARGET_FILE_DIR:voiceconnection_native>"
    VERBATIM)
endif()
