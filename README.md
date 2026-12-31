<p align="center">
  <img src="docs/assets/readme/artemis.svg" width="100%" alt="ArtemisOS · Android testing workspace for Windows x64">
</p>

<p align="center">
  <strong>在一台 Windows 电脑上并排运行多台 Android 设备，手动调试和自动化测试共用一套环境。</strong>
</p>

<p align="center">
  <a href="https://github.com/AreChen/ArtemisOS/releases/latest"><img src="https://img.shields.io/github/v/release/AreChen/ArtemisOS?sort=semver&amp;label=release&amp;logo=github&amp;style=flat-square&amp;labelColor=18243b&amp;color=4267d2" alt="Latest release"></a>
  <a href="#start"><img src="https://img.shields.io/badge/Android-17%20%7C%2015-4267d2?logo=android&amp;logoColor=white&amp;style=flat-square&amp;labelColor=18243b" alt="Android 17 and 15"></a>
  <a href="#stars"><img src="https://img.shields.io/github/stars/AreChen/ArtemisOS?label=stars&amp;style=flat-square&amp;labelColor=18243b&amp;color=4267d2" alt="GitHub stars"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-PolyForm%20Noncommercial-4267d2?style=flat-square&amp;labelColor=18243b" alt="PolyForm Noncommercial 1.0.0"></a>
</p>

<p align="center">
  <a href="#start"><img src="https://img.shields.io/badge/%E5%BF%AB%E9%80%9F%E5%BC%80%E5%A7%8B-4771eb?style=for-the-badge" alt="快速开始"></a>
  <a href="https://github.com/AreChen/ArtemisOS/releases/latest"><img src="https://img.shields.io/badge/%E7%89%88%E6%9C%AC%E8%AF%B4%E6%98%8E-1c2941?style=for-the-badge" alt="版本说明"></a>
  <a href="#adb"><img src="https://img.shields.io/badge/%E8%87%AA%E5%8A%A8%E5%8C%96%E6%B5%8B%E8%AF%95-1c2941?style=for-the-badge" alt="自动化测试"></a>
  <a href="#dev"><img src="https://img.shields.io/badge/%E5%BC%80%E5%8F%91%E6%96%87%E6%A1%A3-1c2941?style=for-the-badge" alt="开发文档"></a>
  <a href="https://github.com/AreChen/ArtemisOS/issues"><img src="https://img.shields.io/badge/%E5%8F%8D%E9%A6%88%E9%97%AE%E9%A2%98-1c2941?style=for-the-badge" alt="反馈问题"></a>
</p>

<p align="center">
  <strong>简体中文</strong> &nbsp; · &nbsp; <a href="README.en.md">English</a>
</p>

## 一台电脑，多组测试环境

用主实例保留已登录的测试账号，在第二台设备上验证首次启动，再用第三台检查横屏布局。每台设备有独立的应用数据、设置和 ADB 连接。切到单台视图时，其余实例继续运行。

![ArtemisOS 17 工作台并排显示两台 Android 设备，卡片顶部显示各自的 ADB 端口和帧率上限](docs/assets/readme/workspace.png)

> **要让测试在后台继续，请最小化工作台。** 上图来自 2.5.0 验收阶段，底栏提示已更改。正式版点 × 或按 Alt+F4 会停止工作台管理的实例，包括隐藏画面的实例。独立窗口需单独关闭。

| 你想做什么 | 在 ArtemisOS 17 中操作 |
| --- | --- |
| 并排比较同一个应用 | 新建实例，分别安装不同版本的 APK。工作台随窗口大小自动排布，也可以放大一台，再点「全部画面」返回。 |
| 调整设备配置 | 点设备名查看设置，点播放键才启动。可分别设置 CPU、内存、分辨率、帧率、渲染后端和模拟运营商。多开默认使用 720p、20 FPS。 |
| 导入测试素材 | 将 APK 拖到目标设备安装，或导入图片、视频。内置 Artemis 相册可查看分辨率和视频码率，支持全屏播放与自动旋转。 |
| 复现卡顿 | 在「运行监测」查看该实例的 Android CPU 和可用内存，打开诊断日志核对高负载、应用无响应及视频解码事件。 |
| 测试视频播放 | 图形渲染和视频解码可分别选择。保留硬件 Vulkan 的同时，也能让 Android 使用推荐的软件解码模式。 |

<details>
<summary>查看单机窗口与快捷操作</summary>

<p align="center">
  <img src="docs/assets/readme/single.png" height="460" alt="独立窗口中的 Android 设置与右侧设备控制栏">
  &nbsp;
  <img src="docs/assets/readme/actions.png" height="460" alt="实例就绪后的快捷操作面板，包括截图、旋转、安装 APK、导入文件与日志">
</p>

设备启动前，右侧面板显示配置。设备就绪后，面板自动切换到「快捷操作」。切回「实例设置」即可检查参数。

</details>

<a name="start"></a>

## 快速开始

| 产品线 | 系统 | 适合场景 |
| --- | --- | --- |
| **ArtemisOS 17 · 2.x** | Android 17 · API 37 | 多实例并行、单机调试、自动化回归 |
| **ArtemisOS 15 · 1.x** | Android 15 · API 35 | 在旧系统上做单机兼容性对照 |

以下步骤适用于 **ArtemisOS 17 v2.5.0**。准备一台 Windows x64 电脑，开启 Intel VT-x 或 AMD-V，并启用 Windows 功能「Windows 虚拟机监控程序平台」。更改 Windows 功能可能需要管理员权限和重启。运行时无需安装 Android Studio、WSL 或 Docker。

1. 从分发方取得完整离线包。GitHub [发行页](https://github.com/AreChen/ArtemisOS/releases/tag/v2.5.0)提供版本说明和 SHA-256，页面自动生成的 Source code 压缩包仅含源码。此版安装程序未使用 Windows 代码签名。
2. 核对 ZIP 后完整解压，保留同目录的 `payload` 和 `licenses`。运行 `ArtemisOS-Setup-2.5.0.exe`。覆盖升级时先停止全部实例，退出所有窗口，确认安装目录与原来一致。
3. 打开「ArtemisOS 17 多开工作台」，选择主实例或点「新建实例」，再点启动。只用一台设备时，也可以从桌面「ArtemisOS 2」快捷方式单独启动。

**更新与数据**　旧版和同版本测试包请用正式包覆盖安装。安装器校验已有文件，只写入有变化或缺失的程序文件，保留实例、应用与偏好。从 2.5.0 起，可在工作台右下角检查签名更新。[安装、卸载与数据保留说明](docs/history/desktop-gpui-2.5.0.md)

<a name="adb"></a>

## 用 ADB 控制指定设备

例如要确认实例 01 已启动并取得系统版本，在设备就绪后，从「快捷操作」复制 ADB 地址。以下 PowerShell 示例在 ArtemisOS 17 安装目录中运行，端口请换成界面显示的实际值。

```powershell
$adb = '.\sdk\platform-tools\adb.exe'
$device = '127.0.0.1:5585'
& $adb connect $device
& $adb devices -l
& $adb -s $device shell getprop sys.boot_completed
& $adb -s $device shell getprop ro.build.version.sdk
```

Android 17 就绪后，最后两条命令应依次输出 `1` 和 `37`。并行跑任务时，为每个任务固定设备序列号。端口冲突时工作台会另选端口，重启后请核对映射。

测试显示组件可以将部分受保护的测试页面显示到 Windows。请使用模拟账号和数据，分享截图、录屏或日志前先检查敏感信息。[显示组件说明](third-party/artemis-scrcpy-display/README.md)

<a name="dev"></a>

## 开发与贡献

Rust 和 GPUI 负责桌面界面，独立的 .NET Framework 进程管理模拟器生命周期、图形后端与 ADB。视频由独立的 scrcpy 显示进程解码，控制消息和视频数据分开传输。

| 目录 | 内容 |
| --- | --- |
| [桌面前端](desktop/artemis-ui) · [安装引擎](desktop/installer-core) | 工作台、单机、设置、安装与卸载 |
| [引擎入口](desktop/engine) · [共享运行逻辑](desktop/frontend) | 启停、端口分配、显示和诊断 |
| [相册](android/gallery) · [更新应用](android/updater) | Android 端应用 |
| [构建工具](tools/preview20) · [更新器](stage/update) | 离线包、签名清单与更新恢复 |

在 Windows x64 上准备 Rust MSVC、Visual Studio C++ 构建工具和 Windows SDK 后，可以先运行两个 Rust 项目的测试。各目录的 `rust-toolchain.toml` 固定了工具链版本。

```powershell
Set-Location desktop/artemis-ui
cargo test --locked
Set-Location ../installer-core
cargo test --locked
```

完整打包还需要单独准备匹配的模拟器运行时、系统镜像、前端依赖和签名配置。下载地址、账号、私钥与用户实例不随仓库分发。

[构建与验收](docs/history/desktop-gpui-2.5.0.md) · [OTA 设计](docs/android17-ota-240.md) · [镜像研究](docs/research/README.md) · [旧版记录](docs/history/legacy-readme.md) · [贡献者](https://github.com/AreChen/ArtemisOS/graphs/contributors)

提交 [Issue](https://github.com/AreChen/ArtemisOS/issues) 时，请附上产品版本、Windows 版本、CPU 和显卡、渲染后端、实例数量及复现步骤。日志请先脱敏。

<a name="stars"></a>

## 星标趋势

<a href="https://www.star-history.com/?repos=AreChen%2FArtemisOS&amp;type=date&amp;legend=top-left">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=AreChen/ArtemisOS&amp;type=date&amp;legend=top-left&amp;theme=dark">
    <img src="https://api.star-history.com/chart?repos=AreChen/ArtemisOS&amp;type=date&amp;legend=top-left" width="720" alt="AreChen/ArtemisOS · GitHub stars">
  </picture>
</a>

## 许可证

ArtemisOS 的原创代码与文档采用 [PolyForm Noncommercial License 1.0.0](LICENSE)。可以在许可范围内进行非商业使用、修改和分发。商业使用须另行取得权利人授权。分发时请附上许可文本或[官方链接](https://polyformproject.org/licenses/noncommercial/1.0.0)，并保留许可要求的通知。

Android 系统镜像、模拟器运行时、SDK、scrcpy、FFmpeg 及其他第三方组件适用各自的许可。详见 [NOTICE](NOTICE) 和 [第三方声明](third-party/)。
