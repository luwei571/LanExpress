using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LanTransfer
{
    // 开发/验收用诊断入口。发布版不编译本文件，主程序只保留业务代码。
    static partial class Program
    {        // 命令行链路体检：LanTransfer.exe --benchtest [ip]
        static void BenchTest(string ip, string hostOverride)
        {
            StringBuilder sb = new StringBuilder();
            Cfg cfg = Cfg.Load();
            Device d = null;
            foreach (Device x in cfg.Devices)
            {
                if (ip == null || string.Equals(x.Ip, ip.Trim(), StringComparison.OrdinalIgnoreCase)) { d = x; break; }
            }
            if (d == null) { sb.AppendLine(Lang.T("找不到设备：") + ip); File.WriteAllText(Path.Combine(Cfg.Dir, "benchtest.log"), sb.ToString(), Encoding.UTF8); return; }

            string pwd = Crypto.Plain(d);
            List<ITransport> ts = new List<ITransport>();
            if (!string.IsNullOrEmpty(d.LastShare))
                ts.Add(new SmbTransport(d.Ip, d.LastShare, d.User, pwd, null));
            if (d.UseFtp) ts.Add(new FtpTransport(hostOverride ?? d.Ip, d.FtpPort, d.FtpRoot, d.User, pwd, d.FtpTls, null));
            if (d.UseSftp) ts.Add(new SftpTransport(d.Ip, d.SftpPort, d.SftpRoot, d.User, pwd, null));
            if (d.UseDav) ts.Add(new DavTransport(hostOverride ?? d.Ip, d.DavPort, d.DavPort == 443, d.DavRoot, d.User, pwd, null));

            sb.AppendLine(Lang.T("设备：") + d.Name + " " + d.Ip + Lang.T("  端点：") + d.ProtocolText());
            sb.AppendLine(Lang.T("时间：") + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if (ts.Count == 0) { sb.AppendLine(Lang.T("没有可用端点")); }

            List<BenchResult> list = new List<BenchResult>();
            foreach (ITransport t in ts)
            {
                sb.AppendLine(Lang.T("-- 测 ") + t.Name + " ...");
                BenchResult r = Bench.Run(t, 8, 40, 4, delegate(string s) { sb.AppendLine("   " + s); });
                list.Add(r);
                sb.AppendLine("   => " + r.Summary());
                try { t.Dispose(); } catch { }
            }
            if (list.Count > 0)
            {
                BenchStore.Save(d.Ip, list);
                sb.AppendLine(Lang.T("推荐：") + BenchStore.RecommendText(d));
                bool manySmall = false;
                sb.AppendLine(Lang.T("大文件任务将选：") + BenchStore.BestProtocol(d.Ip, ts, false));
                sb.AppendLine(Lang.T("小文件任务将选：") + BenchStore.BestProtocol(d.Ip, ts, true) + (manySmall ? "" : ""));
            }
            try { File.WriteAllText(Path.Combine(Cfg.Dir, "benchtest.log"), sb.ToString(), Encoding.UTF8); } catch { }
        }

        static void SelfTest()
        {
            StringBuilder sb = new StringBuilder();
            Action<string> L = delegate(string s) { sb.AppendLine(s); };
            try
            {
                Cfg cfg = Cfg.Load();
                L(Lang.T("[1] 配置加载 OK，设备数 ") + cfg.Devices.Count);
                Device d = cfg.Devices.Count > 0 ? cfg.Devices[0] : null;
                if (d == null) { L(Lang.T("无设备，终止")); return; }
                string pwd = Crypto.Dec(d.Pwd);
                L(Lang.T("[2] 设备 ") + d.Name + " " + d.Ip + Lang.T(" 用户 ") + d.User + Lang.T(" 密码长度 ") + pwd.Length);

                string msg; string usedShare;
                bool ok = NetUtil.MountEx(d.Ip, d.LastShare, d.User, pwd, out msg, out usedShare, L);
                if (ok && !string.Equals(usedShare, d.LastShare, StringComparison.OrdinalIgnoreCase))
                {
                    d.LastShare = usedShare;
                    cfg.Upsert(d);
                }
                L(Lang.T("[3] 挂载 ") + NetUtil.Unc(d.Ip, d.LastShare) + " => " + ok + " " + msg);
                if (!ok) return;

                string wmsg;
                bool writable = NetUtil.ProbeWrite(NetUtil.Unc(d.Ip, d.LastShare), out wmsg);
                L(writable ? Lang.T("[3b] 写入权限探测 OK（可写）") : Lang.T("[3b] 写入权限探测失败：") + wmsg);

                string remote = NetUtil.Unc(d.Ip, d.LastShare) + "\\_lt_test";
                try { Directory.CreateDirectory(remote); } catch { }
                string local = Path.Combine(Path.GetTempPath(), "lt_selftest");
                if (Directory.Exists(local)) Directory.Delete(local, true);
                Directory.CreateDirectory(local);
                byte[] buf = new byte[1024 * 1024];
                for (int i = 0; i < 5; i++)
                {
                    new Random(i).NextBytes(buf);
                    File.WriteAllBytes(Path.Combine(local, "t" + i + ".bin"), buf);
                }
                L(Lang.T("[4] 本地测试集 ") + SizeScan2(local));

                CopyTask t = new CopyTask();
                t.Src = local; t.Dst = remote; t.IsDir = true;
                long bytes; int files, dirs;
                SizeScan.Scan(local, out bytes, out files, out dirs);
                t.Size = bytes; t.Files = files;

                CopyEngine eng = new CopyEngine();
                eng.Tasks = new List<CopyTask> { t };
                eng.Threads = 8; eng.Retry = 1; eng.WaitSec = 1;
                eng.Log = delegate(string s) { if (s.StartsWith(">")) L("    " + s); };
                List<ProgressInfo> samples = new List<ProgressInfo>();
                eng.OnProgress = delegate(ProgressInfo pi)
                {
                    samples.Add(pi);
                };
                DateTime t0 = DateTime.Now;
                TransferResult r = eng.Run();
                L(string.Format(Lang.T("[5] 复制结果 ok={0} 字节={1} 文件={2} 用时={3:0.0}s"),
                    r.Ok, r.Bytes, r.Files, (DateTime.Now - t0).TotalSeconds));
                string pc = "";
                foreach (ProgressInfo pi in samples) pc += pi.Percent.ToString("0.0") + "% ";
                L(Lang.T("    进度采样: ") + pc);

                string zip = Path.Combine(Cfg.Dir, "selftest.zip");
                if (File.Exists(zip)) File.Delete(zip);
                Packer.Pack(new List<string> { local }, "zip", null, null);
                L(Lang.T("[6] 打包 zip OK"));

                string tar = Path.Combine(Cfg.Dir, "selftest.tar");
                string made = Packer.Pack(new List<string> { local }, "tar", null, null);
                L(Lang.T("[7] 打包 tar OK -> ") + made + " " + new FileInfo(made).Length + Lang.T(" 字节"));

                try { Directory.Delete(remote, true); } catch { }
                Directory.Delete(local, true);
                try { if (File.Exists(zip)) File.Delete(zip); } catch { }
                try { if (File.Exists(made)) File.Delete(made); } catch { }
                L(Lang.T("[8] 清理完成"));

                string mask;
                string ip = NetUtil.LocalIpv4(out mask);
                List<string> hosts = NetUtil.SubnetHosts(ip, mask);
                L(Lang.T("[9] 本机 ") + ip + Lang.T(" 掩码 ") + mask + Lang.T(" 扫描地址数 ") + hosts.Count);
                List<string> found = NetUtil.ScanHosts(mask, null);
                L(Lang.T("[10] 445 在线设备数 ") + found.Count);
                foreach (string h in found) L(Lang.T("    在线: ") + h + " " + NetUtil.NetbiosName(h, 2));
            }
            catch (Exception e)
            {
                L(Lang.T("异常: ") + e.ToString());
            }
            finally
            {
                try
                {
                    File.WriteAllText(Path.Combine(Cfg.Dir, "selftest.log"), sb.ToString(), Encoding.UTF8);
                }
                catch { }
            }
        }

        // 换协议测试：首选通道故意指向不存在的共享，验证失败后自动切换到 SMB 并从断点续传完成
        static void FailoverTest()
        {
            StringBuilder sb = new StringBuilder();
            Action<string> L = delegate(string s) { sb.AppendLine(s); };
            try
            {
                Cfg cfg = Cfg.Load();
                Device d = cfg.Devices.Count > 0 ? cfg.Devices[0] : null;
                if (d == null) { L(Lang.T("无设备")); return; }
                string pwd = Crypto.Dec(d.Pwd);
                string msg; string usedShare;
                // 先把真实共享挂上，保证池里有可用通道
                if (!NetUtil.MountEx(d.Ip, d.LastShare, d.User, pwd, out msg, out usedShare, L))
                { L(Lang.T("真实共享挂载失败，终止：") + msg); return; }

                ITransport good = new SmbTransport(d.Ip, usedShare, d.User, pwd, null);
                ITransport bad = new FtpTransport(d.Ip, 21, "", d.User, pwd, false, null);   // Win7 未开 FTP，首选必失败

                string local = Path.Combine(Path.GetTempPath(), "lt_failover");
                if (Directory.Exists(local)) Directory.Delete(local, true);
                Directory.CreateDirectory(local);
                byte[] buf = new byte[1024 * 1024];
                new Random(11).NextBytes(buf);
                string srcFile = Path.Combine(local, "fo.bin");
                File.WriteAllBytes(srcFile, buf);

                CopyTask t = new CopyTask();
                t.Src = srcFile; t.IsDir = false; t.Size = new FileInfo(srcFile).Length; t.Files = 1;
                t.Dst = NetUtil.Unc(d.Ip, usedShare) + "\\_lt_fo"; 
                t.DstFile = Path.Combine(t.Dst, "fo.bin");
                t.T = bad;                        // 首选：不可用通道
                t.Rel = "_lt_fo/fo.bin";
                t.Streams = 1;
                try { Directory.CreateDirectory(t.Dst); } catch { }
                // 预置半截文件，模拟“传到一半断掉”，验证换协议后按偏移续传而不是从头重来
                try
                {
                    using (FileStream fs = new FileStream(t.DstFile, FileMode.Create))
                        fs.Write(buf, 0, buf.Length / 2);
                    L(Lang.T("[0] 预置半截文件：") + (buf.Length / 2) + Lang.T(" 字节 / 共 ") + buf.Length);
                }
                catch (Exception ex) { L(Lang.T("[0] 预置失败：") + ex.Message); }

                CopyEngine eng = new CopyEngine();
                eng.Tasks = new List<CopyTask> { t };
                eng.Threads = 1; eng.Retry = 1; eng.WaitSec = 1;
                eng.Pool = new List<ITransport> { bad, good };
                eng.Host = d.Ip; eng.ManySmall = false;
                Action<string> log = delegate(string s) { L("  " + s); };
                eng.Log = log;
                L(Lang.T("[1] 首选协议=") + bad.Name + Lang.T("（端口 21 未开放，故意不可用），候选=2"));
                TransferResult r = eng.Run();
                L(string.Format(Lang.T("[2] 结果 ok={0} 字节={1} 文件={2}"), r.Ok, r.Bytes, r.Files));
                long onDisk = 0;
                try { onDisk = new FileInfo(t.DstFile).Length; } catch { }
                L(Lang.T("[3] 目标端实际字节=") + onDisk + Lang.T("（源 ") + t.Size + "）");
                byte[] a = File.ReadAllBytes(srcFile);
                byte[] b = null;
                try { b = File.ReadAllBytes(t.DstFile); } catch { }
                bool same = b != null && a.Length == b.Length;
                if (same) for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) { same = false; break; }
                L(Lang.T("[4] 内容校验=") + (same ? Lang.T("一致") : Lang.T("不一致")));
                try { Directory.Delete(t.Dst, true); } catch { }
                Directory.Delete(local, true);
                L(Lang.T("[5] 清理完成"));
            }
            catch (Exception e) { L(Lang.T("异常: ") + e); }
            finally
            {
                try { File.WriteAllText(Path.Combine(Cfg.Dir, "failover.log"), sb.ToString(), Encoding.UTF8); }
                catch { }
            }
        }

        // 凭据自动尝试测试：用空凭据走一遍三级静默尝试，验证日志与兜底顺序
        static void CredTest()
        {
            StringBuilder sb = new StringBuilder();
            Action<string> L = delegate(string s) { sb.AppendLine(s); };
            try
            {
                Cfg cfg = Cfg.Load();
                Device d = cfg.Devices.Count > 0 ? cfg.Devices[0] : null;
                if (d == null) { L(Lang.T("无设备")); return; }
                L(Lang.T("[1] 目标 ") + NetUtil.Unc(d.Ip, d.LastShare));

                // 每次测试前把到该主机/共享的会话清干净，避免残留会话让“自动尝试”看起来成功
                Action clearAll = delegate()
                {
                    Cmd.Run("net", "use \"" + NetUtil.Unc(d.Ip, d.LastShare) + "\" /delete /y", 20);
                    // 兜底共享（如 F$ 挂不上时退回的 F）也要清，否则残留会话会让下次还原失败
                    string alt = d.LastShare.TrimEnd('$');
                    if (alt.Length > 0 && alt != d.LastShare)
                        Cmd.Run("net", "use \"" + NetUtil.Unc(d.Ip, alt) + "\" /delete /y", 20);
                    Cmd.Run("net", "use \\\\" + d.Ip + " /delete /y", 20);
                };

                string usedShare, msg, lastTry; bool ro1;
                clearAll();
                bool r1 = NetUtil.AutoMount(d.Ip, d.LastShare, d.User, Crypto.Dec(d.Pwd), out usedShare, out msg, out lastTry, out ro1, delegate(string s) { L("  " + s); });
                L(Lang.T("[2] 正确凭据 => ") + r1 + Lang.T("，共享 ") + usedShare + (ro1 ? Lang.T("（只读）") : Lang.T("（可写）")));

                clearAll();
                string used2, msg2, last2; bool ro2;
                bool r2 = NetUtil.AutoMount(d.Ip, d.LastShare, d.User, "WRONG_PWD_zz", out used2, out msg2, out last2, out ro2, delegate(string s) { L("  " + s); });
                L(Lang.T("[3] 错误密码 => ") + r2 + (ro2 ? Lang.T("（只读）") : "") + Lang.T("，最后尝试：") + last2);
                L(Lang.T("    结论：") + msg2);

                clearAll();
                string used3, msg3, last3; bool ro3;
                bool r3 = NetUtil.AutoMount(d.Ip, d.LastShare, "", "", out used3, out msg3, out last3, out ro3, delegate(string s) { L("  " + s); });
                L(Lang.T("[4] 空凭据 => ") + r3 + (ro3 ? Lang.T("（只读）") : "") + Lang.T("，最后尝试：") + last3);
                L(Lang.T("    结论：") + msg3);

                // 还原为正常连接状态
                clearAll();
                string u4, m4, l4; bool ro4;
                NetUtil.AutoMount(d.Ip, d.LastShare, d.User, Crypto.Dec(d.Pwd), out u4, out m4, out l4, out ro4, null);
                L(Lang.T("[5] 已还原（可写=") + (!ro4) + "）");
            }
            catch (Exception e) { L(Lang.T("异常: ") + e); }
            finally
            {
                try { File.WriteAllText(Path.Combine(Cfg.Dir, "credtest.log"), sb.ToString(), Encoding.UTF8); }
                catch { }
            }
        }

        // 传输中途断开测试：FTP 写到一半时杀掉服务进程，验证自动换协议 + 按偏移续传
        // 回环起限速 FTP 靶机（pyftpdlib），SMB 走本机 C$，两边落到同一个文件
        static void MidTest(string pyExe)
        {
            StringBuilder sb = new StringBuilder();
            Action<string> L = delegate(string s) { sb.AppendLine(s); };
            string root = @"C:\lt_midtest";
            string unc = @"\\127.0.0.1\C$\lt_midtest";
            const int port = 2121;
            const long total = 40L * 1024 * 1024;
            const long cut = 12L * 1024 * 1024;
            Process ftpd = null;
            StringBuilder pyOut = new StringBuilder();
            try
            {
                Cmd.Run("net", "use \\\\127.0.0.1\\C$ /delete /y", 10);
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Directory.CreateDirectory(root);

                string tmp = Path.Combine(Path.GetTempPath(), "lt_mid");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                string src = Path.Combine(tmp, "big.bin");
                byte[] buf = new byte[1 << 20];
                Random rnd = new Random(7);
                using (FileStream fs = new FileStream(src, FileMode.Create))
                {
                    long w = 0;
                    while (w < total) { rnd.NextBytes(buf); fs.Write(buf, 0, buf.Length); w += buf.Length; }
                }
                L(Lang.T("[0] 源文件 40.00 MB；靶机限速 4 MB/s，计划写到 ") + MainForm.Human(cut) + Lang.T(" 时杀进程"));

                // FTP 根必须与 SMB 的 C$ 根基对齐（都是 C:\），否则两条通道路径对不上
                string ftpRoot = "C:\\";
                string script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "midtest_ftpd.py");
                ProcessStartInfo psi = new ProcessStartInfo(pyExe,
                    string.Format("\"{0}\" {1} {2} {3}", script, ftpRoot, port, 4 * 1024 * 1024));
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                ftpd = Process.Start(psi);
                Thread drain = new Thread(delegate()
                {
                    try
                    {
                        while (true)
                        {
                            string a = ftpd.StandardOutput.ReadLine();
                            string b = ftpd.StandardError.ReadLine();
                            if (a == null && b == null) break;
                            if (b != null) lock (pyOut) pyOut.AppendLine(b);
                        }
                    }
                    catch { }
                });
                drain.IsBackground = true; drain.Start();

                bool ready = false;
                for (int i = 0; i < 120; i++)
                {
                    try { using (TcpClient c = new TcpClient()) { c.Connect("127.0.0.1", port); ready = true; break; } }
                    catch { Thread.Sleep(100); }
                }
                L(Lang.T("[1] FTP 靶机") + (ready ? Lang.T("就绪") : Lang.T("启动失败")) + "（PID " + (ftpd == null ? 0 : ftpd.Id) + "）");
                if (!ready) { lock (pyOut) L(Lang.T("    靶机输出：") + pyOut.ToString()); return; }

                ITransport ftp = new FtpTransport("127.0.0.1", port, "", "t", "t", false, null);
                ITransport smb = new SmbTransport("127.0.0.1", "C$", "", "", null);

                CopyTask t = new CopyTask();
                t.Src = src; t.IsDir = false; t.Size = total; t.Files = 1;
                t.Dst = unc; t.DstFile = Path.Combine(unc, "big.bin");
                t.Rel = "lt_midtest\\big.bin";      // FTP 根=C:\、SMB 共享=C$，两条路都落到 C:\lt_midtest\big.bin
                t.T = ftp; t.Streams = 1;

                CopyEngine eng = new CopyEngine();
                eng.Tasks = new List<CopyTask> { t };
                eng.Threads = 1; eng.Retry = 0; eng.WaitSec = 1;
                eng.Pool = new List<ITransport> { ftp, smb };
                eng.Host = "127.0.0.1"; eng.ManySmall = false;
                int[] ftpActive = new int[1];
                eng.Log = delegate(string s)
                {
                    if (s.IndexOf(Lang.T("> FTP 复制")) >= 0) ftpActive[0] = 1;
                    if (s.IndexOf(Lang.T("由 SMB 完成")) >= 0 || s.IndexOf(Lang.T("该文件记为失败项")) >= 0) ftpActive[0] = 0;
                    L("  " + s);
                };

                bool[] done = new bool[1];
                long[] cutAt = new long[1];
                bool[] cutDone = new bool[1];
                Thread killer = new Thread(delegate()
                {
                    DateTime t0k = DateTime.Now;
                    while (!done[0])
                    {
                        // 只在 FTP 通道确实在写的时候才动手，否则会误杀到 SMB 阶段
                        if (ftpActive[0] == 1)
                        {
                            long len = 0;
                            try { FileInfo fi = new FileInfo(Path.Combine(root, "big.bin")); if (fi.Exists) len = fi.Length; } catch { }
                            if (len >= cut || (DateTime.Now - t0k).TotalSeconds > 25)
                            {
                                cutAt[0] = len;
                                cutDone[0] = true;
                                try { Process.GetProcessById(ftpd.Id).Kill(); } catch { }
                                return;
                            }
                        }
                        Thread.Sleep(10);
                    }
                });
                killer.IsBackground = true; killer.Start();

                L(Lang.T("[2] 开始传输（首选 FTP，兜底 SMB）"));
                DateTime t0 = DateTime.Now;
                TransferResult r = eng.Run();
                done[0] = true;
                double sec = (DateTime.Now - t0).TotalSeconds;

                L(Lang.T("[3] 结果 ok=") + r.Ok + Lang.T(" 字节=") + r.Bytes + Lang.T(" 文件=") + r.Files + Lang.T(" 用时=") + sec.ToString("0.0") + "s");
                L(Lang.T("[4] 断点位置（杀进程瞬间目标文件已有字节）=") + cutAt[0] + "（" + MainForm.Human(cutAt[0]) + Lang.T("）；是否真的在传输中下手=") + cutDone[0]);

                long onDisk = -1;
                try { onDisk = new FileInfo(Path.Combine(root, "big.bin")).Length; } catch { }
                L(Lang.T("[5] 目标端最终字节=") + onDisk + Lang.T("（源 ") + total + "）");
                L(Lang.T("[6] 内容校验=") + (SameFile(src, Path.Combine(root, "big.bin")) ? Lang.T("一致") : Lang.T("不一致")));

                lock (pyOut)
                {
                    string p = pyOut.ToString();
                    if (p.Length > 600) p = p.Substring(Math.Max(0, p.Length - 600));
                    L(Lang.T("    靶机最后输出：") + p.Replace("\r", "").Replace("\n", " | "));
                }

                // 阶段 B：两条通道都不可达，模拟整机断网，只该干净失败
                L("");
                L(Lang.T("[7] 阶段 B：两条通道都不可达（模拟整机断网）"));
                ITransport f2 = new FtpTransport("127.0.0.1", 2122, "", "t", "t", false, null);
                ITransport s2 = new SmbTransport("192.168.31.250", "C$", "", "", null);
                CopyTask t2 = new CopyTask();
                t2.Src = src; t2.IsDir = false; t2.Size = total; t2.Files = 1;
                t2.Dst = @"\\192.168.31.250\C$\lt_midtest";
                t2.DstFile = @"\\192.168.31.250\C$\lt_midtest\big.bin";
                t2.Rel = "lt_midtest\\big.bin";
                t2.T = f2;
                CopyEngine e2 = new CopyEngine();
                e2.Tasks = new List<CopyTask> { t2 };
                e2.Threads = 1; e2.Retry = 0; e2.WaitSec = 1;
                e2.Pool = new List<ITransport> { f2, s2 };
                e2.Host = "192.168.31.250"; e2.ManySmall = false;
                e2.Log = delegate(string s) { L("  " + s); };
                DateTime t1 = DateTime.Now;
                TransferResult r2 = e2.Run();
                L(Lang.T("[8] 结果 ok=") + r2.Ok + Lang.T(" 字节=") + r2.Bytes + Lang.T(" 用时=") + (DateTime.Now - t1).TotalSeconds.ToString("0.0") + Lang.T("s（期望 ok=False 且不卡死）"));

                try { Directory.Delete(root, true); } catch { }
                try { Directory.Delete(tmp, true); } catch { }
                L(Lang.T("[9] 清理完成"));
            }
            catch (Exception e) { L(Lang.T("异常: ") + e); }
            finally
            {
                try { if (ftpd != null && !ftpd.HasExited) ftpd.Kill(); } catch { }
                try { File.WriteAllText(Path.Combine(Cfg.Dir, "midtest.log"), sb.ToString(), Encoding.UTF8); }
                catch { }
            }
        }

        static bool SameFile(string a, string b)
        {
            try
            {
                FileInfo fa = new FileInfo(a), fb = new FileInfo(b);
                if (!fb.Exists || fa.Length != fb.Length) return false;
                using (FileStream sa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                using (FileStream sb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                {
                    byte[] ba = new byte[1 << 20], bb = new byte[1 << 20];
                    while (true)
                    {
                        int na = sa.Read(ba, 0, ba.Length);
                        int nb = sb.Read(bb, 0, bb.Length);
                        if (na != nb) return false;
                        if (na <= 0) break;
                        for (int i = 0; i < na; i++) if (ba[i] != bb[i]) return false;
                    }
                }
                return true;
            }
            catch { return false; }
        }

        // SFTP 端到端测试：本机用户态 paramiko 靶机（不需要管理员）
        // A 正常传输 / B 预置半截后按偏移续传 / C 传到一半杀掉服务，换 SMB 继续
        static void SftpTest(string pyExe)
        {
            // 整个测试放到后台线程跑，卡住时主线程能超时退出，避免测试进程僵死
            Thread th = new Thread(delegate() { SftpTestBody(pyExe); });
            th.IsBackground = true;
            th.Start();
            if (!th.Join(150000))
            {
                try
                {
                    File.AppendAllText(Path.Combine(Cfg.Dir, "sftptest.log"),
                        Lang.T("\r\n[看门狗] 150 秒未结束，强制退出\r\n"), Encoding.UTF8);
                }
                catch { }
            }
        }

        static void SftpTestBody(string pyExe)
        {
            StringBuilder sb = new StringBuilder();
            string logPath = Path.Combine(Cfg.Dir, "sftptest.log");
            Action<string> L = delegate(string s)
            {
                sb.AppendLine(s);
                try { File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8); } catch { }
            };
            string root = @"C:\lt_sftp";
            string unc = @"\\127.0.0.1\C$\lt_sftp";
            const int port = 2222;
            const long total = 8L * 1024 * 1024;
            const long half = 4L * 1024 * 1024;
            const long cut = 2L * 1024 * 1024;
            Process srv = null;
            StringBuilder pyOut = new StringBuilder();
            try
            {
                Cmd.Run("net", "use \\\\127.0.0.1\\C$ /delete /y", 10);
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Directory.CreateDirectory(root);

                string tmp = Path.Combine(Path.GetTempPath(), "lt_sftp");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                string src = Path.Combine(tmp, "big.bin");
                byte[] buf = new byte[1 << 20];
                Random rnd = new Random(23);
                using (FileStream fs = new FileStream(src, FileMode.Create))
                {
                    long w = 0;
                    while (w < total) { rnd.NextBytes(buf); fs.Write(buf, 0, buf.Length); w += buf.Length; }
                }
                L(Lang.T("[0] 源文件 ") + MainForm.Human(total) + Lang.T("；SFTP 靶机限速 4 MB/s"));

                string script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sftptest_sftp.py");
                string dbg = Environment.GetEnvironmentVariable("SFTP_DEBUG");
                if (dbg == null) dbg = "";
                ProcessStartInfo psi = new ProcessStartInfo(pyExe,
                    string.Format("\"{0}\" {1} {2} {3} \"{4}\"", script, "C:\\", port, 4 * 1024 * 1024, dbg));
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                L(Lang.T("[0a] 解释器=") + pyExe + Lang.T("；脚本=") + script);
                try { srv = Process.Start(psi); }
                catch (Exception ex) { L(Lang.T("[0b] 靶机启动失败：") + ex.Message); return; }
                L(Lang.T("[0c] 靶机已启动 PID=") + (srv == null ? 0 : srv.Id));
                Thread drain = new Thread(delegate()
                {
                    try
                    {
                        while (true)
                        {
                            string l2 = srv.StandardError.ReadLine();
                            if (l2 == null) break;
                            lock (pyOut) pyOut.AppendLine(l2);
                        }
                    }
                    catch { }
                });
                drain.IsBackground = true; drain.Start();

                bool ready = false;
                for (int i = 0; i < 150; i++)
                {
                    try { using (TcpClient tc = new TcpClient()) { tc.Connect("127.0.0.1", port); ready = true; break; } }
                    catch { Thread.Sleep(100); }
                }
                L(Lang.T("[1] SFTP 靶机") + (ready ? Lang.T("就绪") : Lang.T("启动失败")) + "（PID " + (srv == null ? 0 : srv.Id) + "）");
                if (!ready) { lock (pyOut) L(Lang.T("    靶机输出：") + pyOut.ToString()); return; }

                ITransport sftp = new SftpTransport("127.0.0.1", port, "", "t", "t", null);
                ITransport smb = new SmbTransport("127.0.0.1", "C$", "", "", null);
                L(Lang.T("[2] 连接测试：") + ConnectDetail(sftp));

                // 指纹不匹配必须拒绝连接；否则 TOFU 只是装饰。
                SftpTransport badKey = new SftpTransport("127.0.0.1", port, "", "t", "t", null);
                badKey.ExpectedHostKey = "0000000000000000000000000000000000000000000000000000000000000000";
                bool rejected = false;
                try { badKey.Connect(); }
                catch { rejected = true; }
                finally { try { badKey.Dispose(); } catch { } }
                L(Lang.T("[2b] 错误主机指纹被拒绝=") + rejected + Lang.T("（应为 True）"));

                // A. 只留 SFTP 一条通道，确认它自己就能把文件传完（不让 SMB 掩盖问题）
                CopyTask a = new CopyTask();
                a.Src = src; a.IsDir = false; a.Size = total; a.Files = 1;
                a.Dst = unc; a.DstFile = Path.Combine(unc, "a.bin");
                a.Rel = "lt_sftp\\a.bin"; a.T = sftp; a.Streams = 1;
                CopyEngine ea = new CopyEngine();
                ea.Tasks = new List<CopyTask> { a };
                ea.Threads = 1; ea.Retry = 0; ea.WaitSec = 1;
                ea.Pool = new List<ITransport> { sftp };
                ea.Host = "127.0.0.1"; ea.ManySmall = false;
                ea.Log = delegate(string s) { L("  " + s); };
                DateTime t0 = DateTime.Now;
                TransferResult ra = ea.Run();
                L(Lang.T("[3] A 正常传输 ok=") + ra.Ok + Lang.T(" 字节=") + ra.Bytes + Lang.T(" 用时=") + (DateTime.Now - t0).TotalSeconds.ToString("0.0") + Lang.T("s，内容=")
                    + (SameFile(src, Path.Combine(root, "a.bin")) ? Lang.T("一致") : Lang.T("不一致")));

                // B. 预置半截，验证 SFTP 的断点续传
                using (FileStream fs = new FileStream(Path.Combine(root, "b.bin"), FileMode.Create))
                {
                    byte[] srcBuf = File.ReadAllBytes(src);
                    fs.Write(srcBuf, 0, (int)half);
                }
                CopyTask b = new CopyTask();
                b.Src = src; b.IsDir = false; b.Size = total; b.Files = 1;
                b.Dst = unc; b.DstFile = Path.Combine(unc, "b.bin");
                b.Rel = "lt_sftp\\b.bin"; b.T = sftp; b.Streams = 1;
                CopyEngine eb = new CopyEngine();
                eb.Tasks = new List<CopyTask> { b };
                eb.Threads = 1; eb.Retry = 0; eb.WaitSec = 1;
                eb.Pool = new List<ITransport> { sftp };
                eb.Host = "127.0.0.1"; eb.ManySmall = false;
                eb.Log = delegate(string s) { L("  " + s); };
                DateTime t1 = DateTime.Now;
                TransferResult rb = eb.Run();
                L(Lang.T("[4] B 续传 ok=") + rb.Ok + Lang.T(" 字节=") + rb.Bytes + Lang.T(" 用时=") + (DateTime.Now - t1).TotalSeconds.ToString("0.0") + Lang.T("s，内容=")
                    + (SameFile(src, Path.Combine(root, "b.bin")) ? Lang.T("一致") : Lang.T("不一致")));

                // C. 传到一半杀掉 SFTP 服务，验证换协议到 SMB 并按偏移续传
                CopyTask c = new CopyTask();
                c.Src = src; c.IsDir = false; c.Size = total; c.Files = 1;
                c.Dst = unc; c.DstFile = Path.Combine(unc, "c.bin");
                c.Rel = "lt_sftp\\c.bin"; c.T = sftp; c.Streams = 1;
                CopyEngine ec = new CopyEngine();
                ec.Tasks = new List<CopyTask> { c };
                ec.Threads = 1; ec.Retry = 0; ec.WaitSec = 1;
                ec.Pool = new List<ITransport> { sftp, smb };
                ec.Host = "127.0.0.1"; ec.ManySmall = false;

                int[] active = new int[1];
                ec.Log = delegate(string s)
                {
                    if (s.IndexOf(Lang.T("> SFTP 复制")) >= 0) active[0] = 1;
                    if (s.IndexOf(Lang.T("由 SMB 完成")) >= 0 || s.IndexOf(Lang.T("该文件记为失败项")) >= 0) active[0] = 0;
                    L("  " + s);
                };
                bool[] done = new bool[1];
                long[] cutAt = new long[1];
                bool[] cutDone = new bool[1];
                Thread killer = new Thread(delegate()
                {
                    DateTime t0k = DateTime.Now;
                    while (!done[0])
                    {
                        if (active[0] == 1)
                        {
                            long len = 0;
                            try { FileInfo fi = new FileInfo(Path.Combine(root, "c.bin")); if (fi.Exists) len = fi.Length; } catch { }
                            if (len >= cut || (DateTime.Now - t0k).TotalSeconds > 25)
                            {
                                cutAt[0] = len; cutDone[0] = true;
                                try { Process.GetProcessById(srv.Id).Kill(); } catch { }
                                return;
                            }
                        }
                        Thread.Sleep(10);
                    }
                });
                killer.IsBackground = true; killer.Start();
                DateTime t2 = DateTime.Now;
                TransferResult rc = ec.Run();
                done[0] = true;
                L(Lang.T("[5] C 中途断连 ok=") + rc.Ok + Lang.T(" 字节=") + rc.Bytes + Lang.T(" 用时=") + (DateTime.Now - t2).TotalSeconds.ToString("0.0") + "s");
                L(Lang.T("[6] C 断点位置=") + cutAt[0] + "（" + MainForm.Human(cutAt[0]) + Lang.T("），是否在传输中下手=") + cutDone[0]
                    + Lang.T("，内容=") + (SameFile(src, Path.Combine(root, "c.bin")) ? Lang.T("一致") : Lang.T("不一致")));

                lock (pyOut)
                {
                    string p = pyOut.ToString();
                    if (p.Length > 500) p = p.Substring(Math.Max(0, p.Length - 500));
                    L(Lang.T("    靶机最后输出：") + p.Replace("\r", "").Replace("\n", " | "));
                }

                try { Directory.Delete(root, true); } catch { }
                try { Directory.Delete(tmp, true); } catch { }
                L(Lang.T("[7] 清理完成"));
            }
            catch (Exception e) { L(Lang.T("异常: ") + e); }
            finally
            {
                try { if (srv != null && !srv.HasExited) srv.Kill(); } catch { }
                try { File.WriteAllText(Path.Combine(Cfg.Dir, "sftptest.log"), sb.ToString(), Encoding.UTF8); }
                catch { }
            }
        }

        static string ConnectDetail(ITransport t)
        {
            try { t.Connect(); return "OK"; }
            catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
        }

        static string SizeScan2(string p)
        {
            long b; int f, d;
            SizeScan.Scan(p, out b, out f, out d);
            return b + Lang.T(" 字节 / ") + f + Lang.T(" 文件");
        }

        static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        static void RecvTest()
        {
            StringBuilder sb = new StringBuilder();
            string root = Path.Combine(Path.GetTempPath(), "lt_recvtest");
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Directory.CreateDirectory(root);
                string src = Path.Combine(root, "src.bin");
                byte[] data = new byte[3 * 1024 * 1024 + 12345];
                new Random(7).NextBytes(data);
                File.WriteAllBytes(src, data);

                ReceiverServer srv = new ReceiverServer(Path.Combine(root, "in"), delegate(string s) { sb.AppendLine("LOG " + s); });
                string err;
                if (!srv.Start(out err)) { sb.AppendLine("FAIL start " + err); File.WriteAllText(Path.Combine(Cfg.Dir, "recvtest.log"), sb.ToString()); Environment.Exit(2); }
                sb.AppendLine("server port=" + srv.Port + " code=" + srv.Code);
                // 首页不允许泄露配对码或保存目录。
                try
                {
                    HttpWebRequest hr = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + srv.Port + "/");
                    using (HttpWebResponse hresp = (HttpWebResponse)hr.GetResponse())
                    using (StreamReader hsr = new StreamReader(hresp.GetResponseStream(), Encoding.UTF8))
                    {
                        string page = hsr.ReadToEnd();
                        sb.AppendLine("page_status=" + (int)hresp.StatusCode);
                        sb.AppendLine("page_has_code=" + page.Contains(srv.Code));
                        sb.AppendLine("page_has_savepath=" + page.Contains(root));
                    }
                }
                catch (Exception pe) { sb.AppendLine("page_error=" + pe.Message); }
                bool ping = LanSender.Ping("127.0.0.1", srv.Port, srv.Code, out err);
                sb.AppendLine("ping=" + ping + " err=" + err);
                bool ping6 = LanSender.Ping("::1", srv.Port, srv.Code, out err);
                sb.AppendLine("ping6=" + ping6 + " err=" + err);
                bool bad = LanSender.Ping("127.0.0.1", srv.Port, "000000", out err);
                sb.AppendLine("badcode=" + bad + Lang.T(" (应为 False)"));
                bool mk = LanSender.MkDir("127.0.0.1", srv.Port, srv.Code, "sub", out err);
                sb.AppendLine("mkdir=" + mk + " err=" + err);
                bool sent = LanSender.SendFile("127.0.0.1", srv.Port, srv.Code, src, "sub/a.bin", null, null, delegate(string s) { sb.AppendLine("SEND " + s); }, out err);
                sb.AppendLine("send=" + sent + " err=" + err);
                string dst = Path.Combine(root, "in", "sub", "a.bin");
                sb.AppendLine("exists=" + File.Exists(dst));
                if (File.Exists(dst))
                {
                    string h1 = Sha256File(dst);
                    sb.AppendLine("sha_src=" + Sha256File(src));
                    sb.AppendLine("sha_dst=" + h1);
                    sb.AppendLine("same=" + (Sha256File(src) == h1));
                    bool sent2 = LanSender.SendFile("127.0.0.1", srv.Port, srv.Code, src, "sub/a.bin", null, null, delegate(string s) { sb.AppendLine("SEND2 " + s); }, out err);
                    string dst2 = Path.Combine(root, "in", "sub", "a (1).bin");
                    sb.AppendLine("resend=" + sent2 + " err=" + err);
                    sb.AppendLine("resend_unique=" + File.Exists(dst2));
                    sb.AppendLine("resend_original_same=" + (h1 == Sha256File(dst)));
                }
                srv.Stop();
                File.WriteAllText(Path.Combine(Cfg.Dir, "recvtest.log"), sb.ToString(), Encoding.UTF8);
                Environment.Exit(0);
            }
            catch (Exception e)
            {
                sb.AppendLine("EX " + e);
                try { File.WriteAllText(Path.Combine(Cfg.Dir, "recvtest.log"), sb.ToString(), Encoding.UTF8); } catch { }
                Environment.Exit(1);
            }
        }

        static void PackTest()
        {
            StringBuilder sb = new StringBuilder();
            string root = Path.Combine(Path.GetTempPath(), "lt_packtest");
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
                string src = Path.Combine(root, "src");
                Directory.CreateDirectory(Path.Combine(src, "empty", "deep"));
                string longDir = src;
                for (int i = 0; i < 8; i++) longDir = Path.Combine(longDir, "verylongdirectoryname" + i);
                Directory.CreateDirectory(longDir);
                File.WriteAllText(Path.Combine(longDir, "long-name-file.txt"), "hello");
                File.WriteAllText(Path.Combine(src, "a.txt"), "aaa");

                string zip = Packer.Pack(new List<string> { src }, "zip", null, null);
                using (ZipArchive za = ZipFile.OpenRead(zip))
                {
                    sb.AppendLine("zip=" + zip);
                    foreach (ZipArchiveEntry e in za.Entries) sb.AppendLine("Z " + e.FullName);
                    sb.AppendLine("zip_empty=" + (za.GetEntry("src/empty/deep/") != null));
                }

                string tar = Packer.Pack(new List<string> { src }, "tar", null, null);
                sb.AppendLine("tar=" + tar);
                List<string> names = TarNames(tar);
                foreach (string n in names) sb.AppendLine("T " + n);
                bool found = false;
                foreach (string n in names) if (n.Contains("verylongdirectoryname7/long-name-file.txt")) found = true;
                sb.AppendLine("tar_long=" + found);
                bool empty = false;
                foreach (string n in names) if (n == "src/empty/deep/") empty = true;
                sb.AppendLine("tar_empty=" + empty);
                File.WriteAllText(Path.Combine(Cfg.Dir, "packtest.log"), sb.ToString(), Encoding.UTF8);
                Environment.Exit(0);
            }
            catch (Exception e)
            {
                sb.AppendLine("EX " + e);
                try { File.WriteAllText(Path.Combine(Cfg.Dir, "packtest.log"), sb.ToString(), Encoding.UTF8); } catch { }
                Environment.Exit(1);
            }
        }

        static List<string> TarNames(string path)
        {
            List<string> list = new List<string>();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read))
            {
                byte[] h = new byte[512];
                while (fs.Read(h, 0, 512) == 512)
                {
                    bool zero = true;
                    foreach (byte b in h) if (b != 0) { zero = false; break; }
                    if (zero) break;
                    string name = Encoding.UTF8.GetString(h, 0, 100).TrimEnd('\0');
                    string prefix = Encoding.UTF8.GetString(h, 345, 155).TrimEnd('\0');
                    string full = prefix.Length > 0 ? prefix + "/" + name : name;
                    list.Add(full);
                    string sizeText = Encoding.ASCII.GetString(h, 124, 12).Trim('\0', ' ');
                    long size = 0;
                    try { size = Convert.ToInt64(sizeText, 8); } catch { }
                    long blocks = (size + 511) / 512;
                    for (long i = 0; i < blocks; i++) fs.Read(new byte[512], 0, 512);
                }
            }
            return list;
        }

    }
}