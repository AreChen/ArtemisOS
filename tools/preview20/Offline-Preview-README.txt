ArtemisOS 2.0 Preview · Windows x64

1. 将 ZIP 解压到可写目录。首次使用建议预留 16 GB 磁盘空间。
2. 双击 Start-Preview.vbs 启动。第一次会校验并解压随包附带的组件，此过程无需另行下载镜像。Start-Preview.cmd 会显示首次解压和启动日志。
3. Windows 须启用 Windows Hypervisor Platform（WHPX），并在 BIOS / UEFI 开启 CPU 虚拟化。

已有 2.0.0 预览用户可关闭模拟器，将 2.0.1 完整包解压到现有预览目录并覆盖同名文件。保留 avd 与 data 目录即可沿用已有的应用、文件和设置。
以后关闭模拟器，运行 update\Check-Update.cmd 检查和安装签名更新。

在自定义窗口点齿轮，或在目录中打开 Configure-Preview.cmd。可设置原生／自定义前端、CPU 和内存、屏幕分辨率、前端 FPS 上限、模拟运营商、Google 预装应用和视频兼容模式。配置在下次启动时应用。硬件 Vulkan 优先，也可手动选 Intel、AMD 或软件 Lavapipe。

默认使用 2 核、4 GB、720 × 1600 和 60 FPS 上限。Android 17 手机实例要求至少 4 GB 虚拟内存。

本包使用 QEMU 11.0.2 和 Android 17（API 37）Google APIs x86_64 镜像，支持测试 ARM64 APK。

预览使用本目录中的独立数据及本机测试端口。正式版 ArtemisOS 15 安装目录和 Android 数据可继续使用。
