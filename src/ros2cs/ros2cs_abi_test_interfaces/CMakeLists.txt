# Copyright (c) 2026 Jianbin Liu.
# SPDX-License-Identifier: Apache-2.0

cmake_minimum_required(VERSION 3.22)
project(ros2cs_abi_test_interfaces)

find_package(ament_cmake REQUIRED)

if(BUILD_TESTING)
  find_package(rosidl_default_generators REQUIRED)
  find_package(rosidl_generator_cs REQUIRED)
  rosidl_generate_interfaces(ros2cs_abi_test_interfaces
    "msg/WidthProbe.idl"
    "srv/WidthService.idl"
  )
  ament_export_dependencies(rosidl_default_runtime)
endif()

ament_package()
