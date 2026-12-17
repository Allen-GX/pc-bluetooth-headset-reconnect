# 电脑蓝牙耳机快速重连

Windows 11 x64 托盘工具「耳机自连」，专用于 **HUAWEI FreeClip 2**。锁屏或息屏时把耳机让给手机，亮屏并解锁后约 1 秒发起重连。平时不打开 Windows 设置，不弹通知。

**[直接下载 EXE](https://github.com/Allen-GX/pc-bluetooth-headset-reconnect/releases/latest/download/FreeClipReconnect.exe)** · [便携 ZIP（含中文说明）](https://github.com/Allen-GX/pc-bluetooth-headset-reconnect/releases/latest/download/FreeClipReconnect-win-x64.zip) · [全部版本](https://github.com/Allen-GX/pc-bluetooth-headset-reconnect/releases)

## 换一台电脑

1. 登录有权访问本私有仓库的 GitHub 账号。在 Windows 蓝牙设置里配对这副耳机，首次先连接一次。
2. 将 `FreeClipReconnect.exe` 放在固定、可写的文件夹，双击运行。ZIP 请先解压。无需安装开发工具，图标已嵌入 EXE。
3. 在系统托盘里找到「耳机自连」，右键可开启 **开机自启动**。检查时可点「立即连接一次」。如托盘显示当前输出是其他设备，请从 Windows 声音菜单选择 FreeClip 2。

程序根据这台电脑上已配对的蓝牙设备和音频设备容器识别耳机，不用从另一台电脑复制配置。若显示「等待配对」，请检查设备名称及蓝牙开关。程序每 10 秒重新查找一次；有多副同名耳机时不会猜测。更换耳机或重新配对后请退出重开。

## 使用边界

- 仅适用于支持经典蓝牙立体声（A2DP）且驱动支持连接操作的设备。通话连接在线不代表立体声就绪。不会改动系统音量、默认输出、配对或蓝牙开关。
- 桌面有声音或飞书使用麦克风时会检查连接。有声可提前触发；蓝牙设备实际准备时间取决于驱动和耳机，极短提示音可能错过或外放，不会补响。
- 锁屏或息屏时尝试释放播放和通话端。有麦克风或飞书通话占用时暂缓。电脑正在播放的音频可能转到扬声器。电脑无法确认手机是否已接管。
- 「静音占用时自动让给手机」只作用于已解锁的桌面，默认关闭。打开后，静音时耳机可能暂时从 Windows 输出列表消失。更多选项见[使用说明](说明.txt)。
- 程序仅在本地工作，不录音，不上传配对信息或日志。配置及日志保存在 EXE 旁，已排除在 Git 之外。升级时先退出托盘，再替换原位置的 EXE。

## 构建与验证

在 Windows 11 x64 上使用 PowerShell 运行以下脚本。构建使用 Windows 自带的 .NET Framework 编译器，输出到仓库根目录。

```powershell
& .\源码\Build.ps1
& .\tests\Run.ps1
```

已配对目标耳机的电脑还可运行 `& .\tests\Run.ps1 -Live` 进行只读识别验证。锁屏、息屏和连接动作测试使用模拟设备。发布时需同时更新仓库中的 EXE 和 Release 附件。
