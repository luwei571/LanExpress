# LanExpress 局域网快传

[English](#english) · 中文

![界面预览](docs/ui-preview.png)

## 一句话说明

同一个局域网里，把文件从这台电脑直接送到那台电脑。不登录账号、不经过云盘、不先配置一套共享服务；左侧选文件，右侧选设备，点「开始传输」。

当前版本：**v2.1.0**（2026-12-16 发布）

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
- **双语界面**：支持中文/英文，默认按系统语言识别，可在「更多 → 语言」中切换。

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

**LanExpress** is a portable Windows utility that sends files and folders directly between computers on the same local network. It does not rely on an online account, cloud drive, chat app, or preconfigured file share; files move from the source machine to the target machine without leaving the LAN.

### Overview

LanExpress combines several common transfer routes in one interface: SMB (Windows sharing), FTP/FTPS, SFTP, and WebDAV. It probes available endpoints, checks permissions with a small test write, benchmarks the working routes, and chooses the fastest available path. A second receiver channel lets another PC accept files through a 6-digit pairing code without opening a traditional share.

### Requirements and download

- **Latest release:** https://github.com/luwei571/LanExpress/releases/latest
- **Supported systems:** Windows 7 SP1, 8, 10, and 11
- **Runtime:** .NET Framework 4.0 or later
- **Portable package:** unzip the archive and double-click `LanExpress.exe`. The app does not write to the registry, install a service, or add a startup item; configuration and logs are stored under `%APPDATA%\LanTransfer`.

### Features

- **Multi-route transfer:** SMB, FTP/FTPS, SFTP, and WebDAV with automatic route selection and mid-transfer failover.
- **Pairing-code receiver:** another PC can run LanExpress and accept files with a 6-digit code; no SMB share or admin rights are required on the receiver.
- **Folder transfer:** recursive folder transfer preserves subdirectory structure and empty folders.
- **Resume support:** per-file transfers record bytes already written and continue from the breakpoint after a disconnect or restart.
- **Pause, resume, and throttle:** pause and resume individual transfers, stop the job, and set a KB/s speed limit.
- **Archive packaging:** pack many small files into a zip or tar archive before sending; empty folders are preserved.
- **Logs and diagnostics:** connection history, protocol switches, and failure reasons are written to the trace log; a redacted diagnostic bundle can be exported for support.
- **Saved devices and trust:** frequently used devices, endpoints, and recent state are remembered; the SFTP fingerprint is trusted after the first connection and rejected if it changes.
- **Bilingual UI:** English and Chinese are built in; the language follows the system by default and can be switched from More → Language.
- **Drag and drop:** drop files or folders into the window, minimize to the tray, and review recent transfer history.

### Quick start

#### Share / NAS route

1. On the right, click **Scan LAN**, or choose **+ Add device** and enter the name, IP, share name, and credentials manually.
2. Select the device and click **Connect**, then browse to the target folder.
3. Select files or folders on the left; enter an optional target subfolder if needed.
4. Click **Start transfer**.

#### Receiver route

1. On the receiving PC, open LanExpress and choose **More → Receive files…** to get the 6-digit code, local address, and port.
2. On the sending PC, choose **More → Send to receiver…**, then enter the receiver's address, port, and code.
3. Select the content to send and start the transfer.

The receiver uses plain HTTP over a trusted LAN; treat the pairing code as a temporary password. Do not enable it on public Wi-Fi or an untrusted network, and close the receiver window after the transfer finishes.

#### Packing many small files

When a job contains hundreds of small files, choose zip or tar in the pre-transfer prompt and send one archive. Zip is the easiest option on Windows 7; tar has no size limit and can preserve long paths and empty folders.

### Build from source

The repository includes a Windows build script that uses the C# compiler included with the .NET Framework:

```powershell
./build.ps1
```

The build output goes to `build/`, including `LanExpress.exe` and `Renci.SshNet.dll`, the SSH.NET assembly required for SFTP.

### Feedback and issues

If something goes wrong, check the in-app log card and `%APPDATA%\LanTransfer\trace.log`, then choose **More → Export diagnostics** to create a redacted archive. Include the issue description and send it to:

**chuantude@foxmail.com**

Please describe both operating systems, the target device address, the step where the job stopped, whether a firewall is involved, and which transfer route you used.

### License and third-party components

The source code and released binaries are currently all rights reserved. Copying, modification, redistribution, or commercial resale is not permitted without written permission from the copyright holder.

The application bundles [SSH.NET / Renci.SshNet](https://github.com/sshnet/SSH.NET) for SFTP connections; it is released under the MIT License.
