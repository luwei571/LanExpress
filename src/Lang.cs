using System;
using System.Collections.Generic;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;

namespace LanTransfer
{
    /// <summary>
    /// Bilingual UI string layer. Chinese remains the fallback; English translations are
    /// looked up by the original Chinese source string. Placeholders use {0}, {1}, ...
    /// </summary>
    public static class Lang
    {
        public const string Zh = "zh";
        public const string En = "en";

        private static readonly Dictionary<string, string> English = new Dictionary<string, string>(StringComparer.Ordinal);

        static Lang()
        {
            Current = Detect();
            LoadEnglish();
        }

        public static string Current { get; private set; }

        public static bool IsEnglish { get { return Current == En; } }

        public static void Init(string code)
        {
            Current = Normalize(code) ?? Detect();
            ApplyCulture();
        }

        public static void SetCurrent(string code)
        {
            Current = Normalize(code) ?? Detect();
            ApplyCulture();
        }

        private static void ApplyCulture()
        {
            try
            {
                var culture = Current == En ? new System.Globalization.CultureInfo("en-US") : new System.Globalization.CultureInfo("zh-CN");
                Thread.CurrentThread.CurrentUICulture = culture;
                Thread.CurrentThread.CurrentCulture = culture;
            }
            catch { }
        }

        public static string LanguageName(string code)
        {
            return code == Zh ? "中文" : "English";
        }

        public static string T(string zh, params object[] args)
        {
            if (zh == null) return "";
            string source = zh;
            if (Current == En)
            {
                string en;
                if (English.TryGetValue(zh, out en) && !string.IsNullOrEmpty(en)) source = en;
            }
            try
            {
                return args == null || args.Length == 0 ? source : string.Format(source, args);
            }
            catch
            {
                return source;
            }
        }

        private static string Normalize(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            code = code.Trim().ToLowerInvariant();
            if (code == "zh" || code == "zh-cn" || code == "zh-tw" || code == "zh-hk") return Zh;
            if (code == "en" || code == "en-us" || code == "en-gb") return En;
            return null;
        }

        private static string Detect()
        {
            try
            {
                string culture = Thread.CurrentThread.CurrentCulture.Name ?? "";
                if (culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return Zh;
            }
            catch { }
            return En;
        }

        private static void Add(string zh, string en)
        {
            English[zh] = en;
        }

        private static void LoadEnglish()
        {
            Add("局域网快传", "LanExpress");
            Add("局域网快传  v2.0.3 — 同一局域网内直接传文件", "LanExpress v2.0.3 — Direct file transfer over the local network");
            Add("同一局域网里，把文件从这台电脑直接传到那台电脑    ·    SMB / FTP / WebDAV / SFTP，或接收端配对码直连",
                "Send files and folders directly between PCs on the same LAN    ·    SMB / FTP / WebDAV / SFTP, or a pairing-code receiver");

            Add("使用说明", "Help");
            Add("更多", "More");
            Add("本地文件", "Local files");
            Add("浏览…", "Browse…");
            Add("未选择", "Nothing selected");
            Add("双击进入文件夹", "Double-click to open a folder");
            Add("目标设备", "Target device");
            Add("＋ 添加设备", "+ Add device");
            Add("目标目录", "Target folder");
            Add("刷新", "Refresh");
            Add("新建文件夹", "New folder");
            Add("上级目录", "Parent folder");
            Add("未连接", "Not connected");
            Add("取消扫描", "Cancel scan");
            Add("开始传输", "Start transfer");
            Add("高级", "Advanced");
            Add("暂停", "Pause");
            Add("停止", "Stop");
            Add("速度 --", "Speed --");
            Add("剩余 --", "ETA --");
            Add("文件 0 / 0", "Files 0 / 0");
            Add("就绪", "Ready");
            Add("日志", "Log");
            Add("每次连接、协议切换、失败原因都会记在这里", "Every connection, protocol switch, and failure reason is recorded here.");
            Add("清屏", "Clear");
            Add("仅打包", "Pack only");
            Add("打开目标", "Open target");
            Add("打包缓存", "Package cache");

            Add("线程数", "Threads");
            Add("并行流", "Streams");
            Add("目标子目录", "Target subfolder");
            Add("打包格式", "Archive format");
            Add("zip（Win7 可直接解压）", "zip (Win7 extractable)");
            Add("tar（无压缩更快）", "tar (faster)");
            Add("两个都不勾 = 按原样传文件；勾选后整批打成一个包再传。", "Leave both unchecked to send files as-is. Check one to pack the whole batch first.");
            Add("同名文件", "Duplicate files");
            Add("覆盖", "Overwrite");
            Add("跳过", "Skip");
            Add("自动重命名", "Rename automatically");
            Add("每次询问", "Ask every time");
            Add("限速", "Speed limit");
            Add("目录也逐文件传（所有协议可用，能暂停/续传，但小文件会慢一些）",
                "Transfer folders file by file (pause/resume; slower for many small files)");
            Add("冲突策略和限速对逐文件传输生效（KB/s，0 = 不限速）；\nSMB 目录不勾逐文件时仍走 robocopy。",
                "Conflict policy and speed limit apply to file-by-file transfer (KB/s; 0 = unlimited).\nFor SMB folders, robocopy is used when file-by-file transfer is disabled.");
            Add("这些设置会记住，下次不用再调。", "These settings are remembered for next time.");
            Add("传输设置", "Transfer settings");
            Add("保存", "Save");
            Add("取消", "Cancel");

            Add("名称", "Name");
            Add("IP 地址", "IP address");
            Add("共享名", "Share name");
            Add("用户名", "Username");
            Add("密码", "Password");
            Add("密码用 Windows DPAPI 加密保存", "Encrypted with Windows DPAPI.");
            Add("重置 SFTP 指纹", "Reset SFTP fingerprint");
            Add("已标记重置", "Marked for reset");
            Add("保存并连接", "Save and connect");
            Add("设备凭据", "Device credentials");
            Add("已连接", "Connected");
            Add("已断开", "Disconnected");
            Add("需要凭据", "Credentials required");
            Add("请手动输入账号密码后重试", "Please enter the username and password manually, then retry.");
            Add("连接", "Connect");
            Add("目标已有同名文件", "A file with the same name already exists");
            Add("覆盖", "Overwrite");
            Add("重命名", "Rename");
            Add("本次传输剩余文件都这样处理", "Apply this to the remaining files in this transfer");

            Add("传输中…", "Transferring…");
            Add("正在停止…", "Stopping…");
            Add("正在停止打包…", "Stopping packaging…");
            Add("速度：", "Speed: ");
            Add("剩余：", "ETA: ");
            Add("平均：", "Average: ");
            Add("接收文件", "Receive files");
            Add("接收文件…", "Receive files…");
            Add("在另一台电脑打开“局域网快传 → 发送到接收端”，输入下面的配对码。",
                "On the other PC, open LanExpress → Send to receiver and enter the pairing code below.");
            Add("保存到", "Save to");
            Add("更改", "Change");
            Add("打开文件夹", "Open folder");
            Add("停止并关闭", "Stop and close");
            Add("本机地址（同一局域网可访问）：", "Local address (reachable on the same LAN): ");
            Add("发送到接收端", "Send to receiver");
            Add("发送到接收端…", "Send to receiver…");
            Add("接收端 IP", "Receiver IP");
            Add("端口", "Port");
            Add("配对码", "Pairing code");
            Add("开始发送", "Send now");
            Add("请填写接收端 IP、端口和配对码。", "Please enter the receiver IP, port, and pairing code.");

            Add("添加设备", "Add device");
            Add("编辑凭据…", "Edit credentials…");
            Add("协议端点设置 - ", "Protocol endpoints - ");
            Add("根路径", "Root path");
            Add("说明：端口 443 视为 HTTPS。WebDAV 不支持断点续传，也不参与分块并行。",
                "Port 443 is treated as HTTPS. WebDAV does not support resume or chunked parallel transfer.");
            Add("同一账号密码，勾选后参与“测速选优”；SMB 始终启用。",
                "Uses the same username and password. Enable to include in speed benchmarking; SMB is always enabled.");
            Add("协议设置…", "Protocol settings…");
            Add("导出诊断包", "Export diagnostics");
            Add("扫描局域网", "Scan LAN");
            Add("语言", "Language");
            Add("语言：", "Language: ");
            Add("扫描中…", "Scanning…");
            Add("正在扫描，请稍候…", "Scanning, please wait…");
            Add("扫描已取消", "Scan canceled");
            Add("上级目录", "Parent folder");
            Add("回到上一级目录", "Back to parent folder");
            Add("只读", "Read-only");
            Add("未知", "Unknown");
            Add("离线", "Offline");
            Add("在线", "Online");

            Add("未测速", "Not benchmarked");
            Add("全部失败，建议重测", "All failed; benchmark again");
            Add("环境已变，建议重测", "Network changed; benchmark again");
            Add("测速选优", "Benchmark & choose");
            Add("发现 {0} 台设备（含 UDP 快传发现）", "Found {0} devices (including UDP discovery)");
            Add("扫描完成，发现 {0} 台设备", "Scan complete: {0} devices found");

            Add("确认删除", "Confirm deletion");
            Add("确定", "OK");
            Add("打开目录", "Open folder");
            Add("打开文件夹…", "Open folder…");
            Add("手动清理打包临时文件：成功 {0} 个，失败 {1} 个，合计 {2}",
                "Manual package-cache cleanup: {0} succeeded, {1} failed, total {2}");
            Add("打包缓存 {0} 个 · {1}", "Package cache: {0} items · {1}");
            Add("打包缓存：空", "Package cache is empty");
            Add("打包缓存…", "Package cache…");
            Add("打包临时文件", "Package temporary files");
            Add("已删除 {0} 个（{1}），{2} 个正被占用或无法删除，可稍后再试。",
                "Deleted {0} ({1}); {2} are locked or could not be deleted and can be retried later.");
            Add("已删除 {0} 个文件，释放 {1}。", "Deleted {0} files and freed {1}.");

            Add("不能使用绝对路径或盘符路径", "Absolute paths or drive letters cannot be used here.");
            Add("路径中不能包含 . 或 ..", "The path must not contain \".\" or \"..\".");
            Add("路径中包含非法字符：", "The path contains invalid characters: ");
            Add("名称不能为空", "Name cannot be empty.");
            Add("名称只能是单个文件夹名，不能包含路径分隔符、盘符或 ..",
                "The name must be a single folder name; it cannot contain separators, drive letters, or \"..\".");
            Add("检测到已有其它凭据连接（1219），清理旧连接后重试",
                "Another credential connection already exists (1219). Clear old connections and retry.");
            Add("目标路径为空", "The target path is empty.");
            Add("当前 Windows 登录身份", "Current Windows identity");
            Add("Guest 空密码", "Guest blank password");
            Add("找不到网络", "Network not found");
            Add("能连上，但没有写入权限：", "Connected, but no write permission: ");
            Add("\n请在目标机开启写权限（关闭“仅来宾”访问、共享权限给到更改/完全控制）。",
                "\nEnable write permission on the target machine (disable Guest-only access and grant Change/Full Control share permission).");
            Add("已自动尝试：已保存凭据、当前 Windows 登录身份、Guest 空密码，均未成功。请手动输入账号密码。",
                "Saved credentials, current Windows identity, and Guest blank password were tried automatically without success. Please enter credentials manually.");
            Add("连接失败：", "Connection failed: ");
            Add("多重连接", "Multiple connections");
            Add("已有其它账号连着这台机器，已自动清理重试；若仍失败，请断开旧连接或重启后再试。",
                "Another account was already connected to this machine. Old connections were cleared and retried. If it still fails, disconnect old sessions or restart and retry.");
            Add("登录失败", "Logon failed");
            Add("用户名或密码不正确，请重新输入。", "Username or password is incorrect. Please re-enter them.");
            Add("账号被限制，无法登录，请检查对方账号权限。", "The account is restricted and cannot log on. Check the target account permissions.");
            Add("找不到网络路径", "The network path was not found.");
            Add("对方端口拒绝连接：对应服务没开，或端口被防火墙拦截。",
                "The remote port refused the connection: the service may be stopped or the port may be blocked by firewall.");
            Add("远端路径不存在。", "The remote path does not exist.");
            Add("访问被拒绝：当前账号在目标机上没有写入权限（可能是只读共享、仅来宾模式或账号受限）。",
                "Access denied: the current account has no write permission on the target (read-only share, Guest-only mode, or restricted account).");
            Add("找不到网络名", "The network name was not found.");
            Add("对方共享名不存在：该共享可能已被关闭，或共享名填写有误。",
                "The remote share name does not exist: the share may have been closed or the share name may be wrong.");
            Add("Web/路由器", "Web / router");
            Add("复制失败：", "Copy failed: ");
            Add("（目录）", "(folder)");
            Add("robocopy 退出码 ", "robocopy exit code ");
            Add("，存在失败项", " with failures");
            Add("断点续传：从 {0} / {1} 继续", "Resume: continue from {0} / {1} bytes");
            Add("源文件读取不完整：{0} / {1} 字节", "Source file read incomplete: {0} / {1} bytes");
            Add("复制出错：", "Copy error: ");
            Add("所在目录 + 文件名", "Folder + file name");
            Add("大小", "Size");
            Add("卡片", "Card");
            Add("设计宽度（Tag）", "Design width (tag)");
            Add("确定/取消", "OK / Cancel");
            Add("配置保存失败：", "Failed to save configuration: ");
            Add("测试设备", "Test device");
            Add("协议设置、导出诊断包、打包缓存…", "Protocol settings, export diagnostics, package cache…");
            Add("最近传输…", "Recent transfers…");
            Add("显示主界面", "Show main window");
            Add("仍在后台运行，双击托盘图标可打开。", "Still running in the background. Double-click the tray icon to open it.");
            Add("标题 + 副标题", "Title + subtitle");
            Add("上一级", "Up");
            Add("重新读取当前文件夹", "Reload current folder");
            Add("全选、取消勾选、打开文件夹…", "Select all, clear selection, open folder…");
            Add("全选", "Select all");
            Add("取消勾选", "Clear selection");
            Add("修改时间", "Modified");
            Add("手动填 IP、共享名和账号密码", "Enter IP, share name, and credentials manually");
            Add("扫描局域网、连接 / 断开、编辑凭据、测速选优…", "Scan LAN, connect / disconnect, edit credentials, benchmark…");
            Add("连接 / 打开远端", "Connect / open remote");
            Add("断开", "Disconnect");
            Add("设备名", "Device");
            Add("共享", "Share");
            Add("协议", "Protocol");
            Add("实测/选用", "Benchmark / selected");
            Add("状态", "Status");
            Add("重新读取目标目录", "Reload target folder");
            Add("正在停止扫描…", "Stopping scan…");
            Add("仅打包（不发）", "Pack only (do not send)");
            Add("打开目标目录", "Open target folder");
            Add("只清空这里的显示，不删日志文件", "Clear the display only; the log file is not deleted.");
            Add("要打包", "Pack");
            Add("一次只能拖入同一个文件夹里的内容。\n可以分几次拖，或用“浏览”切换目录。",
                "You can drag items from only one folder at a time.\nDrag in batches, or use Browse to switch folders.");
            Add("拖入多个位置", "Multiple dropped locations");
            Add("目录不存在：\n", "Folder does not exist:\n");
            Add("无法读取：\n", "Cannot read:\n");
            Add("已选 {0} 项", "{0} item(s) selected");
            Add("已选 {0} 项，约 {1}（仅统计前 200 项）", "{0} item(s) selected, about {1} (first 200 items counted)");
            Add("已选 {0} 项，已统计 {1}（目录较大没数完，实际更大）",
                "{0} item(s) selected, {1} counted (large folder; actual size may be larger)");
            Add("已选 {0} 项，约 {1}", "{0} item(s) selected, about {1}");
            Add("还没有设备，点右上角＋添加", "No devices yet. Click + Add in the top right.");
            Add(" 台已保存", " device(s) saved");
            Add("已连接 ", "Connected ");
            Add("未连接 ", "Not connected ");
            Add("LanExpress 接收端", "LanExpress receiver");
            Add("已安装 LanExpress", "LanExpress installed");
            Add("接收端口 ", "Receiver port ");
            Add("扫描中 {0}/{1}", "Scanning {0}/{1}");
            Add("扫描失败：", "Scan failed: ");
            Add("请先在设备列表中选择一台设备", "Please select a device from the list first.");
            Add("该设备没有可用端点，请先在“协议设置”里填写共享名或勾选协议",
                "This device has no available endpoint. Enter the share name or enable protocols in Protocol settings.");
            Add("将对 ", "Will run write benchmarks against ");
            Add(" 的 ", " using ");
            Add(" 个协议各做一次写入测速（每个约 8MB + 40 个小文件）。\n继续？",
                " protocol(s); each test writes about 8 MB plus 40 small files.\nContinue?");
            Add("=== 开始链路体检：", "=== Starting link benchmark: ");
            Add("测速结果：", "Benchmark result: ");
            Add("推荐：", "Recommended: ");
            Add("=== 体检结束 ===", "=== Benchmark finished ===");
            Add("链路体检", "Link benchmark");
            Add("IP 不能为空", "IP address cannot be empty.");
            Add("提示", "Notice");
            Add("连接未成功：\n", "Connection was not established:\n");
            Add("[挂载] ", "[Mount] ");
            Add(" 成功", " succeeded");
            Add(" 失败：", " failed: ");
            Add("只能读取，无法传输", "Read-only; transfer unavailable");
            Add("[提示] 该共享为只读：", "[Notice] This share is read-only: ");
            Add("连接失败：\n", "Connection failed:\n");
            Add("[测速] 后台自动体检链路…", "[Benchmark] Running automatic link check in the background…");
            Add("目录不存在或未连接：\n", "Folder does not exist or is not connected:\n");
            Add("无法打开", "Cannot open");
            Add("读取失败：\n", "Read failed:\n");
            Add("请先进入一个远端目录", "Open a remote folder first.");
            Add("文件夹名称：", "Folder name: ");
            Add("创建失败：\n", "Creation failed:\n");
            Add("连接 ", "Connection ");
            Add(" 需要账号密码（已自动尝试过默认方式）", " requires credentials (default methods were tried automatically).");
            Add("缺少目标", "Missing target");
            Add("目标子目录不合法：\n", "Target subfolder is invalid:\n");
            Add("无法创建目标子目录：\n", "Cannot create target subfolder:\n");
            Add("目标端已存在：\n", "Already exists on target:\n");
            Add("\n大小 ", "\nSize ");
            Add("。要怎么处理？", ". How should this be handled?");
            Add("目标路径没有匹配到已保存的设备，或该设备没有启用任何传输协议。\n请先添加/选择设备，并确认目标目录属于它。",
                "The target path does not match a saved device, or that device has no transfer protocol enabled.\nAdd or select a device first, then confirm the target folder belongs to it.");
            Add("检测到 {0} 个小文件（平均 {1}），逐个传输会产生大量往返，通常明显更慢。\n建议先打包成一个压缩包再传输。\n\n当前打包格式：{2}\n\n是＝打包后传输；否＝仍逐个传输。",
                "Detected {0} small files (avg {1}). File-by-file transfer causes many round trips and is usually much slower.\nPacking into one archive is recommended.\n\nCurrent archive format: {2}\n\nYes = pack before transfer; No = send files individually.");
            Add("未选择（选\"是\"后会请你先选）", "Not selected (choose Yes to select files first)");
            Add("传输建议", "Transfer suggestion");
            Add("协议不可用", "Protocol unavailable");
            Add("共享未连接，传输已取消", "Share disconnected; transfer canceled.");
            Add("目标共享为只读，或当前账号没有写入权限：\n", "Target share is read-only or the current account lacks write permission:\n");
            Add("无写入权限", "No write permission");
            Add("），回退 SMB", "); falling back to SMB");
            Add("[协议] ", "[Protocol] ");
            Add(" 不可用（", " unavailable (");
            Add("当前设备没有可用的 SMB 通道，无法完成这次目录传输。\n请先连接共享，或在设备设置里启用 SMB。",
                "The current device has no available SMB channel for this folder transfer.\nConnect a share or enable SMB in device settings first.");
            Add("[目标] ", "[Target] ");
            Add("展开目录失败：\n", "Failed to expand folder:\n");
            Add("目录传输", "Folder transfer");
            Add("目标目录已创建，但选中的目录里没有文件需要传输。",
                "The target folder was created, but the selected folder contains no files to transfer.");
            Add("[协议] 本次使用 ", "[Protocol] Using ");
            Add("，并行流 ", ", streams ");
            Add("[协议] 失败自动换协议已启用，候选：", "[Protocol] Automatic failover enabled. Candidates: ");
            Add(" 个（按实测速度降序）", " (sorted by benchmark speed)");
            Add("传输中…（", "Transferring… (");
            Add("=== 开始传输 {0} 个任务，共 {1}，线程 {2} ===", "=== Starting {0} task(s), {1} total, {2} thread(s) ===");
            Add("用户请求停止打包。已生成的临时文件会在取消后清理。", "Packaging stopped by user. Generated temporary files will be cleaned up.");
            Add("用户请求停止。已完成的文件保留，再点“开始传输”会自动续传。",
                "Stop requested. Completed files are kept; click Start transfer again to resume.");
            Add("已暂停（点“继续”恢复）", "Paused (click Continue to resume)");
            Add("用户暂停传输。", "Transfer paused by user.");
            Add("用户继续传输。", "Transfer resumed by user.");
            Add("文件：{0} / {1}", "Files: {0} / {1}");
            Add("传输中… ", "Transferring… ");
            Add("已停止（可再次开始续传）", "Stopped (resume available)");
            Add("完成（有失败项）", "Finished (with failures)");
            Add("=== 结束：{0}，用时 {1}，平均 {2}/s ===", "=== Finished: {0}, elapsed {1}, average {2}/s ===");
            Add("已停止。\n已完成的文件会保留，再次点击“开始传输”继续。",
                "Stopped.\nCompleted files are kept. Click Start transfer again to continue.");
            Add("传输完成\n用时 {0}，平均 {1}/s", "Transfer complete\nElapsed {0}, average {1}/s");
            Add("传输结束，有 ", "Transfer finished with ");
            Add(" 个失败项。\n是否导出一份失败清单？", " failure item(s).\nExport a failure list?");
            Add("导出失败清单", "Export failure list");
            Add("文本文件|*.txt", "Text files|*.txt");
            Add("LanExpress-失败清单-", "LanExpress-failures-");
            Add("局域网快传 · 失败清单", "LanExpress · Failure list");
            Add("时间：", "Time: ");
            Add("目标：", "Target: ");
            Add("失败项：", "Failure items: ");
            Add("已导出：\n", "Exported:\n");
            Add("失败清单", "Failure list");
            Add("导出失败：", "Export failed: ");
            Add("LanExpress 接收", "LanExpress receive");
            Add("没有检测到局域网 IPv4 地址", "No local IPv4 address was detected.");
            Add("等待发送… 端口 ", "Waiting for sender… port ");
            Add("，配对码 ", ", pairing code ");
            Add("提示：Windows 防火墙弹窗时请点“允许访问”。", "Notice: when the Windows firewall prompt appears, click Allow access.");
            Add("选择接收文件保存到哪个文件夹", "Choose the folder for received files");
            Add("保存目录改为：", "Save folder changed to: ");
            Add("目录不可用：", "Folder unavailable: ");
            Add("先在左边选中要发送的文件或文件夹。", "Select the files or folders to send on the left first.");
            Add("共 ", "Total ");
            Add(" 个文件、", " file(s), ");
            Add(" 个目录，", " folder(s), ");
            Add("正在连接 ", "Connecting to ");
            Add("连接成功，开始发送。", "Connected. Sending now.");
            Add("建目录失败：", "Failed to create folder: ");
            Add("%（已停止）", "% (stopped)");
            Add("%（有失败）", "% (failures)");
            Add("，已停止", ", stopped");
            Add("结束：成功 ", "Finished: succeeded ");
            Add("，失败 ", ", failed ");
            Add("发送完成，共 ", "Send complete: ");
            Add(" 个文件。", " file(s).");
            Add("发送结束：成功 ", "Send finished: succeeded ");
            Add(" 个，失败 ", ", failed ");
            Add(" 个。\n失败项已保留在列表中，可修正后重试。", " item(s).\nFailed items remain in the list; fix them and retry.");
            Add("仍在发送，确定停止并关闭？", "Still sending. Stop and close anyway?");
            Add("读取目录失败：", "Failed to read folder: ");
            Add("最近传输", "Recent transfers");
            Add("时间", "Time");
            Add("结果", "Result");
            Add("文件", "File");
            Add("目标", "Target");
            Add("载入这次选择", "Load this selection");
            Add("先选一条记录", "Select a record first.");
            Add("这条记录里的文件已经不在了。", "The files in this record are no longer available.");
            Add("已载入上次选择，点“开始传输”即可重传", "Previous selection loaded. Click Start transfer to send again.");
            Add("请先在左侧选择要打包的文件或文件夹", "Select the files or folders to pack on the left first.");
            Add("请先选择打包格式：勾选「打包为 zip」或「打包为 tar」。\n\n两项都不勾＝不打包。",
                "Choose an archive format first: select Pack as zip or Pack as tar.\n\nLeave both unchecked to skip packing.");
            Add("还没选打包格式", "No archive format selected.");
            Add("共享未连接，已取消", "Share disconnected; canceled.");
            Add("打包中…", "Packing…");
            Add("=== 开始打包 {0} 项 -> {1} ===", "=== Packing {0} item(s) -> {1} ===");
            Add("[打包] 完成：", "[Pack] Done: ");
            Add("打包完成（未发送）", "Pack complete (not sent)");
            Add("压缩包已生成，但当前设备没有可用的传输协议，未发送到目标。\n\n",
                "The archive was generated, but the current device has no available transfer protocol, so it was not sent.\n\n");
            Add("打包完成", "Pack complete");
            Add("已生成：\n", "Generated:\n");
            Add("\n\n大小 ", "\n\nSize ");
            Add("已取消打包", "Packing canceled");
            Add("打包失败", "Pack failed");
            Add("打包已取消。", "Packing canceled.");
            Add("打包失败：", "Pack failed: ");
            Add("打包失败：\n", "Pack failed:\n");
            Add("局域网快传诊断_", "LanExpress-diagnostics-");
            Add("诊断包已生成：\n", "Diagnostic bundle generated:\n");
            Add("诊断导出", "Diagnostics export");
            Add("导出失败：", "Export failed: ");
            Add("生成时间", "Generated");
            Add("全部删除", "Delete all");
            Add("位置：{0}\r\n共 {1} 个文件，合计 {2}。打包/自检产生的中间文件，传完即可删除；不影响已传出的文件。{3}",
                "Location: {0}\r\n{1} file(s), {2} total. These are intermediate files from packing/checks; delete them after transfer. They do not affect files already sent. {3}");
            Add("（另有 ", " (plus ");
            Add(" 个子目录未计入）", " subfolder(s) not counted)");
            Add("打开目录失败：", "Failed to open folder: ");
            Add("将删除 tmp 目录下全部 {0} 个文件，合计 {1}。\r\n删除后不可恢复，需要时重新打包即可。\r\n\r\n确定删除？",
                "Delete all {0} file(s), totaling {1}, in the tmp folder?\r\nThis cannot be undone; repackage later if needed.\r\n\r\nDelete?");
            Add("清理结果", "Cleanup result");
            Add("导出时间：", "Exported: ");
            Add("本机 IP：", "Local IP: ");
            Add("  掩码：", " mask: ");
            Add("系统：", "System: ");
            Add("程序版本：v2.0.3", "App version: v2.0.3");
            Add("启动失败：\n", "Startup failed:\n");
            Add("错误", "Error");

            Add("局域网快传 —— 同一局域网里，把文件从这台电脑直接送到那台电脑。\n\n",
                "LanExpress sends files and folders directly between PCs on the same local network.\n\n");
            Add("两种传法", "Two ways to transfer");
            Add("· 共享 / NAS：对方开着 SMB、FTP、SFTP 或 WebDAV。扫描局域网 → 选设备 → 连接 → 选目标目录 → 开始传输。\n",
                "· Share / NAS: the other side exposes SMB, FTP, SFTP, or WebDAV. Scan LAN → select device → connect → choose target folder → Start transfer.\n");
            Add("· 接收端：对方也打开本软件，点「更多 → 接收文件…」，把 6 位配对码告诉你；你点「更多 → 发送到接收端…」，填地址、端口、配对码。\n\n",
                "· Receiver: the other person opens LanExpress, chooses More → Receive files…, and shares the 6-digit code. Choose More → Send to receiver…, then enter address, port, and code.\n\n");
            Add("传输控制", "Transfer controls");
            Add("· 暂停 / 继续：逐文件传输生效；robocopy 目录任务不支持。\n",
                "· Pause / resume: works for file-by-file transfer; robocopy folder jobs do not support it.\n");
            Add("· 目标目录：右侧「刷新」可手动重读；每次传输结束（完成/失败/停止）会自动刷新目标文件夹。\n",
                "· Target folder: use Refresh on the right to reload manually; the target folder refreshes automatically after every transfer finishes.\n");
            Add("· 限速：高级里填 KB/s，0 = 不限速；只对逐文件传输生效。\n",
                "· Speed limit: enter KB/s in Advanced; 0 = unlimited. Applies to file-by-file transfer only.\n");
            Add("· 同名策略：覆盖 / 跳过 / 自动重命名 / 每次询问；接收端遇到同名文件会自动另存为「名字 (1)」。\n",
                "· Duplicate policy: overwrite / skip / rename automatically / ask each time. The receiver saves duplicates as \"name (1)\".\n");
            Add("· 断点续传：逐文件传输中断后重传，从已传字节继续。\n",
                "· Resume: after an interruption, file-by-file transfer continues from the bytes already written.\n");
            Add("· 打包停止：打包时点停止会真正取消，并清掉未完成的临时压缩包。\n\n",
                "· Stop during packing: stopping cancels packing and removes the unfinished archive.\n\n");
            Add("安全与路径", "Security and paths");
            Add("· 接收端网页不显示配对码或保存路径；配对码只在本机接收窗口里看。\n",
                "· The receiver web page does not show the pairing code or save path; the code is visible only in the local receiver window.\n");
            Add("· 目标子目录/新建文件夹只能填相对名称，不能用盘符、绝对路径或「..」。\n",
                "· Target subfolder/new folder names must be relative; drive letters, absolute paths, and \"..\" are not allowed.\n");
            Add("· SFTP 首次连接会记住主机指纹；指纹变化会拒绝连接。确认服务器换密钥后，可在「编辑设备」里重置指纹。\n\n",
                "· SFTP remembers the host fingerprint on first connection; a changed fingerprint is rejected. If the server key changes, reset the fingerprint in Edit device.\n\n");
            Add("完整说明请查看程序同目录的「使用说明.txt」。",
                "See the full guide in the README file next to the program.");
            Add("【一句话】", "One-line summary");
            Add("局域网快传 · 使用说明", "LanExpress · Help");
            Add("v2.0.3 · 先看「两种传法」，再按场景查下面的步骤",
                "v2.0.3 · Read \"Two ways to transfer\" first, then follow the steps for your scenario");
            Add("用记事本打开", "Open in Notepad");
            Add("传输仍在进行，确定退出？\n（已完成的文件会保留，下次可续传）",
                "A transfer is still in progress. Exit anyway?\n(Completed files are kept and can be resumed later.)");
            Add("正在传输", "Transfer in progress");

            Add(" ｜小文件:", " ｜small files:");
            Add("（环境已变，建议重测）", " (network changed; benchmark again)");
            Add("共享 ", "Share ");
            Add(" 不可用，自动改用同名共享 ", " unavailable; falling back to same-name share ");
            Add(" 挂载失败，试一次同名共享 ", " mount failed; trying same-name share ");
            Add("（错误 ", "(error ");
            Add("[凭据] 用「", "[Credentials] Using \"");
            Add("」连接成功（可写）", "\" connected (writable)");
            Add("」能连上但只读：", "\" connected but read-only: ");
            Add("[凭据] 「", "[Credentials] \"");
            Add("」连接失败：", "\" connection failed: ");
            Add("> {0} 复制 {1}（{2}{3}）", "> {0} copy {1} ({2}{3})");
            Add("，分块 ", ", chunks ");
            Add("[换协议] {0} 未能完成，改用 {1} 继续（已写入部分按偏移续传）",
                "[Failover] {0} could not finish; continuing with {1} (resuming written bytes by offset)");
            Add("同名文件已是最新，跳过：", "Same file already up to date; skipping: ");
            Add("[换协议] 由 ", "[Failover] From ");
            Add(" 完成传输", " completed transfer");
            Add("[换协议] ", "[Failover] ");
            Add("[换协议] 所有候选协议均失败，该文件记为失败项。",
                "[Failover] All candidate protocols failed; this file is marked as failed.");
            Add("> 复制 {0}（{1}）", "> Copy {0} ({1})");
            Add("[协议] ", "[Protocol] ");
            Add(" 启用：", " enabled: ");
            Add("（点“测速选优”实测各协议速度）", "(use Benchmark & choose to measure protocol speeds)");
            Add("[挂载] ", "[Mount] ");
            Add("[提示] 该共享为只读：", "[Notice] This share is read-only: ");
            Add("[测速] 后台自动体检链路…", "[Benchmark] Running automatic link check in the background…");
            Add("[挂载] 自动连接失败：", "[Mount] Automatic connection failed: ");
            Add("[目标] ", "[Target] ");
            Add("[协议] 本次使用 ", "[Protocol] Using ");
            Add("[协议] 失败自动换协议已启用，候选：", "[Protocol] Automatic failover enabled. Candidates: ");
            Add("[打包] 完成：", "[Pack] Done: ");
            Add(" 掩码：", " mask: ");
            Add("两种传法\n", "Two ways to transfer\n");
            Add("传输控制\n", "Transfer controls\n");
            Add("安全与路径\n", "Security and paths\n");

            Add("无法创建接收目录：", "Cannot create receiver folder: ");
            Add("接收端已启动，端口 ", "Receiver started on port ");
            Add("50515-50540 端口都被占用，无法启动接收端。",
                "Ports 50515-50540 are all in use; the receiver could not start.");
            Add("接收端已停止。", "Receiver stopped.");
            Add("<!doctype html><meta charset=\"utf-8\"><title>局域网快传 - 接收端</title>",
                "<!doctype html><meta charset=\"utf-8\"><title>LanExpress - Receiver</title>");
            Add("<h2>局域网快传 · 接收端</h2>", "<h2>LanExpress · Receiver</h2>");
            Add("<p>接收端已启动。请在接收端的本机窗口中查看 6 位配对码，",
                "<p>Receiver is running. Check the 6-digit pairing code in the local receiver window, ");
            Add("再在另一台电脑的 LanExpress 里选择“发送到接收端”。</p>",
                "then choose Send to receiver in LanExpress on the other PC.</p>");
            Add("<p style=\"color:#777\">本页面不显示配对码，也不显示保存路径；传输只应在同一局域网内进行。</p></body>",
                "<p style=\"color:#777\">This page does not show the pairing code or save path. Transfer should stay on the same LAN.</p></body>");
            Add("接收端已停止", "Receiver stopped");
            Add("连接中断，已收 ", "Connection interrupted; received ");
            Add("同名文件已存在，接收为：", "A file with this name already exists; saving as: ");
            Add("接收失败：", "Receive failed: ");

            Add(" 不可用：", " unavailable: ");
            Add("{0}：大文件 {1:0.00} MB/s，小文件 {2:0.0} 个/s，往返 {3:0} ms",
                "{0}: large file {1:0.00} MB/s, small files {2:0.0}/s, round trip {3:0} ms");
            Add("SMB 连接失败：", "SMB connection failed: ");
            Add("FTP 连接失败：", "FTP connection failed: ");
            Add("WebDAV 连接失败：", "WebDAV connection failed: ");
            Add("WebDAV 不支持断点续传", "WebDAV does not support resume");
            Add("SFTP 首次连接，已保存主机指纹：", "SFTP host fingerprint saved on first connection: ");
            Add("SFTP 主机指纹不匹配，已拒绝连接（可能是服务器换密钥或中间人攻击）。",
                "SFTP host fingerprint mismatch; connection rejected. The server key may have changed or this may be a man-in-the-middle attack.");
            Add("    {0} 大文件：{1} MB 用时 {2:0.0}s → {3:0.00} MB/s",
                "    {0} large file: {1} MB in {2:0.0}s → {3:0.00} MB/s");
            Add("    {0} 小文件：{1} 个 × {2}KB 用时 {3:0.0}s → {4:0.0} 个/s",
                "    {0} small files: {1} × {2}KB in {3:0.0}s → {4:0.0}/s");
            Add("    {0} 元数据往返：{1:0} ms", "    {0} metadata round trip: {1:0} ms");
            Add("    {0} 测速失败：{1}", "    {0} benchmark failed: {1}");
            Add("  目标已存在，按设置跳过：", "  Target already exists; skipping per setting: ");
            Add("  目标已存在，改名为：", "  Target already exists; renaming to: ");
            Add("  断点续传：从 {0} / {1} 继续", "  Resume: continue from {0} / {1} bytes");
            Add("分块写入不完整：{0} / {1} 字节", "Chunk write incomplete: {0} / {1} bytes");
            Add("写入不完整：{0} / {1} 字节", "Write incomplete: {0} / {1} bytes");
            Add("  复制出错：", "  copy error: ");

            Add("目标设备不可用", "Target device unavailable");
            Add("目标目录不可用", "Target folder unavailable");
            Add("没有传输通道", "No transfer channel available");
            Add("没有可用的传输协议", "No supported transfer protocol available");
            Add("没有可用的传输协议，传输已取消。", "No supported transfer protocol available; transfer canceled.");
            Add("没有文件", "No files");
            Add("请先选择一台设备", "Please select a device first");
            Add("请先在左侧选择要传输的文件或文件夹", "Please select the files or folders to transfer on the left.");
            Add("请先在右侧连接设备并进入目标目录", "Please connect a device on the right and open the target folder.");
            Add("连接失败", "Connection failed");
            Add("认证失败：账号密码或访问权限不对。", "Authentication failed: username, password, or access permission is incorrect.");
            Add("拒绝访问", "Access denied");
            Add("拒绝连接", "Connection refused");
            Add("连接超时：对方没响应，可能是关机、防火墙拦截或链路太差。",
                "Connection timed out: the other side did not respond. It may be off, blocked by firewall, or the link is too poor.");
            Add("连接被中断：链路不稳定或对方主动断开，可重试。",
                "Connection interrupted: the link is unstable or was closed by the other side. You can retry.");
            Add("找不到对方机器：IP 不对、不在同一网段，或对方已关机、防火墙拦截。",
                "The other machine was not found: wrong IP, different subnet, off, or blocked by firewall.");

            Add("异常: ", "Exception: ");
            Add("失败：", "Failed: ");
            Add("成功", "Success");
            Add("失败", "Failed");
            Add("完成", "Complete");
            Add("有失败", "Some failed");
            Add("有失败项", "Failures present");
            Add("传输结束，但存在失败项，请查看日志。", "Transfer finished, but some items failed. Check the log.");
            Add("已停止", "Stopped");
            Add("已取消", "Canceled");
            Add("已保存", "Saved");
            Add("已保存凭据", "Credentials saved");
            Add("已发送：", "Sent: ");
            Add("已接收：", "Received: ");
            Add("重试", "Retry");
            Add("继续", "Continue");
            Add("退出", "Exit");
            Add("关闭", "Close");
            Add("未知错误", "Unknown error");
            Add("是", "Yes");
            Add("否", "No");

            // Diagnostics / self-test log fragments
            Add("设备：", "Device: ");
            Add("  端点：", " endpoint: ");
            Add("没有可用端点", "No available endpoint");
            Add("-- 测 ", "-- testing ");
            Add("大文件任务将选：", "Large-file task will use: ");
            Add("小文件任务将选：", "Small-file task will use: ");
            Add("找不到设备：", "Device not found: ");
            Add("一致", "match");
            Add("不一致", "mismatch");
            Add("无设备", "No device");
            Add("无设备，终止", "No device, aborting");
            Add("启动失败", "startup failed");
            Add("找不到设备：", "Device not found: ");

            Add("[1] 配置加载 OK，设备数 ", "[1] config loaded OK, device count ");
            Add("[2] 设备 ", "[2] device ");
            Add(" 用户 ", " user ");
            Add(" 密码长度 ", " password length ");
            Add("[3] 挂载 ", "[3] mount ");
            Add("[3b] 写入权限探测 OK（可写）", "[3b] write permission probe OK (writable)");
            Add("[3b] 写入权限探测失败：", "[3b] write permission probe failed: ");
            Add("[4] 本地测试集 ", "[4] local test set ");
            Add(" 字节 / ", " bytes / ");
            Add(" 文件", " files");
            Add("[5] 复制结果 ok={0} 字节={1} 文件={2} 用时={3:0.0}s", "[5] copy result ok={0} bytes={1} files={2} elapsed={3:0.0}s");
            Add("    进度采样: ", "    progress samples: ");
            Add("[6] 打包 zip OK", "[6] zip packaging OK");
            Add("[7] 打包 tar OK -> ", "[7] tar packaging OK -> ");
            Add(" 字节", " bytes");
            Add("[8] 清理完成", "[8] cleanup complete");
            Add("[9] 本机 ", "[9] local host ");
            Add(" 掩码 ", " mask ");
            Add(" 扫描地址数 ", " scan address count ");
            Add("[10] 445 在线设备数 ", "[10] online 445 hosts ");
            Add("    在线: ", "    online: ");

            Add("真实共享挂载失败，终止：", "Real share mount failed, aborting: ");
            Add("[0] 预置半截文件：", "[0] preloaded partial file: ");
            Add(" 字节 / 共 ", " bytes / total ");
            Add("[0] 预置失败：", "[0] preload failed: ");
            Add("[1] 首选协议=", "[1] preferred protocol=");
            Add("（端口 21 未开放，故意不可用），候选=2", " (port 21 closed; intentionally unavailable), candidates=2");
            Add("[2] 结果 ok={0} 字节={1} 文件={2}", "[2] result ok={0} bytes={1} files={2}");
            Add("[3] 目标端实际字节=", "[3] actual bytes on target=");
            Add("（源 ", " (source ");
            Add("[4] 内容校验=", "[4] content check=");
            Add("[5] 清理完成", "[5] cleanup complete");

            Add("[1] 目标 ", "[1] target ");
            Add("[2] 正确凭据 => ", "[2] correct credentials => ");
            Add("，共享 ", ", share ");
            Add("（只读）", " (read-only)");
            Add("（可写）", " (writable)");
            Add("[3] 错误密码 => ", "[3] wrong password => ");
            Add("，最后尝试：", ", last attempt: ");
            Add("    结论：", "    conclusion: ");
            Add("[4] 空凭据 => ", "[4] empty credentials => ");
            Add("[5] 已还原（可写=", "[5] restored (writable=");

            Add("[0] 源文件 40.00 MB；靶机限速 4 MB/s，计划写到 ", "[0] source file 40.00 MB; target capped at 4 MB/s; plan to write to ");
            Add(" 时杀进程", " when killing process");
            Add("[1] FTP 靶机", "[1] FTP target ");
            Add("[1] SFTP 靶机", "[1] SFTP target ");
            Add("    靶机输出：", "    target output: ");
            Add("> FTP 复制", "> FTP copy");
            Add("> SFTP 复制", "> SFTP copy");
            Add("由 SMB 完成", "completed via SMB");
            Add("该文件记为失败项", "this file was marked as failed");
            Add("[2] 开始传输（首选 FTP，兜底 SMB）", "[2] starting transfer (prefer FTP, fall back to SMB)");
            Add("[3] 结果 ok=", "[3] result ok=");
            Add(" 字节=", " bytes=");
            Add(" 文件=", " files=");
            Add(" 用时=", " elapsed=");
            Add("[4] 断点位置（杀进程瞬间目标文件已有字节）=", "[4] resume offset (bytes already on target at kill moment)=");
            Add("）；是否真的在传输中下手=", "); did the kill actually happen during transfer=");
            Add("[5] 目标端最终字节=", "[5] final bytes on target=");
            Add("[6] C 断点位置=", "[6] C resume offset=");
            Add("），是否在传输中下手=", "); did kill happen during transfer=");
            Add("    靶机最后输出：", "    target last output: ");
            Add("[7] 阶段 B：两条通道都不可达（模拟整机断网）", "[7] stage B: both channels unreachable (simulated offline host)");
            Add("[8] 结果 ok=", "[8] result ok=");
            Add("s（期望 ok=False 且不卡死）", "s (expected ok=False, no hang)");
            Add("[9] 清理完成", "[9] cleanup complete");
            Add("[7] 清理完成", "[7] cleanup complete");

            Add("[0a] 解释器=", "[0a] interpreter=");
            Add("；脚本=", "; script=");
            Add("[0b] 靶机启动失败：", "[0b] target failed to start: ");
            Add("[0c] 靶机已启动 PID=", "[0c] target started PID=");
            Add("[2] 连接测试：", "[2] connection test: ");
            Add("[2b] 错误主机指纹被拒绝=", "[2b] wrong host fingerprint rejected=");
            Add("（应为 True）", " (expected True)");
            Add("[3] A 正常传输 ok=", "[3] A normal transfer ok=");
            Add("s，内容=", "s, content=");
            Add("[4] B 续传 ok=", "[4] B resume ok=");
            Add("[5] C 中途断连 ok=", "[5] C mid-transfer disconnect ok=");
            Add("[6] 内容校验=", "[6] content check=");
            Add("，内容=", ", content=");
            Add("\r\n[看门狗] 150 秒未结束，强制退出\r\n", "\r\n[watchdog] did not finish in 150 seconds; forced exit\r\n");
            Add(" (应为 False)", " (expected False)");
            Add("[0] 源文件 ", "[0] source file ");
            Add("；SFTP 靶机限速 4 MB/s", "; SFTP target capped at 4 MB/s");
        }
    }

    public static class Msg
    {
        public static DialogResult Show(string text)
        {
            return Show(null, text, "", MessageBoxButtons.OK, MessageBoxIcon.None);
        }

        public static DialogResult Show(string text, string title)
        {
            return Show(null, text, title, MessageBoxButtons.OK, MessageBoxIcon.None);
        }

        public static DialogResult Show(string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return Show(null, text, title, buttons, icon);
        }

        public static DialogResult Show(IWin32Window owner, string text, string title)
        {
            return Show(owner, text, title, MessageBoxButtons.OK, MessageBoxIcon.None);
        }

        public static DialogResult Show(IWin32Window owner, string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            Form f = new Form();
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            f.BackColor = Color.White;
            f.Font = SystemFonts.DefaultFont;
            f.Text = string.IsNullOrEmpty(title) ? Lang.T("提示") : title;

            Label body = new Label();
            body.AutoSize = true;
            body.MaximumSize = new Size(440, 360);
            body.Text = text ?? "";
            body.Location = new Point(20, 20);
            f.Controls.Add(body);

            string ok = Lang.T("确定");
            string cancel = Lang.T("取消");
            string yes = Lang.T("是");
            string no = Lang.T("否");

            FlatButtonButton[] btns;
            if (buttons == MessageBoxButtons.YesNo)
            {
                btns = new[] { new FlatButtonButton(no, DialogResult.No), new FlatButtonButton(yes, DialogResult.Yes) };
            }
            else if (buttons == MessageBoxButtons.YesNoCancel)
            {
                btns = new[] { new FlatButtonButton(no, DialogResult.No), new FlatButtonButton(cancel, DialogResult.Cancel), new FlatButtonButton(yes, DialogResult.Yes) };
            }
            else if (buttons == MessageBoxButtons.OKCancel)
            {
                btns = new[] { new FlatButtonButton(cancel, DialogResult.Cancel), new FlatButtonButton(ok, DialogResult.OK) };
            }
            else
            {
                btns = new[] { new FlatButtonButton(ok, DialogResult.OK) };
            }

            int right = 460;
            foreach (FlatButtonButton b in btns)
            {
                b.Button.SetBounds(right - 96, body.Bottom + 18, 90, 32);
                b.Button.Click += delegate { f.DialogResult = b.Result; f.Close(); };
                f.Controls.Add(b.Button);
                right -= 100;
            }

            f.ClientSize = new Size(480, Math.Max(160, body.Bottom + 68));
            f.AcceptButton = btns[btns.Length - 1].Button;
            if (buttons == MessageBoxButtons.OKCancel || buttons == MessageBoxButtons.YesNoCancel)
                f.CancelButton = btns[0].Button;

            return f.ShowDialog(owner);
        }

        private sealed class FlatButtonButton
        {
            public Button Button;
            public DialogResult Result;
            public FlatButtonButton(string text, DialogResult result)
            {
                Result = result;
                Button = new Button();
                Button.Text = text;
                Button.DialogResult = result;
                Button.FlatStyle = FlatStyle.System;
                Button.MinimumSize = new Size(90, 32);
            }
        }
    }
}
