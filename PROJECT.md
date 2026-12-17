# 电脑蓝牙耳机快速重连

Windows 11 x64，C# / .NET Framework，WinForms 托盘程序。独立 EXE 运行，禁止依赖特定电脑的蓝牙地址、音频设备 ID 或路径。

- `源码/Native.cs` 与 `源码/Pairing.cs` 只读查询 Windows 配对记录和设备容器。匹配结果不唯一时不操作。
- `源码/Audio.cs` 通过设备拓扑区分 A2DP 和通话端，重新检查设备归属和端点状态后才提交驱动请求。
- `源码/Tray.cs`、`源码/Scheduler.cs` 和 `源码/Handoff.cs` 管理会话、计时、静音与重连。锁屏和屏幕关闭是两种独立信号，亮屏且解锁后才重连。
- 运行配置、日志、备份和测试产物留在本地。提交前检查变更清单，按 README 构建测试，并确认 Release 下载文件的 SHA-256 与本地一致。
