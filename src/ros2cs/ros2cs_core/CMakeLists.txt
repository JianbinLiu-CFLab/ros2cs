# Copyright 2019-2021 Robotec.ai
# Modifications Copyright (c) 2026 Jianbin Liu.
#
# Modifications by Jianbin Liu:
# - Updated standalone dependency closure and Jazzy runtime build metadata.
# - Made standalone imported-target lookup fail loudly and versioned DLL sorting natural when supported.
# - Collected Fast DDS 3 (fastdds/fastcdr targets) and optional iceoryx packages for Linux standalone builds.
# - Resolved the zenoh-c runtime for standalone builds on Linux as well as Windows.
# - Collected the Fast DDS dynamic typesupport that rmw_fastrtps_cpp links on Linux from Jazzy on.
# - Collected the Lyrical rcl_logging_implementation and rosidl_buffer_backend_registry runtimes on Linux.
# - Shipped the Windows VC++ runtime from the build toolset's redist instead of the older ROS copy.
# - Removed the current-directory entry from the standalone Linux RPATH.
#
# Licensed under the Apache License, Version 2.0 (the "License");
# you may not use this file except in compliance with the License.
# You may obtain a copy of the License at
#
#    http://www.apache.org/licenses/LICENSE-2.0
#
# Unless required by applicable law or agreed to in writing, software
# distributed under the License is distributed on an "AS IS" BASIS,
# WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
# See the License for the specific language governing permissions and
# limitations under the License.

cmake_minimum_required(VERSION 3.6)

project(ros2cs_core C)

# Default to C11
if(NOT CMAKE_C_STANDARD)
  set(CMAKE_C_STANDARD 11)
endif()
if(CMAKE_COMPILER_IS_GNUCC OR CMAKE_C_COMPILER_ID MATCHES "Clang")
  add_compile_options(-Wall -Wextra)
endif()

find_package(ros2cs_common REQUIRED)
find_package(ament_cmake_export_assemblies REQUIRED)
find_package(ament_cmake REQUIRED)
find_package(dotnet_cmake_module REQUIRED)

set(CSHARP_TARGET_FRAMEWORK "netstandard2.0")
set(CSBUILD_TOOL "DotNetCore")

find_package(DotNETExtra REQUIRED)

# Used by ros2cs_native
find_package(rcl REQUIRED)
find_package(rcutils REQUIRED)
find_package(rmw REQUIRED)
find_package(rosidl_generator_c REQUIRED)

# Only build the library if a C typesupport exists
get_rmw_typesupport(typesupport_impls "rmw_implementation" LANGUAGE "c")
if(typesupport_impls STREQUAL "")
  message(STATUS "Skipping rclcs because no C typesupport library was found.")
  return()
endif()

function(configure_csharp_c_extension_library _library_name)
  install(TARGETS ${_library_name} EXPORT ${_library_name}
    ARCHIVE DESTINATION lib
    LIBRARY DESTINATION lib
    RUNTIME DESTINATION bin
  )
endfunction()

function(ros2cs_target_dependencies target)
  if(COMMAND ament_target_dependencies)
    ament_target_dependencies(${target} ${ARGN})
    return()
  endif()

  foreach(_pkg_name ${ARGN})
    if(NOT ${_pkg_name}_FOUND)
      message(FATAL_ERROR "Package '${_pkg_name}' was not found before linking ${target}")
    endif()

    set(_dependency_targets "")
    foreach(_candidate ${${_pkg_name}_TARGETS} ${${_pkg_name}_INTERFACES})
      if(TARGET "${_candidate}")
        list(APPEND _dependency_targets "${_candidate}")
      endif()
    endforeach()

    if(_dependency_targets)
      target_link_libraries(${target} ${_dependency_targets})
    else()
      target_compile_definitions(${target} PUBLIC ${${_pkg_name}_DEFINITIONS})
      target_include_directories(${target} PUBLIC ${${_pkg_name}_INCLUDE_DIRS})

      set(_dependency_libraries "")
      foreach(_library ${${_pkg_name}_LIBRARIES})
        if(NOT "${${_pkg_name}_LIBRARY_DIRS}" STREQUAL "")
          if(NOT IS_ABSOLUTE ${_library} OR NOT EXISTS ${_library})
            unset(_resolved_library CACHE)
            find_library(
              _resolved_library
              NAMES ${_library}
              PATHS ${${_pkg_name}_LIBRARY_DIRS}
              NO_DEFAULT_PATH
            )
            if(_resolved_library)
              set(_library ${_resolved_library})
            endif()
          endif()
        endif()
        list(APPEND _dependency_libraries ${_library})
      endforeach()

      if(_dependency_libraries)
        target_link_libraries(${target} ${_dependency_libraries})
      endif()

      set(_dependency_link_flags ${${_pkg_name}_LINK_FLAGS})
      foreach(_link_flag IN LISTS _dependency_link_flags)
        set_property(TARGET ${target} APPEND_STRING PROPERTY LINK_FLAGS " ${_link_flag} ")
      endforeach()
    endif()
  endforeach()
endfunction()

add_library(
  ros2cs_native SHARED
  native/rcl_native_interface.c
  native/rmw_native_interface.c
)

ros2cs_target_dependencies(ros2cs_native
  "rcl"
  "rcutils"
  "rmw"
  "rosidl_generator_c"
)
ament_export_libraries(ros2cs_native)
ament_export_targets(ros2cs_native)
configure_csharp_c_extension_library(ros2cs_native)

if(UNIX AND NOT APPLE)
  set(CMAKE_SHARED_LINKER_FLAGS "${CMAKE_SHARED_LINKER_FLAGS} -Wl,--no-undefined")
endif()

set(CS_INTERFACES
  interfaces/INode.cs
  interfaces/IClient.cs
  interfaces/IService.cs
  interfaces/IPublisher.cs
  interfaces/ISubscription.cs
)

set(CS_NATIVE
  native/RCLRet.cs
  native/NativeRcl.cs
  native/NativeRclInterface.cs
  native/NativeRmwInterface.cs
  native/NativeTypes.cs
)

set(CS_UTILS
  utils/Utils.cs
)

set(CS_SOURCES
  ${CS_INTERFACES}
  ${CS_NATIVE}
  ${CS_UTILS}
  Clock.cs
  Client.cs
  Service.cs
  NativeReleaseResult.cs
  Node.cs
  NodeOptions.cs
  Publisher.cs
  QualityOfServiceProfile.cs
  Ros2cs.cs
  Subscription.cs
  TopicNamesAndTypes.cs
  WaitSet.cs
  properties/AssemblyInfo.cs
)

set(_assembly_deps_dll "")
foreach(_assembly_dep ${ros2cs_common_ASSEMBLIES_DLL})
  list(APPEND _assembly_deps_dll "${_assembly_dep}")
endforeach()

add_dotnet_library(${PROJECT_NAME}
SOURCES
  ${CS_SOURCES}
  INCLUDE_DLLS
  ${_assembly_deps_dll}
)

install_dotnet(${PROJECT_NAME} DESTINATION lib/dotnet)
ament_export_assemblies_dll("lib/dotnet/${PROJECT_NAME}.dll")

ament_export_dependencies(ros2cs_common)
ament_export_dependencies(ament_cmake)
ament_export_dependencies(rcl)
ament_export_dependencies(rosidl_generator_c)

option(STANDALONE_BUILD "Deploy standalone libraries with build" OFF)

set(ros2_distro "$ENV{ROS_DISTRO}")

# There is an issue with resolving environment variable paths in runtime for "rcpputils" library on ros2 foxy.
# We replacing this library with our patched version. See "resources/rcpputils.diff".
if(ros2_distro STREQUAL "foxy")
  if(WIN32)
    install(FILES "${CMAKE_CURRENT_LIST_DIR}/../../../resources/foxy/Windows/x86_64/rcpputils.dll"
    DESTINATION resources
    )
  elseif(UNIX)
    install(FILES "${CMAKE_CURRENT_LIST_DIR}/../../../resources/foxy/Linux/x86_64/librcpputils.so"
      DESTINATION resources
    )
  endif()
endif()

if(STANDALONE_BUILD)
  find_program(PATCHELF "patchelf")
  if(UNIX)
    if(NOT PATCHELF)
      message(FATAL_ERROR "'patchelf' executable not found. Linux standalone version requires 'patchelf' for patching 'runpath' of certain libraries. You can install it via 'sudo apt install patchelf'")
    else()
      message("'patchelf' found in ${PATCHELF}")
    endif()
  endif()
  set(REQ_STANDALONE_LIBS "")
  set(REQ_THIRD_PARTY_STANDALONE_LIBS "")
  set(REQ_STANDALONE_DLLS "")

  macro(get_standalone_third_party_dependencies _library_name)
    find_file(${_library_name}_PATH NAMES ${ARGN} "${_library_name}")
    if("${${_library_name}_PATH}" STREQUAL "${_library_name}_PATH-NOTFOUND")
      message( FATAL_ERROR "Can't find third party dependency: ${_library_name}" )
    endif()

    message(STATUS "Found third party dependency ${_library_name}: ${${_library_name}_PATH}")
    list(APPEND REQ_THIRD_PARTY_STANDALONE_LIBS ${${_library_name}_PATH})
  endmacro()

  function(get_standalone_dll_search_paths _out)
    set(_paths ${CMAKE_PREFIX_PATH})
    foreach(_prefix ${CMAKE_PREFIX_PATH})
      list(APPEND _paths "${_prefix}/bin" "${_prefix}/Library/bin")
    endforeach()

    if(DEFINED ENV{PATH})
      file(TO_CMAKE_PATH "$ENV{PATH}" _env_path)
      list(APPEND _paths ${_env_path})
    endif()

    list(REMOVE_DUPLICATES _paths)
    set(${_out} ${_paths} PARENT_SCOPE)
  endfunction()

  macro(get_standalone_third_party_dependencies_with_pattern _library_name _pattern)
    find_file(${_library_name}_PATH NAMES ${ARGN})
    if("${${_library_name}_PATH}" STREQUAL "${_library_name}_PATH-NOTFOUND")
      set(${_library_name}_MATCHES "")
      get_standalone_dll_search_paths(_standalone_dll_search_paths)
      foreach(_search_path ${_standalone_dll_search_paths})
        if(IS_DIRECTORY "${_search_path}")
          file(GLOB _matches LIST_DIRECTORIES false "${_search_path}/${_pattern}")
          list(APPEND ${_library_name}_MATCHES ${_matches})
        endif()
      endforeach()
      list(REMOVE_DUPLICATES ${_library_name}_MATCHES)
      if(CMAKE_VERSION VERSION_GREATER_EQUAL "3.18")
        list(SORT ${_library_name}_MATCHES COMPARE NATURAL ORDER DESCENDING)
      else()
        list(SORT ${_library_name}_MATCHES)
        list(REVERSE ${_library_name}_MATCHES)
      endif()
      if("${${_library_name}_MATCHES}" STREQUAL "")
        message( FATAL_ERROR "Can't find third party dependency: ${_library_name} (${_pattern})" )
      endif()
      list(GET ${_library_name}_MATCHES 0 ${_library_name}_PATH)
    endif()

    message(STATUS "Found third party dependency ${_library_name}: ${${_library_name}_PATH}")
    list(APPEND REQ_THIRD_PARTY_STANDALONE_LIBS ${${_library_name}_PATH})
  endmacro()

  macro(install_standalone_third_party)
    install(FILES ${REQ_THIRD_PARTY_STANDALONE_LIBS}
      DESTINATION standalone
    )
  endmacro()

  macro(fetch_target_lib _target)
    string(REGEX REPLACE "::" "_" _target_normalized ${_target})
    set(${_target_normalized}_LIB_PATH "")
    set(_locations IMPORTED_LOCATION_NONE IMPORTED_LOCATION_NOCONFIG IMPORTED_LOCATION_RELEASE IMPORTED_LOCATION_RELWITHDEBINFO IMPORTED_LOCATION_DEBUG)
    foreach(_location ${_locations})
      get_target_property(${_target_normalized}_LIB_PATH ${_target} ${_location})
      if(NOT "${${_target_normalized}_LIB_PATH}" STREQUAL "${_target_normalized}_LIB_PATH-NOTFOUND" AND NOT "${${_target_normalized}_LIB_PATH}" STREQUAL "")
        # message("+++++++++++ ${_target_normalized}_LIB_PATH: >> ${${_target_normalized}_LIB_PATH} with ${_location}")
        break()
      endif()
    endforeach()
    if("${${_target_normalized}_LIB_PATH}" STREQUAL "" OR "${${_target_normalized}_LIB_PATH}" STREQUAL "${_target_normalized}_LIB_PATH-NOTFOUND")
      message(FATAL_ERROR "Imported target ${_target} does not expose a standalone library path")
    endif()
    message(STATUS "Found standalone target dependency ${_target}: ${${_target_normalized}_LIB_PATH}")
  endmacro()

  macro(get_standalone_dependencies _library_name)
    find_package(${_library_name} QUIET)

    if(${${_library_name}_FOUND})
      # Get rmw_dds_common typesupports for dds implementations
      if("${_library_name}" STREQUAL "rmw_dds_common")
        ament_index_get_resources(middleware_implementations "rmw_typesupport")
        foreach(rmw_impl ${middleware_implementations})
          string(REGEX REPLACE "rmw_" "" rmw_impl ${rmw_impl})
          list(APPEND REQ_STANDALONE_LIBS ${rmw_dds_common_LIBRARIES__rosidl_typesupport_${rmw_impl}})
        endforeach()
      endif()

      # Get cyclonedds DDSC
      if("${_library_name}" STREQUAL "CycloneDDS")
        if(WIN32)
          if(NOT ros2_distro STREQUAL "humble")
            fetch_target_lib(CycloneDDS::ddsc)
            list(APPEND REQ_STANDALONE_LIBS 
              ${CycloneDDS_ddsc_LIB_PATH})
          else()
            fetch_target_lib(CycloneDDS::ddsc)
            fetch_target_lib(CycloneDDS::idl)
            fetch_target_lib(CycloneDDS::dds_security_ac)
            fetch_target_lib(CycloneDDS::dds_security_auth)
            fetch_target_lib(CycloneDDS::dds_security_crypto)
            list(APPEND REQ_STANDALONE_LIBS 
              ${CycloneDDS_ddsc_LIB_PATH}
              ${CycloneDDS_idl_LIB_PATH}
              ${CycloneDDS_dds_security_ac_LIB_PATH}
              ${CycloneDDS_dds_security_auth_LIB_PATH}
              ${CycloneDDS_dds_security_crypto_LIB_PATH})
          endif()
        elseif(UNIX)
          fetch_target_lib(CycloneDDS::ddsc)
          list(APPEND REQ_STANDALONE_LIBS ${CycloneDDS_ddsc_LIB_PATH})
        endif()
      endif()

      # Fast DDS 3 (Kilted and later) exports the fastdds and fastcdr targets instead of FastRTPS_LIBRARIES.
      if(UNIX AND "${_library_name}" STREQUAL "fastdds")
        fetch_target_lib(fastdds)
        fetch_target_lib(fastcdr)
        list(APPEND REQ_STANDALONE_LIBS ${fastdds_LIB_PATH} ${fastcdr_LIB_PATH})
      endif()

      # Optional runtime packages that only export a <package>::<package> target (see the list below).
      if(UNIX AND "${_library_name}" IN_LIST ros2_optional_target_libs)
        fetch_target_lib(${_library_name}::${_library_name})
        list(APPEND REQ_STANDALONE_LIBS ${${_library_name}_${_library_name}_LIB_PATH})
      endif()

      # Get C++ runtime support libraries used by tf2/rclcpp based packages.
      if(UNIX AND "${_library_name}" STREQUAL "class_loader")
        fetch_target_lib(class_loader::class_loader)
        list(APPEND REQ_STANDALONE_LIBS ${class_loader_class_loader_LIB_PATH})
      endif()

      if(UNIX AND "${_library_name}" STREQUAL "libstatistics_collector")
        fetch_target_lib(libstatistics_collector::libstatistics_collector)
        list(APPEND REQ_STANDALONE_LIBS ${libstatistics_collector_libstatistics_collector_LIB_PATH})
      endif()

      if(UNIX AND "${_library_name}" STREQUAL "rclcpp")
        fetch_target_lib(rclcpp::rclcpp)
        list(APPEND REQ_STANDALONE_LIBS ${rclcpp_rclcpp_LIB_PATH})
      endif()

      if(UNIX AND "${_library_name}" STREQUAL "rclcpp_action")
        fetch_target_lib(rclcpp_action::rclcpp_action)
        list(APPEND REQ_STANDALONE_LIBS ${rclcpp_action_rclcpp_action_LIB_PATH})
      endif()

      # Get spdlog and dependency
      if(UNIX AND "${_library_name}" STREQUAL "spdlog")
        include(${${_library_name}_CONFIG})
        fetch_target_lib(spdlog::spdlog)
        list(APPEND REQ_STANDALONE_LIBS ${spdlog_spdlog_LIB_PATH})
        if(ros2_distro STREQUAL "humble")
          fetch_target_lib(fmt::fmt)
          list(APPEND REQ_STANDALONE_LIBS ${fmt_fmt_LIB_PATH})
        endif()
      endif()

      # Get rmw_cyclonedds_cpp imported target for distros that provide the runtime DLL separately.
      if("${_library_name}" STREQUAL "rmw_cyclonedds_cpp" AND (ros2_distro STREQUAL "humble" OR ros2_distro STREQUAL "jazzy" OR ros2_distro STREQUAL "lyrical" OR ros2_distro STREQUAL "rolling"))
        fetch_target_lib(rmw_cyclonedds_cpp::rmw_cyclonedds_cpp)
        list(APPEND REQ_STANDALONE_LIBS ${rmw_cyclonedds_cpp_rmw_cyclonedds_cpp_LIB_PATH})
      endif()

      # Get rmw_zenoh_cpp and its zenoh-c vendor runtime for distros that ship them (e.g. Lyrical).
      # rmw_zenoh_cpp reuses the FastRTPS typesupport already in the closure; the only new native
      # libraries are rmw_zenoh_cpp and the self-contained zenoh-c runtime (zenohc.dll / libzenohc.so).
      if("${_library_name}" STREQUAL "rmw_zenoh_cpp")
        fetch_target_lib(rmw_zenoh_cpp::rmw_zenoh_cpp)
        list(APPEND REQ_STANDALONE_LIBS ${rmw_zenoh_cpp_rmw_zenoh_cpp_LIB_PATH})
        # On Linux, zenoh-c is installed under the zenoh_cpp_vendor prefix (opt/zenoh_cpp_vendor),
        # which only that vendor package's config adds to the search path.
        if(NOT TARGET zenohc::shared)
          find_package(zenoh_cpp_vendor QUIET)
        endif()
        if(NOT TARGET zenohc::shared)
          set(_zenohc_hints "")
          if(zenoh_cpp_vendor_DIR)
            list(APPEND _zenohc_hints "${zenoh_cpp_vendor_DIR}/../../../opt/zenoh_cpp_vendor")
          endif()
          find_package(zenohc QUIET CONFIG HINTS ${_zenohc_hints})
        endif()
        if(NOT TARGET zenohc::shared)
          message(FATAL_ERROR "rmw_zenoh_cpp requested for standalone deploy but the zenohc::shared target was not found (zenoh_cpp_vendor_DIR='${zenoh_cpp_vendor_DIR}', zenohc_DIR='${zenohc_DIR}')")
        endif()
        # zenohc exposes a plain IMPORTED_LOCATION (bin/zenohc.dll on Windows), not the per-config
        # IMPORTED_LOCATION_<CONFIG> that fetch_target_lib expects, so read it first and fall back.
        get_target_property(zenohc_shared_LIB_PATH zenohc::shared IMPORTED_LOCATION)
        if(NOT zenohc_shared_LIB_PATH)
          fetch_target_lib(zenohc::shared)
        endif()
        message(STATUS "Found standalone target dependency zenohc::shared: ${zenohc_shared_LIB_PATH}")
        list(APPEND REQ_STANDALONE_LIBS ${zenohc_shared_LIB_PATH})
      endif()

      # Get cyclonedds iceoryx dependency for ros2 galaxy (unix only)
      if(UNIX AND NOT ros2_distro STREQUAL "foxy")
        if("${_library_name}" STREQUAL "iceoryx_binding_c" )
          fetch_target_lib(iceoryx_binding_c::iceoryx_binding_c)
          list(APPEND REQ_STANDALONE_LIBS ${iceoryx_binding_c_iceoryx_binding_c_LIB_PATH})
        elseif("${_library_name}" STREQUAL "iceoryx_posh")
          fetch_target_lib(iceoryx_posh::iceoryx_posh)
          list(APPEND REQ_STANDALONE_LIBS ${iceoryx_posh_iceoryx_posh_LIB_PATH})
        elseif("${_library_name}" STREQUAL "iceoryx_utils")
          fetch_target_lib(iceoryx_utils::iceoryx_utils)
          fetch_target_lib(iceoryx_utils::iceoryx_platform)
          list(APPEND REQ_STANDALONE_LIBS
            ${iceoryx_utils_iceoryx_utils_LIB_PATH}
            ${iceoryx_utils_iceoryx_platform_LIB_PATH})
        elseif("${_library_name}" STREQUAL "iceoryx_hoofs")
          fetch_target_lib(iceoryx_hoofs::iceoryx_hoofs)
          fetch_target_lib(iceoryx_hoofs::iceoryx_platform)
          list(APPEND REQ_STANDALONE_LIBS
            ${iceoryx_hoofs_iceoryx_hoofs_LIB_PATH}
            ${iceoryx_hoofs_iceoryx_platform_LIB_PATH})
        endif()
      endif()

      # We skip python libs
      if(WIN32)
        foreach(entry ${${_library_name}_LIBRARIES})
          string(REGEX MATCH ".*libs\/python[0-9]*\.lib" _found ${entry})
          if(_found STREQUAL "")
            list(APPEND REQ_STANDALONE_LIBS ${entry})
          endif()
        endforeach()
      else()
        foreach(entry ${${_library_name}_LIBRARIES})
          string(REGEX MATCH ".*python[0-9]*\.[0-9]*\.so" _found ${entry})
          if(_found STREQUAL "")
            list(APPEND REQ_STANDALONE_LIBS ${entry})
          endif()
        endforeach()
      endif()
    else()
      # Try to use pkg config to look for the packages
      find_package(PkgConfig REQUIRED)
      pkg_check_modules(${_library_name} QUIET ${_library_name})
      if (${${_library_name}_FOUND})
        list(APPEND REQ_STANDALONE_LIBS ${${_library_name}_LINK_LIBRARIES})
      else()
        message(FATAL_ERROR "Could not find ${_library_name}")
      endif()
    endif()
  endmacro()

  macro(install_standalone_dependencies)
    # Filter valid libraries
    list(FILTER REQ_STANDALONE_LIBS INCLUDE REGEX ".*(lib|dll|so)(\.[0-9]+)*$")
    list(REMOVE_DUPLICATES REQ_STANDALONE_LIBS)

    if(WIN32)
      foreach(lib_path ${REQ_STANDALONE_LIBS})
        string(REGEX REPLACE "\/(l|L)ib\/" "/bin/" bin_path ${lib_path})
        string(REGEX REPLACE "\.lib$" ".dll" dll_path ${bin_path})
        list(APPEND REQ_STANDALONE_DLLS ${dll_path})
      endforeach()
      install(FILES ${REQ_STANDALONE_DLLS}
        DESTINATION standalone
      )
    elseif(UNIX)
      set(_resolvedFiles "")
      foreach(lib_path ${REQ_STANDALONE_LIBS})
        # Generate soversion files (.so.<major>). Some libs links to soversion symlinks which are not returned by find_package by default.
        get_filename_component(_resolvedFile "${lib_path}" REALPATH)
        list(APPEND _resolvedFiles "${_resolvedFile}")
      endforeach()

      install(FILES ${_resolvedFiles}
        DESTINATION standalone
      )

      # Fix soversion files
      foreach(_resolvedFile ${_resolvedFiles})
        if("${_resolvedFile}" MATCHES "\\.so(\\.[0-9]+)+$")
          # message("Soversion file detected ${_resolvedFile}")

          # Get file path without so
          string(FIND "${_resolvedFile}" ".so." _findPos)
          string(SUBSTRING "${_resolvedFile}" 0 ${_findPos} _cutted)

          set(_remainingPath "${_resolvedFile}")
          while("${_remainingPath}" MATCHES "\\.so(\\.[0-9]+)+$")
            string(FIND "${_remainingPath}" "." _lastDotPos REVERSE)
            string(SUBSTRING "${_remainingPath}" 0 ${_lastDotPos} _tempPos)
            get_filename_component(_libPathFilename "${_tempPos}" NAME)
            get_filename_component(_resolvedFilename "${_resolvedFile}" NAME)
            # message("ln -s ${_resolvedFilename} ${_libPathFilename}")
            install(CODE "execute_process(COMMAND ln -s ${_resolvedFilename} ${_libPathFilename} WORKING_DIRECTORY ${CMAKE_INSTALL_PREFIX}/standalone ERROR_QUIET)")
            set(_remainingPath "${_tempPos}")
          endwhile()
        endif()
      endforeach()

      # patchelf writes DT_RUNPATH. Each library resolves its own direct dependencies beside itself.
      install(CODE "set(_patchelf \"${PATCHELF}\")")
      install(CODE [[
        file(GLOB_RECURSE _standalone_libraries
          "$ENV{DESTDIR}${CMAKE_INSTALL_PREFIX}/standalone/*.so"
          "$ENV{DESTDIR}${CMAKE_INSTALL_PREFIX}/standalone/*.so.*"
          "$ENV{DESTDIR}${CMAKE_INSTALL_PREFIX}/resources/*.so"
        )
        foreach(_library IN LISTS _standalone_libraries)
          if(NOT IS_SYMLINK "${_library}")
            execute_process(
              COMMAND "${_patchelf}" --set-rpath "$ORIGIN" "${_library}"
              COMMAND_ERROR_IS_FATAL ANY
            )
          endif()
        endforeach()
      ]])
    endif()
  endmacro()

  set(ros2_standalone_libs
    rcl
    class_loader
    libstatistics_collector
    rcl_logging_spdlog
    rcl_yaml_param_parser
    rclcpp
    rclcpp_action
    rcpputils
    rcutils
    rmw
    FastRTPS
    rmw_fastrtps_cpp
    CycloneDDS
    rmw_cyclonedds_cpp
    rmw_dds_common
    rmw_implementation
    rosidl_runtime_c
    rosidl_typesupport_c
    rosidl_typesupport_cpp
    rosidl_typesupport_introspection_c
    rosidl_typesupport_introspection_cpp
    spdlog
    tracetools
    yaml-cpp
    tinyxml2
  )

  if(WIN32)
    # These are provided by the Windows runtime as plain third-party DLLs rather
    # than ROS CMake packages in newer pixi-based distros such as Lyrical.
    list(REMOVE_ITEM ros2_standalone_libs
      FastRTPS
      spdlog
      yaml-cpp
      tinyxml2
    )
  endif()

  # rmw_zenoh_cpp and the zenoh-c runtime ship only in distros that bundle them (Lyrical).
  # Add it Lyrical-only so other distros (e.g. Jazzy) do not fail find_package in the loop below.
  # FastRTPS remains the default RMW; this is purely additive (selectable via RMW_IMPLEMENTATION).
  if(ros2_distro STREQUAL "lyrical")
    list(APPEND ros2_standalone_libs rmw_zenoh_cpp)
  endif()
  
  if(UNIX)
    # Fast DDS 3 renamed the CMake package; FastRTPS stays for distros that still ship Fast DDS 2.
    find_package(fastdds QUIET)
    if(fastdds_FOUND)
      list(REMOVE_ITEM ros2_standalone_libs FastRTPS)
      list(APPEND ros2_standalone_libs fastdds)
    endif()
  endif()

  # Runtime libraries that newer distros link from the core set, collected only when installed:
  # - rosidl_dynamic_typesupport_fastrtps: rmw_fastrtps_cpp, from Jazzy on;
  # - rcl_logging_implementation: rcl, rcl_action, rclcpp and rclcpp_action, from Lyrical on;
  # - rosidl_buffer_backend_registry: rmw_fastrtps_cpp and rmw_zenoh_cpp, from Lyrical on.
  set(ros2_optional_target_libs
    rosidl_dynamic_typesupport_fastrtps
    rcl_logging_implementation
    rosidl_buffer_backend_registry
  )
  if(UNIX)
    foreach(_optional_lib ${ros2_optional_target_libs})
      find_package(${_optional_lib} QUIET)
      if(${_optional_lib}_FOUND)
        list(APPEND ros2_standalone_libs ${_optional_lib})
      endif()
    endforeach()
  endif()

  if(UNIX AND NOT ros2_distro STREQUAL "foxy")
    if(ros2_distro STREQUAL "galactic")
      set(_iceoryx_libs iceoryx_binding_c iceoryx_posh iceoryx_utils)
    else()
      set(_iceoryx_libs iceoryx_binding_c iceoryx_posh iceoryx_hoofs)
    endif()
    # Only collect iceoryx when the distro ships it; a CycloneDDS built without it does not link it.
    foreach(_iceoryx_lib ${_iceoryx_libs})
      find_package(${_iceoryx_lib} QUIET)
      if(${_iceoryx_lib}_FOUND)
        list(APPEND ros2_standalone_libs ${_iceoryx_lib})
      else()
        message(STATUS "Skipping standalone dependency ${_iceoryx_lib}: package not found")
      endif()
    endforeach()
  endif()

  foreach(ros2_standalone_lib ${ros2_standalone_libs})
    get_standalone_dependencies(${ros2_standalone_lib})
  endforeach()
  install_standalone_dependencies()

  if(WIN32)
    if(ros2_distro MATCHES "^(humble|jazzy|lyrical)$")
      include(cmake/WindowsStandaloneOpenSSL.cmake)
      get_filename_component(openssl_ros_root "${rcl_DIR}/../../.." REALPATH)
      ros2cs_select_windows_openssl("${ros2_distro}" "${openssl_ros_root}" selected_ssl selected_crypto)
      list(APPEND REQ_THIRD_PARTY_STANDALONE_LIBS "${selected_ssl}" "${selected_crypto}")
    else()
      get_standalone_third_party_dependencies(openssl_ssl libssl-3-x64.dll libssl-1_1-x64.dll)
      get_standalone_third_party_dependencies(openssl_crypto libcrypto-3-x64.dll libcrypto-1_1-x64.dll)
    endif()

    # The VC++ runtime must be at least as new as the toolset that built the shipped binaries.
    # The ROS install carries an older one, so take it from the active toolset's redist directory.
    if(NOT DEFINED ENV{VCToolsRedistDir})
      message(FATAL_ERROR "VCToolsRedistDir is not set; build from a Visual Studio developer environment.")
    endif()
    file(TO_CMAKE_PATH "$ENV{VCToolsRedistDir}" _vc_redist_dir)
    file(GLOB _vc_crt_dir LIST_DIRECTORIES true "${_vc_redist_dir}/x64/Microsoft.VC*.CRT")
    list(LENGTH _vc_crt_dir _vc_crt_dir_count)
    if(NOT _vc_crt_dir_count EQUAL 1)
      message(FATAL_ERROR "Expected one x64 Microsoft.VC*.CRT directory in ${_vc_redist_dir}, found: ${_vc_crt_dir}")
    endif()
    foreach(_vc_crt_lib msvcp140.dll vcruntime140.dll vcruntime140_1.dll)
      if(NOT EXISTS "${_vc_crt_dir}/${_vc_crt_lib}")
        message(FATAL_ERROR "Missing ${_vc_crt_lib} in ${_vc_crt_dir}")
      endif()
      message(STATUS "Found VC++ runtime ${_vc_crt_lib}: ${_vc_crt_dir}/${_vc_crt_lib}")
      list(APPEND REQ_THIRD_PARTY_STANDALONE_LIBS "${_vc_crt_dir}/${_vc_crt_lib}")
    endforeach()

    set(third_party_standalone_libs
      yaml.dll
      yaml-cpp.dll
      spdlog.dll
      tinyxml2.dll
    )
    if(NOT ros2_distro STREQUAL "humble")
      list(APPEND third_party_standalone_libs fmt.dll)
    endif()
    foreach(third_party_lib ${third_party_standalone_libs})
      get_standalone_third_party_dependencies(${third_party_lib})
    endforeach()
    get_standalone_third_party_dependencies_with_pattern(fastcdr "fastcdr-*.dll" fastcdr-2.3.dll fastcdr-2.2.dll)
    install_standalone_third_party()
  endif()
endif()

ament_package()
