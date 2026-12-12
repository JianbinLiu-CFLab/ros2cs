function(ros2cs_select_windows_openssl distro ros_root ssl_out crypto_out)
  if(distro STREQUAL "humble")
    set(suffix "1_1")
  elseif(distro STREQUAL "jazzy" OR distro STREQUAL "lyrical")
    set(suffix "3")
  else()
    message(FATAL_ERROR "Unsupported Windows OpenSSL distribution: ${distro}")
  endif()

  get_filename_component(ros_root "${ros_root}" REALPATH)
  string(TOLOWER "${ros_root}/" root_key)
  set(ssl_name "libssl-${suffix}-x64.dll")
  set(crypto_name "libcrypto-${suffix}-x64.dll")
  set(directories
    "${ros_root}/bin"
    "${ros_root}/Library/bin"
    "${ros_root}/.pixi/envs/default/Library/bin")
  if("$ENV{PIXI_ENVIRONMENT_NAME}" MATCHES "^[A-Za-z0-9_-]+$")
    list(INSERT directories 0 "${ros_root}/.pixi/envs/$ENV{PIXI_ENVIRONMENT_NAME}/Library/bin")
  endif()

  foreach(directory IN LISTS directories)
    if(NOT EXISTS "${directory}/${ssl_name}" AND NOT EXISTS "${directory}/${crypto_name}")
      continue()
    endif()
    if(NOT EXISTS "${directory}/${ssl_name}" OR IS_DIRECTORY "${directory}/${ssl_name}" OR
        NOT EXISTS "${directory}/${crypto_name}" OR IS_DIRECTORY "${directory}/${crypto_name}")
      message(FATAL_ERROR
        "${distro} requires ${ssl_name} and ${crypto_name} in the same directory. Incomplete pair in ${directory}.")
    endif()

    get_filename_component(directory "${directory}" REALPATH)
    string(TOLOWER "${directory}/" directory_key)
    string(FIND "${directory_key}" "${root_key}" root_position)
    get_filename_component(ssl "${directory}/${ssl_name}" REALPATH)
    get_filename_component(crypto "${directory}/${crypto_name}" REALPATH)
    string(TOLOWER "${ssl}" ssl_key)
    string(TOLOWER "${crypto}" crypto_key)
    if(NOT root_position EQUAL 0 OR NOT ssl_key STREQUAL "${directory_key}${ssl_name}" OR
        NOT crypto_key STREQUAL "${directory_key}${crypto_name}")
      message(FATAL_ERROR "OpenSSL libraries must resolve to the selected directory inside ${ros_root}.")
    endif()
    foreach(kind IN ITEMS ssl crypto)
      set(cache_key "openssl_${kind}_PATH")
      if(DEFINED ${cache_key} AND NOT "${${cache_key}}" STREQUAL "" AND
          NOT "${${cache_key}}" MATCHES "-NOTFOUND$")
        get_filename_component(cached_path "${${cache_key}}" REALPATH)
        string(TOLOWER "${cached_path}" cached_key)
        if(NOT cached_key STREQUAL "${${kind}_key}")
          message(FATAL_ERROR
            "Stale ${cache_key}=${${cache_key}}. Expected ${${kind}}. Configure with a clean CMake cache.")
        endif()
      endif()
      set(${cache_key} "${${kind}}" CACHE FILEPATH "Selected standalone OpenSSL ${kind} DLL" FORCE)
    endforeach()
    set(${ssl_out} "${ssl}" PARENT_SCOPE)
    set(${crypto_out} "${crypto}" PARENT_SCOPE)
    return()
  endforeach()

  message(FATAL_ERROR "${distro} requires ${ssl_name} and ${crypto_name} in the same directory inside ${ros_root}.")
endfunction()

if("${CMAKE_SCRIPT_MODE_FILE}" STREQUAL "${CMAKE_CURRENT_LIST_FILE}")
  ros2cs_select_windows_openssl("${ROS2CS_OPENSSL_DISTRO}" "${ROS2CS_OPENSSL_ROOT}" ssl crypto)
  message(STATUS "openssl_ssl_PATH=${ssl}")
  message(STATUS "openssl_crypto_PATH=${crypto}")
endif()
