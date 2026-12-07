/*
 * Copyright (c) 2026 Jianbin Liu.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 *
 * Modifications by Jianbin Liu:
 * - Added a DLL pair whose dependent library imports its dependency from the same directory.
 */

#ifdef _WIN32
#define ROS2CS_FIXTURE_EXPORT __declspec(dllexport)
#define ROS2CS_FIXTURE_IMPORT __declspec(dllimport)
#else
#define ROS2CS_FIXTURE_EXPORT
#define ROS2CS_FIXTURE_IMPORT
#endif

#ifdef ROS2CS_FIXTURE_DEPENDENT
ROS2CS_FIXTURE_IMPORT int ros2cs_long_path_native_dependency_value(void);

ROS2CS_FIXTURE_EXPORT int ros2cs_long_path_native_dependent_value(void)
{
  return ros2cs_long_path_native_dependency_value() + 1;
}
#else
ROS2CS_FIXTURE_EXPORT int ros2cs_long_path_native_dependency_value(void)
{
  return 41;
}
#endif
