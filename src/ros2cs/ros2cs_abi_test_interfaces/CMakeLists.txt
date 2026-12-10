# Copyright (c) 2026 Jianbin Liu.
# SPDX-License-Identifier: Apache-2.0

cmake_minimum_required(VERSION 3.22)
project(ros2cs_abi_test_interfaces)

find_package(ament_cmake REQUIRED)

if(BUILD_TESTING)
  find_package(rosidl_default_generators REQUIRED)
  find_package(rosidl_generator_cs REQUIRED)

  # Rust lacks long double support. The fixture exercises the C ABI through C#.
  foreach(_extension_point rosidl_generate_interfaces rosidl_generate_idl_interfaces)
    list(FILTER AMENT_EXTENSIONS_${_extension_point} EXCLUDE REGEX "^rosidl_generator_(py|rs):")
  endforeach()
  if(rosidl_generator_type_description_BIN)
    set(rosidl_generator_type_description_BIN "${CMAKE_CURRENT_SOURCE_DIR}/generate_type_description.py")
  endif()

  rosidl_generate_interfaces(ros2cs_abi_test_interfaces
    "msg/WidthProbe.idl"
    "srv/WidthService.idl"
  )
  ament_export_dependencies(rosidl_default_runtime)
endif()

ament_package()
