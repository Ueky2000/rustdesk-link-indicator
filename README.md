# RustDesk 连接指示器

Windows 桌面悬浮条，每秒读取本机 RustDesk 日志，显示直连（IPv4 或 IPv6）、中继或未连接状态。

从 [Releases](https://github.com/Ueky2000/rustdesk-link-indicator/releases/latest) 下载 `rd-link-indicator.exe`。运行后，右键单击悬浮条并选择 **连接诊断和历史**。诊断窗口显示日志读取状态、日志路径和最近一次连接的时间及耗时。历史从 RustDesk 当前和归档日志中恢复，最多显示最近 10 条建立连接记录。保留的记录取决于本机仍有的日志。

## 从源码构建

在项目目录中打开 PowerShell，使用 Windows 自带的 .NET Framework C# 编译器运行以下命令。

```powershell
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /win32icon:rd-link-indicator.ico /out:rd-link-indicator.exe rd-link-indicator.cs
```
