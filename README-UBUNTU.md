# ROS2CS - Ubuntu (Humble 22.04, Jazzy 24.04, Lyrical 26.04)

> Modifications Copyright (c) 2026 Jianbin Liu.
>
> Modifications by Jianbin Liu:
> - Marked Ubuntu instructions as legacy / not recently verified for the current Jazzy maintenance branch.
> - Noted the .NET 10 tests/examples target framework change without rewriting the Ubuntu flow.
> - Refreshed SDK and ROS sourcing examples to avoid stale .NET 6 / Foxy copy-paste paths.
> - Updated tests/examples target framework references to .NET 10.
> - Replaced the legacy status with the Humble, Jazzy and Lyrical CI evidence, and documented the
>   standalone native closure build and its known pitfalls.

## Current verification status

Verified in CI (GitHub Actions, Ubuntu 24.04 runner, official `ros:<distro>` containers):

| ROS 2 | Ubuntu base | Overlay build, tests, examples | Standalone closure (`STANDALONE_BUILD=ON`) |
|---|---|---|---|
| Humble | 22.04 | verified | verified: Fast DDS 2, Cyclone DDS |
| Jazzy | 24.04 | verified | verified: Fast DDS 2, Cyclone DDS |
| Lyrical | 26.04 | verified (direct spin mode) | verified: Fast DDS 3, Cyclone DDS, Zenoh |

Not verified:

- Native Ubuntu installs outside the CI containers.
- Ubuntu 20.04 and ROS 2 Foxy/Galactic. The instructions below may still work there but have no
  current evidence.

Target frameworks: `ros2cs_common`, `ros2cs_core` and generated message assemblies are
`netstandard2.0`; `ros2cs_tests` and `ros2cs_examples` are `net10.0`.

## Building

### Prerequisites

Source the ROS 2 installation first; `setup.bash` sets `ROS_DISTRO`, which the commands below use.

```bash
source /opt/ros/jazzy/setup.bash   # or /opt/ros/humble, /opt/ros/lyrical
```

- ROS 2 Humble, Jazzy or Lyrical, with `test-msgs` and the RMW packages you want to ship.
- `vcstool`.
- .NET 10 SDK ([install guide](https://learn.microsoft.com/dotnet/core/install/linux-ubuntu)).
- `patchelf` for standalone builds.

```bash
sudo apt-get install -y python3-vcstool patchelf \
  ros-${ROS_DISTRO}-test-msgs \
  ros-${ROS_DISTRO}-rmw-fastrtps-cpp \
  ros-${ROS_DISTRO}-rmw-cyclonedds-cpp
# Lyrical only: Zenoh RMW (its zenoh-c runtime is collected into the standalone closure).
if [ "$ROS_DISTRO" = lyrical ]; then sudo apt-get install -y ros-lyrical-rmw-zenoh-cpp; fi
```

On Ubuntu 26.04 (Lyrical), install the .NET runtime dependencies before the SDK; without ICU the
`dotnet` host aborts:

```bash
sudo apt-get install -y ca-certificates libc6 libgcc-s1 libgssapi-krb5-2 libicu78 libssl3t64 libstdc++6 tzdata
```

### Steps

In the ros2cs checkout, with ROS 2 sourced:

```bash
./get_repos.sh                 # vcstool import of ros2_${ROS_DISTRO}.repos
rosdep update                  # run `sudo rosdep init` once first if rosdep was never initialised
rosdep install --from-paths src --ignore-src -y
./build.sh --with-tests        # overlay build into build-$ROS_DISTRO / install-$ROS_DISTRO
./test.sh                      # ros2cs tests against that tree
# Standalone build in its own tree, so it does not reconfigure the overlay build.
./build.sh --standalone \
  --build-base "build-${ROS_DISTRO}-standalone" \
  --install-base "install-${ROS_DISTRO}-standalone"
```

- `get_repos.sh --get-custom-messages` also imports `custom_messages.repos`.
- `build.sh` runs `colcon build --merge-install`. `test.sh` uses the same layout, checks that the
  tree was built for the current `ROS_DISTRO`, clears old results and fails when no test ran. Pass
  the same `--build-base`/`--install-base` to both scripts when you change them.
- See the main README [Testing section](README.md#testing).

## Standalone native closure

`./build.sh --standalone` (CMake `-DSTANDALONE_BUILD=ON` in `ros2cs_core`) copies the ROS 2 native
libraries that ros2cs needs into `<install-base>/standalone` (`install-${ROS_DISTRO}-standalone/standalone`
with the commands above), so a machine without ROS 2 (for example a
Unity Player host) can load them. It collects:

- `rcl`, `rcutils`, `rmw_implementation`, type support and their dependencies;
- Fast DDS: `fastrtps` on Humble and Jazzy, `fastdds` + `fastcdr` (Fast DDS 3) on Lyrical;
- Cyclone DDS when `rmw_cyclonedds_cpp` is installed;
- on Lyrical, `rmw_zenoh_cpp` and `zenohc` when `rmw_zenoh_cpp` is installed;
- optional libraries when present: `rosidl_dynamic_typesupport_fastrtps` (Jazzy and later),
  `rcl_logging_implementation` and `rosidl_buffer_backend_registry` (Lyrical).

Check the closure with only the standalone directory on the library path. Every dependency must
resolve inside that directory or to a base-system library, never to `/opt` or the workspace. Run
from the ros2cs checkout; the check exits `0` when the closure is complete, `1` when a dependency is
unresolved or leaks, and `2` when no library was inspected:

```bash
dir="$PWD/install-${ROS_DISTRO}-standalone/standalone"
log=/tmp/ros2cs-closure.log
find "$dir" -maxdepth 1 -type f -name '*.so*' 2>/dev/null | sort | while IFS= read -r lib; do
  echo "==> $lib"
  env -i PATH=/usr/bin:/bin LD_LIBRARY_PATH="$dir" ldd "$lib" 2>&1 || echo "ldd failed: $lib"
done > "$log"
awk -v dir="$dir/" -v ws="$PWD/" '
  /^==> / { n++; lib = $2; next }
  /not found|ldd failed/ { bad++; print lib ": " $0; next }
  $2 == "=>" && index($3, dir) != 1 && (index($3, "/opt/") == 1 || index($3, ws) == 1) {
    bad++; print lib ": " $0
  }
  END {
    if (n == 0) { print "no libraries inspected in " dir; exit 2 }
    print n " libraries inspected"
    exit bad ? 1 : 0
  }' "$log"
```

This is the ELF part of the CI gate (`.github/workflows/ci.yml`, step "Build ros2cs_core standalone
closure"). CI additionally requires the RMW and DDS libraries to be present, rejects broken symlinks,
and runs a negative case that removes one library and expects the check to fail. Use the CI step as
the reference when the two differ.

## Known pitfalls

- **`ldd` in a ROS-sourced shell hides missing libraries.** `LD_LIBRARY_PATH` from `setup.bash`
  resolves anything the standalone directory lacks. Always check the closure under `env -i`.
- **zenoh-c lookup on Lyrical.** `zenohc` is installed by `zenoh_cpp_vendor` under
  `opt/zenoh_cpp_vendor`. Find `zenoh_cpp_vendor` first, then `zenohc` in config mode with that
  prefix as a hint; a plain `find_package(zenohc)` fails with "zenohc::shared target was not found".
- **Fast DDS 3 renamed its targets.** Lyrical exports `fastdds`/`fastcdr`; Humble and Jazzy export
  `fastrtps`. A closure that only looks for `fastrtps` silently drops the Lyrical DDS libraries.
- **Optional libraries differ per distribution.** A library that only exists on newer
  distributions (for example `rcl_logging_implementation` on Lyrical) must be collected when
  found, or the closure check reports it as unresolved.
- **GitHub Actions container steps default to `sh`.** `read -d ''` and other bash features fail
  silently in `sh`; set `shell: bash` on steps that use them.
- **Jazzy CI flake.** sccache occasionally cannot hash a generated `time_s.c`; the job passes on
  rerun and the failure is unrelated to the change.
