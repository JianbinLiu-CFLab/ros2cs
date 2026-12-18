Ros2cs
=============

> Modifications Copyright (c) 2026 Jianbin Liu.
>
> Modifications by Jianbin Liu:
> - Documented the current conservative verification status for the Jazzy maintenance branch.
> - Clarified Windows 10 LTSC validation, .NET target framework split, and legacy Ubuntu status.
> - Declared the JianbinLiu-CFLab `main` branch as the maintained integration line.
> - Updated tests/examples target framework references to .NET 10.
> - Documented the supported ROS 2 Lyrical Windows runtime and artifact line.
> - Documented the Humble, Jazzy and Lyrical Linux CI matrix.
> - Documented the Linux standalone native closure check and the current Unity artifact validation.
> - Documented the Windows long-path native library loading and its evidence.

A C# .NET library for ROS2, including C# implementation of rcl APIs, message generation, tests and examples.

Ros2cs is also an independent part of [Ros2 For Unity](https://github.com/RobotecAI/ros2-for-unity), which enables high-performance communication between simulation and ROS2 robot packages. Follow instructions there instead if you are intending to use ros2cs with Unity3D.

### Maintained integration line

For the JianbinLiu-CFLab fork, `main` is the maintained integration line.

The upstream RobotecAI repository and its historical branches remain the original source and licensing history, but they are no longer used as the active integration target for this Jazzy/R2FU line. Upstream changes should be reviewed and cherry-picked deliberately rather than merged blindly.

Downstream projects should use the latest public maintenance release for a
stable, reproducible pin:

```text
https://github.com/JianbinLiu-CFLab/ros2cs.git
version: v1.1.0
```

Use `main` only when intentionally tracking current development:

```text
https://github.com/JianbinLiu-CFLab/ros2cs.git
version: main
```

Release notes and artifacts:

- https://github.com/JianbinLiu-CFLab/ros2cs/releases/tag/v1.1.0

### Features

- A set of core abstractions such as Node, Publisher, Subscription, QoS, Clock
- Comes with support for all standard ros2 messages
- Custom messages can be easily generated from unmodified ROS2 packages
- A logger that can be hooked to your application callbacks (e.g. in Unity3D)

### Current verification status

This maintenance branch keeps the historical ros2cs platform goals, but current GREEN evidence is narrower than the legacy support matrix below.

Verified in the current local validation:

- Windows 10 IoT Enterprise LTSC 2021 (`10.0.19044`) with ROS 2 Humble, Jazzy and Lyrical.
- `RMW_IMPLEMENTATION=rmw_fastrtps_cpp`.
- MSVC toolchain with Ninja generator.
- `ros2cs` workspace build/test for the Humble, Jazzy and Lyrical source workspaces.
- ROS2 For Unity Windows standalone artifact validation for the Humble, Jazzy and Lyrical runtime
  artifacts: Unity 6000.3.14f1 EditMode/PlayMode tests and Mono/IL2CPP Players.
- `ros2cs_common`, `ros2cs_core`, and generated message assemblies remain `netstandard2.0`.
- `ros2cs_tests` and `ros2cs_examples` target `net10.0`.
- Windows native library loading from registered directories, including custom message packages in
  directories of up to 300 characters, in fresh .NET processes and in the Unity Editor. See
  [README-WINDOWS.md](README-WINDOWS.md#native-library-loading) for the lookup order, the load
  diagnostics and the measured path limits.

Evidence baseline: the Windows runtime and Unity results above come from runs on the packaged
Humble, Jazzy and Lyrical ZIPs built from ros2cs `6dcfc1a` and ROS2 For Unity `849dabb` (the
long-path loader merge). Each release needs a fresh run on its tagged commits.

Verified in the current CI validation:

- Ubuntu 24.04 GitHub Actions runner with the official `ros:humble`,
  `ros:jazzy` and `ros:lyrical` container images.
- `colcon build` of ros2cs tests, examples and spin benchmarks, and
  `colcon test`, for the Humble, Jazzy and Lyrical source workspaces, with the
  test gate rejecting zero executed test cases.
- Service/client example smoke on all three distributions.
- Standalone native closure (`-DSTANDALONE_BUILD=ON`) on all three distributions: every
  collected library resolves inside the standalone directory or the base system under `env -i`,
  with a negative case that removes one library. See [README-UBUNTU.md](README-UBUNTU.md#standalone-native-closure).
- Spin benchmark smoke: wait-set and direct modes on Humble and Jazzy; direct
  mode only on Lyrical, which uses the direct spin fallback by default.
  Lyrical Linux CI does not validate the Lyrical wait-set path or Unity Player
  artifacts.

Not yet verified in the current maintenance round:

- Ubuntu 20.04.
- Ubuntu 22.04, 24.04 and 26.04 outside the CI containers.
- Runtime communication over Cyclone DDS or Zenoh. CI only checks that their libraries are part of
  the standalone closure.
- Windows 11.
- ROS 2 Foxy / Galactic / Rolling on this branch.
- Unity Players on Linux outside the local WSL2 Jazzy run recorded by ROS2 For Unity.

### Platform goals and legacy matrix

Historical/project OS targets:
- Ubuntu 24.04 (bash)
- Ubuntu 22.04 (bash)
- Ubuntu 20.04 (bash)
- Windows 10 / Windows 10 LTSC (powershell)
- Windows 11 (powershell)

> The current Humble, Jazzy and Lyrical Windows validation evidence is Windows 10
> LTSC locally. Linux CI covers Humble, Jazzy and Lyrical (official `ros:<distro>`
> containers; Lyrical in direct spin mode only). Treat Windows 11, Ubuntu
> 20.04, Ubuntu outside the CI containers, and non-FastRTPS RMW entries
> as expected or legacy targets until they have fresh build/test evidence.

Historical/project ROS2 distribution targets:
- Jazzy
- Lyrical
- Humble
- Galactic
- Foxy
- Rolling (repository file present, unmaintained on this fork)

### Flavours

`ros2cs` libraries can be built in two flavors:
- _standalone_ (no ROS2 installation required on the target machine, e.g., your Unity3D simulation server). All required dependencies are installed and can be used e.g., as a complete set of Unity3D plugins.
- _overlay_ (assuming existing (supported) ROS2 installation on the target machine). Only ros2cs libraries and generated messages are installed.

### Security considerations

- **ROS graph peers.** ros2cs converts every received message, service request and response into
  managed objects before your callback runs. Unbounded strings and sequences are sized by the sender,
  within the limits the RMW/DDS layer accepted. Like rclcpp and rclpy, ros2cs applies no message-size
  budget of its own. For endpoints reachable from untrusted participants, isolate the ROS domain or
  enable SROS2, prefer bounded IDL types, and configure the RMW/DDS maximum sample size.
- **Native library resolution.** ros2cs loads native libraries from its configured directories first.
  It then searches the platform paths: on Windows, the application directory, the system directory and
  the fully qualified `PATH` entries, never the current directory (see `README-WINDOWS.md`). On Linux,
  it uses the `dlopen` search order. Keep these directories writable only by trusted accounts.

## Building

### Generating custom messages

After cloning the project and importing .repos, you can simply put your message package next to other packages in the `src/ros2` sub-folder. Then, build your project, and you have all messages generated. You can also modify and use the `custom_messages.repos` template to automate the process with the `get_repos` script.

### Build instructions

Please follow the OS-specific instructions for your build:

- [Ubuntu Instructions](README-UBUNTU.md) - Humble/Jazzy/Lyrical, verified in the official ROS 2 CI containers
- [Windows Instructions](README-WINDOWS.md) - current validation targets are Windows 10 LTSC + Humble/Jazzy/Lyrical

Windows build profiles for full validation, daily core/test iteration, and
generator/template iteration are documented in
[README-WINDOWS.md](README-WINDOWS.md#build-profiles).

See [docs/UNITY_SAFE_PROFILE.md](docs/UNITY_SAFE_PROFILE.md) for the Unity-safe
compatibility boundary used when adding rclnet-inspired hardening without
replacing ros2cs generated-message support.

## Testing

Make sure your NuGet repositories can resolve the test dependencies used by `ros2cs_tests` (currently NUnit-based). You can call `dotnet nuget list source` to see your current sources for NuGet packages. Please note that `Microsoft Visual Studio Offline Packages` are usually insufficient. You can fix it by adding `nuget.org` repository: `dotnet nuget add source --name nuget.org https://api.nuget.org/v3/index.json`.

- Make sure you built tests with the OS-specific build flag:
    - ubuntu: `./build.sh --with-tests`
    - windows: `.\build.ps1 -with_tests`
- Run OS-specific test script:
    - ubuntu:
    ```bash
    ./test.sh
    ```
    - windows:
    ```powershell
    test.ps1
    ```
- Run a manual test with basic listener/publisher examples (you have to source your ROS2 first):
    - ubuntu
    ```bash
    ros2 run ros2cs_examples ros2cs_talker
    ros2 run ros2cs_examples ros2cs_listener
    ```
    - windows
    ```
    ros2 run ros2cs_examples ros2cs_talker.exe
    ros2 run ros2cs_examples ros2cs_listener.exe
    ```
- Run a manual performance test (you have to source your ROS2 first):
    - ubuntu
    ```bash
    ros2 run ros2cs_examples ros2cs_performance_talker
    ros2 run ros2cs_examples ros2cs_performance_listener
    ```
    - windows
    ```
    ros2 run ros2cs_examples ros2cs_performance_talker.exe
    ros2 run ros2cs_examples ros2cs_performance_listener.exe
    ```

## Acknowledgements

The project started as a fork of [ros2_dotnet](https://github.com/ros2-dotnet/ros2_dotnet) but moved away from its root through new features and design choices. Nevertheless, ros2cs is built on foundation of open-source efforts of Esteve Fernandez (esteve), Lennart Nachtigall (firesurfer), Samuel Lindgren (samiamlabs) and other contributors to ros2_dotnet project.

Open-source release of ros2cs was made possible through cooperation with [Tier IV](https://tier4.jp). Thanks to encouragement, support and requirements driven by Tier IV the project was significantly improved in terms of portability, stability, core structure and user-friendliness.
