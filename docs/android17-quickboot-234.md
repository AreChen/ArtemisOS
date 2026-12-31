# Android 17 多开内存共享验证

2026-12-31，Windows x64 / WHPX，工作台引擎 37.1.12（17269585），Google APIs API 37.0 x86_64 R8，硬件 Vulkan，2 核、4096 MiB、720×1600。只使用独立空白测试 AVD 和独立 ADB 服务。未使用生产目录、账号或用户数据。

**决策**　2.3.4-r3 保持每台独立读写、共用只读系统镜像、冷启动。磁盘镜像复用与共享运行时 RAM 是两件事。当前版本的官方只读参数不能满足独立持久设备的要求。

## 官方说明与实测差异

[Google 历史发布说明](https://developer.android.com/studio/releases/emulator) 描述了同一个 AVD 的只读副本借助文件映射的 Quick Boot RAM 进行写时复制。该描述不能直接套用到新一代引擎。即使发行目录 advancedFeatures.ini 中 QuickbootFileBacked 为 on，仍需对照实际日志。

| 隔离验证步骤 | 结果 |
| --- | --- |
| 测试 AVD 允许快照，关闭强制冷启动，首次启动后写入基线文件并通过模拟器控制台正常退出 | 快照保存耗时 30,060 ms。生成 snapshots.qcow2、版本记录和图形状态文件 |
| 同一 AVD 单独启动，加 `-no-snapshot-save` | 加载耗时 3,177 ms，原 boot ID 和基线文件保留。读写耗时不等于就绪时间 |
| 保持首台可写，另一端口用 `-read-only` 启动同一个 AVD | 启动器拒绝混用，明确要求所有并行实例都为只读 |
| 退出可写实例，在两个端口分别用 `-read-only` 启动 | 两台均冷启动并通过 API 37 和开机完成检查，boot ID 不同，ADB 端口不同，Android ID 相同 |
| 两台分别写入独有标记，再停止 B 并重新启动只读 B | 初始互不可见。A 继续响应，boot ID 和标记保留。B 的标记消失，基线文件还在。新 B 再次冷启动 |

三次只读启动均由 `snapshot_device.cc:89` 明确报告 `Quickboot snapshot load is disabled: -read-only is set (snapshots are not copied into read-only sessions), performing cold boot.`。这个版本下单机快照恢复成功不能证明多机会共享内存。

## 双开内存采样

按两个 QEMU PID 查询 Windows 性能计数器 `Win32_PerfRawData_PerfProc_Process`。以下为 MiB，仅统计引擎进程。非私有工作集是总工作集减私有工作集，含共享库等，不能视作共享的 Android RAM。

| 时刻 UTC+8 | A 私有工作集 | B 私有工作集 | 两台非私有工作集合计 | 私有提交合计 |
| --- | ---: | ---: | ---: | ---: |
| 19:24:55 | 3960 | 3964 | 142 | 10342 |
| 19:25:01 | 4209 | 4243 | 148 | 10484 |
| 19:25:13 | 4211 | 4246 | 148 | 10473 |

最后一次采样两台私有工作集共 8,457 MiB，约 8.26 GiB。未观察到文件映射共享大块来宾内存的效果。五次实际进入 Android 的进程均正常退出，另有一次混用启动被拒绝。只测了短时双开和一次单台重启，未验证长时间稳定性，也没有从双开结果外推四开节省量。

以后升级引擎时，先检查只读模式能否真的加载同一 RAM 快照，再做同负载下的独立实例对照、设备标识和持久性验证。任何无法保留各自应用数据的模式都不能作为现有实例的覆盖升级路径。
