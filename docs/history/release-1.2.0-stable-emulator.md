# ArtemisOS 15 1.2.0 维护版候选

Windows x64 运行时使用 Google Android Emulator 37.3.10 Stable（build 16970787）。Android 15（API 35）镜像、平台工具及 Windows 自定义前端沿用 1.1.1。运行时由 [Google Android SDK 官方索引](https://dl.google.com/android/repository/repository2-3.xml) 提供，压缩包 SHA-1 为 `7599293267e61ce67423f87848ff8219da09258b`，SHA-256 为 `d069eab462ea1da4a18e21b0887c4f95ea240ffba26a1760db056a6f1b0c0338`。

ANGLE、SwiftShader 和 Vulkan 依赖取自同一官方压缩包。硬件 Vulkan 仍由宿主 ANGLE 为 Android OpenGL ES 渲染，保留原有的 Android Vulkan 功能设置。自动模式检测到可用的 PCI 显卡后先由 ANGLE 选择 Vulkan 设备，再核对真实渲染器。启动阶段未能启用硬件 Vulkan 时，自动模式在前一次进程退出后依次尝试硬件 OpenGL 和软件 SwANGLE。进程仍在运行且无法确认控制端口归属时，启动器记录错误并保留该进程。已有的显式选择继续生效，软件渲染快捷方式只覆盖当次启动。

从 1.1.1 升级时，保留 `data/` 下的 Android 实例和用户偏好。镜像 SHA-256 为 `ab633cc0504a61c6006cd39d2b371dff8e341f0176e70384597692d7d90a2752`。

## 本地构建

在仓库根目录使用冻结的 `releases/1.1.1` 完整清单和 [Google Windows x64 压缩包](https://dl.google.com/android/repository/emulator-windows_x64-16970787.zip)。构建脚本核对官方包及原 Android 镜像的校验值，并将安装器写入 `build/release-1.2.0/candidate/`。

```powershell
rtk proxy powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Prepare-Release120.ps1 -Archive .\build\release-1.2.0\emulator-windows_x64-16970787.zip -Compile
```

安装包、更新对象和本机运行日志保存在本地构建目录。候选版本未上传到分发渠道。
