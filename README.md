# LanExpress 局域网快传

![界面预览](docs/ui-preview.png)

## 一句话说明

同一个局域网里，把文件从这台电脑直接送到那台电脑。不登录账号、不经过云盘、不先配置一套共享服务；左侧选文件，右侧选设备，点「开始传输」。

当前版本：**v2.0.3**（2026-12-15 发布）

## 下载与环境要求

- 下载入口：[GitHub Releases](https://github.com/luwei571/LanExpress/releases/latest)
- 支持系统：Windows 7 SP1 / 8 / 10 / 11
- 运行环境：.NET Framework 4.0 或更高版本
- 使用方式：解压后双击 `LanExpress.exe`，免安装；不写注册表、不装服务、不建开机启动项

## 主要功能

- **多种传输通道**：SMB（Windows 共享）、FTP/FTPS、SFTP、WebDAV，连接时按可用性和测速结果自动选路。
- **接收端通道**：另一台电脑打开 LanExpress，通过 6 位配对码接收文件，不需要先开共享。
- **目录传输**：递归传输整个文件夹，保留子目录结构和空目录。
- **断点续传**：逐文件传输记录已写字节数，断网或重传后从断点继续。
- **暂停、继续与限速**：逐文件传输支持暂停、继续和 KB/s 限速。
- **打包传输**：小文件多时可先打成 zip 或 tar 再传。
- **传输日志与诊断包**：记录连接、协议切换、失败原因；可导出脱敏诊断包用于反馈。
- **设备记忆**：保存常用设备、协议端点和最近使用状态；SFTP 指纹首次连接后信任，变更时拒绝连接。

## 快速使用

### 共享 / NAS 方式

1. 右侧点击「扫描局域网」，或点「＋ 添加设备」手动填写名称、IP、共享名和账号。
2. 选中设备后点「连接」，进入目标目录。
3. 左侧选择文件或文件夹，必要时填写目标子目录。
4. 点击「开始传输」。

### 接收端方式

1. 接收方打开 LanExpress，点「更多 → 接收文件…」，获取 6 位配对码、本机地址和端口。
2. 发送方点「更多 → 发送到接收端…」，填写接收方地址、端口和配对码。
3. 选择要发送的内容并开始发送。

接收端是可信局域网内的明文 HTTP 通道，配对码相当于临时口令；不要在公共 Wi-Fi 或不可信网络中开启，传完关闭窗口。

## 从源码构建

仓库包含 Windows 下使用 .NET Framework 自带 C# 编译器的构建脚本：

```powershell
./build.ps1
```

构建产物会输出到 `build/`，其中包含 `LanExpress.exe` 和运行 SFTP 所需的 `Renci.SshNet.dll`。

## 反馈与问题

使用中遇到问题，可先查看软件内日志卡片和 `%APPDATA%\LanTransfer\trace.log`，再通过「更多 → 导出诊断包」生成脱敏压缩包，连同问题描述发送到：

**chuantude@foxmail.com**

请尽量说明：两台机器的系统、目标设备地址、卡在哪一步、是否开启防火墙、使用的是哪种传输方式。

## 许可

源码与发布程序当前均为保留所有权利（All rights reserved）。未经书面许可，不得复制、修改、再分发或用于商业转售。

## 第三方组件

本程序附带 [SSH.NET / Renci.SshNet](https://github.com/sshnet/SSH.NET)，用于 SFTP 功能，按 MIT License 发布。

---

## English

**LanExpress** sends files directly between computers on the same local network. It does not require an account, cloud drive, chat app, or preconfigured file share.

- **Releases:** https://github.com/luwei571/LanExpress/releases/latest
- **Requirements:** Windows 7 SP1 or later, .NET Framework 4.0+
- **Protocols:** SMB, FTP/FTPS, SFTP, WebDAV, plus a paired-code receiver channel
- **Features:** folder transfer, resume, pause, speed limit, zip/tar packaging, transfer logs, saved devices and SFTP fingerprint trust

Report bugs or feedback to **chuantude@foxmail.com**.
