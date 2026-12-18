# ROS2CS - Windows 10 / Windows 10 LTSC / Windows 11

> Modifications Copyright (c) 2026 Jianbin Liu.
>
> Modifications by Jianbin Liu:
> - Documented the Jazzy/FastRTPS RTI Connext DDS Micro probe stderr as a known non-blocking environment warning.
> - Documented Ninja as the required Windows Jazzy generator policy for VS 2026 / VS 18 toolchains.
> - Updated the current Windows verification status for Windows 10 LTSC + ROS 2 Jazzy and .NET 10 tests/examples.
> - Updated tests/examples target framework references to .NET 10.
> - Documented the supported ROS 2 Lyrical Windows runtime and artifact line.
> - Documented the Windows native library loader: registered directories, long paths, load diagnostics and limits.
> - Documented Visual Studio 2022 as the release toolchain.

## Building

### Current verification status

Current GREEN evidence for this maintenance branch is:

- Windows 10 IoT Enterprise LTSC 2021 (`10.0.19044`).
- ROS 2 Humble, Jazzy and Lyrical from local Windows distributions.
- `RMW_IMPLEMENTATION=rmw_fastrtps_cpp`; on Lyrical also `rmw_zenoh_cpp` for the long-path loader runs.
- MSVC 19.44 (Visual Studio 2022) with the Ninja generator.
- `ros2cs` source workspace build/test for Humble, Jazzy and Lyrical.
- ROS2 For Unity Windows standalone artifact rebuild/packaging for Humble, Jazzy and Lyrical.
- [Native library loading](#native-library-loading): each case in a fresh .NET process on the packaged
  runtime, with custom message packages in 250-, 251- and 300-character directories, publishers,
  subscriptions and services exercised against the external `ros2` CLI, plus the load diagnostics.
- `ros2cs_common`, `ros2cs_core`, and generated message assemblies on `netstandard2.0`.
- `ros2cs_tests` and `ros2cs_examples` on `net10.0`.
- Latest public maintenance release: [`v1.1.0`](https://github.com/JianbinLiu-CFLab/ros2cs/releases/tag/v1.1.0).

Windows 11 is an expected target but was not the OS used for the current local validation. Older ROS 2 distributions in this README are legacy context unless fresh evidence is added.

ROS 2 Lyrical is a supported Windows runtime and artifact line for this fork
through `ros2_lyrical.repos`. The environment launchers used by local
validation (`Scripts/env/Enter-Ros2<Distro>Env.py`) live in the
[ros2unity-release](https://github.com/JianbinLiu-CFLab/ros2unity-release)
workspace, not in this repository. Jazzy remains the default maintenance and CI
baseline. The Lyrical ROS2 For Unity package also ships `rmw_zenoh_cpp`;
Fast DDS stays the default RMW.

Lyrical validation evidence must record whether `ROS2CS_SPIN_FALLBACK` was set.
The direct fallback path bypasses `rcl_wait`, so it is fallback-runtime evidence,
not proof that the wait-set path is stable on Lyrical. Wait-set claims require a
separate run with `ROS2CS_SPIN_FALLBACK=waitset`.

### Prerequisites

*  ROS2 installed on the system. For this maintenance branch, the verified Windows targets are ROS 2 Humble, Jazzy and Lyrical.
*  vcstool package - [see here](https://github.com/dirk-thomas/vcstool)
*  .NET 10 SDK for tests/examples.
*  `ros2cs_common`, `ros2cs_core`, and generated message assemblies remain compatible with `netstandard2.0`.
*  For tests only: NUnit test infrastructure as configured by `ros2cs_tests`.

### Important notices

- Windows [path length is limited to 260 characters](https://docs.microsoft.com/en-us/windows/win32/fileio/maximum-file-path-limitation) by default. A good solution is to modify your `HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\FileSystem` registry key `LongPathsEnabled` to 1. This way you will avoid path length issues. Alternatively, you need to clone your repo to `C:\dev` into `r2cs` folder or a similar shallow path to avoid this issue during build. **Cloning into longer path will cause compilation errors!**

- For building and running, an MSVC/Visual Studio configured PowerShell terminal must be used. Standard PowerShell may not have the compiler and Windows SDK paths configured. Release builds use Visual Studio 2022 (MSVC 19.44) and ship its VC++ runtime (14.44.35211). Visual Studio 2026 / VS 18 also compiles with Ninja but has not been validated as a release toolchain.

- Windows Jazzy builds should use the Ninja generator with MSVC (`-G Ninja` or `CMAKE_GENERATOR=Ninja`). Visual Studio 2026 / VS 18 environments are valid compiler environments, but the Jazzy-pinned `colcon_cmake` and CMake versions do not support auto-selecting a Visual Studio 18 generator. Do not rely on colcon's automatic Visual Studio generator detection.

- A powershell terminal with administrator privileges is required for **Windows** and **ros2 galactic**. This is because python packages installation requires a privilage for creating symlinks. More about this issue: [github issue](https://github.com/ament/ament_cmake/issues/350).

- There is a bug with hardcoded include exports in some **ros2 galactic** packages on **Windows**. Easiest workaround is to create a `C:\ci\ws\install\include` directory in your system. More about this bug and proposed workarounds: [github issue](https://github.com/ros2/rclcpp/issues/1688#issuecomment-858467147).

- Sometimes it is required to set NuGet package feed to nuget.org: `dotnet nuget add source --name nuget.org https://api.nuget.org/v3/index.json` in order to resolve some missing packages for `ros2cs` project.

### Steps

- Clone this project.
- Source your ROS2 installation.
  - Legacy example: `C:\dev\ros2_foxy\local_setup.ps1`
  - Current default maintenance target: ROS 2 Jazzy.
  - Supported Lyrical target: ROS 2 Lyrical via `ros2_lyrical.repos`; source
    an equivalent local Lyrical environment before importing repositories.
- Navigate to the top project folder and pull required repositories (`get_repos.ps1`)
  - You can run script with `--get-custom-messages` argument to fetch extra messages from `custom_messages.repos` file.
  - It will use `vcstool` to download required ROS2 packages. By default, this will get repositories as set in `${ROS_DISTRO}`.
- Build package (`build.ps1`)
  - It invokes `colcon_build` with `--merge-install` argument to simplify libraries installation
  - You can build tests by adding `-with_tests` argument
  - Successful builds write `ros2cs_build_info.txt` and `.ros2cs_build_distro`
    under the install base. The default install base is
    `install-$ROS_DISTRO` (for example, `install-jazzy`) and refuses to mix a
    new distro with a previous recorded distro; pass `-install_base` for an
    intentionally isolated custom path.
- Run tests (`test.ps1`)
  - Successful or failing test runs write `ros2cs_test_info.txt` under the
    build base with git commit, `ROS_DISTRO`, and colcon test exit codes.
- To test your build please check main readme [Testing section](README.md#testing)

### Build profiles

Use `.\build.ps1 -with_tests` for full validation or first builds. It uses Ninja,
parallel workers, and optional compiler launcher support.

For daily ros2cs core/test iteration after dependencies are already built:

```powershell
colcon build --packages-select ros2cs_core ros2cs_tests --merge-install
```

For generator/template changes:

```powershell
colcon build --packages-select rosidl_generator_cs std_msgs test_msgs example_interfaces ros2cs_tests --merge-install
```

Avoid deleting `build/`, `install/`, or using CMake clean flags unless the
dependency graph or CMake cache is actually stale.

Record validation commands, exit codes, and key output in your local release or
maintenance notes before making platform support claims.

The build and test scripts also write the current git commit, `ROS_DISTRO`,
install or build base, timestamp, and relevant build/test flags to
`ros2cs_build_info.txt` or `ros2cs_test_info.txt`. Keep those files with local
artifact evidence when comparing Jazzy and Lyrical results.

### Standalone version (Windows)

By default, Windows build process generates standalone libraries in
`install-$ROS_DISTRO/standalone` (for example, `install-jazzy/standalone`).
You can disable this feature by setting CMake option `STANDALONE_BUILD` to `OFF`.

The standalone Windows build selects OpenSSL 1.1 for Humble and OpenSSL 3 for
Jazzy and Lyrical. CMake selects `libssl` and `libcrypto` from the same directory
in the selected ROS installation, including its Pixi environment. Configuration
stops if the pair is incomplete or an existing CMake cache points at a different
copy. Use a fresh build directory when CMake reports a stale cache.

The Windows standalone OpenSSL resolver CI job runs the production CMake
resolver against fixture installations. It covers the supported DLL pairs,
other OpenSSL copies on `PATH`, incomplete pairs, stale cache entries, and Pixi selection.

To run standalone application you must deploy it with libraries from both
`install-$ROS_DISTRO/bin` and `install-$ROS_DISTRO/standalone`.

To run examples with standalone build you should modify `PATH`  environment variable so your executable will find all the required libraries (if executable lies in a different directory than libraries).
Additionally all libraries need to be in a visible path, since they are loaded dynamically at runtime.

## Native library loading

On Windows desktop, ros2cs loads its native libraries itself (`DllLoadUtilsWindowsDesktop` in
`ros2cs_common`). For each library it tries, in order:

1. `GlobalVariables.absolutePath`, when set;
2. each directory registered with `GlobalVariables.RegisterNativeLibraryDirectory`, in registration order;
3. an exact candidate in the application directory, the system directory, then each fully qualified
   `PATH` entry in order.

Step 3 never searches the current directory. Empty, relative and drive-relative `PATH` entries are
skipped, so a same-named DLL in the working directory cannot replace `rcl.dll` or a generated library in
overlay mode. A name not found in any of these places fails with `UnsatisfiedLinkError`. Imports of a
library found in step 3 are resolved by the Windows loader in its standard order, which searches the
current directory after the system directories and then follows `PATH`;
R2FU overlay builds rely on this to take message libraries from the plugin directory they prepend to
`PATH`. A step 3 candidate of 260 characters or more resolves its imports from its own directory first.
Keep every directory on `PATH` and every registered directory writable only by trusted accounts.

A candidate found in step 1 or 2 is loaded as an exact extended-length path (`\\?\...`) with
`LOAD_WITH_ALTERED_SEARCH_PATH`, so its imports resolve from its own directory first. ros2cs then checks
that the process holds exactly that module under that file name. An existing candidate never falls back
to a DLL of the same name somewhere else. Register every directory before the first native load, that is
before `Ros2cs.Init`; directories are normalized and de-duplicated case-insensitively.

`rosidl_typesupport_c` looks up the RMW backend library (`<package>__rosidl_typesupport_fastrtps_c` for
`rmw_fastrtps_cpp` and `rmw_zenoh_cpp`) by bare name through rcutils, which does not see registered
directories. On Windows, generated code therefore calls `TypeSupportBackends.Prepare` when the first
publisher, subscription, service or client of a type is created after `Init`, and ros2cs loads the backend
through its exact loader. `rmw_cyclonedds_cpp` uses introspection and needs no backend.

A failed exact load throws `NativeLibraryLoadError` (an `UnsatisfiedLinkError`) with `CandidatePath`,
`Win32Error` and `Stage`:

- `Probe`: the candidate could not be examined (an error other than "not found"), or it is a directory;
- `Load`: `LoadLibraryExW` failed, for example 126 when a dependency is missing or 206 when a dependency
  path is too long;
- `Identity`: a different module with the same file name was already loaded in the process.

Measured limits (Windows 10 LTSC, `LongPathsEnabled=1`, ROS 2 Humble, Jazzy and Lyrical):

- A custom message package in a registered directory of 300 characters loads and communicates when its
  dependencies are in the same directory or in the runtime directory.
- A package in one long directory that imports a package from another long directory fails with 206.
  Keep interdependent custom packages in one directory, or keep the dependency's directory short.
- The runtime directory (rcl, the RMW and the standalone dependencies) should stay at or below 185
  characters. At 190 characters Windows fails to resolve imports from it (206).
- A bare-name load through `PATH` fails once the DLL's full path reaches 251 characters.

## Troubleshooting

- Tests are not working ('charmap' codec can't decode byte) on Windows

Problem may occur on non english version of Windows. This error is caused by impossibility in decoding `dotnet` output by ament tools.

**Fix**: Change your `dotnet` output to english by temporarily renaming your localization directory (`pl` to `pl.bak`, `fr` to `fr.bak` etc.) in your `dotnet` sdk directory.

- Known non-blocking stderr: `ERRORFailed to load RTI Connext DDS Micro`

Windows Jazzy + FastRTPS builds may print this line while generating interface typesupport. It comes from the ROS 2 `rmw_implementation` loader probing the installed `rmw_connextddsmicro_cpp` plugin without an RTI Connext DDS Micro runtime. It is not a ros2cs code path.

Treat it as non-blocking environment noise only when all of these are true:

- `RMW_IMPLEMENTATION=rmw_fastrtps_cpp`
- `colcon build` exits with code 0
- `colcon test` exits with code 0 and the CTest `Test.xml` / NUnit output has 0 failures
- the message appears only in interface package stderr, not in ros2cs C# or native shim compile/link stderr

Re-evaluate if you switch to `rmw_connextddsmicro_cpp`, install RTI Connext DDS Micro runtime, or any of the conditions above stop being true.

- `Unknown / unsupported VS version '18.0'`

This indicates colcon/CMake tried to infer a Visual Studio generator from a Visual Studio 2026 / VS 18 environment. Use Ninja instead:

```powershell
colcon build --cmake-args -G Ninja
```

Set `CMAKE_GENERATOR=Ninja` in the sourced ROS 2 / MSVC environment, or pass
`--cmake-args -G Ninja` explicitly in reproducible command logs.

**If no solution of your problem is present in the section above, please make sure to check out `ROS2 For Unity` [Troubleshooting section](https://github.com/RobotecAI/ros2-for-unity/blob/master/README-WINDOWS.md#build-troubleshooting) (upstream reference documentation, not a support channel for this fork).**
