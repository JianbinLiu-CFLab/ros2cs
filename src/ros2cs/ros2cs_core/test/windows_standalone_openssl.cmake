cmake_minimum_required(VERSION 3.20)

set(resolver "${CMAKE_CURRENT_LIST_DIR}/../cmake/WindowsStandaloneOpenSSL.cmake")
string(RANDOM LENGTH 10 token)
set(fixture "${CMAKE_CURRENT_BINARY_DIR}/OpenSSL resolver ${token}")
set(foreign_bin "${fixture}/foreign/bin")

function(write_pair directory abi)
  file(MAKE_DIRECTORY "${directory}")
  file(WRITE "${directory}/libssl-${abi}-x64.dll" "ssl")
  file(WRITE "${directory}/libcrypto-${abi}-x64.dll" "crypto")
endfunction()

function(check_resolution label distro root abi selected_dir diagnostic)
  execute_process(
    COMMAND "${CMAKE_COMMAND}" "-DROS2CS_OPENSSL_DISTRO=${distro}"
            "-DROS2CS_OPENSSL_ROOT:PATH=${root}" ${ARGN} -P "${resolver}"
    RESULT_VARIABLE result
    OUTPUT_VARIABLE output
    ERROR_VARIABLE error
  )
  if(diagnostic)
    string(REGEX REPLACE "[ \t\r\n]+" " " error_line "${error}")
    string(FIND "${error_line}" "${diagnostic}" match)
    if(NOT result STREQUAL "1" OR match LESS 0)
      message(FATAL_ERROR "${label}: expected '${diagnostic}' with exit 1, got ${result}\n${output}${error}")
    endif()
  else()
    if(NOT result STREQUAL "0")
      message(FATAL_ERROR "${label}: resolver exited ${result}\n${output}${error}")
    endif()
    file(REAL_PATH "${selected_dir}" expected_dir)
    foreach(kind IN ITEMS ssl crypto)
      set(expected "-- openssl_${kind}_PATH=${expected_dir}/lib${kind}-${abi}-x64.dll")
      string(FIND "${output}\n" "${expected}\n" match)
      if(match LESS 0)
        message(FATAL_ERROR "${label}: expected '${expected}'\n${output}${error}")
      endif()
    endforeach()
  endif()
  message(STATUS "PASS ${label}")
endfunction()

write_pair("${foreign_bin}" "1_1")
write_pair("${foreign_bin}" "3")
set(ENV{PIXI_ENVIRONMENT_NAME} "")
if(CMAKE_HOST_WIN32)
  set(ENV{PATH} "${foreign_bin};$ENV{PATH}")
else()
  set(ENV{PATH} "${foreign_bin}:$ENV{PATH}")
endif()

foreach(distro IN ITEMS humble jazzy lyrical)
  set(abi "3")
  if(distro STREQUAL "humble")
    set(abi "1_1")
  endif()
  set(root "${fixture}/ROS ${distro}")
  write_pair("${root}/bin" "${abi}")
  check_resolution("${distro} ABI under a path with spaces and foreign OpenSSL on PATH"
                   "${distro}" "${root}" "${abi}" "${root}/bin" "")
endforeach()

set(split "${fixture}/split")
file(MAKE_DIRECTORY "${split}/bin" "${split}/Library/bin")
file(WRITE "${split}/bin/libssl-3-x64.dll" "ssl")
file(WRITE "${split}/Library/bin/libcrypto-3-x64.dll" "crypto")
check_resolution("split pair" jazzy "${split}" "3" "" "Incomplete pair")

foreach(kind IN ITEMS ssl crypto)
  set(incomplete "${fixture}/only-${kind}")
  file(MAKE_DIRECTORY "${incomplete}/bin")
  file(WRITE "${incomplete}/bin/lib${kind}-3-x64.dll" "${kind}")
  check_resolution("only ${kind} present" lyrical "${incomplete}" "3" "" "Incomplete pair")
endforeach()

set(empty "${fixture}/empty")
file(MAKE_DIRECTORY "${empty}/bin")
check_resolution("ROS directory has no pair" humble "${empty}" "1_1" "" "in the same directory inside")

foreach(kind IN ITEMS ssl crypto)
  check_resolution("stale ${kind} cache" jazzy "${fixture}/ROS jazzy" "3" "" "Stale openssl_${kind}_PATH"
                   "-Dopenssl_${kind}_PATH:FILEPATH=${foreign_bin}/lib${kind}-3-x64.dll")
endforeach()

set(pixi "${fixture}/Pixi ROS")
set(active_bin "${pixi}/.pixi/envs/release-test/Library/bin")
write_pair("${pixi}/bin" "3")
write_pair("${pixi}/.pixi/envs/default/Library/bin" "3")
write_pair("${active_bin}" "3")
set(ENV{PIXI_ENVIRONMENT_NAME} "release-test")
check_resolution("active Pixi environment" jazzy "${pixi}" "3" "${active_bin}" "")
