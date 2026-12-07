# RustDesk 连接指示器

Windows 桌面悬浮条，每秒读取本机 RustDesk 日志，显示直连（IPv4 或 IPv6）、中继或未连接状态。既适用于本机主动发起连接（主控），也适用于本机被其他设备连接（被控），被控时状态栏显示 `● 被控·直连 IPv6`、`● 被控·中继` 等。

被控检测同时监听用户进程日志和 RustDesk 服务进程日志（服务模式会在 `C:\Windows\ServiceProfiles\LocalService\AppData\Roaming\RustDesk\log\server` 写入会话记录）。使用服务模式时，需为该日志目录授予当前用户只读权限，指示器才能看到被控会话：

```powershell
icacls "C:\Windows\ServiceProfiles\LocalService\AppData\Roaming\RustDesk" /grant "<用户名>:(RX)"
icacls "C:\Windows\ServiceProfiles\LocalService\AppData\Roaming\RustDesk\log" /grant "<用户名>:(OI)(CI)R" /T
```

从 [Releases](https://github.com/Ueky2000/rustdesk-link-indicator/releases/latest) 下载 `rd-link-indicator.exe`。运行后右键悬浮条，选择 **连接诊断和历史**，可查看日志路径、读取状态，以及最近 10 条连接的方向（主控/被控）、类型、建立时间和耗时。历史从本机当前和归档日志恢复。

## 中继流量

右键悬浮条选择 **中继流量**，可查看服务器上已结束的中继会话。窗口每 30 秒刷新，显示最近 7 天内最多 30 条记录，包括转发字节数、会话时长和平均速率。转发量按 `hbbr` 成功转发的应用数据统计。

使用此功能需要自建的 RustDesk 中继服务器、服务端流量日志补丁和专用只读 SSH 账号。参见 [中继统计部署说明](relay-server/README.md)。

## 从源码构建

在项目目录中打开 PowerShell，使用 Windows 自带的 .NET Framework C# 编译器。

```powershell
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /win32icon:rd-link-indicator.ico /out:rd-link-indicator.exe rd-link-indicator.cs
```
