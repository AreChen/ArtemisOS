<p align="center">
  <img src="docs/assets/readme/artemis.svg" width="100%" alt="ArtemisOS · Android testing workspace for Windows x64">
</p>

<p align="center">
  <strong>Run Android devices side by side on Windows. Inspect an app by hand, then run your tests on the same instances.</strong>
</p>

<p align="center">
  <a href="https://github.com/AreChen/ArtemisOS/releases/latest"><img src="https://img.shields.io/github/v/release/AreChen/ArtemisOS?sort=semver&amp;label=release&amp;logo=github&amp;style=flat-square&amp;labelColor=18243b&amp;color=4267d2" alt="Latest release"></a>
  <a href="#start"><img src="https://img.shields.io/badge/Android-17%20%7C%2015-4267d2?logo=android&amp;logoColor=white&amp;style=flat-square&amp;labelColor=18243b" alt="Android 17 and 15"></a>
  <a href="#stars"><img src="https://img.shields.io/github/stars/AreChen/ArtemisOS?label=stars&amp;style=flat-square&amp;labelColor=18243b&amp;color=4267d2" alt="GitHub stars"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-PolyForm%20Noncommercial-4267d2?style=flat-square&amp;labelColor=18243b" alt="PolyForm Noncommercial 1.0.0"></a>
</p>

<p align="center">
  <a href="#start"><img src="https://img.shields.io/badge/Quick%20start-4771eb?style=for-the-badge" alt="Quick start"></a>
  <a href="https://github.com/AreChen/ArtemisOS/releases/latest"><img src="https://img.shields.io/badge/Release%20notes-1c2941?style=for-the-badge" alt="Release notes"></a>
  <a href="#adb"><img src="https://img.shields.io/badge/Automation-1c2941?style=for-the-badge" alt="Automation"></a>
  <a href="#dev"><img src="https://img.shields.io/badge/Development-1c2941?style=for-the-badge" alt="Development"></a>
  <a href="https://github.com/AreChen/ArtemisOS/issues"><img src="https://img.shields.io/badge/Issues-1c2941?style=for-the-badge" alt="Issues"></a>
</p>

<p align="center">
  <a href="README.md">简体中文</a> &nbsp; · &nbsp; <strong>English</strong>
</p>

## One PC, separate test environments

Keep a signed-in test account on one device, verify first launch on a second, and check landscape layout on a third. Each instance has its own app data, preferences, and ADB connection. Focusing one device keeps the others running.

![Two Android devices in the ArtemisOS 17 workspace, each with its own ADB port and frame rate limit](docs/assets/readme/workspace.png)

> **Minimize the workspace to keep tests running.** This screenshot predates the final 2.5.0 footer. In the release build, × and Alt+F4 stop all workspace instances, including hidden ones. Standalone windows close independently.

| Task | How to do it in ArtemisOS 17 |
| --- | --- |
| Compare two builds | Create another instance and install a different APK on each. Resize the workspace to reflow the grid, or expand a device and return to the grid when done. |
| Configure a device | Select a name to inspect its settings. Press Play to start it. Set CPU, memory, resolution, frame rate, renderer, and simulated carrier per instance. The workspace defaults to 720p at 20 FPS. |
| Bring in test files | Drop an APK on a device to install it, or import images and videos. Artemis Gallery shows dimensions and video bitrate, with fullscreen playback and automatic rotation. |
| Investigate a slowdown | Inspect Android CPU and available memory per instance. Use the diagnostic log to correlate high load, unresponsive apps, and video decoder errors. |
| Test video playback | Select graphics rendering and video decoding separately. Keep hardware Vulkan enabled while using the recommended software video decoding mode. |

<details>
<summary>Standalone window and device controls</summary>

<p align="center">
  <img src="docs/assets/readme/single.png" height="460" alt="Android settings in a standalone window with a device toolbar">
  &nbsp;
  <img src="docs/assets/readme/actions.png" height="460" alt="Quick actions for screenshots, rotation, APK installation, file import and logs">
</p>

The inspector shows device settings before startup. Once the device is ready, it switches to quick actions. You can return to settings at any time.

</details>

<a name="start"></a>

## Quick start

| Product | System | Best suited for |
| --- | --- | --- |
| **ArtemisOS 17 · 2.x** | Android 17 · API 37 | Parallel runs, standalone debugging, and automated regression tests |
| **ArtemisOS 15 · 1.x** | Android 15 · API 35 | Single-device compatibility checks on an earlier Android version |

These steps cover **ArtemisOS 17 v2.5.0**. Use a Windows x64 PC with Intel VT-x or AMD-V enabled and turn on Windows Hypervisor Platform. Changing Windows features may require administrator rights and a restart. You can run the emulator without Android Studio, WSL, or Docker.

1. Obtain the offline package from your distributor. The [GitHub release](https://github.com/AreChen/ArtemisOS/releases/tag/v2.5.0) lists the SHA-256 digest and release notes. GitHub’s generated archives contain source code only. The Windows installer for this release is unsigned.
2. Verify the ZIP and extract it in full. Keep `payload` and `licenses` next to `ArtemisOS-Setup-2.5.0.exe`, then run the EXE. To upgrade, first stop every instance, close all windows, and confirm the existing install directory.
3. Open **ArtemisOS 17 多开工作台**, select the main instance or choose **新建实例**, then press Play. The **ArtemisOS 2** desktop shortcut opens standalone mode.

**Updates and data** · Use the full package to upgrade older releases or replace a test build with the same version number. Setup verifies existing files, replaces only missing or changed program files, and preserves instances, apps, and preferences. Starting with 2.5.0, check for signed updates in the lower-right corner of the workspace. [Installation and data retention guide (Chinese)](docs/history/desktop-gpui-2.5.0.md)

<a name="adb"></a>

## Target a device with ADB

To check whether device 01 has booted and read its API level, copy its ADB address from **快捷操作**. Run this PowerShell example in the ArtemisOS 17 installation directory, substituting the port displayed on the device.

```powershell
$adb = '.\sdk\platform-tools\adb.exe'
$device = '127.0.0.1:5585'
& $adb connect $device
& $adb devices -l
& $adb -s $device shell getprop sys.boot_completed
& $adb -s $device shell getprop ro.build.version.sdk
```

A ready Android 17 device returns `1` and `37`, respectively. Pin each parallel task to its own serial. If a port is busy, ArtemisOS can select a different one. Check the mapping after a restart.

The display component can show some protected test screens on Windows. Use synthetic accounts and data, and review screenshots, recordings, and logs before sharing them. [Display component notes (Chinese)](third-party/artemis-scrcpy-display/README.md)

<a name="dev"></a>

## Development and contributions

Rust and GPUI power the desktop interface. A separate .NET Framework process manages emulator lifecycles, graphics selection, and ADB. A dedicated scrcpy process decodes video, keeping frames off the control channel.

| Directory | Responsibility |
| --- | --- |
| [Desktop UI](desktop/artemis-ui) · [Installer core](desktop/installer-core) | Workspace, standalone mode, settings, installation, and removal |
| [Engine](desktop/engine) · [Shared runtime](desktop/frontend) | Device lifecycle, port allocation, display, and diagnostics |
| [Gallery](android/gallery) · [Updater](android/updater) | Android apps |
| [Build tools](tools/preview20) · [Update client](stage/update) | Offline packages, signed manifests, and recovery |

To test the Rust components on Windows x64, install Rust for MSVC, Visual Studio C++ Build Tools, and the Windows SDK. Each crate pins its toolchain in `rust-toolchain.toml`.

```powershell
Set-Location desktop/artemis-ui
cargo test --locked
Set-Location ../installer-core
cargo test --locked
```

A full build additionally requires a matching emulator runtime, system image, display dependencies, and signing configuration. Deployment URLs, credentials, private keys, and user instances are kept outside the repository.

[Build and validation](docs/history/desktop-gpui-2.5.0.md) · [OTA design](docs/android17-ota-240.md) · [Image research](docs/research/README.md) · [Earlier releases](docs/history/legacy-readme.md) · [Contributors](https://github.com/AreChen/ArtemisOS/graphs/contributors)

When [filing an issue](https://github.com/AreChen/ArtemisOS/issues), include your ArtemisOS and Windows versions, CPU, GPU, renderer, instance count, and reproduction steps. Redact sensitive information from logs.

<a name="stars"></a>

## Star history

<a href="https://www.star-history.com/?repos=AreChen%2FArtemisOS&amp;type=date&amp;legend=top-left">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=AreChen/ArtemisOS&amp;type=date&amp;legend=top-left&amp;theme=dark">
    <img src="https://api.star-history.com/chart?repos=AreChen/ArtemisOS&amp;type=date&amp;legend=top-left" width="720" alt="AreChen/ArtemisOS · GitHub stars">
  </picture>
</a>

## License

Original ArtemisOS code and documentation are available under the [PolyForm Noncommercial License 1.0.0](LICENSE). The license permits noncommercial use, changes, and redistribution subject to its terms. Commercial use requires separate permission. When distributing copies, include the license or its [official URL](https://polyformproject.org/licenses/noncommercial/1.0.0) and retain any required notices.

Android images, emulator binaries, SDK tools, scrcpy, FFmpeg, and other third-party components remain under their respective terms. See [NOTICE](NOTICE) and [third-party notices](third-party/).
