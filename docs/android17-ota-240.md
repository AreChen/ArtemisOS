# ArtemisOS 17 从 2.4.0 开始的工作台更新

## 用户操作

- 首次安装或从 2.3.x 升级时，保存工作，停止所有实例，退出独立窗口和工作台。完整解压 FastStart ZIP，保持 EXE 和 BIN 同目录，执行 EXE 并选择原安装目录。保留原实例和偏好，无需卸载。旧的 2.3.4 有多个本地构建，未给这些不同文件组合发布同一份补丁。
- 进入多开工作台，点击右下角「检查更新」。检查可以在实例运行中执行。可用时窗口显示版本、去重后的对象下载量及更新说明。安装对同一目录的全部实例生效。
- 保存自动化任务，停止该目录的全部实例和独立窗口，再点击「下载并安装」。下载校验结束后工作台退出，更新进程完成安装后重新打开工作台。不会自动启动实例。每次只升一级，可再次检查更新。
- 保留 Windows 开始菜单的「检查更新」和主实例独立窗口的 Android 更新入口。多开、后台和其他实例使用工作台更新。若上次安装被中断，关闭所有窗口和实例后运行开始菜单的「检查更新」进行恢复。保留 data/update/pending，故障日志见 data/update/update.log。

## 文件范围

| 类别 | 2.4.0 支持的内容 |
| --- | --- |
| 窗口、工作台与设置 | 根目录 ArtemisOS.exe 及 update/frontend 下的前端、投屏运行库和资源 |
| 内置应用 | update/frontend/guest/Gallery.apk 由各实例在下次启动校验并按需覆盖安装。update/ArtemisUpdate.apk 由主实例的 Android 更新桥接同步。Android 应用必须使用匹配的签名和可覆盖的版本号 |
| 模拟器后端 | preview/engine 和 preview/emulator 下的运行时文件。升级须连同匹配的启动器及必要依赖一起测试 |
| Android 17 系统 | sdk/system-images/android-37.0/google_apis/x86_64 中的 system.img、vendor.img、kernel-ranchu、ramdisk.img 和受限的配套元数据，精确列表见 stage/update/core.ps1 和独立 recovery.ps1 |
| 保留区 | 用户 AVD、已安装的用户应用、SD 卡、实例、设置和数据。禁止通过清单修改系统数据种子、加密密钥、更新公钥、服务器配置和独立恢复脚本 |

OTA 以文件为单位，按 SHA-256 去重，未变化的文件不下载。系统镜像变更可能需要下载整个分区镜像，并为备份和临时副本预留磁盘空间。单文件上限 10 GiB，清单上限 1 MiB、1000 个文件。当前协议不删除文件，不更换分区布局，不支持所有 Android 大版本跨代迁移，也不接管用户自行安装的 APK。新增预装应用应配套发布其启动安装逻辑。安装阶段回滚保障的是主机文件替换，Android 在下次启动后进行的应用数据迁移需另行验证。

## 发布新版本

1. 保留干净的安装文件基线。2.4.0 归档在本地 build/workspace17/release-2.4.0/app，同级 baseline-2.4.0.csv 列出 439 个文件和哈希。不要使用有运行数据的安装目录作为发布源。另拷贝到新构建目录，修改 version.ini 和变更文件。旧目录不可覆盖。
2. 如需重新编译界面，在仓库的 build 子目录中准备带有配套 payload 的干净目标目录，然后使用 tools/preview20/Sync-WorkspaceRelease.ps1。它更新两份前端 EXE、工作台和 OTA 脚本，不生成密钥。工具沿用 ArtemisOS-20-Preview 协议名，17 版远端清单前缀为 preview20-，与 15 版分开。
3. 在隔离副本进行脚本回归、实例冷启动、旧数据和应用覆盖检查。系统变更还需验证整套镜像与运行时配套以及已有数据的可迁移性。测试密钥和虚构版本只用于离线测试。
4. 以下 PowerShell 示例使用正式发布机上已经设置的变量。将 $from、$to 设为实际版本号，$base 和 $next 设为对应干净目录，$repository 设为本次单独的空发布仓库。只有影响引擎或 Android 系统文件时才将 $systemPatch 设为 $true。检查变更清单后再执行第二段。

~~~powershell
$product = 'ArtemisOS-20-Preview'
& ./tools/Publish-Update.ps1 -Product $product -BaseRoot $base -TargetRoot $next -Repository $repository -Notes $notes -IncludeSdk:$systemPatch
(Get-Content "$repository/manifests/$from.json" -Raw | ConvertFrom-Json).files | Select-Object path,size
~~~

~~~powershell
& ./tools/Publish-OpenList.ps1 -Product $product -Repository $repository -FromVersion $from -TargetVersion $to -RemoteRoot /ota -PublicKeyPath "$next/update/trusted-key.xml" -Credential $credential
~~~

5. 保持单人发布，先上传并匿名回读对象，再发布目标版本的已签名无更新清单，最后替换来源版本的清单与签名，逐对回读验签。大于 64 MiB 的 17 版对象使用与安装包相同的分片上传。固定路径的 JSON 和签名不能原子切换，窗口期客户端会停止并提示校验失败，重新检查可获取完整配对。确认安装时会重新核对用户看到的清单摘要。发布失败应以原始字节继续核验，禁止跳过签名及新旧文件校验。
6. 用原版本在隔离环境联网检查，完成升级后再核对签名、版本、各实例数据、任务和无更新状态。归档新的干净基线。不要把正式上传凭据、下载地址、私钥、生产实例或测试清单放入公开仓库。
