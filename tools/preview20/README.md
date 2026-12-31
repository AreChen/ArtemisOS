# ArtemisOS 2.0 Preview

2.0.1 使用 Android Emulator (Preview) 37.1.10（构建 16969890）、QEMU 11.0.2 和 Android 17（API 37）。Windows 需启用 WHPX。首次启动默认使用 2 核、4 GB 和 720 × 1600，Android 使用简体中文和 Asia/Shanghai。Android 17 手机 AVD 要求至少 4 GB 虚拟内存。[Android Emulator 发布说明](https://developer.android.com/studio/releases/emulator)

解压全量包后双击 `Start-Preview.vbs` 启动。`Start-Preview.cmd` 同样启动，但会显示首次解压和启动日志。也可以在 PowerShell 中运行：

~~~powershell
powershell.exe -NoProfile -File .\Install-Preview.ps1 -Headless
~~~

`Configure-Preview.cmd` 与自定义窗口的设置按钮提供同一个界面，可选择 CPU／内存档位、七种分辨率、自定义或原生窗口、三家模拟运营商、Google 应用和视频兼容。自定义前端的帧率上限有 20／30／60 FPS 预设，也可以输入 1–240。关闭并重新打开模拟器后应用新设置。

图形默认优先尝试宿主 Vulkan，可手动指定 Intel、AMD 或软件 Lavapipe。自动模式会在硬件初始化失败并确认已释放端口后尝试软件。旧 `host`（硬件 OpenGL）值映射至硬件 Vulkan，`swiftshader` 和 `swangle` 映射至 Lavapipe。原生窗口没有 scrcpy 帧率选项。启动日志保存在 `logs`。

默认 Google APIs 镜像支持 x86_64 和 ARM64，已用仅含 ARM64 JNI 的 APK 验证实际运行。镜像内的 LicenseChecker 沿用 com.android.vending 包名，系统内没有可启动的 Play 商店界面。可用 -Image default 选择仅支持 x86_64 的基础镜像。两个镜像使用各自的 AVD，数据位于 avd。预览使用独立数据目录。

本机 ADB 服务使用 5043 端口。如果 ADB 还未发现测试设备，可手动连接：

~~~powershell
$adb = '.\sdk\platform-tools\adb.exe'
& $adb -P 5043 connect 127.0.0.1:5585
& $adb -P 5043 -s 127.0.0.1:5585 shell getprop sys.boot_completed
~~~

已有 2.0.0 预览用户可关闭模拟器，将 2.0.1 全量包解压到原来目录并覆盖同名文件。保留 `avd` 和 `data` 可继续使用 Android 应用和配置。2.0.1 之后通过 `update/Check-Update.cmd` 检查签名更新。安装更新前请关闭预览。预览 OTA 可更新启动器、前端和 Windows 更新组件，镜像和 1.x 安装单独管理。

构建全量包用 `Build-OfflinePreview.ps1 -LabRoot <已校验 SDK 缓存> -FrontendRoot <前端运行目录> -OutputDirectory <输出目录>`。签名和发布工具均使用 `-Product ArtemisOS-20-Preview`，在对象仓库中发布 `manifests/preview20-<版本>.json` 和 `.sig`。预览 OTA 的冻结基线以该版本实际发布文件为准。

## 准备本地运行目录

全量包首次运行会从内附离线归档准备以下布局。现有 1.x 安装目录可以继续使用。

| 相对路径 | 来源 |
| --- | --- |
| preview/emulator/ | 官方 SDK 索引的 emulators;latest，Windows 构建 16969890（SHA-1 228dd0ad251c78ebb058d17df274aa63ba9d32c3） |
| sdk/platform-tools/ | 官方 Windows SDK Platform-Tools |
| sdk/system-images/android-37.0/google_apis/x86_64/ | 官方 Google APIs 镜像索引的 Android 37.0 x86_64 r08 归档（SHA-1 a266cfbcf4d6c769b166c0af4d68eff0e4f4a5e3）。该归档内的 source.properties 报告修订号 7 |
| sdk/system-images/android-37.0/default/x86_64/ | 可选。官方基础镜像 x86_64 r06（SHA-1 8842a57a6b146423debb46c1496a9c0986aa1b9e） |

SDK 索引
- [工具和 Windows 运行时](https://dl.google.com/android/repository/repository2-3.xml)
- [Google APIs 系统镜像](https://dl.google.com/android/repository/sys-img/google_apis/sys-img2-3.xml)
- [基础系统镜像](https://dl.google.com/android/repository/sys-img/android/sys-img2-3.xml)
