using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace LanTransfer
{
    // =====================================================================
    // 配置
    // =====================================================================
    public static class BenchStore
    {
        public class Entry
        {
            public string Host, Protocol, Time, Fp;
            public bool Ok;
            public double Big, Small, Stat;
        }

        private static List<Entry> cache = null;
        private static readonly object sync = new object();

        public static string FilePath { get { return Path.Combine(Cfg.Dir, "bench.jsonl"); } }

        // 环境指纹：本机地址 + 默认网关（换网络/换路由就会变，缓存自动失效）
        public static string Fingerprint()
        {
            string ip = "", gw = "";
            try
            {
                string mask;
                ip = NetUtil.LocalIpv4(out mask);
                foreach (System.Net.NetworkInformation.NetworkInterface ni in
                         System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    foreach (System.Net.NetworkInformation.GatewayIPAddressInformation g in
                             ni.GetIPProperties().GatewayAddresses)
                    {
                        if (g.Address == null) continue;
                        string s = g.Address.ToString();
                        if (s.StartsWith("0.")) continue;
                        gw = s; break;
                    }
                    if (gw != "") break;
                }
            }
            catch { }
            return ip + "|" + gw;
        }

        public static void Load()
        {
            lock (sync)
            {
                if (cache != null) return;
                cache = new List<Entry>();
                try
                {
                    if (!File.Exists(FilePath)) return;
                    foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        if (line.Trim().Length == 0) continue;
                        try
                        {
                            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line);
                            if (d == null) continue;
                            Entry e = new Entry();
                            e.Host = Str(d, "host"); e.Protocol = Str(d, "protocol");
                            e.Time = Str(d, "time"); e.Fp = Str(d, "fp");
                            e.Ok = Str(d, "ok") == "True" || Str(d, "ok").ToLowerInvariant() == "true";
                            double v;
                            if (double.TryParse(Str(d, "big"), out v)) e.Big = v;
                            if (double.TryParse(Str(d, "small"), out v)) e.Small = v;
                            if (double.TryParse(Str(d, "stat"), out v)) e.Stat = v;
                            cache.Add(e);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        private static string Str(Dictionary<string, object> d, string k)
        {
            object o;
            if (d.TryGetValue(k, out o) && o != null) return o.ToString();
            return "";
        }

        public static void Save(string host, List<BenchResult> results)
        {
            lock (sync)
            {
                Load();
                string fp = Fingerprint();
                string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                StringBuilder sb = new StringBuilder();
                foreach (BenchResult r in results)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["time"] = now; d["host"] = host; d["fp"] = fp; d["protocol"] = r.Protocol;
                    d["ok"] = r.Ok; d["big"] = Math.Round(r.Big, 3);
                    d["small"] = Math.Round(r.Small, 2); d["stat"] = Math.Round(r.StatMs, 1);
                    if (!r.Ok) d["error"] = r.Error;
                    sb.AppendLine(new JavaScriptSerializer().Serialize(d));
                    Entry e = new Entry();
                    e.Host = host; e.Protocol = r.Protocol; e.Time = now; e.Fp = fp;
                    e.Ok = r.Ok; e.Big = r.Big; e.Small = r.Small; e.Stat = r.StatMs;
                    cache.Add(e);
                }
                try { File.AppendAllText(FilePath, sb.ToString(), Encoding.UTF8); } catch { }
            }
        }

        // 每台设备每种协议取最新一条
        public static List<Entry> Latest(string host)
        {
            lock (sync)
            {
                Load();
                Dictionary<string, Entry> map = new Dictionary<string, Entry>();
                foreach (Entry e in cache)
                {
                    if (e.Host != host) continue;
                    if (!map.ContainsKey(e.Protocol)) map[e.Protocol] = e;
                    else if (string.Compare(e.Time, map[e.Protocol].Time, StringComparison.Ordinal) > 0) map[e.Protocol] = e;
                }
                return new List<Entry>(map.Values);
            }
        }

        public static bool IsCurrent(string host)
        {
            lock (sync)
            {
                string fp = Fingerprint();
                List<Entry> l = Latest(host);
                if (l.Count == 0) return false;
                // 任一协议的成绩来自别的网络，就认为整套成绩过期，避免新旧网络混用。
                foreach (Entry e in l) if (e.Fp != fp) return false;
                return true;
            }
        }

        public static string BestProtocol(string host, List<ITransport> enabled, bool manySmall)
        {
            lock (sync)
            {
                string fp = Fingerprint();
                List<Entry> l = Latest(host);
                string best = "";
                double bestScore = -1;
                foreach (Entry e in l)
                {
                    if (e.Fp != fp) continue;
                    if (!e.Ok) continue;
                    // 明文 FTP 默认不参与自动选优（安全兜底）；FTPS/SFTP/WebDAV/SMB 不受影响
                    if (e.Protocol == "FTP") continue;
                    bool has = false;
                    foreach (ITransport t in enabled) if (t.Name == e.Protocol) { has = true; break; }
                    if (!has) continue;
                    double score = manySmall ? e.Small : e.Big;
                    if (score > bestScore) { bestScore = score; best = e.Protocol; }
                }
                return best;
            }
        }

        // 候选协议按实测速度从快到慢排序；无成绩的排在已知成绩之后，保持原顺序。
        // 明文 FTP 不参与自动排序（安全兜底），只有用户手动选它启动时才会用到。
        public static List<string> RankedProtocols(string host, List<ITransport> enabled, bool manySmall)
        {
            lock (sync)
            {
                string fp = Fingerprint();
                List<string> order = new List<string>();
                List<Entry> l = Latest(host);
                List<string> scored = new List<string>();
                List<double> scores = new List<double>();
                foreach (Entry e in l)
                {
                    if (e.Fp != fp || !e.Ok) continue;
                    if (e.Protocol == "FTP") continue;
                    bool has = false;
                    foreach (ITransport t in enabled) if (t.Name == e.Protocol) { has = true; break; }
                    if (!has) continue;
                    scored.Add(e.Protocol);
                    scores.Add(manySmall ? e.Small : e.Big);
                }
                // 按分数降序插入
                while (scored.Count > 0)
                {
                    int bi = 0;
                    for (int i = 1; i < scored.Count; i++) if (scores[i] > scores[bi]) bi = i;
                    order.Add(scored[bi]);
                    scored.RemoveAt(bi); scores.RemoveAt(bi);
                }
                // 未测过或没成绩的协议接在后面
                foreach (ITransport t in enabled)
                {
                    if (t.Name == "FTP") continue;
                    if (!order.Contains(t.Name)) order.Add(t.Name);
                }
                return order;
            }
        }

        public static string RecommendText(Device d)
        {
            lock (sync)
            {
                string fp = Fingerprint();
                List<Entry> l = Latest(d.Ip);
                if (l.Count == 0) return Lang.T("未测速");
                StringBuilder sb = new StringBuilder();
                Entry big = null, small = null;
                foreach (Entry e in l)
                {
                    if (e.Fp != fp || !e.Ok) continue;
                    if (big == null || e.Big > big.Big) big = e;
                    if (small == null || e.Small > small.Small) small = e;
                }
                if (big == null) return IsCurrent(d.Ip) ? Lang.T("全部失败，建议重测") : Lang.T("环境已变，建议重测");
                sb.Append(big.Protocol).Append(" ").Append(big.Big.ToString("0.0")).Append("MB/s");
                if (small != null && small.Protocol != big.Protocol)
                    sb.Append(Lang.T(" ｜小文件:")).Append(small.Protocol);
                if (!IsCurrent(d.Ip)) sb.Append(Lang.T("（环境已变，建议重测）"));
                return sb.ToString();
            }
        }
    }

    public class Device
    {
        public string Name { get; set; }
        public string Ip { get; set; }
        public string User { get; set; }
        public string Pwd { get; set; }          // dpapi: 前缀密文
        public string LastShare { get; set; }
        public string LastUsed { get; set; }     // yyyy-MM-dd HH:mm:ss，用于“最近使用”排序

        // 其它协议端点（同一账号密码）
        public bool UseFtp { get; set; }
        public bool FtpTls { get; set; }
        public int FtpPort { get; set; }
        public string FtpRoot { get; set; }
        public bool UseSftp { get; set; }
        public int SftpPort { get; set; }
        public string SftpRoot { get; set; }
        public string SftpHostKey { get; set; }   // SHA-256 指纹；首次连接 TOFU 保存，之后变更即拒绝
        public bool UseDav { get; set; }
        public int DavPort { get; set; }
        public string DavRoot { get; set; }

        // 运行时探测结果（不持久化）
        [NonSerialized] public string Kind = "";
        [NonSerialized] public string OpenPorts = "";

        public Device()
        {
            FtpPort = 21; SftpPort = 22; DavPort = 80;
            FtpRoot = ""; SftpRoot = ""; DavRoot = ""; SftpHostKey = "";
        }

        public Device Clone()
        {
            return (Device)MemberwiseClone();
        }

        public string ProtocolText()
        {
            List<string> p = new List<string>();
            if (!string.IsNullOrEmpty(LastShare) || (!UseFtp && !UseSftp && !UseDav)) p.Add("SMB");
            if (UseFtp) p.Add(FtpTls ? "FTPS" : "FTP");
            if (UseSftp) p.Add("SFTP");
            if (UseDav) p.Add("WebDAV");
            return string.Join("、", p.ToArray());
        }
    }

    // 路径安全：用户输入的“目标子目录/新文件夹名”只能作为相对路径使用，
    // 不能是绝对路径、盘符路径，也不能包含 .. 段。
    public static class PathUtil
    {
        public static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return false; }
        }

        public static string NormalizeRelative(string rel, out string error)
        {
            error = "";
            rel = (rel ?? "").Replace('/', '\\').Trim();
            if (rel.Length == 0) return "";
            if (Path.IsPathRooted(rel))
            {
                error = Lang.T("不能使用绝对路径或盘符路径");
                return "";
            }
            string[] parts = rel.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "";
            foreach (string p in parts)
            {
                if (p == "." || p == "..")
                {
                    error = Lang.T("路径中不能包含 . 或 ..");
                    return "";
                }
                if (p.IndexOf(':') >= 0 || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    error = Lang.T("路径中包含非法字符：") + p;
                    return "";
                }
            }
            return string.Join("\\", parts);
        }

        public static string SafeLeafName(string name, out string error)
        {
            error = "";
            name = (name ?? "").Trim();
            if (name.Length == 0) { error = Lang.T("名称不能为空"); return ""; }
            if (name == "." || name == ".." || Path.IsPathRooted(name) ||
                name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0 ||
                name.IndexOf(':') >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = Lang.T("名称只能是单个文件夹名，不能包含路径分隔符、盘符或 ..");
                return "";
            }
            return name;
        }

        // 打包/逐文件传输时保留根目录名；选中 C:\ 时用 C 作为根名，避免生成以 / 开头的归档条目。
        public static string RootName(string path)
        {
            string s = (path ?? "").TrimEnd('\\', '/');
            string n = Path.GetFileName(s);
            if (!string.IsNullOrEmpty(n)) return n;
            string root = Path.GetPathRoot(s);
            if (!string.IsNullOrEmpty(root))
            {
                string d = root.TrimEnd('\\', '/').Replace(":", "");
                if (!string.IsNullOrEmpty(d)) return d;
            }
            return "folder";
        }
    }

    public class Cfg
    {
        public static string LastError = "";
        public static event Action<string> SaveFailed;
        private static readonly object saveLock = new object();

        public List<Device> Devices { get; set; }
        public int Threads { get; set; }
        public int Retry { get; set; }
        public int WaitSec { get; set; }
        public int Conflict { get; set; }       // 0 覆盖 1 跳过 2 重命名 3 每次询问
        public int SpeedKBps { get; set; }      // 0 = 不限速
        public bool NativeDir { get; set; }     // 目录也逐文件传（所有协议可暂停/续传）
        public string LastReceiver { get; set; }
        public string ReceiveDir { get; set; }
        public bool TrayTipShown { get; set; }   // 托盘提示只弹一次
        public string Language { get; set; }

        public Cfg()
        {
            Devices = new List<Device>();
            Threads = 8;
            Retry = 1;
            WaitSec = 1;
            Conflict = 3;
            SpeedKBps = 0;
            NativeDir = true;
            LastReceiver = "";
            ReceiveDir = "";
            TrayTipShown = false;
            Language = "";
        }

        public static string Dir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanTransfer");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string PathFile { get { return Path.Combine(Dir, "config.json"); } }

        public static Cfg Load()
        {
            Cfg c = new Cfg();
            c.Devices.Clear();
            bool hadConfig = File.Exists(PathFile);
            try
            {
                if (hadConfig)
                {
                    string json = File.ReadAllText(PathFile, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null)
                    {
                        object th = Pick(root, "threads");
                        c.Threads = IntValue(th, c.Threads, 1, 64);
                        object rt = Pick(root, "retry");
                        c.Retry = IntValue(rt, c.Retry, 0, 5);
                        object w = Pick(root, "waitsec");
                        if (w == null) w = Pick(root, "wait");
                        c.WaitSec = IntValue(w, c.WaitSec, 0, 30);
                        object cf = Pick(root, "conflict");
                        c.Conflict = IntValue(cf, c.Conflict, 0, 3);
                        object sk = Pick(root, "speedkbps");
                        c.SpeedKBps = IntValue(sk, c.SpeedKBps, 0, 1000000);
                        c.NativeDir = Pick(root, "nativedir") == null ? true : Bool(root, "nativedir");
                        c.LastReceiver = Str(root, "lastreceiver");
                        c.ReceiveDir = Str(root, "receivedir");
                        c.TrayTipShown = Pick(root, "traytipshown") == null ? hadConfig : Bool(root, "traytipshown");
                        c.Language = Str(root, "language");

                        object devs = Pick(root, "devices");
                        if (devs is System.Collections.ArrayList)
                        {
                            foreach (object o in (System.Collections.ArrayList)devs)
                            {
                                Dictionary<string, object> dd = o as Dictionary<string, object>;
                                if (dd == null) continue;
                                Device d = new Device();
                                d.Name = Str(dd, "name");
                                d.Ip = Str(dd, "ip");
                                d.User = Str(dd, "user");
                                d.Pwd = Str(dd, "pwd");
                                string ls = Str(dd, "lastshare");
                                d.LastShare = ls == "" ? Str(dd, "last_share") : ls;
                                d.LastUsed = Str(dd, "lastused");
                                d.UseFtp = Bool(dd, "useftp");
                                d.FtpTls = Bool(dd, "ftptls");
                                int fp; if (int.TryParse(Str(dd, "ftpport"), out fp) && fp > 0) d.FtpPort = fp;
                                d.FtpRoot = Str(dd, "ftproot");
                                d.UseSftp = Bool(dd, "usesftp");
                                int sp; if (int.TryParse(Str(dd, "sftpport"), out sp) && sp > 0) d.SftpPort = sp;
                                d.SftpRoot = Str(dd, "sftproot");
                                d.SftpHostKey = Str(dd, "sftphostkey");
                                d.UseDav = Bool(dd, "usedav");
                                int dp; if (int.TryParse(Str(dd, "davport"), out dp) && dp > 0) d.DavPort = dp;
                                d.DavRoot = Str(dd, "davroot");
                                if (string.IsNullOrEmpty(d.Ip)) continue;
                                if (string.IsNullOrEmpty(d.Name)) d.Name = d.Ip;
                                c.Devices.Add(d);
                            }
                        }
                    }
                }
            }
            catch { }
            // 首次启动不预置任何设备：分发包里绝不能带开发机的内网地址和口令。
            foreach (Device d in c.Devices)
            {
                if (string.IsNullOrEmpty(d.Name)) d.Name = d.Ip;
            }
            return c;
        }

        private static object Pick(Dictionary<string, object> d, string key)
        {
            string k = key.Replace("_", "").ToLower();
            foreach (KeyValuePair<string, object> kv in d)
            {
                if (kv.Key.Replace("_", "").ToLower() == k) return kv.Value;
            }
            return null;
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object o = Pick(d, key);
            return o == null ? "" : o.ToString();
        }

        private static bool Bool(Dictionary<string, object> d, string key)
        {
            object o = Pick(d, key);
            if (o == null) return false;
            if (o is bool) return (bool)o;
            string s = o.ToString().Trim().ToLowerInvariant();
            return s == "true" || s == "1";
        }

        private static int IntValue(object o, int fallback, int min, int max)
        {
            if (o == null) return fallback;
            int v;
            if (!int.TryParse(o.ToString(), out v)) return fallback;
            if (v < min) v = min;
            if (v > max) v = max;
            return v;
        }

        public void Save()
        {
            lock (saveLock)
            {
                string tmp = PathFile + ".tmp";
                try
                {
                    var copy = new Cfg();
                    copy.Threads = Threads; copy.Retry = Retry; copy.WaitSec = WaitSec;
                    copy.Conflict = Conflict; copy.SpeedKBps = SpeedKBps;
                    copy.NativeDir = NativeDir; copy.LastReceiver = LastReceiver;
                    copy.ReceiveDir = ReceiveDir; copy.TrayTipShown = TrayTipShown; copy.Language = Language;
                    copy.Devices = new List<Device>();
                    foreach (Device d in Devices) copy.Devices.Add(d.Clone());
                    // 落盘前加密
                    foreach (Device d in copy.Devices)
                    {
                        if (!string.IsNullOrEmpty(d.Pwd) && !d.Pwd.StartsWith("dpapi:"))
                            d.Pwd = Crypto.Enc(d.Pwd);
                    }
                    string json = new JavaScriptSerializer().Serialize(copy);
                    File.WriteAllText(tmp, json, Encoding.UTF8);
                    // 先写临时文件再替换，避免断电/崩溃留下截断的 config.json。
                    try
                    {
                        if (File.Exists(PathFile))
                            File.Replace(tmp, PathFile, PathFile + ".bak");
                        else
                            File.Move(tmp, PathFile);
                    }
                    catch
                    {
                        // 某些文件系统不支持 Replace；退化为覆盖写，但不再直接写正式文件。
                        File.Copy(tmp, PathFile, true);
                        try { File.Delete(tmp); } catch { }
                    }
                    // 内存里也保持密文
                    foreach (Device d in Devices)
                    {
                        if (!string.IsNullOrEmpty(d.Pwd) && !d.Pwd.StartsWith("dpapi:"))
                            d.Pwd = Crypto.Enc(d.Pwd);
                    }
                    LastError = "";
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    try { MainForm.Trace("cfg:save-error " + ex); } catch { }
                    Action<string> h = SaveFailed;
                    if (h != null) { try { h(ex.Message); } catch { } }
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }

        public Device Find(string ip)
        {
            foreach (Device d in Devices) if (d.Ip == ip) return d;
            return null;
        }

        public void Upsert(Device dev)
        {
            Device old = Find(dev.Ip);
            if (old != null)
            {
                old.Name = dev.Name; old.User = dev.User;
                old.Pwd = dev.Pwd; old.LastShare = dev.LastShare; old.LastUsed = dev.LastUsed;
                old.UseFtp = dev.UseFtp; old.FtpTls = dev.FtpTls; old.FtpPort = dev.FtpPort; old.FtpRoot = dev.FtpRoot;
                old.UseSftp = dev.UseSftp; old.SftpPort = dev.SftpPort; old.SftpRoot = dev.SftpRoot;
                old.SftpHostKey = dev.SftpHostKey;
                old.UseDav = dev.UseDav; old.DavPort = dev.DavPort; old.DavRoot = dev.DavRoot;
            }
            else Devices.Add(dev);
            Save();
        }
    }

    public static class Crypto
    {
        public static string Enc(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(plain);
                byte[] enc = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
                return "dpapi:" + Convert.ToBase64String(enc);
            }
            catch { return plain; }
        }

        public static string Dec(string token)
        {
            if (string.IsNullOrEmpty(token)) return "";
            if (!token.StartsWith("dpapi:")) return token;
            try
            {
                byte[] raw = Convert.FromBase64String(token.Substring(6));
                byte[] data = ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(data);
            }
            catch { return ""; }
        }

        public static string Plain(Device d)
        {
            return d == null ? "" : Dec(d.Pwd);
        }
    }

    // 传输过程中的全局节流/暂停：同一时刻只有一个传输引擎，用静态开关最省事
    public static class FlowControl
    {
        public static volatile bool Paused;
        public static volatile bool Abort;
        public static int LimitKBps;

        public static void Reset()
        {
            Paused = false; Abort = false;
        }

        // 每写一块调用一次；暂停时原地等，限速时按块大小睡够时间
        public static void Wait(long bytes)
        {
            while (Paused && !Abort) Thread.Sleep(120);
            if (Abort || LimitKBps <= 0 || bytes <= 0) return;
            long ms = bytes * 1000L / (LimitKBps * 1024L);
            // 不能只睡 2 秒就返回：100 KB/s 传 1 MB 需要 10 秒，截断会把实际速度放大 5 倍。
            while (ms > 0 && !Abort)
            {
                if (Paused) { while (Paused && !Abort) Thread.Sleep(120); continue; }
                int slice = (int)Math.Min(ms, 2000);
                Thread.Sleep(slice);
                ms -= slice;
            }
        }
    }

    public enum ConflictAction { Overwrite = 0, Skip = 1, Rename = 2 }

    // Windows 7+ 任务栏进度条
    public static class TaskbarProgress
    {
        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
        private class TaskbarListClass { }

        [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
            void MarkFullscreenWindow(IntPtr hwnd, bool fFullscreen);
            void SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
            void SetProgressState(IntPtr hwnd, int tbpFlags);
        }

        private static ITaskbarList3 list;

        private static ITaskbarList3 Get()
        {
            if (list != null) return list;
            try
            {
                list = (ITaskbarList3)new TaskbarListClass();
                list.HrInit();
            }
            catch { list = null; }
            return list;
        }

        public static void Set(IntPtr hwnd, int percent)
        {
            try
            {
                ITaskbarList3 t = Get(); if (t == null) return;
                t.SetProgressState(hwnd, 2); // TBPF_NORMAL
                t.SetProgressValue(hwnd, (ulong)Math.Max(0, Math.Min(100, percent)), 100);
            }
            catch { }
        }

        public static void Paused(IntPtr hwnd, int percent)
        {
            try
            {
                ITaskbarList3 t = Get(); if (t == null) return;
                t.SetProgressState(hwnd, 8); // TBPF_PAUSED
                t.SetProgressValue(hwnd, (ulong)Math.Max(0, Math.Min(100, percent)), 100);
            }
            catch { }
        }

        public static void Clear(IntPtr hwnd)
        {
            try
            {
                ITaskbarList3 t = Get(); if (t == null) return;
                t.SetProgressState(hwnd, 0); // TBPF_NOPROGRESS
            }
            catch { }
        }

        public static void Error(IntPtr hwnd)
        {
            try
            {
                ITaskbarList3 t = Get(); if (t == null) return;
                t.SetProgressState(hwnd, 4); // TBPF_ERROR
                t.SetProgressValue(hwnd, 100, 100);
            }
            catch { }
        }
    }

    // =====================================================================
    // 命令行
    // =====================================================================
    public class ProcResult
    {
        public int Code;
        public string Out;
    }

    public static class Cmd
    {
        public static ProcResult Run(string exe, string args, int timeoutSec)
        {
            ProcResult r = new ProcResult();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardInput = true;   // 立刻关闭 stdin：net use 若想交互式要密码会直接拿到 EOF，不会卡住
                psi.StandardOutputEncoding = Encoding.GetEncoding(936);
                psi.StandardErrorEncoding = Encoding.GetEncoding(936);
                Process p = Process.Start(psi);
                try { p.StandardInput.Close(); }
                catch { }
                StringBuilder sb = new StringBuilder();
                StringWriter sw = new StringWriter(sb);
                Thread t1 = new Thread(delegate()
                {
                    try { sw.Write(p.StandardOutput.ReadToEnd()); }
                    catch { }
                });
                t1.IsBackground = true; t1.Start();
                string err = "";
                try { err = p.StandardError.ReadToEnd(); }
                catch { }
                bool done = p.WaitForExit(timeoutSec * 1000);
                if (!done) { try { p.Kill(); } catch { } }
                t1.Join(1200);
                r.Code = done ? p.ExitCode : -1;
                r.Out = sb.ToString() + err;
            }
            catch (Exception e)
            {
                r.Code = -2; r.Out = e.Message;
            }
            return r;
        }
    }

    // =====================================================================
    // 网络与共享
    // =====================================================================
    public static class NetUtil
    {
        public static string Unc(string ip, string share)
        {
            return "\\\\" + ip + "\\" + share;
        }

        public static bool IsMounted(string ip, string share)
        {
            if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(share)) return false;
            ProcResult r = Cmd.Run("net", "use", 20);
            if (r.Code != 0) return false;
            return r.Out.ToLower().Contains(Unc(ip, share).ToLower());
        }

        public static bool Mount(string ip, string share, string user, string pwd, out string msg, Action<string> log)
        {
            string used;
            return MountEx(ip, share, user, pwd, out msg, out used, log);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NETRESOURCE
        {
            public int dwScope;
            public int dwType;
            public int dwDisplayType;
            public int dwUsage;
            public string lpLocalName;
            public string lpRemoteName;
            public string lpProvider;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetAddConnection2(ref NETRESOURCE lpNetResource,
            string lpPassword, string lpUsername, int dwFlags);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetCancelConnection2(string lpName, int dwFlags, bool fForce);

        private const int RESOURCETYPE_DISK = 1;
        private const int CONNECT_TEMPORARY = 0x00000004;
        private const int ERROR_SESSION_CREDENTIAL_CONFLICT = 1219;

        // 不再走 net use：命令行参数会进进程列表，等于把密码明文交出去。
        private static int ConnectShare(string ip, string share, string user, string pwd)
        {
            NETRESOURCE nr = new NETRESOURCE();
            nr.dwType = RESOURCETYPE_DISK;
            nr.lpRemoteName = Unc(ip, share);
            string password = string.IsNullOrEmpty(user)
                ? (string.IsNullOrEmpty(pwd) ? null : pwd)
                : (pwd ?? "");                 // 指定了账号但密码为空：显式传空串
            string username = string.IsNullOrEmpty(user) ? null : user;
            return WNetAddConnection2(ref nr, password, username, CONNECT_TEMPORARY);
        }

        private static void DisconnectShare(string ip, string share)
        {
            try { WNetCancelConnection2(Unc(ip, share), 0, true); }
            catch { }
        }

        // 带共享名兜底：管理共享（如 F$）已被关闭时，自动尝试去掉 $ 的同名普通共享。
        // usedShare 返回最终实际挂上的共享名（兜底发生时与入参不同）。
        public static bool MountEx(string ip, string share, string user, string pwd, out string msg, out string usedShare, Action<string> log)
        {
            usedShare = share;
            if (IsMounted(ip, share)) { msg = Lang.T("已连接"); return true; }

            Func<string, int> attempt = delegate(string sh)
            {
                return ConnectShare(ip, sh, user, pwd);
            };

            int code = attempt(share);
            if (code == ERROR_SESSION_CREDENTIAL_CONFLICT)
            {
                if (log != null) log(Lang.T("检测到已有其它凭据连接（1219），清理旧连接后重试"));
                // 先只断目标共享，避免误伤同一台机器上的其它映射
                DisconnectShare(ip, share);
                code = attempt(share);
                if (code == ERROR_SESSION_CREDENTIAL_CONFLICT)
                {
                    // 同一服务器上还有用别的账号连着的共享，才清这台 IP 的连接
                    Cmd.Run("net", "use \\\\" + ip + " /delete /y", 25);
                    code = attempt(share);
                }
            }

            // 兜底：以 $ 结尾的管理共享挂载失败，找同名普通共享（F$ -> F）。
            // 枚举列表为空（对方限制了枚举）时，也直接试一次去 $ 的名字。
            if (code != 0 && share.EndsWith("$"))
            {
                string alt = share.TrimEnd('$');
                List<string> listed = Shares(ip);
                bool listedAlt = listed.Exists(delegate(string s) { return string.Equals(s, alt, StringComparison.OrdinalIgnoreCase); });
                if (alt != "" && (listedAlt || listed.Count == 0))
                {
                    if (log != null)
                        log(listedAlt
                            ? Lang.T("共享 ") + share + Lang.T(" 不可用，自动改用同名共享 ") + alt
                            : Lang.T("共享 ") + share + Lang.T(" 挂载失败，试一次同名共享 ") + alt);
                    int code2 = attempt(alt);
                    if (code2 == 0)
                    {
                        usedShare = alt;
                        msg = Lang.T("已连接");
                        return true;
                    }
                    code = code2;
                }
            }

            msg = code == 0 ? Lang.T("已连接") : new Win32Exception(code).Message + Lang.T("（错误 ") + code + "）";
            return code == 0;
        }

        // 枚举对方机器上列出的共享名（net view \\ip）
        public static List<string> Shares(string ip)
        {
            List<string> res = new List<string>();
            ProcResult r = Cmd.Run("net", "view \\" + ip, 25);
            if (r.Code != 0) return res;
            bool pastHeader = false;
            foreach (string line in r.Out.Split('\n'))
            {
                if (line.Contains("----")) { pastHeader = true; continue; }
                if (!pastHeader) continue;
                string t = line.Trim();
                if (t == "") continue;
                string[] parts = t.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) res.Add(parts[0]);
            }
            return res;
        }

        // 只读探测：在共享根写一个临时探针文件并删除；返回是否具备写入权限。
        public static bool ProbeWrite(string uncRoot, out string msg)
        {
            msg = "";
            if (string.IsNullOrEmpty(uncRoot)) { msg = Lang.T("目标路径为空"); return false; }
            string probeDir = Path.Combine(uncRoot, ".lt_probe_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(probeDir);
                string probeFile = Path.Combine(probeDir, "p.bin");
                File.WriteAllBytes(probeFile, new byte[] { 1 });
                File.Delete(probeFile);
                Directory.Delete(probeDir);
                return true;
            }
            catch (Exception ex)
            {
                try { if (Directory.Exists(probeDir)) Directory.Delete(probeDir, true); } catch { }
                msg = NetError.Friendly(ex.Message);
                return false;
            }
        }

        // 凭据自动尝试：先已保存凭据 → 当前 Windows 登录身份 → Guest 空密码；
        // 全部失败才交给调用方弹凭据框。不猜常见密码，避免把对方账号试到锁定。
        public static bool AutoMount(string ip, string share, string user, string pwd,
            out string usedShare, out string msg, out string lastTry, out bool readOnly, Action<string> log)
        {
            usedShare = share; msg = ""; lastTry = ""; readOnly = false;
            List<string> labels = new List<string>();
            List<string> users = new List<string>();
            List<string> pwds = new List<string>();

            if (!string.IsNullOrEmpty(user) || !string.IsNullOrEmpty(pwd))
            {
                labels.Add(Lang.T("已保存凭据")); users.Add(user); pwds.Add(pwd);
            }
            labels.Add(Lang.T("当前 Windows 登录身份")); users.Add(""); pwds.Add("");
            labels.Add(Lang.T("Guest 空密码")); users.Add("Guest"); pwds.Add("");

            int roIndex = -1; string roShare = ""; string roReason = "";
            for (int i = 0; i < labels.Count; i++)
            {
                string us = users[i], pw = pwds[i];
                string m, used;
                if (MountEx(ip, share, us, pw, out m, out used, log))
                {
                    // 连上不等于能传：传输必须可写，只读连接视为未成功，继续试下一组
                    string wmsg;
                    if (ProbeWrite(Unc(ip, used), out wmsg))
                    {
                        usedShare = used;
                        msg = m;
                        if (i > 0 && log != null) log(Lang.T("[凭据] 用「") + labels[i] + Lang.T("」连接成功（可写）"));
                        return true;
                    }
                    if (log != null) log(Lang.T("[凭据] 「") + labels[i] + Lang.T("」能连上但只读：") + wmsg);
                    if (roIndex < 0) { roIndex = i; roShare = used; roReason = wmsg; }
                    Unmount(ip, used);
                    lastTry = labels[i];
                    continue;
                }
                lastTry = labels[i];
                if (log != null) log(Lang.T("[凭据] 「") + labels[i] + Lang.T("」连接失败：") + NetError.Friendly(m));
                // 机器本身不可达就不用再换凭据试了
                bool unreachable = m.Contains("53 ") || m.Contains("51 ") || m.Contains("67 ")
                    || m.ToLower().Contains("network path") || m.Contains(Lang.T("找不到网络"));
                if (unreachable) break;
                // 换下一组凭据前清掉可能残留的半截会话
                Cmd.Run("net", "use \\\\" + ip + " /delete /y", 20);
            }

            // 至少有一个能连上但只读：把会话重新挂起来，让界面还能浏览，同时明确告知不能传输
            if (roIndex >= 0)
            {
                string m2, used2;
                MountEx(ip, share, users[roIndex], pwds[roIndex], out m2, out used2, null);
                usedShare = roShare;
                readOnly = true;
                msg = Lang.T("能连上，但没有写入权限：") + roReason + Lang.T("\n请在目标机开启写权限（关闭“仅来宾”访问、共享权限给到更改/完全控制）。");
                return false;
            }

            msg = labels.Count > 1
                ? Lang.T("已自动尝试：已保存凭据、当前 Windows 登录身份、Guest 空密码，均未成功。请手动输入账号密码。")
                : Lang.T("连接失败：") + NetError.Friendly(lastTry);
            return false;
        }

        public static void Unmount(string ip, string share)
        {
            Cmd.Run("net", "use \"" + Unc(ip, share) + "\" /delete /y", 25);
        }

        public static string NetbiosName(string ip, int timeout)
        {
            ProcResult r = Cmd.Run("nbtstat", "-A " + ip, timeout);
            if (r.Code != 0) return "";
            foreach (string line in r.Out.Split('\n'))
            {
                if (line.Contains("<00>") && line.ToUpper().Contains("UNIQUE"))
                {
                    string[] parts = line.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && !parts[0].StartsWith("MAC")) return parts[0];
                }
            }
            return "";
        }

        public static string LocalIpv4(out string mask)
        {
            mask = null;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.") || ip.StartsWith("127.")) continue;
                        mask = ua.IPv4Mask == null ? "255.255.255.0" : ua.IPv4Mask.ToString();
                        return ip;
                    }
                }
            }
            catch { }
            return null;
        }

        public static List<string> SubnetHosts(string ip, string mask)
        {
            List<string> list = new List<string>();
            string[] p = ip.Split('.');
            string[] m = (mask ?? "255.255.255.0").Split('.');
            if (p.Length != 4 || m.Length != 4) return list;
            if (m[0] != "255" || m[1] != "255") { m[0] = "255"; m[1] = "255"; m[2] = "255"; m[3] = "0"; }
            int a = int.Parse(p[0]), b = int.Parse(p[1]), c = int.Parse(p[2]);
            int segs = (m[2] == "255") ? 1 : 256;
            for (int x = 0; x < segs; x++)
            {
                int cc = (m[2] == "255") ? c : x;
                for (int y = 1; y < 255; y++)
                {
                    string cand = a + "." + b + "." + cc + "." + y;
                    if (cand != ip) list.Add(cand);
                }
            }
            return list;
        }

        public static bool Probe445(string ip, int timeoutMs)
        {
            AddressFamily fam = ip != null && ip.IndexOf(':') >= 0 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            Socket s = new Socket(fam, SocketType.Stream, ProtocolType.Tcp);
            s.Blocking = true;
            try
            {
                IAsyncResult ar = s.BeginConnect(ip, 445, null, null);
                bool ok = ar.AsyncWaitHandle.WaitOne(timeoutMs, false);
                if (!ok) return false;
                try { s.EndConnect(ar); return true; }
                catch { return false; }
            }
            finally { try { s.Close(); } catch { } }
        }

        public static List<string> ScanHosts(string mask, Action<int, int> progress)
        {
            string localIp = LocalIpv4(out mask);
            if (localIp == null) return new List<string>();
            string useMask;
            string lip = LocalIpv4(out useMask);
            List<string> hosts = SubnetHosts(lip, useMask);
            List<string> found = new List<string>();
            object locker = new object();
            int index = 0;
            int total = hosts.Count;
            int workers = 48;
            List<Thread> threads = new List<Thread>();
            for (int w = 0; w < workers; w++)
            {
                Thread t = new Thread(delegate()
                {
                    while (true)
                    {
                        int i;
                        lock (locker) { i = index++; }
                        if (i >= hosts.Count) break;
                        if (Probe445(hosts[i], 700))
                        {
                            lock (locker) found.Add(hosts[i]);
                        }
                        if (progress != null && i % 16 == 0) progress(i, total);
                    }
                });
                t.IsBackground = true;
                threads.Add(t);
                t.Start();
            }
            foreach (Thread t in threads) t.Join();
            found.Sort(delegate(string x, string y)
            {
                string[] a = x.Split('.'), b = y.Split('.');
                for (int i = 0; i < 4; i++)
                {
                    int d = int.Parse(a[i]) - int.Parse(b[i]);
                    if (d != 0) return d;
                }
                return 0;
            });
            return found;
        }
    }

    // =====================================================================
    // 错误信息人话化
    // =====================================================================
    public static class NetError
    {
        public static string Friendly(Exception ex)
        {
            if (ex == null) return Lang.T("未知错误");
            return Friendly(ex.Message);
        }

        public static string Friendly(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return Lang.T("未知错误");
            string s = raw;
            string low = s.ToLower();
            if (s.Contains("1219") || low.Contains("multiple connections") || s.Contains(Lang.T("多重连接")))
                return Lang.T("已有其它账号连着这台机器，已自动清理重试；若仍失败，请断开旧连接或重启后再试。");
            if (s.Contains("1326") || low.Contains("login failure") || low.Contains(Lang.T("登录失败")))
                return Lang.T("用户名或密码不正确，请重新输入。");
            if (s.Contains("1327") || low.Contains("account restricted"))
                return Lang.T("账号被限制，无法登录，请检查对方账号权限。");
            if (s.Contains("53 ") || s.Contains("51 ") || low.Contains("network path not found") || low.Contains(Lang.T("找不到网络路径")))
                return Lang.T("找不到对方机器：IP 不对、不在同一网段，或对方已关机、防火墙拦截。");
            if (low.Contains("timeout") || low.Contains("timed out"))
                return Lang.T("连接超时：对方没响应，可能是关机、防火墙拦截或链路太差。");
            if (low.Contains("refused") || low.Contains(Lang.T("拒绝连接")))
                return Lang.T("对方端口拒绝连接：对应服务没开，或端口被防火墙拦截。");
            if (s.Contains("401") || s.Contains("403") || low.Contains("unauthorized") || low.Contains("forbidden"))
                return Lang.T("认证失败：账号密码或访问权限不对。");
            if (low.Contains("not found") || s.Contains("404"))
                return Lang.T("远端路径不存在。");
            if (low.Contains("broken pipe") || low.Contains("connection reset"))
                return Lang.T("连接被中断：链路不稳定或对方主动断开，可重试。");
            if (s.Contains("0x00000005") || low.Contains("access is denied") || s.Contains(Lang.T("拒绝访问")))
                return Lang.T("访问被拒绝：当前账号在目标机上没有写入权限（可能是只读共享、仅来宾模式或账号受限）。");
            if (s.Contains("67 ") || low.Contains("network name cannot be found") || low.Contains(Lang.T("找不到网络名")))
                return Lang.T("对方共享名不存在：该共享可能已被关闭，或共享名填写有误。");
            return s.Trim();
        }
    }

    // =====================================================================
    // 多端口探测与设备类型识别
    // =====================================================================
    public class HostProbe
    {
        public string Ip;
        public Dictionary<int, bool> Ports = new Dictionary<int, bool>();
    }

    public static class PortProbe
    {
        public static readonly int[] WellKnownPorts = new int[] { 445, 21, 22, 80, 443 };

        public static Dictionary<int, bool> ProbeAll(string ip, int timeoutMs)
        {
            Dictionary<int, bool> res = new Dictionary<int, bool>();
            foreach (int p in WellKnownPorts) res[p] = ProbeOne(ip, p, timeoutMs);
            return res;
        }

        public static bool ProbeOne(string ip, int port, int timeoutMs)
        {
            AddressFamily fam = ip != null && ip.IndexOf(':') >= 0 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            Socket s = null;
            IAsyncResult ar = null;
            try
            {
                s = new Socket(fam, SocketType.Stream, ProtocolType.Tcp);
                s.Blocking = true;
                ar = s.BeginConnect(ip, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false)) return false;
                try { s.EndConnect(ar); return true; }
                catch { return false; }
            }
            catch { return false; }
            finally
            {
                if (ar != null) { try { ar.AsyncWaitHandle.Close(); } catch { } }
                if (s != null) { try { s.Close(); } catch { } }
            }
        }

        public static string Kind(Dictionary<int, bool> ports)
        {
            if (ports == null) return Lang.T("未知");
            if (ports.ContainsKey(445) && ports[445]) return "Windows/SMB";
            if (ports.ContainsKey(22) && ports[22]) return "Linux/SSH";
            if (ports.ContainsKey(21) && ports[21]) return "FTP";
            if ((ports.ContainsKey(80) && ports[80]) || (ports.ContainsKey(443) && ports[443])) return Lang.T("Web/路由器");
            return Lang.T("未知");
        }

        public static string OpenPortsText(Dictionary<int, bool> ports)
        {
            if (ports == null) return "";
            List<string> l = new List<string>();
            foreach (KeyValuePair<int, bool> kv in ports)
                if (kv.Value) l.Add(kv.Key.ToString());
            return string.Join("/", l.ToArray());
        }

        public static List<HostProbe> ScanSubnet(Action<int, int> progress)
        {
            return ScanSubnet(progress, null);
        }

        public static List<HostProbe> ScanSubnet(Action<int, int> progress, Func<bool> cancel)
        {
            string mask;
            string local = NetUtil.LocalIpv4(out mask);
            List<string> hosts = NetUtil.SubnetHosts(local, mask);
            List<HostProbe> res = new List<HostProbe>();
            object locker = new object();
            int index = 0, total = hosts.Count;
            List<Thread> threads = new List<Thread>();
            for (int w = 0; w < 48; w++)
            {
                Thread t = new Thread(delegate()
                {
                    while (true)
                    {
                        if (cancel != null && cancel()) break;
                        int i;
                        lock (locker) { i = index++; }
                        if (i >= hosts.Count) break;
                        try
                        {
                            Dictionary<int, bool> ports = ProbeAll(hosts[i], 700);
                            bool any = false;
                            foreach (KeyValuePair<int, bool> kv in ports) if (kv.Value) { any = true; break; }
                            if (any)
                            {
                                HostProbe h = new HostProbe();
                                h.Ip = hosts[i]; h.Ports = ports;
                                lock (locker) res.Add(h);
                            }
                        }
                        catch { } // 单台主机探测失败不能终止整轮扫描
                        if (progress != null && i % 16 == 0) progress(i, total);
                    }
                });
                t.IsBackground = true;
                threads.Add(t);
                t.Start();
            }
            foreach (Thread t in threads) t.Join();
            if (cancel != null && cancel()) return res;
            if (progress != null) progress(total, total);
            return res;
        }
    }

    // =====================================================================
    // 体积扫描
    // =====================================================================
    public static class SizeScan
    {
        public static void Scan(string path, out long bytes, out int files, out int dirs)
        {
            bool cut;
            Scan(path, out bytes, out files, out dirs, DateTime.MaxValue, out cut);
        }

        // deadline：到点就收工（超大目录会走很久，界面不能等它）；cut=true 表示没走完
        public static void Scan(string path, out long bytes, out int files, out int dirs, DateTime deadline, out bool cut)
        {
            bytes = 0; files = 0; dirs = 0; cut = false;
            Stack<string> stack = new Stack<string>();
            stack.Push(path);
            int step = 0;
            while (stack.Count > 0)
            {
                if ((++step & 0xFF) == 0 && DateTime.UtcNow > deadline) { cut = true; return; }
                string d = stack.Pop();
                try { if (PathUtil.IsReparsePoint(d)) continue; } catch { continue; }
                try
                {
                    foreach (string entry in Directory.EnumerateFileSystemEntries(d))
                    {
                        try
                        {
                            FileAttributes attr = File.GetAttributes(entry);
                            if ((attr & FileAttributes.ReparsePoint) != 0) continue; // 不跟 junction/symlink
                            if ((attr & FileAttributes.Directory) != 0)
                            {
                                dirs++;
                                stack.Push(entry);
                            }
                            else
                            {
                                files++;
                                bytes += new FileInfo(entry).Length;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        // 只统计“已经写完并落定”的文件：最近 quietSeconds 秒内还在被写入的文件不算
        public static void ScanSettled(string path, int quietSeconds,
            out long bytes, out int files, out string busyName, out long busySize)
        {
            bytes = 0; files = 0; busyName = ""; busySize = 0;
            DateTime cutoff = DateTime.Now.AddSeconds(-quietSeconds);
            DateTime deadline = DateTime.UtcNow.AddSeconds(30); // 兜底：最多统计 30 秒，避免卡死在超大目录
            DateTime newest = DateTime.MinValue;
            Stack<string> stack = new Stack<string>();
            stack.Push(path);
            int step = 0;
            while (stack.Count > 0)
            {
                if ((++step & 0xFF) == 0 && DateTime.UtcNow > deadline) break;
                string d = stack.Pop();
                try { if (PathUtil.IsReparsePoint(d)) continue; } catch { continue; }
                try
                {
                    foreach (string entry in Directory.EnumerateFileSystemEntries(d))
                    {
                        try
                        {
                            FileAttributes attr = File.GetAttributes(entry);
                            if ((attr & FileAttributes.ReparsePoint) != 0) continue; // 不跟 junction/symlink
                            if ((attr & FileAttributes.Directory) != 0) { stack.Push(entry); continue; }
                            FileInfo fi = new FileInfo(entry);
                            if (fi.LastWriteTime > cutoff)
                            {
                                if (fi.LastWriteTime > newest) { newest = fi.LastWriteTime; busyName = fi.Name; busySize = fi.Length; }
                            }
                            else { files++; bytes += fi.Length; }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
    }

    // =====================================================================
    // 任务与复制引擎
    // =====================================================================
    public class CopyTask
    {
        public string Src;
        public string Dst;
        public string DstFile;   // 单文件时的目标完整路径；目录时等于 Dst
        public bool IsDir;
        public long Size;
        public int Files;
        public long DoneBytes;
        public int DoneFiles;
        public ITransport T;     // 单文件使用的协议通道
        public string Rel;       // 相对该通道根目录的路径
        public int Streams = 1;  // 分块并行数
    }

    public class ProgressInfo
    {
        public double Percent;
        public long DoneBytes;
        public long TotalBytes;
        public int DoneFiles;
        public int TotalFiles;
        public double Speed;
        public double Eta;
        public bool Approx;        // 目录任务：进度按目标端已分配大小估算，不到收尾不显示 100%
        public string CurrentName; // 正在传的文件名
        public bool Writing;       // 目标端最近几秒内确实在写入（心跳）
    }

    public class TransferResult
    {
        public bool Ok = true;
        public bool Stopped;
        public double Elapsed;
        public long Bytes;
        public int Files;
        public string Error;
        public List<string> Failed = new List<string>();
    }

    public class CopyEngine
    {
        public List<CopyTask> Tasks = new List<CopyTask>();
        public int Threads = 8;
        public int Retry = 1;
        public int WaitSec = 1;
        public Action<string> Log;
        public Action<ProgressInfo> OnProgress;
        public int ConflictMode = 0;
        public Func<string, long, ConflictAction> OnConflict;
        public int SpeedKBps = 0;

        // 传输中动态换协议：候选协议池（含首选），失败后按测速排名依次切换
        public List<ITransport> Pool;
        public string Host;
        public bool ManySmall;

        private Process proc;
        private volatile bool stopped;
        private volatile CopyTask current;
        private volatile int curPct = -1;
        private long copiedBytes = 0;
        private volatile bool nativeCopy = false;
        private volatile string busyName = "";
        private DateTime taskStart = DateTime.Now;
        private long totalBytes, totalFiles;
        public TransferResult Result = new TransferResult();

        public void Stop()
        {
            stopped = true;
            FlowControl.Abort = true;
            FlowControl.Paused = false;
            try { if (proc != null && !proc.HasExited) proc.Kill(); }
            catch { }
        }

        public void Pause(bool pause)
        {
            FlowControl.Paused = pause;
        }

        private static long ScanDst(CopyTask t)
        {
            long b; int f, d;
            if (t.IsDir)
            {
                SizeScan.Scan(t.Dst, out b, out f, out d);
                return b;
            }
            try { return new FileInfo(t.DstFile).Length; }
            catch { return 0; }
        }

        private static int ScanDstFiles(CopyTask t)
        {
            if (!t.IsDir) { try { return File.Exists(t.DstFile) ? 1 : 0; } catch { return 0; } }
            long b; int f, d;
            SizeScan.Scan(t.Dst, out b, out f, out d);
            return f;
        }

        public TransferResult Run()
        {
            DateTime t0 = DateTime.Now;
            FlowControl.Reset();
            FlowControl.LimitKBps = SpeedKBps;
            totalBytes = 0; totalFiles = 0;
            foreach (CopyTask t in Tasks) { totalBytes += t.Size; totalFiles += t.Files; }
            if (totalBytes <= 0) totalBytes = 1;

            Thread watcher = new Thread(delegate() { Watch(); });
            watcher.IsBackground = true;
            watcher.Start();

            try
            {
                long aggDone = 0; int aggFiles = 0;
                foreach (CopyTask t in Tasks)
                {
                    if (stopped) { Result.Stopped = true; break; }
                    current = t;
                    taskStart = DateTime.Now;
                    if (!t.IsDir)
                    {
                        // 单文件：自带复制通道，能看到真实字节进度，也能真正续传
                        nativeCopy = true;
                        Interlocked.Exchange(ref copiedBytes, 0);
                        int rc1 = CopyOneFile(t);
                        t.DoneBytes = Math.Max(t.DoneBytes, Math.Min(Interlocked.Read(ref copiedBytes), t.Size));
                        t.DoneFiles = t.DoneBytes >= t.Size ? 1 : 0;
                        aggDone += t.DoneBytes; aggFiles += t.DoneFiles;
                        if (rc1 == 5) { Result.Stopped = true; break; }
                        if (rc1 >= 8 && !stopped) { Result.Ok = false; Result.Failed.Add(t.Src); if (Log != null) Log(Lang.T("复制失败：") + t.Src); }
                        continue;
                    }
                    nativeCopy = false;
                    long baseB = Math.Min(ScanDst(t), t.Size);
                    int baseF = Math.Min(ScanDstFiles(t), t.Files);
                    int rc = RunRobocopy(t);
                    long endB = Math.Min(ScanDst(t), t.Size);
                    int endF = Math.Min(ScanDstFiles(t), t.Files);
                    t.DoneBytes = Math.Max(baseB, endB);
                    t.DoneFiles = Math.Max(baseF, endF);
                    aggDone += t.DoneBytes; aggFiles += t.DoneFiles;
                    if (rc >= 8 && !stopped) { Result.Ok = false; Result.Failed.Add(t.Src + Lang.T("（目录）")); }
                    if (Log != null && rc >= 8) Log(Lang.T("robocopy 退出码 ") + rc + Lang.T("，存在失败项"));
                }
                Result.Elapsed = (DateTime.Now - t0).TotalSeconds;
                Result.Bytes = aggDone; Result.Files = aggFiles;
                if (Result.Stopped) Result.Ok = false;
                return Result;
            }
            finally
            {
                // 无论正常结束还是异常，都必须先让 watcher 退出，否则它会继续访问已失效的进度状态。
                stopped = true;
                try { watcher.Join(1500); } catch { }
                try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
            }
        }

        private void Watch()
        {
            DateTime last = DateTime.Now;
            long lastB = 0;
            double speed = 0;
            DateTime nextScan = DateTime.MinValue;
            long cachedBytes = 0; int cachedFiles = 0;
            while (!stopped)
            {
                long done = 0; int doneF = 0;
                CopyTask cur = current;
                DateTime scanStart = DateTime.Now;
                bool needScan = DateTime.Now >= nextScan;
                foreach (CopyTask t in Tasks)
                {
                    if (cur != null && t == cur)
                    {
                        int pct = curPct;
                        if (nativeCopy && !t.IsDir)
                        {
                            // 单文件用自带的复制通道，进度就是真实写入字节
                            long cb = Math.Min(Interlocked.Read(ref copiedBytes), t.Size);
                            done += cb;
                            doneF += cb >= t.Size ? 1 : 0;
                        }
                        else if (pct >= 0 && !t.IsDir)
                        {
                            // 单文件：用 robocopy 自己输出的百分比，准确且不需要访问网络
                            done += (long)(t.Size * Math.Min(100, pct) / 100.0);
                            doneF += pct >= 100 ? 1 : 0;
                        }
                        else if (needScan)
                        {
                            // 没有百分比可参考时，才去扫目标端（较慢，5 秒一次）
                            if (t.IsDir)
                            {
                                long sb; int sf; string bn; long bs;
                                SizeScan.ScanSettled(t.Dst, 10, out sb, out sf, out bn, out bs);
                                busyName = bn;
                                cachedBytes = Math.Min(t.Size, sb + (pct >= 0 ? (long)(bs * Math.Min(100, pct) / 100.0) : 0));
                                cachedFiles = Math.Min(t.Files, sf);
                            }
                            else
                            {
                                // 单文件刚开始那几秒 robocopy 还没报百分比，
                                // 而目标文件一创建长度就是满的，这时候不能采信扫描值
                                if ((DateTime.Now - taskStart).TotalSeconds < 8)
                                {
                                    cachedBytes = 0; cachedFiles = 0;
                                }
                                else
                                {
                                    long sz = ScanDst(t);
                                    cachedBytes = Math.Min(t.Size, sz);
                                    cachedFiles = sz >= t.Size ? 1 : 0;
                                }
                            }
                            done += cachedBytes; doneF += cachedFiles;
                        }
                        else { done += cachedBytes; doneF += cachedFiles; }
                    }
                    else { done += t.DoneBytes; doneF += t.DoneFiles; }
                }
                if (needScan) nextScan = DateTime.Now.AddSeconds(5);
                DateTime now = DateTime.Now;
                double dt = Math.Max(0.001, (now - last).TotalSeconds);
                double inst = (done - lastB) / dt;
                if (done >= lastB) speed = (speed <= 0) ? inst : (0.6 * speed + 0.4 * inst);
                last = now; lastB = done;

                ProgressInfo pi = new ProgressInfo();
                pi.DoneBytes = done; pi.TotalBytes = totalBytes;
                pi.DoneFiles = doneF; pi.TotalFiles = (int)totalFiles;
                pi.Percent = Math.Min(100.0, done * 100.0 / totalBytes);
                pi.Speed = speed;
                pi.Eta = speed > 5000 ? (totalBytes - done) / speed : 0;
                pi.Approx = (cur == null || cur.IsDir);
                try
                {
                    if (cur == null) pi.CurrentName = "";
                    else if (!string.IsNullOrEmpty(busyName)) pi.CurrentName = busyName;
                    else pi.CurrentName = Path.GetFileName(cur.Src.TrimEnd('\\'));
                }
                catch { pi.CurrentName = ""; }
                pi.Writing = false;
                try
                {
                    if (cur != null) pi.Writing = curPct >= 0 && !cur.IsDir;
                }
                catch { }
                if (OnProgress != null) OnProgress(pi);

                int sleepMs = 1200;
                double scanMs = (DateTime.Now - scanStart).TotalMilliseconds;
                if (scanMs > 1000) sleepMs = (int)Math.Min(10000, scanMs * 2);
                Thread.Sleep(sleepMs);
            }
        }

        // 组换协议链：首选 → 其他候选（按实测速度降序）→ 未测速的 → SMB 兜底排最后
        // 按通道实例去重，同一协议配置了多个端点也不会被合并
        private List<ITransport> BuildFailoverChain(ITransport first)
        {
            List<ITransport> chain = new List<ITransport>();
            if (first != null) chain.Add(first);
            if (Pool == null || Pool.Count == 0) return chain;

            List<string> ranked = BenchStore.RankedProtocols(Host, Pool, ManySmall);
            foreach (string name in ranked)
            {
                foreach (ITransport t in Pool)
                {
                    if (t.Name == name && !chain.Contains(t)) { chain.Add(t); break; }
                }
            }
            // 未测速或没进排序的通道补在后面；明文 FTP 不自动参与
            foreach (ITransport t in Pool)
            {
                if (t.Name == "FTP") continue;
                if (!chain.Contains(t)) chain.Add(t);
            }
            // SMB 永远排最后兜底（系统自带，不需要目标端额外服务）
            ITransport smb = null;
            foreach (ITransport t in chain) if (t.Name == "SMB") { smb = t; break; }
            if (smb != null && chain[chain.Count - 1] != smb)
            {
                chain.Remove(smb);
                chain.Add(smb);
            }
            return chain;
        }

        // 单文件复制：真实字节进度 + 断点续传 + 可选分块并行。返回 0 成功 / 1 跳过 / 5 被停止 / 8 失败
        private int CopyOneFile(CopyTask t)
        {
            try
            {
                FileInfo src = new FileInfo(t.Src);
                long total = src.Length;
                Interlocked.Exchange(ref copiedBytes, 0);

                // 走协议通道（SMB/FTP/SFTP/WebDAV 统一实现）
                if (t.T != null)
                {
                    if (Log != null)
                        Log(string.Format(Lang.T("> {0} 复制 {1}（{2}{3}）"), t.T.Name, src.Name,
                            MainForm.Human(total), t.Streams > 1 ? Lang.T("，分块 ") + t.Streams : ""));
                    List<ITransport> chain = BuildFailoverChain(t.T);
                    string lastErr = "";
                    for (int ci = 0; ci < chain.Count; ci++)
                    {
                        ITransport tr = chain[ci];
                        if (ci > 0 && Log != null)
                            Log(string.Format(Lang.T("[换协议] {0} 未能完成，改用 {1} 继续（已写入部分按偏移续传）"),
                                chain[ci - 1].Name, tr.Name));
                        CopyOutcome o = FileCopier.CopyFile(tr, t.Src, t.Rel,
                            tr.CanParallel ? t.Streams : 1,
                            delegate(long b) { Interlocked.Exchange(ref copiedBytes, b); },
                            delegate { return stopped; }, Log,
                            ci == 0 ? ConflictMode : 0, ci == 0 ? OnConflict : null);
                        if (o.Canceled) return 5;
                        if (o.Ok)
                        {
                            if (o.Skipped && Log != null) Log(Lang.T("同名文件已是最新，跳过：") + src.Name);
                            if (ci > 0 && Log != null) Log(Lang.T("[换协议] 由 ") + tr.Name + Lang.T(" 完成传输"));
                            Interlocked.Exchange(ref copiedBytes, total);
                            return o.Skipped ? 1 : 0;
                        }
                        lastErr = o.Error;
                        if (Log != null)
                            Log(Lang.T("[换协议] ") + tr.Name + Lang.T(" 失败：") + NetError.Friendly(o.Error));
                        if (stopped) return 5;
                    }
                    if (Log != null && chain.Count > 1)
                        Log(Lang.T("[换协议] 所有候选协议均失败，该文件记为失败项。") + (lastErr == "" ? "" : "（" + NetError.Friendly(lastErr) + "）"));
                    return 8;
                }

                if (Log != null) Log(string.Format(Lang.T("> 复制 {0}（{1}）"), src.Name, MainForm.Human(total)));
                try { Directory.CreateDirectory(t.Dst); } catch { }
                string dst = t.DstFile;

                long existing = 0;
                DateTime dstTime = DateTime.MinValue;
                bool dstExists = File.Exists(dst);
                if (dstExists)
                {
                    FileInfo di = new FileInfo(dst);
                    existing = di.Length;
                    dstTime = di.LastWriteTimeUtc;
                }

                // 已经完整复制过（大小一致且时间戳已按源对齐）
                if (dstExists && existing == total &&
                    Math.Abs((dstTime - src.LastWriteTimeUtc).TotalSeconds) <= 2)
                {
                    Interlocked.Exchange(ref copiedBytes, total);
                    if (Log != null) Log(Lang.T("同名文件已是最新，跳过：") + src.Name);
                    return 1;
                }

                // 目标比源短：从断点续写；其他情况一律从头覆盖
                long start = (dstExists && existing > 0 && existing < total) ? existing : 0;
                if (start > 0 && Log != null)
                    Log(string.Format(Lang.T("断点续传：从 {0} / {1} 继续"), MainForm.Human(start), MainForm.Human(total)));

                using (FileStream fin = new FileStream(t.Src, FileMode.Open, FileAccess.Read,
                           FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                using (FileStream fout = new FileStream(dst,
                           start > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write,
                           FileShare.None, 1 << 20, FileOptions.SequentialScan))
                {
                    if (start > 0) fin.Seek(start, SeekOrigin.Begin);
                    long done = start;
                    Interlocked.Exchange(ref copiedBytes, start);
                    byte[] buf = new byte[1 << 20];
                    DateTime lastFlush = DateTime.Now;
                    while (true)
                    {
                        if (stopped) { try { fout.Flush(); } catch { } return 5; }
                        int n = fin.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        fout.Write(buf, 0, n);
                        done += n;
                        Interlocked.Exchange(ref copiedBytes, done);
                        FlowControl.Wait(n);
                        if ((DateTime.Now - lastFlush).TotalSeconds >= 1)
                        {
                            try { fout.Flush(); } catch { }
                            lastFlush = DateTime.Now;
                        }
                    }
                    fout.Flush();
                    if (done != total)
                        throw new Exception(string.Format(Lang.T("源文件读取不完整：{0} / {1} 字节"), done, total));
                }
                try { File.SetLastWriteTimeUtc(dst, src.LastWriteTimeUtc); } catch { }
                Interlocked.Exchange(ref copiedBytes, total);
                return 0;
            }
            catch (Exception ex)
            {
                if (Log != null) Log(Lang.T("复制出错：") + NetError.Friendly(ex));
                return 8;
            }
        }

        private int RunRobocopy(CopyTask t)
        {
            string args;
            if (t.IsDir)
            {
                args = string.Format("\"{0}\" \"{1}\" /E /MT:{2} /R:{3} /W:{4} /DCOPY:DAT /COPY:DAT",
                    t.Src, t.Dst, Math.Max(1, Threads), Math.Max(0, Retry), Math.Max(0, WaitSec));
            }
            else
            {
                // 单文件：源给Lang.T("所在目录 + 文件名")，否则 robocopy 会把文件当目录报 267
                args = string.Format("\"{0}\" \"{1}\" \"{2}\" /MT:{3} /R:{4} /W:{5} /COPY:DAT",
                    Path.GetDirectoryName(t.Src), t.Dst,
                    Path.GetFileName(t.Src), Math.Max(1, Threads), Math.Max(0, Retry), Math.Max(0, WaitSec));
            }
            if (Log != null) Log("> robocopy " + args);
            curPct = -1;
            busyName = "";
            ProcessStartInfo psi = new ProcessStartInfo("robocopy", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.StandardOutputEncoding = Encoding.GetEncoding(936);
            proc = Process.Start(psi);
            try
            {
                Action<string> sink = delegate(string s)
                {
                    int p = ParsePercent(s);
                    if (p >= 0) { if (p > curPct) curPct = p; return; }   // 纯百分比行不入日志，避免刷屏
                    if (Log != null) Log(s);
                };
                ReadStream(proc.StandardOutput, sink);
                try { proc.WaitForExit(); } catch { }
                int rc = -1;
                try { rc = proc.ExitCode; } catch { }
                return rc;
            }
            finally
            {
                try { if (proc != null) proc.Dispose(); } catch { }
                proc = null;
            }
        }

        // 识别 robocopy 的进度行，如 "  45.3%"
        private static int ParsePercent(string s)
        {
            if (s == null) return -1;
            s = s.Trim();
            if (s.Length < 2 || s[s.Length - 1] != '%') return -1;
            string num = s.Substring(0, s.Length - 1).Trim();
            double v;
            if (!double.TryParse(num, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v)) return -1;
            if (v < 0 || v > 100) return -1;
            return (int)Math.Round(v);
        }

        private static void ReadStream(StreamReader sr, Action<string> log)
        {
            char[] buf = new char[4096];
            StringBuilder line = new StringBuilder();
            int n;
            while ((n = sr.Read(buf, 0, buf.Length)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    char c = buf[i];
                    if (c == '\r' || c == '\n')
                    {
                        if (line.Length > 0)
                        {
                            string s = line.ToString().Trim();
                            if (s.Length > 0 && log != null) log(s);
                            line.Length = 0;
                        }
                    }
                    else line.Append(c);
                }
            }
            if (line.Length > 0 && log != null) log(line.ToString());
        }
    }

    // =====================================================================
    // 打包
    // =====================================================================
    public static class Packer
    {
        public static string Pack(List<string> items, string fmt, Action<double> progress, Func<bool> isCanceled)
        {
            long total = 0;
            foreach (string it in items)
            {
                if (Directory.Exists(it)) { long b; int f, d; SizeScan.Scan(it, out b, out f, out d); total += b; }
                else if (File.Exists(it)) total += new FileInfo(it).Length;
            }
            if (total <= 0) total = 1;
            long done = 0;

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string tmp = Path.Combine(Cfg.Dir, "tmp");
            if (!Directory.Exists(tmp)) Directory.CreateDirectory(tmp);
            string dest = Path.Combine(tmp, "pack_" + stamp + (fmt == "zip" ? ".zip" : ".tar"));

            try
            {
            if (fmt == "zip")
            {
                using (FileStream fs = new FileStream(dest, FileMode.Create))
                using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Create, true))
                {
                    foreach (string it in items)
                    {
                        if (isCanceled != null && isCanceled()) throw new Exception(Lang.T("已取消"));
                        if (PathUtil.IsReparsePoint(it)) continue;
                        if (Directory.Exists(it))
                        {
                            string rootName = PathUtil.RootName(it);
                            AddDir(za, it, rootName, ref done, total, progress, isCanceled);
                        }
                        else if (File.Exists(it))
                        {
                            AddFile(za, it, Path.GetFileName(it), isCanceled);
                            done += new FileInfo(it).Length;
                            if (progress != null) progress(done * 100.0 / total);
                        }
                    }
                }
            }
            else
            {
                using (FileStream fs = new FileStream(dest, FileMode.Create))
                {
                    foreach (string it in items)
                    {
                        if (isCanceled != null && isCanceled()) throw new Exception(Lang.T("已取消"));
                        if (PathUtil.IsReparsePoint(it)) continue;
                        if (Directory.Exists(it))
                        {
                            string rootName = PathUtil.RootName(it);
                            AddTarDir(fs, it, rootName, ref done, total, progress, isCanceled);
                        }
                        else if (File.Exists(it))
                        {
                            AddTarFile(fs, it, Path.GetFileName(it), isCanceled);
                            done += new FileInfo(it).Length;
                            if (progress != null) progress(done * 100.0 / total);
                        }
                    }
                    byte[] end = new byte[1024];
                    fs.Write(end, 0, end.Length);
                }
            }
            }
            catch
            {
                // 取消或失败时不要留下半个压缩包，避免用户误当成完整文件。
                try { if (File.Exists(dest)) File.Delete(dest); } catch { }
                throw;
            }
            return dest;
        }

        private static void AddDir(ZipArchive za, string dir, string rel, ref long done, long total,
                                   Action<double> progress, Func<bool> isCanceled)
        {
            bool any = false;
            foreach (string f in Directory.EnumerateFiles(dir))
            {
                if (PathUtil.IsReparsePoint(f)) continue; // 不打包 junction/symlink 目标
                any = true;
                if (isCanceled != null && isCanceled()) throw new Exception(Lang.T("已取消"));
                string arc = rel + "/" + Path.GetFileName(f);
                AddFile(za, f, arc, isCanceled);
                done += new FileInfo(f).Length;
                if (progress != null) progress(done * 100.0 / total);
            }
            foreach (string d in Directory.EnumerateDirectories(dir))
            {
                if (PathUtil.IsReparsePoint(d)) continue;
                any = true;
                AddDir(za, d, rel + "/" + Path.GetFileName(d), ref done, total, progress, isCanceled);
            }
            if (!any && !string.IsNullOrEmpty(rel)) za.CreateEntry(rel.Replace('\\', '/') + "/");
        }

        private static void AddFile(ZipArchive za, string full, string arc, Func<bool> isCanceled)
        {
            ZipArchiveEntry e = za.CreateEntry(arc, CompressionLevel.Fastest);
            using (Stream os = e.Open())
            using (FileStream fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] buf = new byte[131072];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    if (isCanceled != null && isCanceled()) throw new Exception(Lang.T("已取消"));
                    os.Write(buf, 0, n);
                }
            }
        }

        private static void AddTarDir(FileStream fs, string dir, string rel, ref long done, long total,
                                      Action<double> progress, Func<bool> isCanceled)
        {
            bool any = false;
            foreach (string f in Directory.EnumerateFiles(dir))
            {
                if (PathUtil.IsReparsePoint(f)) continue;
                any = true;
                if (isCanceled != null && isCanceled()) throw new Exception(Lang.T("已取消"));
                AddTarFile(fs, f, rel + "/" + Path.GetFileName(f), isCanceled);
                done += new FileInfo(f).Length;
                if (progress != null) progress(done * 100.0 / total);
            }
            foreach (string d in Directory.EnumerateDirectories(dir))
            {
                if (PathUtil.IsReparsePoint(d)) continue;
                any = true;
                AddTarDir(fs, d, rel + "/" + Path.GetFileName(d), ref done, total, progress, isCanceled);
            }
            if (!any && !string.IsNullOrEmpty(rel)) AddTarDirEntry(fs, rel.Replace('\\', '/') + "/");
        }

        private static void AddTarDirEntry(FileStream fs, string arc)
        {
            byte[] header = new byte[512];
            SetTarName(header, arc);
            WriteOct(header, 100, 8, 493);            // 0755
            WriteOct(header, 108, 8, 0);
            WriteOct(header, 116, 8, 0);
            WriteOct(header, 124, 12, 0);
            long mtime = (long)((DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds);
            WriteOct(header, 136, 12, mtime);
            header[156] = (byte)'5';
            SetTarUstar(header);
            for (int i = 148; i < 156; i++) header[i] = (byte)' ';
            long sum = 0;
            foreach (byte b in header) sum += b;
            string chk = Convert.ToString(sum, 8);
            while (chk.Length < 6) chk = "0" + chk;
            WriteAscii(header, 148, chk + "\0 ");
            fs.Write(header, 0, 512);
        }

        private static void SetTarName(byte[] header, string name)
        {
            name = (name ?? "").Replace('\\', '/');
            byte[] utf8 = Encoding.UTF8.GetBytes(name);
            if (utf8.Length <= 100)
            {
                Array.Copy(utf8, 0, header, 0, utf8.Length);
                return;
            }
            // ustar 支持 prefix(155) + name(100)，从右往左找斜杠切分
            int cut = -1;
            for (int i = name.Length - 1; i > 0; i--)
            {
                if (name[i] != '/') continue;
                byte[] left = Encoding.UTF8.GetBytes(name.Substring(0, i));
                byte[] right = Encoding.UTF8.GetBytes(name.Substring(i + 1));
                if (left.Length <= 155 && right.Length <= 100) { cut = i; break; }
            }
            if (cut > 0)
            {
                byte[] left = Encoding.UTF8.GetBytes(name.Substring(0, cut));
                byte[] right = Encoding.UTF8.GetBytes(name.Substring(cut + 1));
                Array.Copy(right, 0, header, 0, right.Length);
                Array.Copy(left, 0, header, 345, left.Length);
                return;
            }
            // 实在放不下：保留尾部 90 字节并加短哈希，避免不同长路径截断后撞名
            string hash = BitConverter.ToString(SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(name))).Replace("-", "").Substring(0, 8);
            byte[] tail = Encoding.UTF8.GetBytes(name);
            int start = Math.Max(0, tail.Length - 85);
            byte[] fit = new byte[100];
            int n = Math.Min(85, tail.Length - start);
            Array.Copy(tail, start, fit, 0, n);
            byte[] hb = Encoding.ASCII.GetBytes("~" + hash);
            Array.Copy(hb, 0, fit, n, hb.Length);
            Array.Copy(fit, 0, header, 0, fit.Length);
        }

        private static void AddTarFile(FileStream fs, string full, string arc, Func<bool> isCanceled)
        {
            FileInfo fi = new FileInfo(full);
            long size = fi.Length;
            byte[] header = new byte[512];
            string name = arc.Replace('\\', '/');
            SetTarName(header, name);
            WriteOct(header, 100, 8, 420);            // 0644
            WriteOct(header, 108, 8, 0);
            WriteOct(header, 116, 8, 0);
            WriteOct(header, 124, 12, size);
            long mtime = (long)((fi.LastWriteTimeUtc - new DateTime(1970, 1, 1)).TotalSeconds);
            WriteOct(header, 136, 12, mtime);
            header[156] = (byte)'0';
            SetTarUstar(header);
            for (int i = 148; i < 156; i++) header[i] = (byte)' ';
            long sum = 0;
            foreach (byte b in header) sum += b;
            string chk = Convert.ToString(sum, 8);
            while (chk.Length < 6) chk = "0" + chk;
            WriteAscii(header, 148, chk + "\0 ");
            fs.Write(header, 0, 512);

            using (FileStream src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] buf = new byte[131072];
                long left = size;
                while (left > 0)
                {
                    if (isCanceled != null && isCanceled()) throw new Exception(Lang.T("已取消"));
                    int want = (int)Math.Min(buf.Length, left);
                    int n = src.Read(buf, 0, want);
                    if (n <= 0) break;
                    fs.Write(buf, 0, n);
                    left -= n;
                }
            }
            int pad = (int)((512 - (size % 512)) % 512);
            if (pad > 0) fs.Write(new byte[pad], 0, pad);
        }

        private static void SetTarUstar(byte[] header)
        {
            // 标准 POSIX ustar：magic 6 字节 "ustar\0"，version 2 字节 "00"。
            WriteAscii(header, 257, "ustar");
            header[262] = 0;
            header[263] = (byte)'0';
            header[264] = (byte)'0';
        }

        private static void WriteAscii(byte[] buf, int offset, string s)
        {
            for (int i = 0; i < s.Length && offset + i < buf.Length; i++)
                buf[offset + i] = (byte)(s[i] < 128 ? s[i] : '?');
        }

        private static void WriteOct(byte[] buf, int offset, int len, long value)
        {
            string s = Convert.ToString(value, 8);
            while (s.Length < len - 1) s = "0" + s;
            if (s.Length > len - 1) s = s.Substring(s.Length - (len - 1));
            WriteAscii(buf, offset, s);
            buf[offset + len - 1] = 0;
        }
    }

    // =====================================================================
    // 视觉令牌：取自 chuantu.de 的色板（低饱和蓝紫、细边框、轻阴影）
    // 所有颜色/字号只在这里定义，界面代码不写死色值
    // =====================================================================
    public static class Ui
    {
        public static readonly Color Bg = Color.FromArgb(0xF2, 0xF4, 0xFB);
        public static readonly Color Card = Color.White;
        public static readonly Color CardSoft = Color.FromArgb(0xFB, 0xFC, 0xFF);
        public static readonly Color Line = Color.FromArgb(0xE6, 0xE9, 0xF2);
        public static readonly Color LineSoft = Color.FromArgb(0xEE, 0xF0, 0xF8);
        public static readonly Color Ink = Color.FromArgb(0x20, 0x25, 0x3A);
        public static readonly Color Ink2 = Color.FromArgb(0x45, 0x4E, 0x6D);
        public static readonly Color Muted = Color.FromArgb(0x69, 0x72, 0x8C);
        public static readonly Color Primary = Color.FromArgb(0x53, 0x65, 0xE9);
        public static readonly Color PrimaryDark = Color.FromArgb(0x3D, 0x4E, 0xD1);
        public static readonly Color Soft = Color.FromArgb(0xEF, 0xF1, 0xFF);
        public static readonly Color Tint = Color.FromArgb(0xEE, 0xF3, 0xFF);
        public static readonly Color Track = Color.FromArgb(0xEC, 0xEF, 0xF6);
        public static readonly Color Ok = Color.FromArgb(0x16, 0x7C, 0x69);
        public static readonly Color Danger = Color.FromArgb(0xC0, 0x45, 0x3F);

        private static readonly Font _fBody = new Font("Microsoft YaHei UI", 9F);
        public static Font FTitle() { return new Font("Microsoft YaHei UI", 13.5F, FontStyle.Bold); }
        public static Font FSection() { return new Font("Microsoft YaHei UI", 10F, FontStyle.Bold); }
        public static Font FBody() { return _fBody; }
        public static Font FStrong() { return new Font("Microsoft YaHei UI", 10F, FontStyle.Bold); }
        public static Font FMono() { return new Font("Consolas", 9F); }

        // 进程是 DPI 感知的，Control.DeviceDpi 在本机高 DPI 下仍报 96，
        // 真正可用的是 OnShown 里算出的缩放比，统一从这里取。
        public static float ScaleF = 1f;
        public static float S { get { return ScaleF < 1f ? 1f : ScaleF; } }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(2, radius * 2);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // 列表统一外观：白底、无边框、隔行淡底、浅蓝选中行、灰字表头
        // 注意：只挂 DrawSubItem（每格自己画），不要再挂 DrawItem 设 DrawDefault=false，
        // 否则部分列会不刷新（曾出现Lang.T("大小")列空白）。
        public static void StyleList(ListView lv)
        {
            lv.BorderStyle = BorderStyle.None;
            lv.BackColor = Card;
            lv.ForeColor = Ink;
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                float sc = Ui.S;
                using (SolidBrush b = new SolidBrush(Ui.CardSoft)) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Ui.LineSoft)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, Ui.FBody(),
                    new Rectangle(e.Bounds.X + (int)(8 * sc), e.Bounds.Y, e.Bounds.Width - (int)(10 * sc), e.Bounds.Height),
                    Ui.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                    (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
            };
            lv.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                float sc = Ui.S;
                bool sel = e.Item.Selected;
                Color back = sel ? Ui.Soft : (e.ItemIndex % 2 == 0 ? Ui.Card : Ui.CardSoft);
                using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
                Color fore = sel ? Ui.Ink : (e.Item.ForeColor == Color.Empty ? Ui.Ink : e.Item.ForeColor);
                HorizontalAlignment align = e.Header == null ? HorizontalAlignment.Left : e.Header.TextAlign;
                TextFormatFlags fl = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                    (align == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Ui.FBody(),
                    new Rectangle(e.Bounds.X + (int)(8 * sc), e.Bounds.Y, e.Bounds.Width - (int)(10 * sc), e.Bounds.Height),
                    fore, fl);
            };
        }

        // 用 1 像素宽的 ImageList 把行撑高，让列表更像Lang.T("卡片")而不是密排表格
        public static void SetRowHeight(ListView lv, int designHeight)
        {
            if (lv == null) return;
            lv.Tag = designHeight;
            ApplyRowHeight(lv, S);
        }

        public static void ApplyRowHeight(ListView lv, float f)
        {
            if (lv == null || !(lv.Tag is int)) return;
            int h = Math.Max(16, (int)(((int)lv.Tag) * f));
            ImageList il = new ImageList();
            il.ImageSize = new Size(1, h);
            il.ColorDepth = ColorDepth.Depth32Bit;
            il.Images.Add(new Bitmap(1, 1));
            ImageList old = lv.SmallImageList;
            lv.SmallImageList = il;
            if (old != null) { try { old.Dispose(); } catch { } }
        }
        // 列宽自适应：按Lang.T("设计宽度（Tag）")和多倍缩放重算，最后一列吃满余量，
        // 目的：不出现横向滚动条，右侧也不露系统灰块。
        public static void FitColumns(ListView lv)
        {
            if (lv == null || lv.Columns.Count < 2) return;
            float f = S;
            int n = lv.Columns.Count;
            int rowH = (int)(24 * f);
            bool vScroll = lv.Items.Count * rowH > lv.ClientSize.Height;
            int avail = lv.ClientSize.Width - (vScroll ? SystemInformation.VerticalScrollBarWidth + 6 : 0);
            if (avail < (int)(220 * f)) return;
            float[] b = new float[n];
            float total = 0;
            for (int i = 0; i < n; i++)
            {
                ColumnHeader c = lv.Columns[i];
                object t = c.Tag;
                if (t is int) b[i] = (int)t;
                else
                {
                    // 没登记过设计宽度时，按当前宽度当设计宽度（调用方给的都是 96dpi 设计值）
                    b[i] = c.Width; if (b[i] < 40) b[i] = 40;
                    c.Tag = (int)b[i];
                }
                total += b[i];
            }
            int[] w = new int[n];
            int sum = 0;
            for (int i = 0; i < n - 1; i++) { w[i] = (int)Math.Round(b[i] * f); sum += w[i]; }
            int lastWant = (int)Math.Round(b[n - 1] * f);
            int minCol = (int)(52 * f);
            int last = avail - sum;
            if (last < lastWant)
            {
                float k = (float)(avail - lastWant) / Math.Max(1, sum);
                if (k < 0.5f) k = 0.5f;
                sum = 0;
                for (int i = 0; i < n - 1; i++)
                {
                    w[i] = Math.Max(minCol, (int)Math.Round(b[i] * f * k));
                    sum += w[i];
                }
                last = avail - sum;
                if (last < minCol) last = minCol;
                int over = sum + last - avail;
                if (over > 0 && w[0] - over >= minCol)
                {
                    w[0] -= over; sum -= over;
                    last = avail - sum;
                }
            }
            for (int i = 0; i < n - 1; i++) lv.Columns[i].Width = w[i];
            if (last < minCol) last = minCol;
            lv.Columns[n - 1].Width = last;
            KillHScroll(lv);
        }

        // 原生 ListView 一旦显示出横向滚动条就不会自己收回去（实测即使内容变窄仍保留），
        // 这里直接清掉 WS_HSCROLL 再走一次 FRAMECHANGED。
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        // 双击快捷方式时，Windows 允许新进程抢一次前台；但如果启动瞬间用户还在别的窗口上，
        // 单纯 Activate() 会被前台锁定规则挡回来，窗口就悄悄开在浏览器背后——看起来像“点了没反应”。
        // 这里按经典做法临时挂到前台线程的输入队列上，再 SetForegroundWindow。
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        public static void ForceForeground(Form f)
        {
            try
            {
                IntPtr me = f.Handle;
                IntPtr fg = GetForegroundWindow();
                uint pid;
                uint tidFg = GetWindowThreadProcessId(fg, out pid);
                uint tidMe = GetWindowThreadProcessId(me, out pid);
                if (tidFg != 0 && tidMe != 0 && tidFg != tidMe)
                {
                    AttachThreadInput(tidMe, tidFg, true);
                    SetForegroundWindow(me);
                    AttachThreadInput(tidMe, tidFg, false);
                }
                else SetForegroundWindow(me);
                f.Activate();
            }
            catch { }
        }

        private static void KillHScroll(ListView lv)
        {
            try
            {
                IntPtr h = lv.Handle;
                const int GWL_STYLE = -16, WS_HSCROLL = 0x00100000;
                int st = GetWindowLong(h, GWL_STYLE);
                if ((st & WS_HSCROLL) == 0) return;
                SetWindowLong(h, GWL_STYLE, st & ~WS_HSCROLL);
                SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0037);  // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED
            }
            catch { }
        }

        // 列表填完数据后，滚动条出现会挤掉可用宽度，需要延迟再算一次列宽
        public static void FitLater(ListView lv)
        {
            if (lv == null) return;
            try { lv.BeginInvoke((Action)delegate { FitColumns(lv); }); } catch { }
        }
    }

    // 白底圆角卡片，替代默认 GroupBox 的方框
    public class CardBox : GroupBox
    {
        public bool Bare;   // true = 不画标题，纯白圆角卡片

        public CardBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Card;
            ForeColor = Ui.Ink;
            Padding = new Padding(14, 36, 14, 12);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Ui.S;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Math.Max(4, (int)(10 * s));
            // 极轻的投影，模拟 chuantu 卡片悬浮感（WinForms 无真阴影，用两层低透明度描边近似）
            for (int i = 2; i >= 1; i--)
            {
                Rectangle sh = new Rectangle(r.X - i, r.Y + i, r.Width, r.Height);
                using (GraphicsPath sp = Ui.Round(sh, rad))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(10, 41, 53, 115)))
                    g.FillPath(sb, sp);
            }
            using (GraphicsPath p = Ui.Round(r, rad))
            using (SolidBrush b = new SolidBrush(Ui.Card)) g.FillPath(b, p);
            using (GraphicsPath p2 = Ui.Round(r, rad))
            using (Pen pen = new Pen(Ui.Line, Math.Max(1f, s))) g.DrawPath(pen, p2);
            if (!Bare && !string.IsNullOrEmpty(Text))
            {
                // 标题前的细竖条（品牌色），替代纯文字标题
                Rectangle bar = new Rectangle((int)(14 * s), (int)(13 * s), (int)(3 * s), (int)(16 * s));
                using (GraphicsPath bp = Ui.Round(bar, (int)(2 * s)))
                using (SolidBrush bb = new SolidBrush(Ui.Primary))
                    g.FillPath(bb, bp);
                using (Font f = Ui.FSection())
                using (SolidBrush tb = new SolidBrush(Ui.Ink))
                    g.DrawString(Text.Trim(), f, tb, new PointF(24 * s, 10 * s));
            }
        }
    }

    // 左上角品牌方块：圆角蓝紫底 + 双向箭头
    public class MarkBox : Control
    {
        public MarkBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(38, 38);
            BackColor = Ui.Card;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Ui.S;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Ui.Round(r, (int)(11 * s)))
            using (LinearGradientBrush lg = new LinearGradientBrush(
                new Rectangle(r.X, r.Y, r.Width, r.Height + 1), Ui.Primary, Ui.PrimaryDark, 90f))
                g.FillPath(lg, p);
            using (Font f = new Font("Segoe UI Symbol", 14F * s, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(Color.White))
            {
                float cx = Width / 2f, cy = Height / 2f;
                using (Pen pen = new Pen(Color.White, 2.6f * s))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    g.DrawLine(pen, cx - 7 * s, cy + 1 * s, cx - 7 * s, cy - 9 * s);
                    g.DrawLine(pen, cx - 11 * s, cy - 5 * s, cx - 7 * s, cy - 9 * s);
                    g.DrawLine(pen, cx - 3 * s, cy - 5 * s, cx - 7 * s, cy - 9 * s);
                    g.DrawLine(pen, cx + 7 * s, cy - 1 * s, cx + 7 * s, cy + 9 * s);
                    g.DrawLine(pen, cx + 3 * s, cy + 5 * s, cx + 7 * s, cy + 9 * s);
                    g.DrawLine(pen, cx + 11 * s, cy + 5 * s, cx + 7 * s, cy + 9 * s);
                }
            }
        }
    }

public enum BtnKind { Secondary, Primary, Danger, Ghost }

    // 扁平圆角按钮：主操作填蓝紫，其余白底细边
    // 注意：这里刻意不继承 Button，而是从 Control 自绘。
    // 系统 Button 在 100% 缩放的 Win7 上会在右下角留下主题色的一小块三角残影，
    // 且 FlatStyle 边框无法完全关掉；纯 Control 没有任何原生绘制，彻底避免。
    public class FlatButton : Control, IButtonControl
    {
        public BtnKind Kind = BtnKind.Secondary;
        public bool ShowCaret;   // 右侧画一个小三角，表示点开有菜单
        private bool hover, down;
        private DialogResult _dlg = DialogResult.None;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.Selectable, true);
            Font = Ui.FBody();
            Padding = new Padding(16, 8, 16, 8);
            Cursor = Cursors.Hand;
            BackColor = Ui.Card;
            TabStop = true;
        }

        // IButtonControl：对话框里当Lang.T("确定/取消")用时需要
        public DialogResult DialogResult
        {
            get { return _dlg; }
            set { _dlg = value; }
        }
        public void NotifyDefault(bool value) { }
        public void PerformClick() { if (Enabled && Visible) OnClick(EventArgs.Empty); }

        // 兼容原来 Button.AutoSizeMode 的写法（自绘按钮只有 GrowAndShrink 一种行为）
        public System.Windows.Forms.AutoSizeMode AutoSizeMode
        {
            get { return System.Windows.Forms.AutoSizeMode.GrowAndShrink; }
            set { }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size t = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font);
            int extra = ShowCaret ? (int)(13 * Ui.S) : 0;
            return new Size(t.Width + Padding.Horizontal + extra, t.Height + Padding.Vertical + 2);
        }

        private void AdjustSize()
        {
            if (!AutoSize) return;
            Size p = GetPreferredSize(Size.Empty);
            if (Width != p.Width || Height != p.Height) Size = p;
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AdjustSize(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); AdjustSize(); Invalidate(); }
        protected override void OnPaddingChanged(EventArgs e) { base.OnPaddingChanged(e); AdjustSize(); Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Focus(); Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { PerformClick(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (_dlg != DialogResult.None)
            {
                Form f = FindForm();
                if (f != null) f.DialogResult = _dlg;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Ui.S;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Math.Max(3, (int)(7 * s));
            Color back, fore, border = Color.Empty;
            switch (Kind)
            {
                case BtnKind.Primary:
                    back = !Enabled ? Color.FromArgb(0xC9, 0xD0, 0xEA) : (down || hover ? Ui.PrimaryDark : Ui.Primary);
                    fore = Color.White;
                    border = back;
                    break;
                case BtnKind.Danger:
                    back = !Enabled ? Color.FromArgb(0xE7, 0xC3, 0xC1) : (hover ? Color.FromArgb(0xD8, 0x5A, 0x54) : Ui.Danger);
                    fore = Color.White;
                    border = back;
                    break;
                case BtnKind.Ghost:
                    back = hover ? Ui.Soft : Ui.Card;
                    fore = !Enabled ? Ui.Muted : (hover ? Ui.Primary : Ui.Ink2);
                    border = hover ? Ui.Soft : Color.Empty;
                    break;
                default:
                    back = !Enabled ? Ui.LineSoft : (hover ? Ui.Soft : Ui.Card);
                    fore = !Enabled ? Ui.Muted : Ui.Ink2;
                    border = hover ? Color.FromArgb(0xC9, 0xD0, 0xEA) : Ui.Line;
                    break;
            }
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width, Height), rad))
            using (SolidBrush b = new SolidBrush(back)) g.FillPath(b, p);
            if (border != Color.Empty)
                using (GraphicsPath p2 = Ui.Round(r, rad))
                using (Pen pen = new Pen(border, Math.Max(1f, s))) g.DrawPath(pen, p2);
            Rectangle trc = ClientRectangle;
            if (ShowCaret) trc.Width -= (int)(14 * s);
            TextRenderer.DrawText(g, Text, Font, trc, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (ShowCaret)
            {
                int cx = Width - (int)(12 * s);
                int cy = Height / 2;
                Point[] pts = new Point[] {
                    new Point(cx - (int)(4 * s), cy - (int)(2 * s)),
                    new Point(cx + (int)(4 * s), cy - (int)(2 * s)),
                    new Point(cx, cy + (int)(3 * s)) };
                using (SolidBrush fb = new SolidBrush(fore)) g.FillPolygon(fb, pts);
            }
            if (Focused && ShowFocusCues)
            {
                Rectangle fr = new Rectangle((int)(4 * s), (int)(4 * s), Width - (int)(9 * s), Height - (int)(9 * s));
                ControlPaint.DrawFocusRectangle(g, fr, fore, back);
            }
        }
    }

    // 细进度条：轨道浅灰，进度用蓝紫填充
    public class SlimBar : Control
    {
        private int _value, _max = 100, _min;

        public SlimBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 10;
            MinimumSize = new Size(0, 8);
            BackColor = Ui.Bg;   // 与底部面板同色，视觉上只剩轨道和进度
            SetStyle(ControlStyles.SupportsTransparentBackColor, false);
        }

        public int Value
        {
            get { return _value; }
            set { _value = value < _min ? _min : (value > _max ? _max : value); Invalidate(); }
        }
        public int Maximum { get { return _max; } set { _max = value < 1 ? 1 : value; Invalidate(); } }
        public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = Math.Max(4, Math.Min(Height - 2, 10));
            Rectangle track = new Rectangle(0, (Height - h) / 2, Width - 1, h);
            using (GraphicsPath p = Ui.Round(track, h / 2))
            using (SolidBrush b = new SolidBrush(Ui.Track)) g.FillPath(b, p);
            int span = Math.Max(1, _max - _min);
            int w = (int)Math.Round((double)(_value - _min) / span * track.Width);
            if (w > 2)
            {
                Rectangle fill = new Rectangle(track.X, track.Y, Math.Max(h, w), track.Height);
                using (GraphicsPath p2 = Ui.Round(fill, h / 2))
                using (LinearGradientBrush lg = new LinearGradientBrush(new Rectangle(fill.X, fill.Y, fill.Width, fill.Height + 1), Ui.Primary, Ui.PrimaryDark, 90f))
                    g.FillPath(lg, p2);
            }
        }
    }

    // =====================================================================
    // 主窗体
    // =====================================================================
    public class MainForm : Form
    {
        private Cfg cfg;
        private string localPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private string remotePath = "";
        private string lastTransferTarget = "";
        private List<string> selectedItems = new List<string>();
        private CopyEngine engine;
        private volatile bool transferring = false;
        private bool paused = false;
        private bool suppressDriveEvent = false;
        private bool columnsScaled = false;
        private bool uiTest = false;
        private bool dirTest = false;
        private string lastArchive = "";
        private volatile bool scanning = false;
        private volatile bool scanCancel = false;
        private volatile bool packing = false;
        private volatile bool packCancel = false;
        private FlatButton btnScanCancel;
        private ConflictAction bulkConflict;
        private bool bulkConflictSet;

        // 控件
        private SplitContainer split;
        private Panel topPanel, bottomPanel;
        private MarkBox markBox;
        private Label titleLabel, subLabel;
        private CardBox gbLeft, gbRight, gbLog;
        private ComboBox cbDrives;
        private TextBox txtLocalPath;
        private ListView lvLocal;
        private Label lblSel;
        private ListView lvDev;
        private TextBox txtRemote;
        private ListView lvRemote;
        private Label lblMount;
        private ComboBox cbThreads;
        private ComboBox cbStreams;
        private TextBox txtSubdir;
        private RadioButton rbZip, rbTar;
        private FlatButton btnStart, btnStop, btnPackOnly, btnOpenTarget, btnTmp, btnPause;
        private SlimBar pb;
        private Label lblPct, lblSpeed, lblEta, lblFiles, lblStatus;
        private TextBox txtLog;
        private Label lblScanInfo;
        private Label lblLocalHint, lblDevCount;
        private ToolTip tips;
        private FlatButton btnTopMore;
        private NotifyIcon tray;
        private LanDiscoveryResponder discovery;
        private ReceiverServer receiverServer;

        public MainForm()
        {
            Trace("ctor:start");
            cfg = Cfg.Load();
            Lang.Init(cfg.Language);
            Trace("ctor:cfg");
            Text = Lang.T("局域网快传  v2.0.3 — 同一局域网内直接传文件");
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            AutoScaleDimensions = new SizeF(96F, 96F);
            Size = new Size(1240, 820);
            MinimumSize = new Size(980, 660);
            StartPosition = FormStartPosition.CenterScreen;
            Trace("size " + Width + "x" + Height);

            BuildUi();
            Trace("ctor:ui");
            Cfg.SaveFailed += delegate(string msg)
            {
                try { SafeUi(delegate { AppendLog(Lang.T("配置保存失败：") + msg); }); } catch { }
            };
            SetupTray();
            try
            {
                discovery = new LanDiscoveryResponder(delegate { return receiverServer == null ? 0 : receiverServer.Port; });
                discovery.Start();
            }
            catch { }
            AllowDrop = true;
            DragEnter += delegate(object s, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
                else e.Effect = DragDropEffects.None;
            };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                HandleDroppedPaths(paths);
            };
            FillDrives();
            LoadLocal(localPath);
            Trace("ctor:local");
            LoadDeviceRows();
            Trace("ctor:devices");
            FormClosing += OnFormClosing;
            Trace("ctor:done");
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                uiTest = args.Length > 1 && (args[1] == "--uitest" || args[1] == "--dirtest");
                dirTest = args.Length > 1 && args[1] == "--dirtest";
            }
            catch { }
        }

        private void RunUiTest()
        {
            try
            {
                Trace("uitest:start");
                Device d = cfg.Devices[0];
                string msg; string usedShare;
                bool m = NetUtil.MountEx(d.Ip, d.LastShare, d.User, Crypto.Dec(d.Pwd), out msg, out usedShare, AppendLog);
                if (m && !string.Equals(usedShare, d.LastShare, StringComparison.OrdinalIgnoreCase))
                {
                    d.LastShare = usedShare;
                    cfg.Upsert(d);
                }
                Trace("uitest:mount " + m + " " + msg);
                LoadRemote(NetUtil.Unc(d.Ip, d.LastShare));
                Trace("uitest:remote items " + lvRemote.Items.Count);
                Application.DoEvents();

                string tmp = Path.Combine(Path.GetTempPath(), dirTest ? "lt_dirtest" : "lt_uitest");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                string[] aa = Environment.GetCommandLineArgs();
                int mb = 1;
                if (aa.Length > 2) { try { mb = Math.Max(1, int.Parse(aa[2])); } catch { mb = 1; } }
                byte[] b = new byte[1024 * 1024];
                new Random(7).NextBytes(b);
                if (dirTest)
                {
                    string one = Path.Combine(tmp, "onlydir");
                    Directory.CreateDirectory(Path.Combine(one, "sub1", "sub2", "empty"));
                    Directory.CreateDirectory(Path.Combine(one, "empty-at-root"));
                    for (int k = 0; k < 2; k++)
                    {
                        using (FileStream fsw = File.Create(Path.Combine(one, "sub1", "d" + k + ".bin")))
                            for (int i = 0; i < mb; i++) fsw.Write(b, 0, b.Length);
                    }
                    File.WriteAllText(Path.Combine(one, "根文件.txt"), "dirtest");
                }
                else
                {
                    for (int k = 0; k < 2; k++)
                    {
                        using (FileStream fsw = File.Create(Path.Combine(tmp, "f" + k + ".bin")))
                            for (int i = 0; i < mb; i++) fsw.Write(b, 0, b.Length);
                    }
                }
                LoadLocal(tmp);
                SelectAll();
                Application.DoEvents();
                Trace("uitest:selected " + selectedItems.Count);

                txtSubdir.Text = "_uitest";
                StartTransfer();
                Trace("uitest:transfer started, transferring=" + transferring);
            }
            catch (Exception e)
            {
                Trace("uitest:error " + e.Message);
            }
        }

        public static void Trace(string s)
        {
            try
            {
                File.AppendAllText(Path.Combine(Cfg.Dir, "trace.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        // 启动时不做任何自动清理；tmp 目录的清理交给界面按钮，用户自己决定
        public static bool AutoCloseTmpDialog;
        public static bool AutoConfirmTmpDelete;
        public static bool DlgShot;
        public static bool RecvShot;
        public static bool HelpShot;
        public static bool MainShot;
        public static bool SelTest;
        private FlatButton btnHelp;
        private bool suppressSelUpdate;
        private volatile int selGen;

        // 运行时手写创建的对话框，尺寸/坐标都是按 96dpi 写死的像素值。
        // 高分屏下进程是 DPI 感知的，字号会自然放大，但像素布局不会——结果就是文字互相压、被裁。
        // 这里在窗口搭完之后把整张对话框连同控件按 DPI 比例放大一次。
        private static float DlgScale(Form f)
        {
            float k;
            using (Graphics g = f.CreateGraphics()) k = g.DpiX / 96f;
            if (k < 1.01f) return 1f;
            if (k > 4f) k = 4f;
            f.Scale(new SizeF(k, k));
            return k;
        }

        // 测试用：把对话框自绘成 png 再关掉，避免桌面截图受 DPI 虚拟化影响
        private void ShotDialog(Form f, string name)
        {
            if (!DlgShot) return;
            f.Shown += delegate
            {
                System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer();
                tm.Interval = 900;
                tm.Tick += delegate
                {
                    tm.Stop();
                    try
                    {
                        Bitmap bmp = new Bitmap(f.Width, f.Height);
                        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(Path.Combine(Cfg.Dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                        bmp.Dispose();
                        Trace(string.Format("dlgshot:{0} {1}x{2}", name, f.Width, f.Height));
                    }
                    catch (Exception ex) { Trace("dlgshot-error " + ex.Message); }
                    f.Close();
                };
                tm.Start();
            };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                float f = CurrentAutoScaleDimensions.Width / 96f;
                if (f < 1.0f) f = 1.0f;
                Size = new Size((int)(1240 * f), (int)(820 * f));
                MinimumSize = new Size((int)(1000 * f), (int)(680 * f));
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                if (Width > wa.Width) Width = wa.Width - 10;
                if (Height > wa.Height) Height = wa.Height - 10;
                if (topPanel != null) topPanel.Height = (int)(84 * f);
                if (markBox != null)
                {
                    markBox.Size = new Size((int)(34 * f), (int)(34 * f));
                    markBox.Left = (int)(24 * f);
                    markBox.Top = (topPanel.Height - markBox.Height) / 2;
                    if (titleLabel != null)
                    {
                        titleLabel.Left = markBox.Right + (int)(14 * f);
                        titleLabel.Top = topPanel.Height / 2 - titleLabel.Height - (int)(1 * f);
                        if (subLabel != null)
                        {
                            subLabel.Left = titleLabel.Left + (int)(2 * f);
                            subLabel.Top = topPanel.Height / 2 + (int)(1 * f);
                        }
                    }
                }
                LayoutTopBar();
                BeginInvoke((Action)LayoutTopBar);
                if (bottomPanel != null) bottomPanel.Height = (int)(244 * f);
                Padding pad = new Padding((int)(16 * f), (int)(14 * f), (int)(16 * f), (int)(12 * f));
                if (gbLeft != null) gbLeft.Padding = pad;
                if (gbRight != null) gbRight.Padding = pad;
                if (gbLog != null) gbLog.Padding = new Padding((int)(16 * f), (int)(10 * f), (int)(16 * f), (int)(12 * f));
                ScaleColumns(new ListView[] { lvLocal, lvDev, lvRemote }, f);
                if (split != null && split.Width > 600)
                    split.SplitterDistance = Math.Max(430, (int)(split.Width * 0.47));
            }
            catch { }
            try
            {
                Rectangle wa2 = Screen.FromControl(this).WorkingArea;
                if (Width > wa2.Width - 8) Width = wa2.Width - 8;
                if (Height > wa2.Height - 8) Height = wa2.Height - 8;
                Left = wa2.Left + (wa2.Width - Width) / 2;
                Top = wa2.Top + (wa2.Height - Height) / 2;
            }
            catch { }
            try { Ui.ForceForeground(this); }
            catch { }
            // 抢前台在某些机器上仍会被系统挡回；先用 0.8 秒置顶把窗口“抬”出来，
            // 再降回普通窗口，z 序会留在最上面，避免开在浏览器背后看不见。
            try
            {
                TopMost = true;
                System.Windows.Forms.Timer ft = new System.Windows.Forms.Timer();
                ft.Interval = 800;
                ft.Tick += delegate
                {
                    ft.Stop(); ft.Dispose();
                    TopMost = false;
                    Activate();
                };
                ft.Start();
            }
            catch { }
            Trace(string.Format("shown {0}x{1}, split {2}, dpi {3}, cur {4}",
                Width, Height, split == null ? -1 : split.SplitterDistance,
                DeviceDpi, CurrentAutoScaleDimensions));
            try
            {
                Trace(string.Format("bounds top={0} splitTop={1} splitH={2} local={3} dev={4} rem={5} pb={6} log={7}",
                    topPanel.Height, split.Top, split.Height, lvLocal.Bounds, lvDev.Bounds,
                    lvRemote.Bounds, pb.Bounds, txtLog.Bounds));
            }
            catch { }
            if (uiTest) BeginInvoke((Action)RunUiTest);
            if (SelTest)
                BeginInvoke((MethodInvoker)delegate
                {
                    DateTime t0 = DateTime.UtcNow;
                    SelectAll();
                    Trace(string.Format("seltest:selected={0} ms={1:0} label={2}",
                        lvLocal.SelectedItems.Count, (DateTime.UtcNow - t0).TotalMilliseconds, lblSel.Text));
                    System.Windows.Forms.Timer st = new System.Windows.Forms.Timer();
                    st.Interval = 12000;
                    st.Tick += delegate
                    {
                        st.Stop();
                        Trace("seltest:after label=" + lblSel.Text);
                        try
                        {
                            Bitmap bmp = new Bitmap(Width, Height);
                            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                            bmp.Save(Path.Combine(Cfg.Dir, "selall.png"), System.Drawing.Imaging.ImageFormat.Png);
                            bmp.Dispose();
                        }
                        catch (Exception ex) { Trace("seltest:shot-error " + ex.Message); }
                        Close();
                    };
                    st.Start();
                });
            if (RecvShot)
                BeginInvoke((MethodInvoker)delegate {
                    try { ShowReceiverDialog(); Trace("recvshot:closed"); }
                    catch (Exception ex) { Trace("recvshot:error " + ex); }
                    Close();
                });
            if (HelpShot)
                BeginInvoke((MethodInvoker)delegate
                {
                    try { ShowHelp(); Trace("helpshot:closed"); }
                    catch (Exception ex) { Trace("helpshot:error " + ex); }
                    Close();
                });
            else if (DlgShot)
                BeginInvoke((MethodInvoker)delegate
                {
                    if (MainShot)
                    {
                        System.Windows.Forms.Timer mt = new System.Windows.Forms.Timer();
                        mt.Interval = 1500;
                        mt.Tick += delegate
                        {
                            mt.Stop();
                            try
                            {
                                Bitmap bmp = new Bitmap(Width, Height);
                                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                                bmp.Save(Path.Combine(Cfg.Dir, "main.png"), System.Drawing.Imaging.ImageFormat.Png);
                                bmp.Dispose();
                                Trace(string.Format("mainshot {0}x{1} items={2} hscrollLocal={3}", Width, Height, lvLocal.Items.Count, HasHScroll(lvLocal)));
                            }
                            catch (Exception ex) { Trace("mainshot-error " + ex.Message); }
                            Close();
                        };
                        mt.Start();
                        return;
                    }
                    try
                    {
                        Device d0 = cfg.Devices.Count > 0 ? cfg.Devices[0]
                            : new Device { Name = Lang.T("测试设备"), Ip = "192.168.31.171", LastShare = "F$" };
                        EditDevice(d0);
                        if (lvDev.Items.Count > 0)
                        {
                            lvDev.Items[0].Selected = true;
                            lvDev.Items[0].Focused = true;
                            lvDev.Select();
                        }
                        Trace("dlgtest:devselected=" + lvDev.SelectedItems.Count);
                        if (lvDev.SelectedItems.Count > 0) EditProtocols();
                        ShowAdvancedDialog();
                        AutoCloseTmpDialog = true;   // 只借这个开关让 tmp 弹窗自己截图并关掉
                        ShowTmpDialog();
                        AutoCloseTmpDialog = false;
                    }
                    catch (Exception ex) { Trace("dlgtest-error " + ex.Message); }
                    finally { Close(); }
                });
            if (AutoCloseTmpDialog)
                BeginInvoke((MethodInvoker)delegate { try { ShowTmpDialog(); } catch (Exception ex) { Trace("tmpdlg:error " + ex.Message); } finally { Close(); } });
        }

        // -----------------------------------------------------------------
        // 界面搭建
        // -----------------------------------------------------------------
private void BuildUi()
        {
            BackColor = Ui.Bg;
            ForeColor = Ui.Ink;

            // ---- 顶栏：品牌块 + 标题 + 副标题 + 右侧两个轻按钮 ----
            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = 84;
            top.BackColor = Ui.Card;
            topPanel = top;
            Panel topLine = new Panel();
            topLine.Dock = DockStyle.Bottom;
            topLine.Height = 1;
            topLine.BackColor = Ui.Line;
            top.Controls.Add(topLine);

            MarkBox mark = markBox = new MarkBox();
            mark.Size = new Size(34, 34);
            mark.Location = new Point(24, 25);
            top.Controls.Add(mark);

            Label t1 = titleLabel = new Label();
            t1.Text = Lang.T("局域网快传");
            t1.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            t1.ForeColor = Ui.Ink;
            t1.BackColor = Color.Transparent;
            t1.AutoSize = true;
            t1.Location = new Point(70, 14);
            top.Controls.Add(t1);

            Label t2 = subLabel = new Label();
            t2.Text = Lang.T("同一局域网里，把文件从这台电脑直接传到那台电脑    ·    SMB / FTP / WebDAV / SFTP，或接收端配对码直连");
            t2.ForeColor = Ui.Muted;
            t2.BackColor = Color.Transparent;
            t2.AutoSize = true;
            t2.Location = new Point(72, 52);
            top.Controls.Add(t2);

            tips = new ToolTip();
            tips.AutoPopDelay = 9000;
            tips.InitialDelay = 400;
            tips.ReshowDelay = 100;

            FlatButton help = btnHelp = new FlatButton();
            help.Kind = BtnKind.Secondary;
            help.Text = Lang.T("使用说明");
            help.AutoSize = true;
            help.Padding = new Padding(14, 6, 14, 6);
            help.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            help.Location = new Point(Width - 230, 26);
            help.Click += delegate { ShowHelp(); };
            top.Controls.Add(help);

            FlatButton more = btnTopMore = new FlatButton();
            more.Kind = BtnKind.Secondary;
            more.Text = Lang.T("更多");
            more.ShowCaret = true;
            more.AutoSize = true;
            more.Padding = new Padding(14, 6, 12, 6);
            more.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            more.ShowCaret = true;
            more.Location = new Point(Width - 100, 26);
            tips.SetToolTip(more, Lang.T("协议设置、导出诊断包、打包缓存…"));
            more.Click += delegate
            {
                ContextMenuStrip m = BuildMenu(new string[][] {
                    new string[] { Lang.T("接收文件…"), "recv" },
                    new string[] { Lang.T("发送到接收端…"), "send" },
                    new string[] { Lang.T("最近传输…"), "recent" },
                    new string[] { "-", "" },
                    new string[] { Lang.T("协议设置…"), "proto" },
                    new string[] { Lang.T("导出诊断包"), "diag" },
                    new string[] { Lang.T("打包缓存…"), "tmp" },
                    new string[] { Lang.T("语言") + ": " + Lang.LanguageName(Lang.Current), "lang" },
                    new string[] { "-", "" },
                    new string[] { Lang.T("使用说明"), "help" }
                });
                m.Show(more, new Point(0, more.Height));
            };
            top.Controls.Add(more);

            EventHandler layTop = delegate { LayoutTopBar(); };
            top.Resize += layTop;
            help.SizeChanged += layTop;
            more.SizeChanged += layTop;
            Controls.Add(top);

            // ---- 底部：传输条 + 日志卡 ----
            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 236;
            bottom.BackColor = Ui.Bg;
            bottomPanel = bottom;
            BuildBottom(bottom);
            Controls.Add(bottom);

            // ---- 中间：左右两栏 ----
            SplitContainer sp = new SplitContainer();
            sp.Dock = DockStyle.Fill;
            sp.Orientation = Orientation.Vertical;
            sp.SplitterDistance = 560;
            sp.BackColor = Ui.Bg;
            sp.Panel1.BackColor = Ui.Bg;
            sp.Panel2.BackColor = Ui.Bg;
            sp.SplitterWidth = 10;
            Controls.Add(sp);
            sp.BringToFront();
            split = sp;

            BuildLeft(split.Panel1);
            BuildRight(split.Panel2);
        }

        // 顶栏右侧按钮统一右对齐并垂直居中
        private void SetupTray()
        {
            try
            {
                tray = new NotifyIcon();
                tray.Icon = this.Icon != null ? this.Icon : SystemIcons.Application;
                tray.Text = Lang.T("局域网快传");
                ContextMenuStrip m = new ContextMenuStrip();
                m.Items.Add(Lang.T("显示主界面"), null, delegate { ShowFromTray(); });
                m.Items.Add(Lang.T("接收文件…"), null, delegate { ShowFromTray(); ShowReceiverDialog(); });
                m.Items.Add(Lang.T("最近传输…"), null, delegate { ShowFromTray(); ShowRecentDialog(); });
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(Lang.T("退出"), null, delegate { Application.Exit(); });
                tray.ContextMenuStrip = m;
                tray.DoubleClick += delegate { ShowFromTray(); };
                tray.Visible = true;
                this.Resize += delegate
                {
                    if (WindowState == FormWindowState.Minimized && tray != null)
                    {
                        Hide();
                        if (cfg != null && !cfg.TrayTipShown)
                        {
                            cfg.TrayTipShown = true;
                            cfg.Save();
                            try { tray.ShowBalloonTip(1200, Lang.T("局域网快传"), Lang.T("仍在后台运行，双击托盘图标可打开。"), ToolTipIcon.Info); }
                            catch { }
                        }
                    }
                };
            }
            catch { }
        }

        private void ShowFromTray()
        {
            try
            {
                ShowInTaskbar = true;
                if (!Visible) Show();
                WindowState = FormWindowState.Normal;
                Activate();
                BringToFront();
                Ui.ForceForeground(this);
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (Program.ActivateMessage != 0 && m.Msg == Program.ActivateMessage)
            {
                ShowFromTray();
                return;
            }
            base.WndProc(ref m);
        }

        private void LayoutTopBar()
        {
            if (topPanel == null || btnTopMore == null || btnHelp == null) return;
            btnTopMore.Left = topPanel.Width - btnTopMore.Width - 20;
            btnHelp.Left = btnTopMore.Left - btnHelp.Width - 10;
            // 与左侧Lang.T("标题 + 副标题")这一整块对齐，而不是与顶栏高度对齐
            int cy;
            if (titleLabel != null && subLabel != null) cy = (titleLabel.Top + subLabel.Bottom) / 2;
            else cy = topPanel.Height / 2;
            btnTopMore.Top = Math.Max(6, cy - btnTopMore.Height / 2);
            btnHelp.Top = Math.Max(6, cy - btnHelp.Height / 2);
        }

        // 顶栏/右侧卡片里的"⋯"菜单：条目用 code 映射到具体动作
        private ContextMenuStrip BuildMenu(string[][] items)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Font = Ui.FBody();
            m.ShowImageMargin = false;
            m.Padding = new Padding(2, 4, 2, 4);
            foreach (string[] it in items)
            {
                if (it[0] == "-") { m.Items.Add(new ToolStripSeparator()); continue; }
                ToolStripMenuItem mi = new ToolStripMenuItem(it[0]);
                string code = it[1];
                mi.Click += delegate
                {
                    switch (code)
                    {
                        case "scan": ScanLan(); break;
                        case "recv": ShowReceiverDialog(); break;
                        case "send": ShowSendDialog(); break;
                        case "recent": ShowRecentDialog(); break;
                        case "add": EditDevice(null); break;
                        case "cred": EditSelectedDevice(); break;
                        case "connect": ConnectSelected(false); break;
                        case "disconnect": DisconnectSelected(); break;
                        case "proto": EditProtocols(); break;
                        case "bench": RunBench(); break;
                        case "diag": ExportDiagnostics(); break;
                        case "tmp": ShowTmpDialog(); break;
                        case "lang": ShowLanguageDialog(); break;
                        case "help": ShowHelp(); break;
                        case "all": SelectAll(); break;
                        case "none": lvLocal.SelectedItems.Clear(); UpdateSel(); break;
                        case "pack": DoPack(false); break;
                        case "open": OpenTarget(); break;
                        case "adv": ShowAdvancedDialog(); break;
                        case "folder":
                            FolderBrowserDialog d = new FolderBrowserDialog();
                            d.SelectedPath = txtLocalPath.Text;
                            if (d.ShowDialog() == DialogResult.OK) LoadLocal(d.SelectedPath);
                            break;
                    }
                };
                m.Items.Add(mi);
            }
            return m;
        }

        // 卡片右上角的小按钮：一律带文字，别让用户猜图标
        private FlatButton BarButton(string text, string tipText, EventHandler onClick)
        {
            FlatButton b = new FlatButton();
            b.Kind = BtnKind.Secondary;
            b.Text = text;
            b.AutoSize = true;
            b.Padding = new Padding(12, 5, 12, 5);
            b.Margin = new Padding(0, 0, 6, 0);
            b.Click += onClick;
            if (tips != null && !string.IsNullOrEmpty(tipText)) tips.SetToolTip(b, tipText);
            return b;
        }

        // 带下拉三角的小按钮：文字后面画 ▾，点了弹菜单
        private FlatButton CaretButton(string text, string tipText, EventHandler onClick)
        {
            FlatButton b = BarButton(text, tipText, onClick);
            b.ShowCaret = true;
            b.Size = b.GetPreferredSize(Size.Empty);
            return b;
        }

        private void BuildLeft(Control host)
        {
            host.BackColor = Ui.Bg;
            host.Padding = new Padding(14, 8, 7, 10);
            CardBox gb = gbLeft = new CardBox();
            gb.Bare = true;
            gb.Padding = new Padding(16, 14, 16, 12);
            gb.Dock = DockStyle.Fill;
            host.Controls.Add(gb);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.ColumnCount = 1;
            t.RowCount = 4;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            gb.Controls.Add(t);

            // 标题行：本地文件 + 三个图标按钮
            TableLayoutPanel hd = new TableLayoutPanel();
            hd.Dock = DockStyle.Fill;
            hd.AutoSize = true;
            hd.ColumnCount = 3;
            hd.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hd.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            hd.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hd.Margin = new Padding(0, 0, 0, 8);

            Label cap = new Label();
            cap.Text = Lang.T("本地文件");
            cap.Font = new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold);
            cap.ForeColor = Ui.Ink;
            cap.AutoSize = true;
            cap.Anchor = AnchorStyles.Left;
            cap.Margin = new Padding(0, 0, 8, 0);
            hd.Controls.Add(cap, 0, 0);

            Label hint = new Label();
            hint.Text = "";
            hint.ForeColor = Ui.Muted;
            hint.AutoSize = true;
            hint.Anchor = AnchorStyles.Left;
            hd.Controls.Add(hint, 1, 0);
            lblLocalHint = hint;

            FlowLayoutPanel icons = new FlowLayoutPanel();
            icons.AutoSize = true;
            icons.WrapContents = false;
            icons.Margin = new Padding(0);
            icons.Anchor = AnchorStyles.Right;
            icons.Controls.Add(BarButton(Lang.T("上一级"), Lang.T("回到上一级目录"), delegate { GoUpLocal(); }));
            icons.Controls.Add(BarButton(Lang.T("刷新"), Lang.T("重新读取当前文件夹"), delegate { LoadLocal(localPath); }));
            icons.Controls.Add(CaretButton(Lang.T("更多"), Lang.T("全选、取消勾选、打开文件夹…"), delegate
            {
                ContextMenuStrip m = BuildMenu(new string[][] {
                    new string[] { Lang.T("全选"), "all" },
                    new string[] { Lang.T("取消勾选"), "none" },
                    new string[] { "-", "" },
                    new string[] { Lang.T("打开文件夹…"), "folder" }
                });
                m.Show(icons, new Point(icons.Width - m.Width + 6, icons.Height));
            }));
            hd.Controls.Add(icons, 2, 0);
            t.Controls.Add(hd, 0, 0);

            // 路径行：盘符 + 路径 + 浏览
            TableLayoutPanel pb2 = new TableLayoutPanel();
            pb2.Dock = DockStyle.Fill;
            pb2.AutoSize = true;
            pb2.ColumnCount = 3;
            pb2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pb2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pb2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pb2.Margin = new Padding(0, 0, 0, 10);

            cbDrives = new ComboBox();
            cbDrives.DropDownStyle = ComboBoxStyle.DropDownList;
            cbDrives.Width = 80;
            cbDrives.Margin = new Padding(0, 3, 8, 3);
            cbDrives.SelectedIndexChanged += delegate
            {
                if (suppressDriveEvent || cbDrives.SelectedItem == null) return;
                localPath = cbDrives.SelectedItem.ToString();
                LoadLocal(localPath);
            };
            pb2.Controls.Add(cbDrives, 0, 0);

            txtLocalPath = new TextBox();
            txtLocalPath.Text = localPath;
            txtLocalPath.Dock = DockStyle.Fill;
            txtLocalPath.Margin = new Padding(0, 4, 8, 4);
            txtLocalPath.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) LoadLocal(txtLocalPath.Text); };
            pb2.Controls.Add(txtLocalPath, 1, 0);

            FlatButton br = new FlatButton();
            br.Text = Lang.T("浏览…");
            br.AutoSize = true;
            br.Padding = new Padding(12, 4, 12, 4);
            br.Anchor = AnchorStyles.Left;
            br.Margin = new Padding(0, 4, 0, 2);
            br.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.SelectedPath = txtLocalPath.Text;
                if (d.ShowDialog() == DialogResult.OK) LoadLocal(d.SelectedPath);
            };
            pb2.Controls.Add(br, 2, 0);
            t.Controls.Add(pb2, 0, 1);

            lvLocal = MakeListView(true);
            Ui.StyleList(lvLocal);
            Ui.SetRowHeight(lvLocal, 30);
            lvLocal.Columns.Add(Lang.T("名称"), 320, HorizontalAlignment.Left);
            lvLocal.Columns.Add(Lang.T("大小"), 90, HorizontalAlignment.Right);
            lvLocal.Columns.Add(Lang.T("修改时间"), 140, HorizontalAlignment.Left);
            lvLocal.DoubleClick += delegate { OpenSelectedLocal(); };
            lvLocal.ItemSelectionChanged += delegate { UpdateSel(); };
            t.Controls.Add(lvLocal, 0, 2);

            // 底部：已选摘要（左）+ 提示（右）
            TableLayoutPanel ft = new TableLayoutPanel();
            ft.Dock = DockStyle.Fill;
            ft.AutoSize = true;
            ft.ColumnCount = 2;
            ft.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ft.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ft.Margin = new Padding(0, 10, 0, 0);

            lblSel = new Label();
            lblSel.Text = Lang.T("未选择");
            lblSel.ForeColor = Ui.Muted;
            lblSel.AutoSize = true;
            lblSel.Anchor = AnchorStyles.Left;
            lblSel.Margin = new Padding(2, 0, 0, 0);
            ft.Controls.Add(lblSel, 0, 0);

            Label tip = new Label();
            tip.Text = Lang.T("双击进入文件夹");
            tip.ForeColor = Ui.Muted;
            tip.AutoSize = true;
            tip.Anchor = AnchorStyles.Right;
            ft.Controls.Add(tip, 1, 0);
            t.Controls.Add(ft, 0, 3);
        }

        private void BuildRight(Control host)
        {
            host.BackColor = Ui.Bg;
            host.Padding = new Padding(7, 8, 14, 10);
            CardBox gb = gbRight = new CardBox();
            gb.Bare = true;
            gb.Padding = new Padding(16, 14, 16, 12);
            gb.Dock = DockStyle.Fill;
            host.Controls.Add(gb);

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.ColumnCount = 1;
            t.RowCount = 5;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            gb.Controls.Add(t);

            // 标题行：目标设备 + 状态 + 添加 + ⋯
            TableLayoutPanel hd = new TableLayoutPanel();
            hd.Dock = DockStyle.Fill;
            hd.AutoSize = true;
            hd.ColumnCount = 4;
            hd.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hd.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            hd.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hd.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hd.Margin = new Padding(0, 0, 0, 8);

            Label cap = new Label();
            cap.Text = Lang.T("目标设备");
            cap.Font = new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold);
            cap.ForeColor = Ui.Ink;
            cap.AutoSize = true;
            cap.Anchor = AnchorStyles.Left;
            cap.Margin = new Padding(0, 0, 10, 0);
            hd.Controls.Add(cap, 0, 0);

            Label cnt = new Label();
            cnt.Text = "";
            cnt.ForeColor = Ui.Ok;
            cnt.AutoSize = true;
            cnt.Anchor = AnchorStyles.Left;
            hd.Controls.Add(cnt, 1, 0);
            lblDevCount = cnt;

            FlatButton add = new FlatButton();
            add.Kind = BtnKind.Secondary;
            add.Text = Lang.T("＋ 添加设备");
            add.AutoSize = true;
            add.Padding = new Padding(12, 5, 12, 5);
            add.Margin = new Padding(0, 0, 6, 0);
            add.Anchor = AnchorStyles.Right;
            add.Click += delegate { EditDevice(null); };
            if (tips != null) tips.SetToolTip(add, Lang.T("手动填 IP、共享名和账号密码"));
            hd.Controls.Add(add, 2, 0);

            FlatButton more = new FlatButton();
            more.Kind = BtnKind.Secondary;
            more.Text = Lang.T("更多");
            more.ShowCaret = true;
            more.AutoSize = true;
            more.Padding = new Padding(12, 5, 12, 5);
            more.Margin = new Padding(0, 0, 0, 0);
            more.Anchor = AnchorStyles.Right;
            if (tips != null) tips.SetToolTip(more, Lang.T("扫描局域网、连接 / 断开、编辑凭据、测速选优…"));
            more.Click += delegate
            {
                ContextMenuStrip m = BuildMenu(new string[][] {
                    new string[] { Lang.T("扫描局域网"), "scan" },
                    new string[] { "-", "" },
                    new string[] { Lang.T("连接 / 打开远端"), "connect" },
                    new string[] { Lang.T("断开"), "disconnect" },
                    new string[] { Lang.T("编辑凭据…"), "cred" },
                    new string[] { Lang.T("测速选优"), "bench" },
                    new string[] { Lang.T("协议设置…"), "proto" },
                    new string[] { "-", "" },
                    new string[] { Lang.T("导出诊断包"), "diag" },
                    new string[] { Lang.T("打包缓存…"), "tmp" }
                });
                m.Show(more, new Point(more.Width - m.Width + 8, more.Height));
            };
            hd.Controls.Add(more, 3, 0);
            t.Controls.Add(hd, 0, 0);

            lvDev = MakeListView(false);
            Ui.StyleList(lvDev);
            Ui.SetRowHeight(lvDev, 34);
            lvDev.Columns.Add(Lang.T("设备名"), 150, HorizontalAlignment.Left);
            lvDev.Columns.Add(Lang.T("IP 地址"), 118, HorizontalAlignment.Left);
            lvDev.Columns.Add(Lang.T("共享"), 62, HorizontalAlignment.Left);
            lvDev.Columns.Add(Lang.T("协议"), 86, HorizontalAlignment.Left);
            lvDev.Columns.Add(Lang.T("实测/选用"), 130, HorizontalAlignment.Left);
            lvDev.Columns.Add(Lang.T("状态"), 62, HorizontalAlignment.Left);
            lvDev.DoubleClick += delegate { ConnectSelected(true); };
            lvDev.SelectedIndexChanged += delegate { UpdateMountLabel(); };
            t.Controls.Add(lvDev, 0, 1);

            // 目标目录行
            TableLayoutPanel rp = new TableLayoutPanel();
            rp.Dock = DockStyle.Fill;
            rp.AutoSize = true;
            rp.ColumnCount = 5;
            rp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rp.Margin = new Padding(0, 10, 0, 8);

            Label l1 = new Label();
            l1.Text = Lang.T("目标目录"); l1.AutoSize = true; l1.Anchor = AnchorStyles.Left;
            l1.Margin = new Padding(0, 0, 8, 0);
            rp.Controls.Add(l1, 0, 0);

            txtRemote = new TextBox();
            txtRemote.Dock = DockStyle.Fill;
            txtRemote.Margin = new Padding(0, 4, 8, 4);
            txtRemote.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) LoadRemote(txtRemote.Text); };
            rp.Controls.Add(txtRemote, 1, 0);

            FlatButton rf = new FlatButton();
            rf.Text = Lang.T("刷新"); rf.AutoSize = true; rf.Padding = new Padding(12, 4, 12, 4); rf.Anchor = AnchorStyles.Left;
            rf.Margin = new Padding(0, 2, 6, 2);
            rf.Click += delegate { RefreshRemoteView(); };
            if (tips != null) tips.SetToolTip(rf, Lang.T("重新读取目标目录"));
            rp.Controls.Add(rf, 2, 0);

            FlatButton mk = new FlatButton();
            mk.Text = Lang.T("新建文件夹"); mk.AutoSize = true; mk.Padding = new Padding(12, 4, 12, 4); mk.Anchor = AnchorStyles.Left;
            mk.Margin = new Padding(0, 2, 6, 2);
            mk.Click += delegate { MakeRemoteDir(); };
            rp.Controls.Add(mk, 3, 0);

            FlatButton upr = new FlatButton();
            upr.Text = Lang.T("上级目录"); upr.AutoSize = true; upr.Padding = new Padding(12, 4, 12, 4); upr.Anchor = AnchorStyles.Left;
            upr.Margin = new Padding(0, 2, 0, 2);
            upr.Click += delegate { RemoteUp(); };
            rp.Controls.Add(upr, 4, 0);
            t.Controls.Add(rp, 0, 2);

            lvRemote = MakeListView(false);
            Ui.StyleList(lvRemote);
            Ui.SetRowHeight(lvRemote, 28);
            lvRemote.Columns.Add(Lang.T("名称"), 330, HorizontalAlignment.Left);
            lvRemote.Columns.Add(Lang.T("大小"), 90, HorizontalAlignment.Right);
            lvRemote.DoubleClick += delegate { OpenSelectedRemote(); };
            t.Controls.Add(lvRemote, 0, 3);

            // 底部：连接状态（左）+ 扫描信息（右）
            TableLayoutPanel ft = new TableLayoutPanel();
            ft.Dock = DockStyle.Fill;
            ft.AutoSize = true;
            ft.ColumnCount = 3;
            ft.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ft.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ft.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ft.Margin = new Padding(0, 10, 0, 0);

            lblMount = new Label();
            lblMount.Text = Lang.T("未连接");
            lblMount.ForeColor = Ui.Muted;
            lblMount.AutoSize = true;
            lblMount.Anchor = AnchorStyles.Left;
            lblMount.Margin = new Padding(2, 0, 0, 0);
            ft.Controls.Add(lblMount, 0, 0);

            FlatButton cancelScan = new FlatButton();
            cancelScan.Kind = BtnKind.Secondary;
            cancelScan.Text = Lang.T("取消扫描");
            cancelScan.AutoSize = true;
            cancelScan.Padding = new Padding(10, 3, 10, 3);
            cancelScan.Margin = new Padding(0, 0, 8, 0);
            cancelScan.Visible = false;
            cancelScan.Click += delegate { scanCancel = true; lblScanInfo.Text = Lang.T("正在停止扫描…"); };
            btnScanCancel = cancelScan;
            ft.Controls.Add(cancelScan, 1, 0);

            lblScanInfo = new Label();
            lblScanInfo.Text = "";
            lblScanInfo.ForeColor = Ui.Muted;
            lblScanInfo.AutoSize = true;
            lblScanInfo.Anchor = AnchorStyles.Right;
            ft.Controls.Add(lblScanInfo, 2, 0);
            t.Controls.Add(ft, 0, 4);
        }

        private void BuildBottom(Control host)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.ColumnCount = 1;
            t.RowCount = 2;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.Padding = new Padding(14, 4, 14, 10);
            host.Controls.Add(t);

            // ---- 传输条 ----
            CardBox bar = new CardBox();
            bar.Bare = true;
            bar.Padding = new Padding(14, 12, 14, 10);
            bar.Dock = DockStyle.Fill;
            bar.AutoSize = true;
            bar.Margin = new Padding(0, 0, 0, 10);

            TableLayoutPanel bt = new TableLayoutPanel();
            bt.Dock = DockStyle.Fill;
            bt.AutoSize = true;
            bt.ColumnCount = 1;
            bt.RowCount = 2;
            bt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bar.Controls.Add(bt);

            // 第 1 行：主按钮 + 拆分箭头 + 进度 + 百分比 + 高级 + 停止
            TableLayoutPanel r2 = new TableLayoutPanel();
            r2.Dock = DockStyle.Fill;
            r2.AutoSize = true;
            r2.ColumnCount = 7;
            r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            r2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            FlowLayoutPanel left = new FlowLayoutPanel();
            left.AutoSize = true;
            left.WrapContents = false;
            left.Margin = new Padding(0);
            left.Anchor = AnchorStyles.Left;

            btnStart = new FlatButton();
            btnStart.Text = Lang.T("开始传输");
            btnStart.AutoSize = true;
            btnStart.Kind = BtnKind.Primary;
            btnStart.Font = Ui.FStrong();
            btnStart.Padding = new Padding(24, 10, 24, 10);
            btnStart.Margin = new Padding(0, 0, 4, 0);
            btnStart.Click += delegate { StartTransfer(); };
            left.Controls.Add(btnStart);

            FlatButton caret = new FlatButton();
            caret.Kind = BtnKind.Primary;
            caret.Text = "▾";
            caret.AutoSize = false;
            caret.Size = new Size(26, btnStart.PreferredSize.Height);
            caret.Padding = new Padding(0);
            caret.Margin = new Padding(0, 0, 12, 0);
            caret.Click += delegate
            {
                ContextMenuStrip m = BuildMenu(new string[][] {
                    new string[] { Lang.T("仅打包（不发）"), "pack" },
                    new string[] { Lang.T("打开目标目录"), "open" },
                    new string[] { "-", "" },
                    new string[] { Lang.T("打包缓存…"), "tmp" }
                });
                m.Show(caret, new Point(0, caret.Height));
            };
            left.Controls.Add(caret);
            r2.Controls.Add(left, 0, 0);

            // 进度条 + 百分比放同一格，上下两行
            TableLayoutPanel mid = new TableLayoutPanel();
            mid.Dock = DockStyle.Fill;
            mid.AutoSize = true;
            mid.ColumnCount = 2;
            mid.RowCount = 1;
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            mid.Margin = new Padding(6, 4, 12, 0);

            pb = new SlimBar();
            pb.Dock = DockStyle.Fill;
            pb.Margin = new Padding(0, 12, 10, 0);
            mid.Controls.Add(pb, 0, 0);

            lblPct = new Label();
            lblPct.Text = "0.0%";
            lblPct.Font = Ui.FStrong();
            lblPct.ForeColor = Ui.Ink;
            lblPct.AutoSize = true;
            lblPct.Anchor = AnchorStyles.Right;
            lblPct.Margin = new Padding(0, 8, 0, 0);
            mid.Controls.Add(lblPct, 1, 0);
            r2.Controls.Add(mid, 1, 0);

            FlatButton adv = new FlatButton();
            adv.Kind = BtnKind.Ghost;
            adv.Text = Lang.T("高级");
            adv.AutoSize = true;
            adv.Padding = new Padding(14, 8, 14, 8);
            adv.Margin = new Padding(0, 1, 8, 0);
            adv.Anchor = AnchorStyles.Right;
            adv.Click += delegate { ShowAdvancedDialog(); };
            r2.Controls.Add(adv, 2, 0);

            btnPause = new FlatButton();
            btnPause.Kind = BtnKind.Ghost;
            btnPause.Text = Lang.T("暂停");
            btnPause.AutoSize = true;
            btnPause.Padding = new Padding(14, 8, 14, 8);
            btnPause.Enabled = false;
            btnPause.Margin = new Padding(0, 1, 8, 0);
            btnPause.Anchor = AnchorStyles.Right;
            btnPause.Click += delegate { TogglePause(); };
            r2.Controls.Add(btnPause, 3, 0);

            btnStop = new FlatButton();
            btnStop.Text = Lang.T("停止");
            btnStop.AutoSize = true;
            btnStop.Padding = new Padding(18, 8, 18, 8);
            btnStop.Enabled = false;
            btnStop.Margin = new Padding(0, 1, 0, 0);
            btnStop.Anchor = AnchorStyles.Right;
            btnStop.Click += delegate { StopTransfer(); };
            r2.Controls.Add(btnStop, 4, 0);

            bt.Controls.Add(r2, 0, 0);

            // 第 2 行：速度 · 剩余 · 文件 · 状态
            FlowLayoutPanel r3 = new FlowLayoutPanel();
            r3.Dock = DockStyle.Fill;
            r3.AutoSize = true;
            r3.WrapContents = false;
            r3.Margin = new Padding(0, 8, 0, 0);

            lblSpeed = new Label();
            lblSpeed.Text = Lang.T("速度 --"); lblSpeed.AutoSize = true;
            lblSpeed.ForeColor = Ui.Muted;
            lblSpeed.Margin = new Padding(2, 0, 18, 0);
            r3.Controls.Add(lblSpeed);

            lblEta = new Label();
            lblEta.Text = Lang.T("剩余 --"); lblEta.AutoSize = true;
            lblEta.ForeColor = Ui.Muted;
            lblEta.Margin = new Padding(0, 0, 18, 0);
            r3.Controls.Add(lblEta);

            lblFiles = new Label();
            lblFiles.Text = Lang.T("文件 0 / 0"); lblFiles.AutoSize = true;
            lblFiles.ForeColor = Ui.Muted;
            lblFiles.Margin = new Padding(0, 0, 18, 0);
            r3.Controls.Add(lblFiles);

            lblStatus = new Label();
            lblStatus.Text = Lang.T("就绪"); lblStatus.AutoSize = true;
            lblStatus.ForeColor = Ui.Ink2;
            lblStatus.Margin = new Padding(0, 0, 0, 0);
            r3.Controls.Add(lblStatus);
            bt.Controls.Add(r3, 0, 1);

            t.Controls.Add(bar, 0, 0);

            // ---- 日志卡 ----
            CardBox lg = gbLog = new CardBox();
            lg.Bare = true;
            lg.Padding = new Padding(16, 10, 16, 12);
            lg.Dock = DockStyle.Fill;

            TableLayoutPanel lt = new TableLayoutPanel();
            lt.Dock = DockStyle.Fill;
            lt.ColumnCount = 1;
            lt.RowCount = 2;
            lt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lt.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            TableLayoutPanel lh = new TableLayoutPanel();
            lh.Dock = DockStyle.Fill;
            lh.AutoSize = true;
            lh.ColumnCount = 2;
            lh.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            lh.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lh.Margin = new Padding(0, 0, 0, 6);

            FlowLayoutPanel lhead = new FlowLayoutPanel();
            lhead.AutoSize = true;
            lhead.WrapContents = false;
            lhead.Margin = new Padding(0);
            lhead.Anchor = AnchorStyles.Left;

            Label lcap = new Label();
            lcap.Text = Lang.T("日志");
            lcap.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            lcap.ForeColor = Ui.Ink;
            lcap.AutoSize = true;
            lcap.Margin = new Padding(0, 0, 12, 0);
            lhead.Controls.Add(lcap);

            Label lhint = new Label();
            lhint.Text = Lang.T("每次连接、协议切换、失败原因都会记在这里");
            lhint.ForeColor = Ui.Muted;
            lhint.AutoSize = true;
            lhint.Margin = new Padding(0, 3, 0, 0);
            lhead.Controls.Add(lhint);

            lh.Controls.Add(lhead, 0, 0);

            FlatButton clr = new FlatButton();
            clr.Kind = BtnKind.Ghost;
            clr.Text = Lang.T("清屏");
            clr.AutoSize = true;
            clr.Padding = new Padding(10, 4, 10, 4);
            clr.Anchor = AnchorStyles.Right;
            if (tips != null) tips.SetToolTip(clr, Lang.T("只清空这里的显示，不删日志文件"));
            clr.Click += delegate { txtLog.Clear(); };
            lh.Controls.Add(clr, 1, 0);
            lt.Controls.Add(lh, 0, 0);

            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.ReadOnly = true;
            txtLog.Dock = DockStyle.Fill;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.Font = Ui.FMono();
            txtLog.BackColor = Ui.CardSoft;
            lt.Controls.Add(txtLog, 0, 1);
            lg.Controls.Add(lt);
            t.Controls.Add(lg, 0, 1);

            // 兼容旧逻辑：仅打包 / 打开目标 的可用状态仍在这两个按钮上维护（不显示，动作走菜单）
            btnPackOnly = new FlatButton(); btnPackOnly.Text = Lang.T("仅打包");
            btnOpenTarget = new FlatButton(); btnOpenTarget.Text = Lang.T("打开目标");
            btnTmp = new FlatButton(); btnTmp.Text = Lang.T("打包缓存");
            BuildAdvancedPanel();
        }

// 高级设置里的控件（线程 / 并行流 / 子目录 / 打包格式）
        // 这些控件常驻在这个 Panel 里，弹窗打开时挂进去、关闭时摘下来，值一直保留。
        private Panel advPanel;
        private ComboBox cbConflict;
        private TextBox txtSpeed;
        private CheckBox chkNativeDir;
        private void BuildAdvancedPanel()
        {
            advPanel = new Panel();
            advPanel.Size = new Size(440, 360);
            advPanel.BackColor = Ui.Card;

            Label l1 = new Label(); l1.Text = Lang.T("线程数"); l1.TextAlign = ContentAlignment.MiddleLeft;
            l1.SetBounds(0, 6, 92, 22);
            advPanel.Controls.Add(l1);
            cbThreads = new ComboBox();
            cbThreads.DropDownStyle = ComboBoxStyle.DropDownList;
            cbThreads.Items.AddRange(new object[] { "4", "8", "16", "32" });
            cbThreads.SelectedItem = cfg.Threads.ToString();
            if (cbThreads.SelectedIndex < 0) cbThreads.SelectedIndex = 1;
            cbThreads.SetBounds(100, 4, 96, 24);
            advPanel.Controls.Add(cbThreads);

            Label l2 = new Label(); l2.Text = Lang.T("并行流"); l2.TextAlign = ContentAlignment.MiddleLeft;
            l2.SetBounds(0, 44, 92, 22);
            advPanel.Controls.Add(l2);
            cbStreams = new ComboBox();
            cbStreams.DropDownStyle = ComboBoxStyle.DropDownList;
            cbStreams.Items.AddRange(new object[] { "1", "2", "4", "8" });
            cbStreams.SelectedIndex = 0;
            cbStreams.SetBounds(100, 42, 96, 24);
            advPanel.Controls.Add(cbStreams);

            Label l3 = new Label(); l3.Text = Lang.T("目标子目录"); l3.TextAlign = ContentAlignment.MiddleLeft;
            l3.AutoSize = true; l3.SetBounds(0, 82, 110, 22);
            advPanel.Controls.Add(l3);
            txtSubdir = new TextBox();
            txtSubdir.SetBounds(118, 80, 322, 24);
            advPanel.Controls.Add(txtSubdir);

            Label l4 = new Label(); l4.Text = Lang.T("打包格式"); l4.TextAlign = ContentAlignment.MiddleLeft;
            l4.AutoSize = true; l4.SetBounds(0, 120, 110, 22);
            advPanel.Controls.Add(l4);
            rbZip = new RadioButton();
            rbZip.Text = Lang.T("zip（Win7 可直接解压）");
            // 默认两个都不勾：勾上才是Lang.T("要打包")，勾哪个就是打包成哪种格式
            rbZip.SetBounds(118, 118, 170, 24);
            advPanel.Controls.Add(rbZip);
            rbTar = new RadioButton();
            rbTar.Text = Lang.T("tar（无压缩更快）");
            rbTar.SetBounds(300, 118, 130, 24);
            advPanel.Controls.Add(rbTar);

            Label note = new Label();
            note.Text = Lang.T("两个都不勾 = 按原样传文件；勾选后整批打成一个包再传。");
            note.ForeColor = Ui.Muted;
            note.SetBounds(0, 150, 440, 20);
            advPanel.Controls.Add(note);

            Label l5 = new Label(); l5.Text = Lang.T("同名文件"); l5.TextAlign = ContentAlignment.MiddleLeft;
            l5.AutoSize = true; l5.SetBounds(0, 184, 110, 22);
            advPanel.Controls.Add(l5);
            cbConflict = new ComboBox();
            cbConflict.DropDownStyle = ComboBoxStyle.DropDownList;
            cbConflict.Items.AddRange(new object[] { Lang.T("覆盖"), Lang.T("跳过"), Lang.T("自动重命名"), Lang.T("每次询问") });
            cbConflict.SelectedIndex = Math.Max(0, Math.Min(3, cfg.Conflict));
            cbConflict.SetBounds(118, 182, 130, 24);
            advPanel.Controls.Add(cbConflict);

            Label l6 = new Label(); l6.Text = Lang.T("限速"); l6.TextAlign = ContentAlignment.MiddleLeft;
            l6.SetBounds(260, 184, 44, 22);
            advPanel.Controls.Add(l6);
            txtSpeed = new TextBox();
            txtSpeed.Text = cfg.SpeedKBps > 0 ? cfg.SpeedKBps.ToString() : "0";
            txtSpeed.SetBounds(306, 182, 70, 24);
            advPanel.Controls.Add(txtSpeed);
            Label l6b = new Label(); l6b.Text = "KB/s"; l6b.ForeColor = Ui.Muted;
            l6b.SetBounds(382, 184, 58, 22);
            advPanel.Controls.Add(l6b);

            chkNativeDir = new CheckBox();
            chkNativeDir.Text = Lang.T("目录也逐文件传（所有协议可用，能暂停/续传，但小文件会慢一些）");
            chkNativeDir.Checked = cfg.NativeDir;
            chkNativeDir.SetBounds(0, 218, 440, 24);
            advPanel.Controls.Add(chkNativeDir);

            Label note2 = new Label();
            note2.Text = Lang.T("冲突策略和限速对逐文件传输生效（KB/s，0 = 不限速）；\nSMB 目录不勾逐文件时仍走 robocopy。");
            note2.ForeColor = Ui.Muted;
            note2.SetBounds(0, 252, 440, 56);
            advPanel.Controls.Add(note2);

            Label note3 = new Label();
            note3.Text = Lang.T("这些设置会记住，下次不用再调。");
            note3.ForeColor = Ui.Muted;
            note3.SetBounds(0, 316, 440, 20);
            advPanel.Controls.Add(note3);
        }

        private void ShowAdvancedDialog()
        {
            Form f = new Form();
            f.Text = Lang.T("传输设置");
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Ui.Card;
            f.Font = Font;
            f.ClientSize = new Size(480, 430);
            f.AutoScaleMode = AutoScaleMode.None;

            // 暂存旧值，取消时还原
            string oldT = cbThreads.SelectedItem == null ? "8" : cbThreads.SelectedItem.ToString();
            string oldS = cbStreams.SelectedItem == null ? "1" : cbStreams.SelectedItem.ToString();
            string oldSub = txtSubdir.Text;
            bool oldZip = rbZip.Checked, oldTar = rbTar.Checked;
            int oldCf = cbConflict.SelectedIndex;
            string oldSp = txtSpeed.Text;
            bool oldNd = chkNativeDir.Checked;

            advPanel.Parent = null;
            advPanel.Location = new Point(20, 16);
            f.Controls.Add(advPanel);

            FlatButton ok = new FlatButton();
            ok.Kind = BtnKind.Primary;
            ok.Text = Lang.T("保存");
            ok.SetBounds(272, 380, 88, 34);
            ok.Click += delegate
            {
                try { cfg.Threads = int.Parse(cbThreads.SelectedItem.ToString()); } catch { }
                cfg.Conflict = cbConflict.SelectedIndex;
                int sp;
                if (int.TryParse(txtSpeed.Text.Trim(), out sp) && sp >= 0) cfg.SpeedKBps = sp;
                cfg.NativeDir = chkNativeDir.Checked;
                cfg.Save();
                f.DialogResult = DialogResult.OK;
                f.Close();
            };
            f.Controls.Add(ok);

            FlatButton cancel = new FlatButton();
            cancel.Text = Lang.T("取消");
            cancel.SetBounds(370, 380, 88, 34);
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Click += delegate { f.Close(); };
            f.Controls.Add(cancel);
            f.CancelButton = cancel;

            float k = DlgScale(f);
            Trace("advdlg:scale=" + k);
            ShotDialog(f, "dlg_adv");

            DialogResult r = f.ShowDialog(this);
            if (r != DialogResult.OK)
            {
                if (cbThreads.Items.Contains(oldT)) cbThreads.SelectedItem = oldT;
                if (cbStreams.Items.Contains(oldS)) cbStreams.SelectedItem = oldS;
                txtSubdir.Text = oldSub;
                rbZip.Checked = oldZip;
                rbTar.Checked = oldTar;
                if (oldCf >= 0 && oldCf < cbConflict.Items.Count) cbConflict.SelectedIndex = oldCf;
                txtSpeed.Text = oldSp;
                chkNativeDir.Checked = oldNd;
            }
            advPanel.Parent = null;
            f.Dispose();
        }

        private void ShowLanguageDialog()
        {
            Form f = new Form();
            f.Text = Lang.T("语言");
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Ui.Card;
            f.Font = Font;
            f.ClientSize = new Size(360, 150);
            f.AutoScaleMode = AutoScaleMode.None;

            Label l = new Label();
            l.Text = Lang.T("语言：");
            l.SetBounds(20, 20, 120, 22);
            f.Controls.Add(l);

            ComboBox cb = new ComboBox();
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.Items.Add("中文");
            cb.Items.Add("English");
            cb.SelectedIndex = Lang.Current == Lang.Zh ? 0 : 1;
            cb.SetBounds(140, 18, 180, 24);
            f.Controls.Add(cb);

            FlatButton ok = new FlatButton();
            ok.Kind = BtnKind.Primary;
            ok.Text = Lang.T("保存");
            ok.SetBounds(170, 90, 80, 32);
            ok.Click += delegate
            {
                cfg.Language = cb.SelectedIndex == 0 ? Lang.Zh : Lang.En;
                Lang.SetCurrent(cfg.Language);
                cfg.Save();
                f.DialogResult = DialogResult.OK;
                f.Close();
                Application.Restart();
            };
            f.Controls.Add(ok);

            FlatButton cancel = new FlatButton();
            cancel.Text = Lang.T("取消");
            cancel.SetBounds(260, 90, 80, 32);
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Click += delegate { f.Close(); };
            f.Controls.Add(cancel);
            f.CancelButton = cancel;

            DlgScale(f);
            f.ShowDialog(this);
        }

        private ListView MakeListView(bool multi)
        {
            ListView lv = new ListView();
            lv.Dock = DockStyle.Fill;
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.MultiSelect = multi;
            lv.HideSelection = false;
            lv.GridLines = false;
            lv.BorderStyle = BorderStyle.FixedSingle;
            return lv;
        }

        // -----------------------------------------------------------------
        // 本地浏览
        // -----------------------------------------------------------------
        private void FillDrives()
        {
            cbDrives.Items.Clear();
            foreach (string d in Directory.GetLogicalDrives()) cbDrives.Items.Add(d);
        }

        private void HandleDroppedPaths(string[] paths)
        {
            if (paths == null || paths.Length == 0) return;
            string parent = null;
            foreach (string p in paths)
            {
                if (!File.Exists(p) && !Directory.Exists(p)) continue;
                string dir = Directory.Exists(p) ? Path.GetDirectoryName(p.TrimEnd('\\', '/')) : Path.GetDirectoryName(p);
                if (dir == null) continue;
                if (parent == null) parent = dir;
                else if (!string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase))
                {
                    Msg.Show(Lang.T("一次只能拖入同一个文件夹里的内容。\n可以分几次拖，或用“浏览”切换目录。"),
                        Lang.T("拖入多个位置"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
            if (parent == null) return;
            LoadLocal(parent);
            HashSet<string> set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            suppressSelUpdate = true;
            lvLocal.BeginUpdate();
            try
            {
                foreach (ListViewItem it in lvLocal.Items)
                    it.Selected = set.Contains((string)it.Tag);
            }
            finally
            {
                lvLocal.EndUpdate();
                suppressSelUpdate = false;
            }
            UpdateSel();
        }

        private void LoadLocal(string path)
        {
            if (!Directory.Exists(path))
            {
                Msg.Show(Lang.T("目录不存在：\n") + path);
                return;
            }
            localPath = path;
            Trace("loadlocal:enter " + path);
            txtLocalPath.Text = path;
            suppressDriveEvent = true;
            string root = path.Length >= 2 ? path.Substring(0, 2) + "\\" : "";
            if (root != "" && cbDrives.Items.Contains(root)) cbDrives.SelectedItem = root;
            suppressDriveEvent = false;
            lvLocal.BeginUpdate();
            lvLocal.Items.Clear();
            List<DirectoryInfo> dirs = new List<DirectoryInfo>();
            List<FileInfo> files = new List<FileInfo>();
            try
            {
                foreach (string e in Directory.EnumerateFileSystemEntries(path))
                {
                    try
                    {
                        FileAttributes at = File.GetAttributes(e);
                        if ((at & FileAttributes.Directory) != 0) dirs.Add(new DirectoryInfo(e));
                        else files.Add(new FileInfo(e));
                    }
                    catch { }
                }
            }
            catch (Exception ex) { Msg.Show(Lang.T("无法读取：\n") + ex.Message); }
            dirs.Sort(delegate(DirectoryInfo a, DirectoryInfo b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            files.Sort(delegate(FileInfo a, FileInfo b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            foreach (DirectoryInfo d in dirs)
            {
                ListViewItem it = new ListViewItem(d.Name);
                it.SubItems.Add("");
                try { it.SubItems.Add(d.LastWriteTime.ToString("yyyy-MM-dd HH:mm")); }
                catch { it.SubItems.Add(""); }
                it.ForeColor = Ui.PrimaryDark;
                it.Tag = d.FullName;
                lvLocal.Items.Add(it);
            }
            foreach (FileInfo f in files)
            {
                ListViewItem it = new ListViewItem(f.Name);
                try { it.SubItems.Add(Human(f.Length)); } catch { it.SubItems.Add(""); }
                try { it.SubItems.Add(f.LastWriteTime.ToString("yyyy-MM-dd HH:mm")); } catch { it.SubItems.Add(""); }
                it.Tag = f.FullName;
                lvLocal.Items.Add(it);
            }
            lvLocal.EndUpdate();
            Trace("loadlocal:items=" + lvLocal.Items.Count + " dirs=" + dirs.Count + " files=" + files.Count);
            Ui.FitLater(lvLocal);
            UpdateSel();
        }

        private void GoUpLocal()
        {
            string p = Path.GetDirectoryName(localPath.TrimEnd('\\'));
            if (p != null && Directory.Exists(p)) LoadLocal(p);
        }

        private void OpenSelectedLocal()
        {
            if (lvLocal.SelectedItems.Count == 0) return;
            string p = (string)lvLocal.SelectedItems[0].Tag;
            if (Directory.Exists(p)) LoadLocal(p);
        }

        private void SelectAll()
        {
            // 逐项 API 选中会触发 N 次 ItemSelectionChanged；以前每次都同步递归统计体积，
            // 一下就卡死（C:\Users 下几万个文件 × 56 项）。这里先屏蔽重算，最后只算一次。
            suppressSelUpdate = true;
            lvLocal.BeginUpdate();
            try
            {
                foreach (ListViewItem it in lvLocal.Items) it.Selected = true;
            }
            finally
            {
                lvLocal.EndUpdate();
                suppressSelUpdate = false;
            }
            UpdateSel();
        }

        private void UpdateSel()
        {
            if (suppressSelUpdate) return;
            selectedItems.Clear();
            foreach (ListViewItem it in lvLocal.SelectedItems) selectedItems.Add((string)it.Tag);
            int gen = ++selGen;                      // 每次选择变化发一个新号，旧的后台统计自动作废
            if (selectedItems.Count == 0) { lblSel.Text = Lang.T("未选择"); return; }

            // 体积统计要递归走目录（几十万文件得走好一会儿），一律放后台：
            // 界面上先立刻给出项数，算完再把大小补到后面，绝不阻塞点击。
            List<string> snap = new List<string>(selectedItems);
            lblSel.Text = string.Format(Lang.T("已选 {0} 项"), snap.Count);
            Thread th = new Thread(delegate()
            {
                long total = 0;
                bool cut = false;
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);   // 整体预算，超时就按已算出的下限报
                int cap = Math.Min(snap.Count, 200);
                for (int i = 0; i < cap; i++)
                {
                    if (gen != selGen) return;                         // 选择已变，丢弃本次结果
                    if (DateTime.UtcNow > deadline) { cut = true; break; }
                    string p = snap[i];
                    try
                    {
                        if (Directory.Exists(p))
                        {
                            long b; int f, d; bool c2;
                            SizeScan.Scan(p, out b, out f, out d, deadline, out c2);
                            total += b;
                            if (c2) { cut = true; break; }
                        }
                        else if (File.Exists(p)) total += new FileInfo(p).Length;
                    }
                    catch { }
                }
                long totalFinal = total; int n = snap.Count; bool c3 = cut;
                SafeUi(delegate
                {
                    if (gen != selGen) return;
                    if (n > 200)
                        lblSel.Text = string.Format(Lang.T("已选 {0} 项，约 {1}（仅统计前 200 项）"), n, Human(totalFinal));
                    else if (c3)
                        lblSel.Text = string.Format(Lang.T("已选 {0} 项，已统计 {1}（目录较大没数完，实际更大）"), n, Human(totalFinal));
                    else
                        lblSel.Text = string.Format(Lang.T("已选 {0} 项，约 {1}"), n, Human(totalFinal));
                });
            });
            th.IsBackground = true;
            th.Start();
        }

        // -----------------------------------------------------------------
        // 设备
        // -----------------------------------------------------------------
        private void LoadDeviceRows()
        {
            string keepIp = "";
            Device keep = SelectedDevice();
            if (keep != null) keepIp = keep.Ip;
            lvDev.BeginUpdate();
            lvDev.Items.Clear();
            List<Device> ordered = new List<Device>(cfg.Devices);
            ordered.Sort(delegate(Device a, Device b)
            {
                return string.Compare(b.LastUsed ?? "", a.LastUsed ?? "", StringComparison.Ordinal);
            });
            foreach (Device d in ordered)
            {
                ListViewItem it = new ListViewItem(string.IsNullOrEmpty(d.Name) ? d.Ip : d.Name);
                it.SubItems.Add(d.Ip);
                it.SubItems.Add(d.LastShare ?? "");
                it.SubItems.Add(d.ProtocolText());
                it.SubItems.Add(BenchStore.RecommendText(d));
                it.SubItems.Add(Lang.T("已保存"));
                it.Tag = d;
                lvDev.Items.Add(it);
            }
            lvDev.EndUpdate();
            // 刷新设备表时保留原选中设备；只有原设备已被删除时才选第一台。
            ListViewItem pick = null;
            foreach (ListViewItem it in lvDev.Items)
            {
                Device d = it.Tag as Device;
                if (d != null && string.Equals(d.Ip, keepIp, StringComparison.OrdinalIgnoreCase)) { pick = it; break; }
            }
            if (pick == null && lvDev.Items.Count > 0) pick = lvDev.Items[0];
            if (pick != null)
            {
                pick.Selected = true;
                pick.Focused = true;
                try { pick.EnsureVisible(); } catch { }
            }
            SetDevCount();
            Ui.FitLater(lvDev);
        }

        private void AddDeviceRow(string name, string ip, string share, string status, Device dev)
        {
            ListViewItem it = new ListViewItem(name);
            it.SubItems.Add(ip);
            it.SubItems.Add(share ?? "");
            it.SubItems.Add(dev == null ? "SMB" : dev.ProtocolText());
            it.SubItems.Add(dev == null ? "" : BenchStore.RecommendText(dev));
            it.SubItems.Add(status);
            it.Tag = dev ?? new Device { Ip = ip, LastShare = share };
            if (status == Lang.T("已连接")) it.ForeColor = Color.FromArgb(19, 115, 51);
            else if (status.IndexOf(Lang.T("失败")) >= 0) it.ForeColor = Color.FromArgb(179, 38, 30);
            lvDev.Items.Add(it);
            SetDevCount();
        }

        private void SetDevCount()
        {
            if (lblDevCount == null) return;
            int n = lvDev.Items.Count;
            lblDevCount.Text = n == 0 ? Lang.T("还没有设备，点右上角＋添加") : n + Lang.T(" 台已保存");
        }

        private Device SelectedDevice()
        {
            if (lvDev.SelectedItems.Count == 0) return null;
            return (Device)lvDev.SelectedItems[0].Tag;
        }

        private void UpdateMountLabel()
        {
            Device d = SelectedDevice();
            if (d == null) { lblMount.Text = Lang.T("未连接"); return; }
            string share = d.LastShare ?? "";
            bool mounted = !string.IsNullOrEmpty(share) && NetUtil.IsMounted(d.Ip, share);
            lblMount.Text = (mounted ? Lang.T("已连接 ") : Lang.T("未连接 ")) + NetUtil.Unc(d.Ip, share);
            lblMount.ForeColor = mounted ? Color.FromArgb(19, 115, 51) : Color.Gray;
        }

        private void ScanLan()
        {
            if (scanning)
            {
                lblScanInfo.Text = Lang.T("正在扫描，请稍候…");
                return;
            }
            scanning = true;
            scanCancel = false;
            lblScanInfo.Text = Lang.T("扫描中…");
            btnStart.Enabled = false;
            if (btnScanCancel != null) btnScanCancel.Visible = true;
            Thread th = new Thread(delegate()
            {
                List<Device> found = new List<Device>();
                int probeCount = 0;
                try
                {
                    // 先做一次 UDP 广播：装了 LanExpress 的机器直接应答，不用等端口扫描
                    try
                    {
                        string mask0; string lip0 = NetUtil.LocalIpv4(out mask0);
                        foreach (string[] r in LanDiscovery.Discover(1200))
                        {
                            if (scanCancel) break;
                            if (r.Length < 3) continue;
                            string ip = r[2];
                            if (ip == lip0) continue;
                            if (ip.StartsWith("127.")) continue;
                            bool dup = false;
                            foreach (Device x in found) if (x.Ip == ip) { dup = true; break; }
                            if (dup) continue;
                            Device saved0 = cfg.Find(ip);
                            Device d0 = saved0 ?? new Device { Name = r[1], Ip = ip, LastShare = "" };
                            d0.Kind = Lang.T("LanExpress 接收端");
                            d0.OpenPorts = r.Length > 3 && r[3] != "0" ? Lang.T("接收端口 ") + r[3] : Lang.T("已安装 LanExpress");
                            found.Add(d0);
                        }
                    }
                    catch { }
                    if (scanCancel) return;
                    List<HostProbe> probes = PortProbe.ScanSubnet(delegate(int done, int total)
                    {
                        SafeUi(delegate { lblScanInfo.Text = string.Format(Lang.T("扫描中 {0}/{1}"), done, total); });
                    }, delegate { return scanCancel; });
                    probeCount = probes.Count;
                    if (scanCancel)
                    {
                        SafeUi(delegate { lblScanInfo.Text = Lang.T("扫描已取消"); });
                        return;
                    }
                    foreach (HostProbe hp in probes)
                    {
                        bool dup = false;
                        foreach (Device x in found) if (x.Ip == hp.Ip) { dup = true; break; }
                        if (dup) continue;
                        string nm = NetUtil.NetbiosName(hp.Ip, 2);
                        Device saved = cfg.Find(hp.Ip);
                        Device d = saved ?? new Device { Name = (nm == "" ? hp.Ip : nm), Ip = hp.Ip, LastShare = "" };
                        d.Kind = PortProbe.Kind(hp.Ports);
                        d.OpenPorts = PortProbe.OpenPortsText(hp.Ports);
                        found.Add(d);
                    }
                    // 已保存但没被扫到的设备，单独再确认一次（无线环境下初次探测容易漏）
                    foreach (Device saved in cfg.Devices)
                    {
                        bool exists = false;
                        foreach (Device f in found) if (f.Ip == saved.Ip) { exists = true; break; }
                        if (!exists && NetUtil.Probe445(saved.Ip, 1500)) found.Add(saved);
                    }
                    if (scanCancel) return;
                    Dictionary<string, bool> onlineMap = new Dictionary<string, bool>();
                    foreach (Device d in found) onlineMap[d.Ip] = NetUtil.Probe445(d.Ip, 700);
                    SafeUi(delegate { RefreshDeviceList(found, probeCount, onlineMap); });
                }
                catch (Exception ex)
                {
                    try { MainForm.Trace("scan:error " + ex); } catch { }
                    SafeUi(delegate { lblScanInfo.Text = Lang.T("扫描失败：") + ex.Message; });
                }
                finally
                {
                    scanning = false;
                    SafeUi(delegate
                    {
                        btnStart.Enabled = !transferring;
                        if (btnScanCancel != null) btnScanCancel.Visible = false;
                    });
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        private void RefreshDeviceList(List<Device> found, int count, Dictionary<string, bool> onlineMap)
        {
            Device keep = SelectedDevice();
            string keepIp = keep == null ? "" : keep.Ip;
            lvDev.BeginUpdate();
            lvDev.Items.Clear();
            foreach (Device d in found)
            {
                bool online;
                if (onlineMap == null || !onlineMap.TryGetValue(d.Ip, out online)) online = NetUtil.Probe445(d.Ip, 300);
                string status = online ? Lang.T("在线") : Lang.T("离线");
                if (!string.IsNullOrEmpty(d.Kind)) status += " · " + d.Kind;
                AddDeviceRow(d.Name, d.Ip, d.LastShare, status, d);
            }
            lvDev.EndUpdate();
            ListViewItem pick = null;
            foreach (ListViewItem it in lvDev.Items)
            {
                Device d = it.Tag as Device;
                if (d != null && string.Equals(d.Ip, keepIp, StringComparison.OrdinalIgnoreCase)) { pick = it; break; }
            }
            if (pick == null && lvDev.Items.Count > 0) pick = lvDev.Items[0];
            if (pick != null) { pick.Selected = true; pick.Focused = true; }
            lblScanInfo.Text = string.Format(Lang.T("发现 {0} 台设备（含 UDP 快传发现）"), found.Count);
            btnStart.Enabled = !transferring;
            AppendLog(string.Format(Lang.T("扫描完成，发现 {0} 台设备"), count));
        }

        // ---------------- 多协议：端点、测速、选优 ----------------
        private List<ITransport> BuildTransports(Device d)
        {
            List<ITransport> list = new List<ITransport>();
            if (d == null) return list;
            string pwd = Crypto.Plain(d);
            if (!string.IsNullOrEmpty(d.LastShare))
                list.Add(new SmbTransport(d.Ip, d.LastShare, d.User, pwd, AppendLog));
            if (d.UseFtp)
                list.Add(new FtpTransport(d.Ip, d.FtpPort, d.FtpRoot, d.User, pwd, d.FtpTls, AppendLog));
            if (d.UseSftp)
            {
                SftpTransport st = new SftpTransport(d.Ip, d.SftpPort, d.SftpRoot, d.User, pwd, AppendLog);
                st.ExpectedHostKey = d.SftpHostKey;
                st.SaveHostKey = delegate(string fp)
                {
                    d.SftpHostKey = fp;
                    cfg.Upsert(d);
                };
                list.Add(st);
            }
            if (d.UseDav)
                list.Add(new DavTransport(d.Ip, d.DavPort, d.DavPort == 443, d.DavRoot, d.User, pwd, AppendLog));
            return list;
        }

        private void EditProtocols()
        {
            Device d = SelectedDevice();
            if (d == null) { Msg.Show(Lang.T("请先在设备列表中选择一台设备")); return; }

            Form f = new Form();
            f.BackColor = Ui.Card;
            f.Text = Lang.T("协议端点设置 - ") + d.Name;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.MaximizeBox = false; f.MinimizeBox = false;
            f.ClientSize = new Size(520, 290);
            f.Font = Font;

Label tip = new Label();
            tip.Text = Lang.T("同一账号密码，勾选后参与“测速选优”；SMB 始终启用。");
            tip.ForeColor = Color.Gray; tip.SetBounds(18, 12, 484, 36);
            f.Controls.Add(tip);

            int rowY = 42;
            CheckBox cbFtp = new CheckBox(); cbFtp.Text = "FTP / FTPS"; cbFtp.SetBounds(18, rowY, 112, 24);
            cbFtp.Checked = d.UseFtp; f.Controls.Add(cbFtp);
            Label lf = new Label(); lf.Text = Lang.T("端口"); lf.TextAlign = ContentAlignment.MiddleLeft;
            lf.SetBounds(138, rowY + 1, 34, 22); f.Controls.Add(lf);
            TextBox tf = new TextBox(); tf.SetBounds(176, rowY, 56, 24); tf.Text = d.FtpPort.ToString(); f.Controls.Add(tf);
            CheckBox cbTls = new CheckBox(); cbTls.Text = "TLS"; cbTls.SetBounds(248, rowY, 62, 24);
            cbTls.Checked = d.FtpTls; f.Controls.Add(cbTls);
            Label lr1 = new Label(); lr1.Text = Lang.T("根路径"); lr1.TextAlign = ContentAlignment.MiddleLeft;
            lr1.SetBounds(318, rowY + 1, 46, 22); f.Controls.Add(lr1);
            TextBox tr1 = new TextBox(); tr1.SetBounds(366, rowY, 138, 24); tr1.Text = d.FtpRoot ?? ""; f.Controls.Add(tr1);

            CheckBox cbSftp = new CheckBox(); cbSftp.Text = "SFTP"; cbSftp.SetBounds(18, rowY + 40, 112, 24);
            cbSftp.Checked = d.UseSftp; f.Controls.Add(cbSftp);
            Label ls = new Label(); ls.Text = Lang.T("端口"); ls.TextAlign = ContentAlignment.MiddleLeft;
            ls.SetBounds(138, rowY + 41, 34, 22); f.Controls.Add(ls);
            TextBox tsp = new TextBox(); tsp.SetBounds(176, rowY + 40, 56, 24); tsp.Text = d.SftpPort.ToString(); f.Controls.Add(tsp);
            Label lr2 = new Label(); lr2.Text = Lang.T("根路径"); lr2.TextAlign = ContentAlignment.MiddleLeft;
            lr2.SetBounds(318, rowY + 41, 46, 22); f.Controls.Add(lr2);
            TextBox tr2 = new TextBox(); tr2.SetBounds(366, rowY + 40, 138, 24); tr2.Text = d.SftpRoot ?? ""; f.Controls.Add(tr2);

            CheckBox cbDav = new CheckBox(); cbDav.Text = "WebDAV"; cbDav.SetBounds(18, rowY + 80, 112, 24);
            cbDav.Checked = d.UseDav; f.Controls.Add(cbDav);
            Label ld = new Label(); ld.Text = Lang.T("端口"); ld.TextAlign = ContentAlignment.MiddleLeft;
            ld.SetBounds(138, rowY + 81, 34, 22); f.Controls.Add(ld);
            TextBox td = new TextBox(); td.SetBounds(176, rowY + 80, 56, 24); td.Text = d.DavPort.ToString(); f.Controls.Add(td);
            Label lr3 = new Label(); lr3.Text = Lang.T("根路径"); lr3.TextAlign = ContentAlignment.MiddleLeft;
            lr3.SetBounds(318, rowY + 81, 46, 22); f.Controls.Add(lr3);
            TextBox tr3 = new TextBox(); tr3.SetBounds(366, rowY + 80, 138, 24); tr3.Text = d.DavRoot ?? ""; f.Controls.Add(tr3);

            Label note = new Label();
            note.Text = Lang.T("说明：端口 443 视为 HTTPS。WebDAV 不支持断点续传，也不参与分块并行。");
            note.ForeColor = Color.Gray; note.SetBounds(18, 166, 484, 44);
            f.Controls.Add(note);

            FlatButton ok = new FlatButton(); ok.Text = Lang.T("保存"); ok.Kind = BtnKind.Primary; ok.SetBounds(300, 232, 90, 34);
            FlatButton cancel = new FlatButton(); cancel.Text = Lang.T("取消"); cancel.SetBounds(400, 232, 90, 34);
            f.Controls.Add(ok); f.Controls.Add(cancel);
            cancel.Click += delegate { f.Close(); };
            ok.Click += delegate
            {
                int v;
                d.UseFtp = cbFtp.Checked; d.FtpTls = cbTls.Checked;
                if (int.TryParse(tf.Text.Trim(), out v) && v > 0) d.FtpPort = v;
                d.FtpRoot = tr1.Text.Trim();
                d.UseSftp = cbSftp.Checked;
                if (int.TryParse(tsp.Text.Trim(), out v) && v > 0) d.SftpPort = v;
                d.SftpRoot = tr2.Text.Trim();
                d.UseDav = cbDav.Checked;
                if (int.TryParse(td.Text.Trim(), out v) && v > 0) d.DavPort = v;
                d.DavRoot = tr3.Text.Trim();
                cfg.Upsert(d);
                LoadDeviceRows();
                f.Close();
                AppendLog(Lang.T("[协议] ") + d.Name + Lang.T(" 启用：") + d.ProtocolText() + Lang.T("（点“测速选优”实测各协议速度）"));
            };
            DlgScale(f);
            ShotDialog(f, "dlg_proto");
            f.ShowDialog(this);
        }

        private void RunBench()
        {
            Device d = SelectedDevice();
            if (d == null) { Msg.Show(Lang.T("请先在设备列表中选择一台设备")); return; }
            List<ITransport> ts = BuildTransports(d);
            if (ts.Count == 0) { Msg.Show(Lang.T("该设备没有可用端点，请先在“协议设置”里填写共享名或勾选协议")); return; }

            if (Msg.Show(Lang.T("将对 ") + d.Name + Lang.T(" 的 ") + ts.Count + Lang.T(" 个协议各做一次写入测速（每个约 8MB + 40 个小文件）。\n继续？"),
                    Lang.T("测速选优"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            btnStart.Enabled = false;
            AppendLog(Lang.T("=== 开始链路体检：") + d.Name + "（" + d.ProtocolText() + "）===");
            Thread th = new Thread(delegate()
            {
                List<BenchResult> list = new List<BenchResult>();
                foreach (ITransport t in ts)
                {
                    ITransport cur = t;
                    BenchResult r = Bench.Run(cur, 8, 40, 4, delegate(string s) { SafeUi(delegate { AppendLog(s); }); });
                    list.Add(r);
                    try { cur.Dispose(); } catch { }
                }
                BenchStore.Save(d.Ip, list);
                SafeUi(delegate
                {
                    LoadDeviceRows();
                    btnStart.Enabled = !transferring;
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine(Lang.T("测速结果："));
                    foreach (BenchResult r in list) sb.AppendLine("  " + r.Summary());
                    sb.AppendLine();
                    sb.AppendLine(Lang.T("推荐：") + BenchStore.RecommendText(d));
                    AppendLog(Lang.T("=== 体检结束 ==="));
                    Msg.Show(sb.ToString(), Lang.T("链路体检"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
            });
            th.IsBackground = true;
            th.Start();
        }

        private void EditSelectedDevice()
        {
            Device d = SelectedDevice();
            if (d == null) { Msg.Show(Lang.T("请先在设备列表中选择一台设备")); return; }
            EditDevice(d);
        }

        private void EditDevice(Device dev)
        {
            Form f = new Form();
            f.BackColor = Ui.Card;
            f.Text = Lang.T("设备凭据");
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.MaximizeBox = false; f.MinimizeBox = false;
            f.ClientSize = new Size(430, 266);
            f.Font = Font;

            Label l1 = new Label(); l1.Text = Lang.T("名称"); l1.SetBounds(16, 20, 90, 20); f.Controls.Add(l1);
            TextBox n = new TextBox(); n.SetBounds(110, 16, 290, 24); n.Text = dev == null ? "" : dev.Name; f.Controls.Add(n);

            Label l2 = new Label(); l2.Text = Lang.T("IP 地址"); l2.SetBounds(16, 56, 90, 20); f.Controls.Add(l2);
            TextBox ip = new TextBox(); ip.SetBounds(110, 52, 290, 24); ip.Text = dev == null ? "" : dev.Ip; f.Controls.Add(ip);

            Label l3 = new Label(); l3.Text = Lang.T("共享名"); l3.SetBounds(16, 92, 90, 20); f.Controls.Add(l3);
            TextBox sh = new TextBox(); sh.SetBounds(110, 88, 290, 24);
            sh.Text = dev == null ? "" : (dev.LastShare ?? "");
            f.Controls.Add(sh);

            Label l4 = new Label(); l4.Text = Lang.T("用户名"); l4.SetBounds(16, 128, 90, 20); f.Controls.Add(l4);
            TextBox us = new TextBox(); us.SetBounds(110, 124, 290, 24);
            us.Text = dev == null ? "" : (dev.User ?? "");
            f.Controls.Add(us);

            Label l5 = new Label(); l5.Text = Lang.T("密码"); l5.SetBounds(16, 164, 90, 20); f.Controls.Add(l5);
            TextBox pw = new TextBox(); pw.SetBounds(110, 160, 290, 24); pw.UseSystemPasswordChar = true;
            pw.Text = dev == null ? "" : Crypto.Plain(dev);
            f.Controls.Add(pw);

            Label tip = new Label();
            tip.Text = Lang.T("密码用 Windows DPAPI 加密保存");
            tip.ForeColor = Color.Gray;
            tip.SetBounds(176, 192, 238, 20);
            f.Controls.Add(tip);
            bool resetHostKey = false;
            FlatButton resetKey = new FlatButton();
            resetKey.Text = Lang.T("重置 SFTP 指纹");
            resetKey.Kind = BtnKind.Secondary;
            resetKey.SetBounds(16, 188, 150, 26);
            resetKey.Click += delegate { resetHostKey = true; resetKey.Text = Lang.T("已标记重置"); };
            f.Controls.Add(resetKey);

            FlatButton ok = new FlatButton(); ok.Text = Lang.T("保存并连接"); ok.Kind = BtnKind.Primary; ok.SetBounds(200, 220, 110, 32);
            FlatButton cancel = new FlatButton(); cancel.Text = Lang.T("取消"); cancel.SetBounds(320, 220, 80, 32);
            f.Controls.Add(ok); f.Controls.Add(cancel);
            cancel.Click += delegate { f.Close(); };

            ok.Click += delegate
            {
                string ipp = ip.Text.Trim();
                if (ipp == "") { Msg.Show(Lang.T("IP 不能为空"), Lang.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                Device nd = new Device();
                nd.Name = n.Text.Trim() == "" ? ipp : n.Text.Trim();
                nd.Ip = ipp; nd.User = us.Text.Trim(); nd.Pwd = pw.Text;
                nd.LastShare = sh.Text.Trim();
                if (dev != null)
                {
                    nd.UseFtp = dev.UseFtp; nd.FtpTls = dev.FtpTls; nd.FtpPort = dev.FtpPort; nd.FtpRoot = dev.FtpRoot;
                    nd.UseSftp = dev.UseSftp; nd.SftpPort = dev.SftpPort; nd.SftpRoot = dev.SftpRoot;
                    nd.SftpHostKey = resetHostKey ? "" : ((dev != null && string.Equals(dev.Ip, ipp, StringComparison.OrdinalIgnoreCase)) ? dev.SftpHostKey : "");
                    nd.UseDav = dev.UseDav; nd.DavPort = dev.DavPort; nd.DavRoot = dev.DavRoot;
                }
                string msg = ""; string usedShare = ""; bool okc = true;
                if (!string.IsNullOrEmpty(nd.LastShare))
                    okc = NetUtil.MountEx(ipp, nd.LastShare, nd.User, nd.Pwd, out msg, out usedShare, AppendLog);
                if (okc && !string.IsNullOrEmpty(usedShare)) nd.LastShare = usedShare;
                cfg.Upsert(nd);
                LoadDeviceRows();
                f.Close();
                if (!okc) Msg.Show(Lang.T("连接未成功：\n") + NetError.Friendly(msg), Lang.T("连接失败"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else if (!string.IsNullOrEmpty(nd.LastShare))
                {
                    AppendLog(Lang.T("[挂载] ") + NetUtil.Unc(ipp, nd.LastShare) + Lang.T(" 成功"));
                    LoadRemote(NetUtil.Unc(ipp, nd.LastShare));
                    UpdateMountLabel();
                }
            };
            DlgScale(f);
            ShotDialog(f, "dlg_cred");
            f.ShowDialog(this);
        }

        private void ConnectSelected(bool openRoot)
        {
            Device d = SelectedDevice();
            if (d == null) { Msg.Show(Lang.T("请先选择一台设备")); return; }
            string share = d.LastShare ?? "";
            if (share == "")
            {
                EditDevice(d);
                return;
            }
            string msg; string usedShare; string lastTry; bool ro;
            bool ok = NetUtil.AutoMount(d.Ip, share, d.User, Crypto.Plain(d), out usedShare, out msg, out lastTry, out ro, AppendLog);
            if (ok && !string.Equals(usedShare, share, StringComparison.OrdinalIgnoreCase))
            {
                share = usedShare;
                d.LastShare = usedShare;
                cfg.Upsert(d);
            }
            AppendLog(Lang.T("[挂载] ") + NetUtil.Unc(d.Ip, share) + (ok ? Lang.T(" 成功") : Lang.T(" 失败：") + msg));
            if (ro)
            {
                // 能连上但只读：允许浏览，但明确告知不能传输
                UpdateMountLabel();
                if (openRoot && Directory.Exists(NetUtil.Unc(d.Ip, share))) LoadRemote(NetUtil.Unc(d.Ip, share));
                Msg.Show(msg, Lang.T("只能读取，无法传输"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (ok)
            {
                UpdateMountLabel();
                if (lvDev.SelectedItems.Count > 0)
                {
                    lvDev.SelectedItems[0].SubItems[5].Text = Lang.T("已连接");
                    lvDev.SelectedItems[0].ForeColor = Color.FromArgb(19, 115, 51);
                }
                // 早期只读探测：只读共享在连接时就给出提示，不必等到传输
                string wmsg;
                if (!NetUtil.ProbeWrite(NetUtil.Unc(d.Ip, share), out wmsg))
                    AppendLog(Lang.T("[提示] 该共享为只读：") + wmsg);
                if (openRoot) LoadRemote(NetUtil.Unc(d.Ip, share));
                AutoBench(d);
            }
            else Msg.Show(Lang.T("连接失败：\n") + NetError.Friendly(msg), Lang.T("连接失败"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        // 连接成功后后台静默体检；已有当前环境有效记录则不重复跑，不弹窗
        private void AutoBench(Device d)
        {
            if (d == null) return;
            if (BenchStore.IsCurrent(d.Ip)) return;
            List<ITransport> ts = BuildTransports(d);
            if (ts.Count == 0) return;
            AppendLog(Lang.T("[测速] 后台自动体检链路…"));
            Thread th = new Thread(delegate()
            {
                List<BenchResult> list = new List<BenchResult>();
                foreach (ITransport t in ts)
                {
                    BenchResult r = Bench.Run(t, 8, 40, 4, AppendLog);
                    list.Add(r);
                    try { t.Dispose(); } catch { }
                }
                BenchStore.Save(d.Ip, list);
                SafeUi(delegate { LoadDeviceRows(); });
            });
            th.IsBackground = true;
            th.Start();
        }

        private void DisconnectSelected()
        {
            Device d = SelectedDevice();
            if (d == null) return;
            NetUtil.Unmount(d.Ip, d.LastShare ?? "");
            if (lvDev.SelectedItems.Count > 0) lvDev.SelectedItems[0].SubItems[5].Text = Lang.T("已断开");
            UpdateMountLabel();
        }

        // -----------------------------------------------------------------
        // 远端浏览
        // -----------------------------------------------------------------
        private void LoadRemote(string path)
        {
            path = path.TrimEnd('\\');
            if (path == "" || !Directory.Exists(path))
            {
                Msg.Show(Lang.T("目录不存在或未连接：\n") + path, Lang.T("无法打开"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            remotePath = path;
            txtRemote.Text = path;
            lvRemote.BeginUpdate();
            lvRemote.Items.Clear();
            List<DirectoryInfo> dirs = new List<DirectoryInfo>();
            List<FileInfo> files = new List<FileInfo>();
            try
            {
                foreach (string e in Directory.EnumerateFileSystemEntries(path))
                {
                    try
                    {
                        FileAttributes at = File.GetAttributes(e);
                        if ((at & FileAttributes.Directory) != 0) dirs.Add(new DirectoryInfo(e));
                        else files.Add(new FileInfo(e));
                    }
                    catch { }
                }
            }
            catch (Exception ex) { Msg.Show(Lang.T("读取失败：\n") + ex.Message); }
            dirs.Sort(delegate(DirectoryInfo a, DirectoryInfo b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            files.Sort(delegate(FileInfo a, FileInfo b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            foreach (DirectoryInfo d in dirs)
            {
                ListViewItem it = new ListViewItem(d.Name);
                it.SubItems.Add("");
                it.ForeColor = Ui.PrimaryDark;
                it.Tag = d.FullName;
                lvRemote.Items.Add(it);
            }
            foreach (FileInfo f in files)
            {
                ListViewItem it = new ListViewItem(f.Name);
                try { it.SubItems.Add(Human(f.Length)); } catch { it.SubItems.Add(""); }
                it.Tag = f.FullName;
                lvRemote.Items.Add(it);
            }
            lvRemote.EndUpdate();
            Ui.FitLater(lvRemote);
            string[] parts = path.TrimStart('\\').Split('\\');
            if (parts.Length >= 2)
            {
                Device d = cfg.Find(parts[0]);
                if (d != null && d.LastShare != parts[1])
                {
                    d.LastShare = parts[1]; cfg.Save(); LoadDeviceRows();
                }
                SelectDeviceByIp(parts[0]);
            }
        }

        private void OpenSelectedRemote()
        {
            if (lvRemote.SelectedItems.Count == 0) return;
            string p = (string)lvRemote.SelectedItems[0].Tag;
            if (Directory.Exists(p)) LoadRemote(p);
        }

        private void RemoteUp()
        {
            string p = Path.GetDirectoryName(remotePath.TrimEnd('\\'));
            if (p != null && Directory.Exists(p)) LoadRemote(p);
        }

        // 手动刷新与传输结束自动刷新共用：优先刷新这次实际写入的目标目录；
        // 目标暂时不可读时退回当前浏览目录，刷新失败不弹框打扰用户。
        private void RefreshRemoteView(string path = null)
        {
            string p = (path ?? "").Trim();
            if (p == "") p = (txtRemote == null ? "" : txtRemote.Text);
            p = (p ?? "").Trim().TrimEnd('\\');
            if (p == "" || !p.StartsWith("\\\\", StringComparison.Ordinal)) p = (remotePath ?? "").TrimEnd('\\');
            if (p == "" || !p.StartsWith("\\\\", StringComparison.Ordinal)) return;
            try
            {
                if (Directory.Exists(p)) LoadRemote(p);
            }
            catch { }
        }

        private void MakeRemoteDir()
        {
            if (!Directory.Exists(remotePath)) { Msg.Show(Lang.T("请先进入一个远端目录")); return; }
            string name = Prompt(Lang.T("新建文件夹"), Lang.T("文件夹名称："), "");
            string nameError;
            name = PathUtil.SafeLeafName(name, out nameError);
            if (name.Length == 0)
            {
                if (nameError != "" && nameError != Lang.T("名称不能为空")) Msg.Show(nameError, Lang.T("新建文件夹"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                Directory.CreateDirectory(Path.Combine(remotePath, name));
                LoadRemote(remotePath);
            }
            catch (Exception ex) { Msg.Show(Lang.T("创建失败：\n") + ex.Message); }
        }

        // -----------------------------------------------------------------
        // 传输
        // -----------------------------------------------------------------
        private bool EnsureMounted()
        {
            if (!remotePath.StartsWith("\\\\")) return false;
            string[] parts = remotePath.TrimStart('\\').Split('\\');
            if (parts.Length < 2) return false;
            string ip = parts[0], share = parts[1];
            if (NetUtil.IsMounted(ip, share)) return true;

            Device d = cfg.Find(ip);
            string msg; string usedShare; string lastTry; bool ro;
            string user = d == null ? "" : d.User;
            string pwd = Crypto.Plain(d);
            if (NetUtil.AutoMount(ip, share, user, pwd, out usedShare, out msg, out lastTry, out ro, AppendLog))
            {
                if (!string.Equals(usedShare, share, StringComparison.OrdinalIgnoreCase))
                {
                    // 共享名兜底（F$ → F）时保留原来的子目录，避免目标被悄悄退回共享根。
                    string oldRoot = NetUtil.Unc(ip, share);
                    string suffix = remotePath.StartsWith(oldRoot, StringComparison.OrdinalIgnoreCase)
                        ? remotePath.Substring(oldRoot.Length).Trim('\\') : "";
                    share = usedShare;
                    remotePath = NetUtil.Unc(ip, share);
                    if (suffix != "") remotePath += "\\" + suffix;
                    txtRemote.Text = remotePath;
                    if (d != null) { d.LastShare = usedShare; cfg.Upsert(d); }
                }
                UpdateMountLabel(); return true;
            }
            if (ro)
            {
                // 连得上但只读：直接说清原因，不要让用户再重复输密码
                AppendLog(Lang.T("[挂载] ") + msg);
                Msg.Show(msg, Lang.T("只能读取，无法传输"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            AppendLog(Lang.T("[挂载] 自动连接失败：") + msg);

            // 弹窗补凭据
            Form f = new Form();
            f.BackColor = Ui.Card;
            f.Text = Lang.T("需要凭据");
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.ClientSize = new Size(420, 200);
            f.MaximizeBox = false; f.MinimizeBox = false;
            f.Font = Font;
            Label l = new Label();
            l.Text = Lang.T("连接 ") + NetUtil.Unc(ip, share) + Lang.T(" 需要账号密码（已自动尝试过默认方式）");
            l.SetBounds(16, 14, 390, 20);
            f.Controls.Add(l);
            Label l2 = new Label(); l2.Text = Lang.T("用户名"); l2.SetBounds(16, 48, 70, 20); f.Controls.Add(l2);
            TextBox u = new TextBox(); u.SetBounds(92, 44, 300, 24); u.Text = user == "" ? "Administrator" : user; f.Controls.Add(u);
            Label l3 = new Label(); l3.Text = Lang.T("密码"); l3.SetBounds(16, 84, 70, 20); f.Controls.Add(l3);
            TextBox p = new TextBox(); p.SetBounds(92, 80, 300, 24); p.UseSystemPasswordChar = true; p.Text = pwd; f.Controls.Add(p);
            Label err = new Label(); err.ForeColor = Color.Firebrick; err.SetBounds(16, 108, 390, 34); err.Text = Lang.T("请手动输入账号密码后重试"); f.Controls.Add(err);
            FlatButton ok = new FlatButton(); ok.Text = Lang.T("连接"); ok.Kind = BtnKind.Primary; ok.SetBounds(230, 150, 76, 30); f.Controls.Add(ok);
            FlatButton cancel = new FlatButton(); cancel.Text = Lang.T("取消"); cancel.SetBounds(312, 150, 76, 30); f.Controls.Add(cancel);
            bool result = false;
            cancel.Click += delegate { f.Close(); };
            ok.Click += delegate
            {
                string m2; string m2Share;
                if (NetUtil.MountEx(ip, share, u.Text.Trim(), p.Text, out m2, out m2Share, AppendLog))
                {
                    Device nd = d ?? new Device { Name = ip, Ip = ip };
                    nd.User = u.Text.Trim(); nd.Pwd = p.Text; nd.LastShare = m2Share;
                    cfg.Upsert(nd);
                    LoadDeviceRows();
                    result = true; f.Close();
                }
                else err.Text = m2;
            };
            DlgScale(f);
            f.ShowDialog(this);
            if (result) UpdateMountLabel();
            return result;
        }

        // 目标框是可编辑的：用户可能直接输入/粘贴路径后点“开始传输”，
        // 此时必须先把输入同步到 remotePath，否则仍会按上一次浏览的目录写入。
        private void SyncRemoteFromUi()
        {
            if (txtRemote == null) return;
            string p = (txtRemote.Text ?? "").Trim().TrimEnd('\\');
            if (p == "") p = (remotePath ?? "").TrimEnd('\\');
            if (p == "") return;
            remotePath = p;
            if (!string.Equals(txtRemote.Text, p, StringComparison.Ordinal)) txtRemote.Text = p;
        }

        // SMB 通道的 Rel 是“相对共享根”的路径（例如 F$\BaiduNetdisk\a.txt），
        // 不能只传文件名，否则会落到 F 盘根目录。非 SMB 通道由调用方沿用 sub。
        private static string ShareRel(string target, ITransport use)
        {
            SmbTransport smb = use as SmbTransport;
            if (smb == null || string.IsNullOrEmpty(target)) return "";
            string root = (smb.Unc ?? "").TrimEnd('\\');
            string path = target.TrimEnd('\\');
            if (root.Length == 0 || path.Length < root.Length ||
                !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "";
            return path.Substring(root.Length).Trim('\\').Replace('\\', '/');
        }

        private string TargetRoot()
        {
            if (!remotePath.StartsWith("\\\\") || !Directory.Exists(remotePath))
            {
                Msg.Show(Lang.T("请先在右侧连接设备并进入目标目录"), Lang.T("缺少目标"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string sub = txtSubdir.Text.Trim();
            string subError;
            sub = PathUtil.NormalizeRelative(sub, out subError);
            if (subError != "")
            {
                Msg.Show(Lang.T("目标子目录不合法：\n") + subError, Lang.T("目标子目录"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string basePath = remotePath;
            if (sub != "")
            {
                basePath = Path.Combine(remotePath, sub);
                try { Directory.CreateDirectory(basePath); }
                catch (Exception ex) { Msg.Show(Lang.T("无法创建目标子目录：\n") + ex.Message); return null; }
            }
            return basePath;
        }

        private static string JoinRel(string a, string b)
        {
            a = (a ?? "").Replace('\\', '/').Trim('/');
            b = (b ?? "").Replace('\\', '/').Trim('/');
            if (a == "") return b;
            if (b == "") return a;
            return a + "/" + b;
        }

        // 把一个目录展开成逐文件任务：所有协议都能传目录，进度/续传/冲突策略也统一
        private List<CopyTask> ExpandDirTasks(string root, string target, string sub,
            ITransport use, int streams, ref long bytes, ref int files)
        {
            List<CopyTask> list = new List<CopyTask>();
            if (use == null) throw new Exception(Lang.T("没有可用的传输协议"));
            if (PathUtil.IsReparsePoint(root)) return list; // 选中的根目录本身是 junction，不跟
            string shareBase = ShareRel(remotePath, use);
            string allSub = JoinRel(shareBase, sub);
            if (allSub != "") use.MkDir(allSub);
            Stack<string> stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                try { if (PathUtil.IsReparsePoint(d)) continue; } catch { continue; }
                string relDir = d.Length > root.Length ? d.Substring(root.Length).TrimStart('\\', '/') : "";
                string remoteDir = JoinRel(shareBase, JoinRel(sub, relDir));
                if (remoteDir != "") use.MkDir(remoteDir);

                foreach (string f in Directory.EnumerateFiles(d))
                {
                    if (PathUtil.IsReparsePoint(f)) continue;
                    FileInfo fi = new FileInfo(f);
                    string rel = JoinRel(relDir, fi.Name);
                    CopyTask t = new CopyTask();
                    t.Src = f;
                    t.Dst = target;
                    string dstRel = JoinRel(PathUtil.RootName(root), rel);
                    t.DstFile = string.IsNullOrEmpty(target) ? f : Path.Combine(target, dstRel.Replace('/', '\\'));
                    t.Size = fi.Length;
                    t.Files = 1;
                    t.IsDir = false;
                    t.T = use;
                    t.Rel = JoinRel(shareBase, JoinRel(sub, rel));
                    t.Streams = streams;
                    list.Add(t);
                    bytes += fi.Length;
                    files++;
                }
                foreach (string sd in Directory.EnumerateDirectories(d))
                {
                    try
                    {
                        FileAttributes attr = File.GetAttributes(sd);
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue; // 不跟 junction，避免绕圈
                    }
                    catch { continue; }
                    stack.Push(sd);
                }
            }
            return list;
        }

        private ConflictAction AskConflictUi(string rel, long size)
        {
            if (bulkConflictSet) return bulkConflict;
            if (IsDisposed) return ConflictAction.Skip;
            try
            {
                return (ConflictAction)Invoke(new Func<string, long, ConflictAction>(AskConflictDialog), rel, size);
            }
            catch { return ConflictAction.Skip; }
        }

        private ConflictAction AskConflictDialog(string rel, long size)
        {
            ConflictAction result = ConflictAction.Skip;
            using (Form f = new Form())
            {
                f.Text = Lang.T("目标已有同名文件");
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = false; f.MinimizeBox = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.BackColor = Ui.Card;
                f.Font = Font;
                f.ClientSize = new Size(470, 176);

                Label l = new Label();
                l.Text = Lang.T("目标端已存在：\n") + rel + Lang.T("\n大小 ") + Human(size) + Lang.T("。要怎么处理？");
                l.SetBounds(16, 12, 438, 62);
                f.Controls.Add(l);

                CheckBox all = new CheckBox();
                all.Text = Lang.T("本次传输剩余文件都这样处理");
                all.SetBounds(16, 82, 300, 24);
                f.Controls.Add(all);

                FlatButton over = new FlatButton(); over.Text = Lang.T("覆盖"); over.Kind = BtnKind.Primary;
                over.SetBounds(118, 124, 96, 32); f.Controls.Add(over);
                FlatButton skip = new FlatButton(); skip.Text = Lang.T("跳过"); skip.Kind = BtnKind.Secondary;
                skip.SetBounds(224, 124, 96, 32); f.Controls.Add(skip);
                FlatButton ren = new FlatButton(); ren.Text = Lang.T("重命名"); ren.Kind = BtnKind.Secondary;
                ren.SetBounds(330, 124, 96, 32); f.Controls.Add(ren);

                over.Click += delegate { result = ConflictAction.Overwrite; f.Close(); };
                skip.Click += delegate { result = ConflictAction.Skip; f.Close(); };
                ren.Click += delegate { result = ConflictAction.Rename; f.Close(); };

                DlgScale(f);
                f.ShowDialog(this);
                if (all.Checked) { bulkConflict = result; bulkConflictSet = true; }
            }
            return result;
        }

        private void StartTransfer()
        {
            if (transferring) return;
            if (selectedItems.Count == 0) { Msg.Show(Lang.T("请先在左侧选择要传输的文件或文件夹")); return; }
            SyncRemoteFromUi();

            Device dev = DeviceForRemote();
            List<ITransport> pool = BuildTransports(dev);
            if (pool.Count == 0)
            {
                Msg.Show(Lang.T("目标路径没有匹配到已保存的设备，或该设备没有启用任何传输协议。\n请先添加/选择设备，并确认目标目录属于它。"), Lang.T("目标设备不可用"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string subError;
            string sub = PathUtil.NormalizeRelative(txtSubdir.Text, out subError);
            if (subError != "")
            {
                Msg.Show(Lang.T("目标子目录不合法：\n") + subError, Lang.T("目标子目录"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool anyDir = false;
            long fileBytes = 0; int fileCount = 0;
            foreach (string p in selectedItems)
            {
                if (Directory.Exists(p)) anyDir = true;
                else { fileBytes += new FileInfo(p).Length; fileCount++; }
            }

            // 大量小文件：先提示打包，避免逐个传输的往返开销
            bool manySmall = fileCount >= 20 && fileBytes / Math.Max(1, fileCount) < 8 * 1024 * 1024;
            if (manySmall)
            {
                DialogResult dr = Msg.Show(
                    string.Format(Lang.T("检测到 {0} 个小文件（平均 {1}），逐个传输会产生大量往返，通常明显更慢。\n建议先打包成一个压缩包再传输。\n\n当前打包格式：{2}\n\n是＝打包后传输；否＝仍逐个传输。"),
                        fileCount, Human(fileBytes / Math.Max(1, fileCount)),
                        rbTar.Checked ? "tar" : (rbZip.Checked ? "zip" : Lang.T("未选择（选\"是\"后会请你先选）"))),
                    Lang.T("传输建议"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (dr == DialogResult.Cancel) return;
                if (dr == DialogResult.Yes) { DoPack(true); return; }
            }

            // 选协议：目录默认走 SMB（robocopy）；勾了“目录逐文件”后所有协议都能传目录
            string proto = "SMB";
            if (dev != null && pool.Count > 0 && (!anyDir || cfg.NativeDir))
            {
                string best = BenchStore.BestProtocol(dev.Ip, pool, manySmall);
                if (!string.IsNullOrEmpty(best)) proto = best;
            }

            ITransport use = null;
            foreach (ITransport t in pool) if (t.Name == proto) { use = t; break; }
            if (use == null && pool.Count > 0) use = pool[0];
            if (use == null)
            {
                Msg.Show(Lang.T("没有可用的传输协议，传输已取消。"), Lang.T("协议不可用"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (anyDir && !cfg.NativeDir) proto = "SMB";
            if (use is SmbTransport || (anyDir && !cfg.NativeDir))
            {
                if (!EnsureMounted()) { Msg.Show(Lang.T("共享未连接，传输已取消")); return; }
                // 共享名兜底可能改了 LastShare；按新共享重建通道，避免仍用旧的 F$ 根。
                dev = DeviceForRemote();
                pool = BuildTransports(dev);
                // 只读探测：只读/拒绝访问在正式复制前拦下来，避免跑到一半报错误 5
                string wmsg;
                if (!NetUtil.ProbeWrite(remotePath, out wmsg))
                {
                    Msg.Show(Lang.T("目标共享为只读，或当前账号没有写入权限：\n") + wmsg, Lang.T("无写入权限"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string target0 = TargetRoot();
                if (target0 == null) return;
                if (proto != "SMB") proto = "SMB";
                use = null;
                foreach (ITransport t in pool) if (t.Name == "SMB") { use = t; break; }
            }
            else
            {
                try { use.Connect(); if (sub != "") use.MkDir(sub); }
                catch (Exception ex)
                {
                    AppendLog(Lang.T("[协议] ") + proto + Lang.T(" 不可用（") + ex.Message + Lang.T("），回退 SMB"));
                    proto = "SMB";
                    if (!EnsureMounted()) { Msg.Show(Lang.T("共享未连接，传输已取消")); return; }
                    dev = DeviceForRemote();
                    pool = BuildTransports(dev);
                    string target1 = TargetRoot();
                    if (target1 == null) return;
                    use = null;
                    foreach (ITransport t in pool) if (t.Name == "SMB") { use = t; break; }
                }
            }

            string target;
            if (use is SmbTransport || (anyDir && !cfg.NativeDir))
            {
                target = TargetRoot();
                if (target == null) return;
            }
            else
            {
                target = remotePath ?? "";
            }
            if (use == null)
            {
                Msg.Show(Lang.T("当前设备没有可用的 SMB 通道，无法完成这次目录传输。\n请先连接共享，或在设备设置里启用 SMB。"), Lang.T("没有传输通道"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            AppendLog(Lang.T("[目标] ") + target);
            lastTransferTarget = target;

            int streams = 1;
            try { streams = int.Parse(cbStreams.SelectedItem.ToString()); } catch { }

            List<CopyTask> tasks = new List<CopyTask>();
            foreach (string p in selectedItems)
            {
                if (Directory.Exists(p) && cfg.NativeDir)
                {
                    try
                    {
                        long bytes = 0; int files = 0;
                        string dirSub = JoinRel(sub, PathUtil.RootName(p));
                        tasks.AddRange(ExpandDirTasks(p, target, dirSub, use, streams, ref bytes, ref files));
                    }
                    catch (Exception ex)
                    {
                        Msg.Show(Lang.T("展开目录失败：\n") + ex.Message, Lang.T("目录传输"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    continue;
                }
                CopyTask t = new CopyTask();
                t.Src = p; t.Dst = target;
                if (Directory.Exists(p))
                {
                    long b; int f, d; SizeScan.Scan(p, out b, out f, out d);
                    t.Size = b; t.Files = f; t.IsDir = true;
                    // robocopy 也保留选中的根目录名，避免和逐文件传输的结果不一致。
                    t.Dst = Path.Combine(target, PathUtil.RootName(p));
                    t.DstFile = t.Dst;
                }
                else
                {
                    t.Size = new FileInfo(p).Length; t.Files = 1; t.IsDir = false;
                    t.DstFile = Path.Combine(target, Path.GetFileName(p));
                    t.T = use;
                    string relBase = ShareRel(target, use);
                    if (relBase == "") relBase = sub;
                    t.Rel = JoinRel(relBase, Path.GetFileName(p));
                    t.Streams = streams;
                }
                tasks.Add(t);
            }
            cfg.Threads = int.Parse(cbThreads.SelectedItem.ToString());
            if (tasks.Count == 0)
            {
                Msg.Show(Lang.T("目标目录已创建，但选中的目录里没有文件需要传输。"), Lang.T("没有文件"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            cfg.Save();
            AppendLog(Lang.T("[协议] 本次使用 ") + proto + (streams > 1 ? Lang.T("，并行流 ") + streams : ""));
            if (pool.Count > 1 && !anyDir)
                AppendLog(Lang.T("[协议] 失败自动换协议已启用，候选：") + pool.Count + Lang.T(" 个（按实测速度降序）"));
            lblStatus.Text = Lang.T("传输中…（") + proto + "）";
            BeginTransfer(tasks, pool, dev == null ? null : dev.Ip, manySmall);
        }

        private Device DeviceForRemote()
        {
            // 目标路径优先于“当前选中的设备”。否则先选中 A、再把目标目录改成 B 时，
            // 会用 A 的通道往 A 写，而界面显示的是 B。
            string host, share;
            if (TryParseUnc(remotePath, out host, out share))
            {
                foreach (Device d in cfg.Devices)
                {
                    if (string.Equals(d.Ip, host, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
                return null; // 目标主机没有保存的凭据/协议，交给 StartTransfer 明确提示
            }
            return SelectedDevice();
        }

        private static bool TryParseUnc(string path, out string host, out string share)
        {
            host = ""; share = "";
            if (string.IsNullOrEmpty(path) || !path.StartsWith("\\\\", StringComparison.Ordinal)) return false;
            string[] parts = path.TrimStart('\\').Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            host = parts[0]; share = parts[1];
            return host.Length > 0 && share.Length > 0;
        }

        private void SelectDeviceByIp(string ip)
        {
            if (lvDev == null || string.IsNullOrEmpty(ip)) return;
            foreach (ListViewItem it in lvDev.Items)
            {
                Device d = it.Tag as Device;
                if (d != null && string.Equals(d.Ip, ip, StringComparison.OrdinalIgnoreCase))
                {
                    if (!it.Selected) it.Selected = true;
                    it.Focused = true;
                    try { it.EnsureVisible(); } catch { }
                    break;
                }
            }
        }

        private void BeginTransfer(List<CopyTask> tasks)
        {
            BeginTransfer(tasks, null, null, false);
        }

        private void BeginTransfer(List<CopyTask> tasks, List<ITransport> pool, string host, bool manySmall)
        {
            transferring = true;
            bulkConflictSet = false;
            btnStart.Enabled = false;
            btnStop.Enabled = true;
            btnPause.Enabled = !tasks.Exists(delegate(CopyTask t) { return t.IsDir; }); // robocopy 目录任务无法暂停
            btnPause.Text = Lang.T("暂停");
            paused = false;
            btnPackOnly.Enabled = false;
            pb.Value = 0; lblPct.Text = "0.0%";
            lblStatus.Text = Lang.T("传输中…");
            try { TaskbarProgress.Set(Handle, 0); } catch { }
            long total = 0;
            foreach (CopyTask t in tasks) total += t.Size;
            AppendLog(string.Format(Lang.T("=== 开始传输 {0} 个任务，共 {1}，线程 {2} ==="),
                tasks.Count, Human(total), cbThreads.SelectedItem));
            DateTime t0 = DateTime.Now;

            CopyEngine eng = new CopyEngine();
            eng.Tasks = tasks;
            eng.Threads = int.Parse(cbThreads.SelectedItem.ToString());
            eng.Retry = cfg.Retry;
            eng.WaitSec = cfg.WaitSec;
            eng.Log = AppendLog;
            eng.Pool = pool;
            eng.Host = host;
            eng.ManySmall = manySmall;
            eng.ConflictMode = cfg.Conflict;
            eng.SpeedKBps = cfg.SpeedKBps;
            eng.OnConflict = AskConflictUi;
            eng.OnProgress = delegate(ProgressInfo pi) { SafeUi(delegate { ShowProgress(pi); }); };
            engine = eng;

            Thread th = new Thread(delegate()
            {
                TransferResult res;
                try { res = eng.Run(); }
                catch (Exception ex) { res = new TransferResult(); res.Ok = false; res.Error = ex.Message; }
                SafeUi(delegate { FinishTransfer(res, t0); });
            });
            th.IsBackground = true;
            th.Start();
        }

        private void StopTransfer()
        {
            if (packing && !transferring)
            {
                packCancel = true;
                lblStatus.Text = Lang.T("正在停止打包…");
                AppendLog(Lang.T("用户请求停止打包。已生成的临时文件会在取消后清理。"));
                return;
            }
            if (engine != null)
            {
                paused = false;
                FlowControl.Paused = false;
                btnPause.Text = Lang.T("暂停");
                engine.Stop();
                lblStatus.Text = Lang.T("正在停止…");
                AppendLog(Lang.T("用户请求停止。已完成的文件保留，再点“开始传输”会自动续传。"));
            }
            else if (packing)
            {
                packCancel = true;
                lblStatus.Text = Lang.T("正在停止打包…");
            }
        }

        private void TogglePause()
        {
            if (engine == null || !transferring) return;
            paused = !paused;
            engine.Pause(paused);
            btnPause.Text = paused ? Lang.T("继续") : Lang.T("暂停");
            lblStatus.Text = paused ? Lang.T("已暂停（点“继续”恢复）") : Lang.T("传输中…");
            if (paused) TaskbarProgress.Paused(Handle, pb.Value);
            else TaskbarProgress.Set(Handle, pb.Value);
            AppendLog(paused ? Lang.T("用户暂停传输。") : Lang.T("用户继续传输。"));
        }

        private void ShowProgress(ProgressInfo pi)
        {
            double shown = pi.Percent;
            // 目录任务按“目标端已占用大小”估算，收尾前不让它显示成 100% 以免误判为已完成
            if (transferring && pi.Approx && shown > 99.0) shown = 99.0;
            pb.Value = (int)Math.Round(shown);
            pb.Maximum = 100;
            if (paused) TaskbarProgress.Paused(Handle, (int)Math.Round(shown));
            else TaskbarProgress.Set(Handle, (int)Math.Round(shown));
            lblPct.Text = shown.ToString("0.0") + "%";
            lblSpeed.Text = Lang.T("速度：") + Human((long)pi.Speed) + "/s";
            lblEta.Text = Lang.T("剩余：") + (pi.Eta > 0 ? Hms(pi.Eta) : "--:--");
            lblFiles.Text = string.Format(Lang.T("文件：{0} / {1}"), pi.DoneFiles, pi.TotalFiles);
            if (transferring && !string.IsNullOrEmpty(pi.CurrentName))
                lblStatus.Text = Lang.T("传输中… ") + pi.CurrentName + (pi.Writing ? "  " + pi.Percent.ToString("0") + "%" : "");
            if (uiTest) Trace(string.Format("pct {0:0.0}% {1}", shown, pi.CurrentName));
        }

        private void FinishTransfer(TransferResult res, DateTime t0)
        {
            transferring = false;
            btnStart.Enabled = true;
            btnStop.Enabled = false;
            btnPause.Enabled = false;
            btnPause.Text = Lang.T("暂停");
            paused = false;
            FlowControl.Paused = false;
            btnPackOnly.Enabled = true;
            if (!res.Ok && !res.Stopped) TaskbarProgress.Error(Handle);
            else TaskbarProgress.Clear(Handle);
            double elapsed = res.Elapsed > 0 ? res.Elapsed : (DateTime.Now - t0).TotalSeconds;
            long speed = elapsed > 0 ? (long)(res.Bytes / elapsed) : 0;
            lblStatus.Text = res.Stopped ? Lang.T("已停止（可再次开始续传）") : (res.Ok ? Lang.T("完成") : Lang.T("完成（有失败项）"));
            lblSpeed.Text = Lang.T("平均：") + Human(speed) + "/s";
            AppendLog(string.Format(Lang.T("=== 结束：{0}，用时 {1}，平均 {2}/s ==="),
                lblStatus.Text, Hms(elapsed), Human(speed)));
            WriteHistory(res, elapsed, speed);
            // 让目标列表立刻反映这次写入的结果；失败/停止也刷新，保留已完成的部分文件。
            RefreshRemoteView(lastTransferTarget);
            if (uiTest)
            {
                Trace(string.Format("uitest:done ok={0} stopped={1} bytes={2} files={3} elapsed={4:0.0}",
                    res.Ok, res.Stopped, res.Bytes, res.Files, elapsed));
                try
                {
                    string[] lines = txtLog.Text.Split('\n');
                    int from = Math.Max(0, lines.Length - 40);
                    for (int i = from; i < lines.Length; i++)
                        Trace("LOG " + lines[i].TrimEnd('\r'));
                }
                catch { }
                BeginInvoke((Action)Close);
                return;
            }
            if (res.Stopped)
                Msg.Show(Lang.T("已停止。\n已完成的文件会保留，再次点击“开始传输”继续。"), Lang.T("已停止"));
            else if (res.Ok)
                Msg.Show(string.Format(Lang.T("传输完成\n用时 {0}，平均 {1}/s"), Hms(elapsed), Human(speed)),
                    Lang.T("完成"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
            {
                if (res.Failed.Count > 0 &&
                    Msg.Show(Lang.T("传输结束，有 ") + res.Failed.Count + Lang.T(" 个失败项。\n是否导出一份失败清单？"), Lang.T("有失败项"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    ExportFailures(res);
                else if (res.Failed.Count == 0)
                    Msg.Show(Lang.T("传输结束，但存在失败项，请查看日志。"), Lang.T("有失败项"),
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ExportFailures(TransferResult res)
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Title = Lang.T("导出失败清单");
                d.Filter = Lang.T("文本文件|*.txt");
                d.FileName = Lang.T("LanExpress-失败清单-") + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".txt";
                d.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine(Lang.T("局域网快传 · 失败清单"));
                    sb.AppendLine(Lang.T("时间：") + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    sb.AppendLine(Lang.T("目标：") + (remotePath ?? ""));
                    sb.AppendLine(Lang.T("失败项：") + res.Failed.Count);
                    sb.AppendLine();
                    foreach (string s in res.Failed) sb.AppendLine(s);
                    File.WriteAllText(d.FileName, sb.ToString(), Encoding.UTF8);
                    Msg.Show(Lang.T("已导出：\n") + d.FileName, Lang.T("失败清单"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex) { Msg.Show(Lang.T("导出失败：") + ex.Message, Lang.T("失败清单")); }
            }
        }

        private void WriteHistory(TransferResult res, double elapsed, long speed)
        {
            try
            {
                Device dev = DeviceForRemote();
                if (dev != null)
                {
                    dev.LastUsed = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    cfg.Upsert(dev);
                }
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                d["ok"] = res.Ok;
                d["stopped"] = res.Stopped;
                d["elapsed"] = Math.Round(elapsed, 1);
                d["bytes"] = res.Bytes;
                d["files"] = res.Files;
                d["speed"] = speed;
                d["threads"] = cbThreads.SelectedItem == null ? "" : cbThreads.SelectedItem.ToString();
                d["target"] = remotePath ?? "";
                d["device"] = dev == null ? "" : dev.Ip;
                d["items"] = new List<string>(selectedItems);
                string line = new JavaScriptSerializer().Serialize(d);
                File.AppendAllText(Path.Combine(Cfg.Dir, "history.jsonl"), line + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        private void ShowReceiverDialog()
        {
            Trace("recv:dialog-enter");
            string root = string.IsNullOrEmpty(cfg.ReceiveDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Lang.T("LanExpress 接收"))
                : cfg.ReceiveDir;

            Form f = new Form();
            f.Text = Lang.T("接收文件");
            f.Icon = this.Icon;
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Ui.Card;
            f.Font = Font;
            f.ClientSize = new Size(620, 520);
            f.MinimizeBox = false;

            Label l1 = new Label();
            l1.Text = Lang.T("在另一台电脑打开“局域网快传 → 发送到接收端”，输入下面的配对码。");
            l1.SetBounds(20, 16, 580, 22);
            f.Controls.Add(l1);

            Label code = new Label();
            code.Text = "······";
            code.Font = new Font("Consolas", 26, FontStyle.Bold);
            code.ForeColor = Ui.PrimaryDark;
            code.SetBounds(20, 44, 580, 54);
            f.Controls.Add(code);

            Label addr = new Label();
            addr.ForeColor = Ui.Muted;
            addr.SetBounds(20, 100, 580, 44);
            f.Controls.Add(addr);

            Label l2 = new Label(); l2.Text = Lang.T("保存到"); l2.SetBounds(20, 150, 60, 22);
            f.Controls.Add(l2);
            TextBox save = new TextBox();
            save.Text = root;
            save.SetBounds(84, 148, 430, 24);
            f.Controls.Add(save);
            FlatButton browse = new FlatButton();
            browse.Text = Lang.T("更改");
            browse.SetBounds(522, 146, 78, 28);
            f.Controls.Add(browse);

            TextBox log = new TextBox();
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = Ui.CardSoft;
            log.SetBounds(20, 186, 580, 260);
            f.Controls.Add(log);

            FlatButton open = new FlatButton();
            open.Text = Lang.T("打开文件夹");
            open.SetBounds(20, 458, 110, 36);
            f.Controls.Add(open);
            FlatButton close = new FlatButton();
            close.Kind = BtnKind.Primary;
            close.Text = Lang.T("停止并关闭");
            close.SetBounds(470, 458, 130, 36);
            f.Controls.Add(close);

            Action<Action> ui = UiInvoker(f);
            Action<string> addLog = delegate(string s)
            {
                ui(delegate
                {
                    log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\r\n");
                });
            };

            ReceiverServer srv = new ReceiverServer(save.Text.Trim(), addLog);
            receiverServer = srv;
            string err;
            if (!srv.Start(out err))
            {
                Msg.Show(err, Lang.T("接收文件"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (receiverServer == srv) receiverServer = null;
                f.Dispose();
                return;
            }
            code.Text = srv.Code;
            List<string> ips = LocalIPv4List();
            StringBuilder sb = new StringBuilder();
            foreach (string ip in ips) sb.Append("http://" + ip + ":" + srv.Port + "    ");
            if (sb.Length == 0) sb.Append(Lang.T("没有检测到局域网 IPv4 地址"));
            addr.Text = Lang.T("本机地址（同一局域网可访问）：") + sb.ToString();
            addLog(Lang.T("等待发送… 端口 ") + srv.Port + Lang.T("，配对码 ") + srv.Code);
            addLog(Lang.T("提示：Windows 防火墙弹窗时请点“允许访问”。"));

            browse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = Lang.T("选择接收文件保存到哪个文件夹");
                    if (d.ShowDialog(f) == DialogResult.OK)
                    {
                        save.Text = d.SelectedPath;
                        srv.SaveRoot = d.SelectedPath;
                        try { Directory.CreateDirectory(d.SelectedPath); } catch { }
                        cfg.ReceiveDir = d.SelectedPath; cfg.Save();
                        addLog(Lang.T("保存目录改为：") + d.SelectedPath);
                    }
                }
            };
            save.Leave += delegate
            {
                string p = save.Text.Trim();
                if (p.Length == 0) return;
                try { Directory.CreateDirectory(p); srv.SaveRoot = p; cfg.ReceiveDir = p; cfg.Save(); }
                catch (Exception ex) { Msg.Show(Lang.T("目录不可用：") + ex.Message); }
            };
            open.Click += delegate
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + srv.SaveRoot + "\""); }
                catch { }
            };
            close.Click += delegate { f.Close(); };
            f.FormClosing += delegate { try { srv.Stop(); } catch { } };
            DlgScale(f);
            if (RecvShot) { DlgShot = true; ShotDialog(f, "dlg_recv"); }
            f.ShowDialog(this);
            try { srv.Stop(); } catch { }
            if (receiverServer == srv) receiverServer = null;
            f.Dispose();
        }

        private static List<string> LocalIPv4List()
        {
            List<string> list = new List<string>();
            try
            {
                foreach (IPAddress a in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    if (a.AddressFamily != AddressFamily.InterNetwork) continue;
                    string s = a.ToString();
                    if (s.StartsWith("127.")) continue;
                    if (!list.Contains(s)) list.Add(s);
                }
            }
            catch { }
            if (list.Count == 0)
            {
                string mask;
                string ip = NetUtil.LocalIpv4(out mask);
                if (!string.IsNullOrEmpty(ip)) list.Add(ip);
            }
            return list;
        }

        private void ShowSendDialog()
        {
            if (selectedItems.Count == 0)
            {
                Msg.Show(Lang.T("先在左边选中要发送的文件或文件夹。"), Lang.T("发送到接收端"));
                return;
            }

            List<string> files = new List<string>();
            List<string> rels = new List<string>();
            List<string> dirs = new List<string>();
            long total = 0;
            try
            {
                foreach (string item in selectedItems)
                {
                    if (Directory.Exists(item))
                    {
                        if (PathUtil.IsReparsePoint(item)) continue;
                        string baseName = PathUtil.RootName(item);
                        dirs.Add(baseName);
                        AddSendDir(item, baseName, files, rels, dirs, ref total);
                    }
                    else if (File.Exists(item))
                    {
                        files.Add(item);
                        rels.Add(Path.GetFileName(item));
                        try { total += new FileInfo(item).Length; } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Msg.Show(ex.Message, Lang.T("发送到接收端"));
                return;
            }

            Form f = new Form();
            f.Text = Lang.T("发送到接收端");
            f.Icon = this.Icon;
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Ui.Card;
            f.Font = Font;
            f.ClientSize = new Size(600, 460);
            f.MinimizeBox = false;

            Label l1 = new Label(); l1.Text = Lang.T("接收端 IP"); l1.SetBounds(20, 22, 80, 22); f.Controls.Add(l1);
            TextBox host = new TextBox(); host.SetBounds(104, 20, 220, 24); f.Controls.Add(host);
            Label l2 = new Label(); l2.Text = Lang.T("端口"); l2.SetBounds(340, 22, 44, 22); f.Controls.Add(l2);
            TextBox port = new TextBox(); port.SetBounds(386, 20, 70, 24); port.Text = "50515"; f.Controls.Add(port);
            Label l3 = new Label(); l3.Text = Lang.T("配对码"); l3.SetBounds(20, 62, 80, 22); f.Controls.Add(l3);
            TextBox code = new TextBox(); code.SetBounds(104, 60, 120, 24); f.Controls.Add(code);

            string last = cfg.LastReceiver ?? "";
            int colon = last.LastIndexOf(':');
            if (colon > 0)
            {
                host.Text = last.Substring(0, colon);
                port.Text = last.Substring(colon + 1);
            }

            Label info = new Label();
            info.ForeColor = Ui.Muted;
            info.Text = Lang.T("共 ") + files.Count + Lang.T(" 个文件、") + dirs.Count + Lang.T(" 个目录，") + Human(total);
            info.SetBounds(240, 62, 340, 22);
            f.Controls.Add(info);

            SlimBar bar = new SlimBar();
            bar.SetBounds(20, 102, 560, 10);
            bar.Maximum = 1000;
            f.Controls.Add(bar);
            Label pct = new Label();
            pct.Text = "0%";
            pct.SetBounds(20, 118, 560, 20);
            pct.ForeColor = Ui.Muted;
            f.Controls.Add(pct);

            TextBox log = new TextBox();
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = Ui.CardSoft;
            log.SetBounds(20, 146, 560, 240);
            f.Controls.Add(log);

            FlatButton send = new FlatButton();
            send.Kind = BtnKind.Primary;
            send.Text = Lang.T("开始发送");
            send.SetBounds(340, 400, 110, 38);
            f.Controls.Add(send);
            FlatButton cancel = new FlatButton();
            cancel.Text = Lang.T("取消");
            cancel.SetBounds(460, 400, 90, 38);
            f.Controls.Add(cancel);

            bool sending = false;
            bool canceled = false;
            Action<Action> ui = UiInvoker(f);
            Action<string> addLog = delegate(string s)
            {
                ui(delegate { log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\r\n"); });
            };

            send.Click += delegate
            {
                if (sending) return;
                string h = host.Text.Trim();
                int p;
                if (h.Length == 0 || !int.TryParse(port.Text.Trim(), out p) || code.Text.Trim().Length == 0)
                {
                    Msg.Show(Lang.T("请填写接收端 IP、端口和配对码。"), Lang.T("发送到接收端"));
                    return;
                }
                sending = true;
                canceled = false;
                send.Enabled = false;
                cancel.Text = Lang.T("停止");
                // 后台线程绝不能直接读 WinForms 控件；先把值取到局部变量。
                string targetHost = h;
                int targetPort = p;
                string targetCode = code.Text.Trim();
                cfg.LastReceiver = h + ":" + p;
                cfg.Save();

                Thread th = new Thread(delegate()
                {
                    string err;
                    addLog(Lang.T("正在连接 ") + targetHost + ":" + targetPort + " …");
                    if (!LanSender.Ping(targetHost, targetPort, targetCode, out err))
                    {
                        addLog(Lang.T("连接失败：") + err);
                        ui(delegate { sending = false; send.Enabled = true; cancel.Text = Lang.T("取消"); Msg.Show(f, Lang.T("连接失败：\n") + err, Lang.T("发送到接收端")); });
                        return;
                    }
                    addLog(Lang.T("连接成功，开始发送。"));
                    foreach (string d in dirs)
                    {
                        if (canceled) break;
                        if (!LanSender.MkDir(targetHost, targetPort, targetCode, d, out err)) addLog(Lang.T("建目录失败：") + d + "（" + err + "）");
                    }
                    long done = 0;
                    int ok = 0, fail = 0;
                    for (int i = 0; i < files.Count; i++)
                    {
                        if (canceled) break;
                        string local = files[i];
                        string rel = rels[i];
                        long before = done;
                        long sent = 0;
                        bool r = LanSender.SendFile(targetHost, targetPort, targetCode, local, rel,
                            delegate(long n) { sent = n; ui(delegate { bar.Value = total <= 0 ? 1000 : (int)Math.Min(1000, (before + n) * 1000 / total); pct.Text = (total <= 0 ? "100" : Math.Min(100, (before + n) * 100 / total).ToString("0")) + "%"; }); },
                            delegate { return canceled; }, addLog, out err);
                        if (r)
                        {
                            long fileLen = 0;
                            try { fileLen = new FileInfo(local).Length; } catch { }
                            long actual = sent > 0 ? sent : fileLen;
                            done = Math.Min(total, before + Math.Max(0, actual));
                            ok++;
                            addLog(Lang.T("已发送：") + rel);
                        }
                        else
                        {
                            fail++;
                            addLog(Lang.T("失败：") + rel + "（" + err + "）");
                            if (canceled) break;
                        }
                        ui(delegate { bar.Value = total <= 0 ? 1000 : (int)Math.Min(1000, done * 1000 / total); pct.Text = (total <= 0 ? "100" : Math.Min(100, done * 100 / total).ToString("0")) + "%"; });
                    }
                    ui(delegate
                    {
                        sending = false;
                        send.Enabled = true;
                        cancel.Text = Lang.T("关闭");
                        int shown = total <= 0 ? 100 : (int)Math.Min(100, done * 100 / total);
                        bar.Value = total <= 0 ? 1000 : (int)Math.Min(1000, done * 1000 / total);
                        pct.Text = canceled ? (shown.ToString("0") + Lang.T("%（已停止）")) : (fail > 0 ? shown.ToString("0") + Lang.T("%（有失败）") : "100%");
                        addLog(Lang.T("结束：成功 ") + ok + Lang.T("，失败 ") + fail + (canceled ? Lang.T("，已停止") : ""));
                        if (fail == 0 && !canceled) Msg.Show(f, Lang.T("发送完成，共 ") + ok + Lang.T(" 个文件。"), Lang.T("发送到接收端"));
                        else if (!canceled) Msg.Show(f, Lang.T("发送结束：成功 ") + ok + Lang.T(" 个，失败 ") + fail + Lang.T(" 个。\n失败项已保留在列表中，可修正后重试。"), Lang.T("发送到接收端"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                });
                th.IsBackground = true;
                th.Start();
            };
            cancel.Click += delegate
            {
                if (sending) { canceled = true; addLog(Lang.T("正在停止…")); }
                else f.Close();
            };
            f.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (sending)
                {
                    if (Msg.Show(f, Lang.T("仍在发送，确定停止并关闭？"), Lang.T("发送到接收端"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    { e.Cancel = true; return; }
                    canceled = true;
                }
            };
            DlgScale(f);
            f.ShowDialog(this);
            f.Dispose();
        }

        private static void AddSendDir(string dir, string rel, List<string> files, List<string> rels, List<string> dirs, ref long total)
        {
            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    if (PathUtil.IsReparsePoint(sub)) continue;
                    string name = Path.GetFileName(sub);
                    string r = rel + "/" + name;
                    dirs.Add(r);
                    AddSendDir(sub, r, files, rels, dirs, ref total);
                }
                foreach (string file in Directory.GetFiles(dir))
                {
                    if (PathUtil.IsReparsePoint(file)) continue;
                    files.Add(file);
                    rels.Add(rel + "/" + Path.GetFileName(file));
                    try { total += new FileInfo(file).Length; } catch { }
                }
            }
            catch (Exception ex)
            {
                throw new IOException(Lang.T("读取目录失败：") + dir + "（" + ex.Message + "）");
            }
        }

        private void ShowRecentDialog()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            try
            {
                string path = Path.Combine(Cfg.Dir, "history.jsonl");
                if (File.Exists(path))
                {
                    string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    int from = Math.Max(0, lines.Length - 200);
                    for (int i = from; i < lines.Length; i++)
                    {
                        try
                        {
                            Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(lines[i]);
                            if (d != null) rows.Add(d);
                        }
                        catch { }
                    }
                }
            }
            catch { }

            using (Form f = new Form())
            {
                f.Text = Lang.T("最近传输");
                f.StartPosition = FormStartPosition.CenterParent;
                f.BackColor = Ui.Card;
                f.Font = Font;
                f.ClientSize = new Size(760, 420);
                f.MinimizeBox = false;

                ListView lv = MakeListView(false);
                lv.SetBounds(14, 14, 732, 330);
                lv.Columns.Add(Lang.T("时间"), 150);
                lv.Columns.Add(Lang.T("结果"), 70);
                lv.Columns.Add(Lang.T("文件"), 60);
                lv.Columns.Add(Lang.T("大小"), 90);
                lv.Columns.Add(Lang.T("目标"), 340);
                f.Controls.Add(lv);

                for (int i = rows.Count - 1; i >= 0; i--)
                {
                    Dictionary<string, object> d = rows[i];
                    string time = d.ContainsKey("time") ? Convert.ToString(d["time"]) : "";
                    bool ok = false;
                    if (d.ContainsKey("ok")) bool.TryParse(Convert.ToString(d["ok"]), out ok);
                    bool stopped = false;
                    if (d.ContainsKey("stopped")) bool.TryParse(Convert.ToString(d["stopped"]), out stopped);
                    int files = 0;
                    if (d.ContainsKey("files")) int.TryParse(Convert.ToString(d["files"]), out files);
                    long bytes = 0;
                    if (d.ContainsKey("bytes")) long.TryParse(Convert.ToString(d["bytes"]), out bytes);
                    string target = d.ContainsKey("target") ? Convert.ToString(d["target"]) : "";
                    ListViewItem it = new ListViewItem(time);
                    it.SubItems.Add(stopped ? Lang.T("已停止") : (ok ? Lang.T("完成") : Lang.T("有失败")));
                    it.SubItems.Add(files.ToString());
                    it.SubItems.Add(Human(bytes));
                    it.SubItems.Add(target);
                    it.Tag = d;
                    lv.Items.Add(it);
                }

                FlatButton load = new FlatButton();
                load.Kind = BtnKind.Primary;
                load.Text = Lang.T("载入这次选择");
                load.SetBounds(520, 360, 130, 36);
                f.Controls.Add(load);
                FlatButton close = new FlatButton();
                close.Text = Lang.T("关闭");
                close.SetBounds(660, 360, 86, 36);
                close.Click += delegate { f.Close(); };
                f.Controls.Add(close);

                load.Click += delegate
                {
                    if (lv.SelectedItems.Count == 0) { Msg.Show(Lang.T("先选一条记录")); return; }
                    Dictionary<string, object> d = (Dictionary<string, object>)lv.SelectedItems[0].Tag;
                    List<string> items = new List<string>();
                    if (d.ContainsKey("items") && d["items"] is System.Collections.ArrayList)
                        foreach (object o in (System.Collections.ArrayList)d["items"]) items.Add(Convert.ToString(o));
                    items.RemoveAll(delegate(string p) { return !File.Exists(p) && !Directory.Exists(p); });
                    if (items.Count == 0) { Msg.Show(Lang.T("这条记录里的文件已经不在了。")); return; }
                    HandleDroppedPaths(items.ToArray());
                    if (d.ContainsKey("target")) { remotePath = Convert.ToString(d["target"]); if (txtRemote != null) txtRemote.Text = remotePath; }
                    string ip = d.ContainsKey("device") ? Convert.ToString(d["device"]) : "";
                    foreach (ListViewItem it in lvDev.Items)
                    {
                        Device dv = it.Tag as Device;
                        if (dv != null && dv.Ip == ip) { it.Selected = true; break; }
                    }
                    f.Close();
                    lblStatus.Text = Lang.T("已载入上次选择，点“开始传输”即可重传");
                };

                DlgScale(f);
                f.ShowDialog(this);
            }
        }

        // -----------------------------------------------------------------
        // 打包
        // -----------------------------------------------------------------
        private void DoPack(bool thenTransfer)
        {
            if (transferring) return;
            if (selectedItems.Count == 0) { Msg.Show(Lang.T("请先在左侧选择要打包的文件或文件夹")); return; }
            if (!rbZip.Checked && !rbTar.Checked)
            {
                Msg.Show(Lang.T("请先选择打包格式：勾选「打包为 zip」或「打包为 tar」。\n\n两项都不勾＝不打包。"),
                    Lang.T("还没选打包格式"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string target = null;
            if (thenTransfer)
            {
                SyncRemoteFromUi();
                // 先挂载再取目标根：目标路径的共享名可能被“共享名兜底”改写。
                if (!EnsureMounted()) { Msg.Show(Lang.T("共享未连接，已取消")); return; }
                target = TargetRoot();
                if (target == null) return;
            }
            string fmt = rbTar.Checked ? "tar" : "zip";
            string packSubError;
            string packSub = PathUtil.NormalizeRelative(txtSubdir.Text, out packSubError);
            if (packSubError != "")
            {
                Msg.Show(Lang.T("目标子目录不合法：\n") + packSubError, Lang.T("目标子目录"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            packing = true;
            packCancel = false;
            transferring = true;
            btnStart.Enabled = false; btnStop.Enabled = true; btnPackOnly.Enabled = false;
            pb.Value = 0; lblStatus.Text = Lang.T("打包中…");
            AppendLog(string.Format(Lang.T("=== 开始打包 {0} 项 -> {1} ==="), selectedItems.Count, fmt));

            List<string> items = new List<string>(selectedItems);
            string localTarget = target;
            List<ITransport> packPool = BuildTransports(DeviceForRemote());
            ITransport packUse = null;
            foreach (ITransport pt in packPool) if (pt.Name == "SMB") { packUse = pt; break; }
            if (packUse == null && packPool.Count > 0) packUse = packPool[0];
            Thread th = new Thread(delegate()
            {
                string archive = null;
                try
                {
                    archive = Packer.Pack(items, fmt,
                        delegate(double pct) { SafeUi(delegate { pb.Value = (int)Math.Round(pct); lblPct.Text = pct.ToString("0.0") + "%"; }); },
                        delegate { return packCancel; });
                    lastArchive = archive;
                    long sz = new FileInfo(archive).Length;
                    SafeUi(delegate { AppendLog(Lang.T("[打包] 完成：") + archive + "（" + Human(sz) + "）"); });
                    if (localTarget != null)
                    {
                        if (packUse == null)
                        {
                            SafeUi(delegate
                            {
                                packing = false;
                                transferring = false; btnStart.Enabled = true; btnStop.Enabled = false; btnPackOnly.Enabled = true;
                                lblStatus.Text = Lang.T("打包完成（未发送）");
                                Msg.Show(Lang.T("压缩包已生成，但当前设备没有可用的传输协议，未发送到目标。\n\n") + archive);
                            });
                            return;
                        }
                        CopyTask t = new CopyTask();
                        t.Src = archive; t.Dst = localTarget; t.Size = sz; t.Files = 1; t.IsDir = false;
                        t.DstFile = Path.Combine(localTarget, Path.GetFileName(archive));
                        t.T = packUse;
                        string relBase = ShareRel(localTarget, packUse);
                        if (relBase == "") relBase = packSub;
                        t.Rel = JoinRel(relBase, Path.GetFileName(archive));
                        t.Streams = 1;
                        lastTransferTarget = localTarget;
                        packing = false;
                        SafeUi(delegate { BeginTransfer(new List<CopyTask> { t }, packPool, DeviceForRemote() == null ? null : DeviceForRemote().Ip, false); });
                    }
                    else
                    {
                        SafeUi(delegate
                        {
                            packing = false;
                            transferring = false; btnStart.Enabled = true; btnStop.Enabled = false; btnPackOnly.Enabled = true;
                            lblStatus.Text = Lang.T("打包完成");
                            Msg.Show(Lang.T("已生成：\n") + archive + Lang.T("\n\n大小 ") + Human(sz));
                        });
                    }
                }
                catch (Exception ex)
                {
                    SafeUi(delegate
                    {
                        packing = false;
                        transferring = false; btnStart.Enabled = true; btnStop.Enabled = false; btnPackOnly.Enabled = true;
                        bool canceled = packCancel;
                        lblStatus.Text = canceled ? Lang.T("已取消打包") : Lang.T("打包失败");
                        AppendLog(canceled ? Lang.T("打包已取消。") : Lang.T("打包失败：") + ex.Message);
                        if (canceled && !string.IsNullOrEmpty(archive)) { try { File.Delete(archive); } catch { } }
                        if (!canceled) Msg.Show(Lang.T("打包失败：\n") + ex.Message);
                    });
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        private void OpenTarget()
        {
            if (Directory.Exists(remotePath)) Process.Start("explorer.exe", "\"" + remotePath + "\"");
            else Msg.Show(Lang.T("目标目录不可用"));
        }

        // 导出诊断包：日志/测速/历史 + 脱敏配置 + 环境信息，不含密码
        private void ExportDiagnostics()
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string zipPath = Path.Combine(desktop, Lang.T("局域网快传诊断_") + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip");
                string[] logs = new string[] { "history.jsonl", "bench.jsonl", "trace.log", "selftest.log", "benchtest.log" };
                using (FileStream fs = File.Create(zipPath))
                using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Create, true))
                {
                    foreach (string fn in logs)
                    {
                        string fp = Path.Combine(Cfg.Dir, fn);
                        if (File.Exists(fp))
                        {
                            ZipArchiveEntry e = za.CreateEntry(fn, CompressionLevel.Fastest);
                            using (Stream es = e.Open())
                            using (FileStream rf = File.OpenRead(fp)) rf.CopyTo(es);
                        }
                    }
                    string cfgCopy = SanitizedConfig();
                    if (cfgCopy != "")
                    {
                        ZipArchiveEntry e = za.CreateEntry("config_redacted.json", CompressionLevel.Fastest);
                        using (Stream es = e.Open())
                        {
                            byte[] b = Encoding.UTF8.GetBytes(cfgCopy);
                            es.Write(b, 0, b.Length);
                        }
                    }
                    ZipArchiveEntry e2 = za.CreateEntry("环境.txt", CompressionLevel.Fastest);
                    using (Stream es = e2.Open())
                    {
                        byte[] b = Encoding.UTF8.GetBytes(BuildEnvReport());
                        es.Write(b, 0, b.Length);
                    }
                }
                Msg.Show(Lang.T("诊断包已生成：\n") + zipPath, Lang.T("诊断导出"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Msg.Show(Lang.T("导出失败：") + NetError.Friendly(ex), Lang.T("诊断导出"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // 打包临时文件：按钮文字显示当前占用，点开看明细、一键删除
        private void UpdateTmpButton()
        {
            try
            {
                if (btnTmp == null) return;
                string dir = Path.Combine(Cfg.Dir, "tmp");
                long total = 0; int n = 0;
                if (Directory.Exists(dir))
                {
                    foreach (string p in Directory.GetFiles(dir))
                    {
                        try { total += new FileInfo(p).Length; n++; }
                        catch { }
                    }
                }
                btnTmp.Text = n == 0 ? Lang.T("打包缓存：空") : string.Format(Lang.T("打包缓存 {0} 个 · {1}"), n, Human(total).Replace(" ", ""));
                btnTmp.ForeColor = n == 0 ? Color.Gray : Color.Black;
                btnTmp.Enabled = true;
            }
            catch { }
        }

        private void ShowTmpDialog()
        {
            string dir = Path.Combine(Cfg.Dir, "tmp");
            Form f = new Form();
            f.BackColor = Ui.Card;
            f.Text = Lang.T("打包临时文件");
            f.StartPosition = FormStartPosition.Manual;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.ClientSize = new Size(640, 432);
            f.MinimumSize = new Size(520, 340);
            f.Font = Font;

            Label head = new Label();
            head.SetBounds(12, 10, 616, 58);
            head.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            f.Controls.Add(head);

            ListView lv = new ListView();
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.HideSelection = false;
            lv.MultiSelect = true;
            lv.SetBounds(12, 72, 616, 288);
            lv.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lv.Columns.Add(Lang.T("文件"), 340, HorizontalAlignment.Left);
            lv.Columns.Add(Lang.T("大小"), 100, HorizontalAlignment.Right);
            lv.Columns.Add(Lang.T("生成时间"), 150, HorizontalAlignment.Left);
            Ui.StyleList(lv);
            f.Controls.Add(lv);

            FlatButton open = new FlatButton(); open.Text = Lang.T("打开目录"); open.AutoSize = true; open.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            open.Padding = new Padding(10, 4, 10, 4);
            open.Location = new Point(12, 372);
            open.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            FlatButton del = new FlatButton(); del.Text = Lang.T("全部删除"); del.Kind = BtnKind.Danger; del.AutoSize = true; del.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            del.Padding = new Padding(10, 4, 10, 4);
            del.Location = new Point(open.Right + 8, 372);
            del.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            FlatButton close = new FlatButton(); close.Text = Lang.T("关闭"); close.AutoSize = true; close.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            close.Padding = new Padding(10, 4, 10, 4);
            close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            close.DialogResult = DialogResult.Cancel;
            f.Controls.Add(open); f.Controls.Add(del); f.Controls.Add(close);
            f.CancelButton = close;

            // 主窗口在小屏上会比屏幕还大，按父窗口居中会跑到屏幕外；这里按屏幕工作区居中并收拢
            f.Shown += delegate
            {
                try
                {
                    Rectangle wa = Screen.FromControl(this).WorkingArea;
                    int x = wa.Left + (wa.Width - f.Width) / 2;
                    int y = wa.Top + (wa.Height - f.Height) / 2;
                    if (x < wa.Left) x = wa.Left;
                    if (y < wa.Top) y = wa.Top;
                    if (x + f.Width > wa.Right) x = wa.Right - f.Width;
                    if (y + f.Height > wa.Bottom) y = wa.Bottom - f.Height;
                    f.Location = new Point(x, y);
                    close.Location = new Point(f.ClientSize.Width - close.Width - 12,
                        del.Top + (del.Height - close.Height) / 2);
                    Trace(string.Format("tmpdlg:place wa={0} size={1}x{2} -> {3}", wa, f.Width, f.Height, f.Location));
                }
                catch (Exception ex) { Trace("tmpdlg:place-error " + ex.Message); }
            };

            Action refresh = delegate()
            {
                lv.BeginUpdate();
                lv.Items.Clear();
                long total = 0; int n = 0; int subdirs = 0;
                try
                {
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    foreach (string p in Directory.GetFiles(dir))
                    {
                        FileInfo fi = new FileInfo(p);
                        ListViewItem it = new ListViewItem(fi.Name);
                        it.SubItems.Add(Human(fi.Length));
                        it.SubItems.Add(fi.LastWriteTime.ToString("MM-dd HH:mm"));
                        it.Tag = p;
                        lv.Items.Add(it);
                        total += fi.Length; n++;
                    }
                    try { subdirs = Directory.GetDirectories(dir).Length; } catch { }
                }
                catch { }
                head.Text = string.Format(
                    Lang.T("位置：{0}\r\n共 {1} 个文件，合计 {2}。打包/自检产生的中间文件，传完即可删除；不影响已传出的文件。{3}"),
                    dir, n, Human(total), subdirs > 0 ? Lang.T("（另有 ") + subdirs + Lang.T(" 个子目录未计入）") : "");
                del.Enabled = n > 0;
                open.Enabled = true;
            };

            open.Click += delegate
            {
                try
                {
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    Process.Start("explorer.exe", "\"" + dir + "\"");
                }
                catch (Exception ex) { Msg.Show(this, Lang.T("打开目录失败：") + ex.Message, Lang.T("打包临时文件")); }
            };

            del.Click += delegate
            {
                if (lv.Items.Count == 0) return;
                long total = 0;
                foreach (ListViewItem it in lv.Items)
                {
                    try { total += new FileInfo((string)it.Tag).Length; } catch { }
                }
                string ask = string.Format(Lang.T("将删除 tmp 目录下全部 {0} 个文件，合计 {1}。\r\n删除后不可恢复，需要时重新打包即可。\r\n\r\n确定删除？"),
                    lv.Items.Count, Human(total));
                if (!AutoConfirmTmpDelete && Msg.Show(this, ask, Lang.T("确认删除"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                int okn = 0, fail = 0;
                foreach (ListViewItem it in lv.Items)
                {
                    try { File.Delete((string)it.Tag); okn++; }
                    catch { fail++; }
                }
                Trace(string.Format(Lang.T("手动清理打包临时文件：成功 {0} 个，失败 {1} 个，合计 {2}"), okn, fail, Human(total)));
                refresh();
                UpdateTmpButton();
                if (AutoConfirmTmpDelete) return;
                if (fail > 0)
                    Msg.Show(this, string.Format(Lang.T("已删除 {0} 个（{1}），{2} 个正被占用或无法删除，可稍后再试。"), okn, Human(total), fail),
                        Lang.T("清理结果"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    Msg.Show(this, string.Format(Lang.T("已删除 {0} 个文件，释放 {1}。"), okn, Human(total)),
                        Lang.T("清理结果"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            refresh();
            if (AutoConfirmTmpDelete)
                BeginInvoke((MethodInvoker)delegate { try { del.PerformClick(); } catch (Exception ex) { Trace("tmpdlg:del-error " + ex.Message); } });

            if (AutoCloseTmpDialog)
            {
                System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer();
                tm.Interval = 6000;
                tm.Tick += delegate
                {
                    tm.Stop();
                    Trace("tmpdlg:shown-ok items=" + lv.Items.Count + " head=" + (head.Text.Length > 0)
                        + " loc=" + f.Location + " size=" + f.Width + "x" + f.Height);
                    try
                    {
                        Bitmap bmp = new Bitmap(f.Width, f.Height);
                        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(Path.Combine(Cfg.Dir, "tmpdlg.png"), System.Drawing.Imaging.ImageFormat.Png);
                        bmp.Dispose();
                    }
                    catch (Exception ex) { Trace("tmpdlg:shot-error " + ex.Message); }
                    f.Close();
                };
                tm.Start();
            }

            float kk = DlgScale(f);
            if (kk > 1.01f) foreach (ColumnHeader ch in lv.Columns) ch.Width = (int)(ch.Width * kk);
            try
            {
                // 让最后一列吃掉剩余宽度，右侧不留系统灰块
                int avail = lv.ClientSize.Width;
                int used = 0;
                for (int i = 0; i < lv.Columns.Count - 1; i++) used += lv.Columns[i].Width;
                int lastw = avail - used - 2;
                if (lastw > 80) lv.Columns[lv.Columns.Count - 1].Width = lastw;
            }
            catch { }
            f.ShowDialog(this);
            UpdateTmpButton();
        }

        private string SanitizedConfig()
        {
            try
            {
                string json = File.ReadAllText(Cfg.PathFile, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                if (root != null)
                {
                    object devs = ConfigValue(root, "devices");
                    if (devs is System.Collections.ArrayList)
                    {
                        foreach (object o in (System.Collections.ArrayList)devs)
                        {
                            Dictionary<string, object> d = o as Dictionary<string, object>;
                            if (d == null) continue;
                            string pwdKey = ConfigKey(d, "pwd");
                            if (pwdKey != null) d[pwdKey] = "***";
                            else d["Pwd"] = "***";
                        }
                    }
                }
                return ser.Serialize(root);
            }
            catch { return ""; }
        }

        private static string ConfigKey(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            string want = key.Replace("_", "").ToLowerInvariant();
            foreach (string k in d.Keys)
                if (k.Replace("_", "").ToLowerInvariant() == want) return k;
            return null;
        }

        private static object ConfigValue(Dictionary<string, object> d, string key)
        {
            string k = ConfigKey(d, key);
            return k == null ? null : d[k];
        }

        private string BuildEnvReport()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Lang.T("导出时间：") + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            string mask; string lip = NetUtil.LocalIpv4(out mask);
            sb.AppendLine(Lang.T("本机 IP：") + lip + Lang.T("  掩码：") + mask);
            sb.AppendLine(Lang.T("系统：") + Environment.OSVersion.VersionString);
            sb.AppendLine(Lang.T("程序版本：v2.0.3"));
            return sb.ToString();
        }

        // -----------------------------------------------------------------
        // 杂项
        // -----------------------------------------------------------------
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        private static bool HasHScroll(ListView lv)
        {
            try { return (GetWindowLong(lv.Handle, -16) & 0x00100000) != 0; } catch { return false; }
        }

        
        private void ScaleColumns(ListView[] views, float f)
        {
            if (columnsScaled) return;
            columnsScaled = true;
            Ui.ScaleF = f;
            foreach (ListView lv in views)
            {
                if (lv == null) continue;
                ListView v = lv;
                for (int i = 0; i < lv.Columns.Count; i++)
                    if (lv.Columns[i].Tag == null) lv.Columns[i].Tag = lv.Columns[i].Width;
                // 尊重 SetRowHeight 登记的设计行高；不能在这里统一压成 18px。
                Ui.ApplyRowHeight(lv, f);
                lv.Resize += delegate { Ui.FitColumns(v); };
                Ui.FitColumns(v);
            }
        }

        private void AppendLog(string s)
        {
            try
            {
                if (s == null || txtLog == null || txtLog.IsDisposed) return;
                // 传输线程、协议回调都会直接调这里；跨线程碰 TextBox 会偶发卡死/异常。
                if (txtLog.InvokeRequired)
                {
                    SafeUi(delegate { AppendLogCore(s); });
                    return;
                }
                AppendLogCore(s);
            }
            catch { }
        }

        // 只能在 UI 线程调用
        private void AppendLogCore(string s)
        {
            if (txtLog == null || txtLog.IsDisposed) return;
            if (txtLog.Lines.Length > 1500)
            {
                string[] keep = new string[900];
                Array.Copy(txtLog.Lines, txtLog.Lines.Length - 900, keep, 0, 900);
                txtLog.Lines = keep;
            }
            txtLog.AppendText(s.Replace("\r", "").Replace("\n", " ") + "\r\n");
        }

        private void SafeUi(Action a)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke((Action)delegate { try { a(); } catch { } });
                else a();
            }
            catch { }
        }

        private static Action<Action> UiInvoker(Form f)
        {
            return delegate(Action a)
            {
                try
                {
                    if (f.IsDisposed) return;
                    if (f.InvokeRequired) f.BeginInvoke((Action)delegate { try { a(); } catch { } });
                    else a();
                }
                catch { }
            };
        }

        private static string BuildHelpFallback()
        {
            return
            Lang.T("局域网快传 —— 同一局域网里，把文件从这台电脑直接送到那台电脑。\n\n") +
            Lang.T("两种传法\n") +
            Lang.T("· 共享 / NAS：对方开着 SMB、FTP、SFTP 或 WebDAV。扫描局域网 → 选设备 → 连接 → 选目标目录 → 开始传输。\n") +
            Lang.T("· 接收端：对方也打开本软件，点「更多 → 接收文件…」，把 6 位配对码告诉你；你点「更多 → 发送到接收端…」，填地址、端口、配对码。\n\n") +
            Lang.T("传输控制\n") +
            Lang.T("· 暂停 / 继续：逐文件传输生效；robocopy 目录任务不支持。\n") +
            Lang.T("· 目标目录：右侧「刷新」可手动重读；每次传输结束（完成/失败/停止）会自动刷新目标文件夹。\n") +
            Lang.T("· 限速：高级里填 KB/s，0 = 不限速；只对逐文件传输生效。\n") +
            Lang.T("· 同名策略：覆盖 / 跳过 / 自动重命名 / 每次询问；接收端遇到同名文件会自动另存为「名字 (1)」。\n") +
            Lang.T("· 断点续传：逐文件传输中断后重传，从已传字节继续。\n") +
            Lang.T("· 打包停止：打包时点停止会真正取消，并清掉未完成的临时压缩包。\n\n") +
            Lang.T("安全与路径\n") +
            Lang.T("· 接收端网页不显示配对码或保存路径；配对码只在本机接收窗口里看。\n") +
            Lang.T("· 目标子目录/新建文件夹只能填相对名称，不能用盘符、绝对路径或「..」。\n") +
            Lang.T("· SFTP 首次连接会记住主机指纹；指纹变化会拒绝连接。确认服务器换密钥后，可在「编辑设备」里重置指纹。\n\n") +
            Lang.T("完整说明请查看程序同目录的「使用说明.txt」。");
        }

        private void ShowHelp()
        {
            string doc = Path.Combine(Application.StartupPath, "使用说明.txt");
            string text = BuildHelpFallback();
            bool hasDoc = false;
            try
            {
                if (File.Exists(doc))
                {
                    text = File.ReadAllText(doc, Encoding.UTF8);
                    hasDoc = true;
                    int cut = text.IndexOf(Lang.T("【一句话】"));
                    if (cut > 0) text = text.Substring(cut);
                }
            }
            catch { }

            Form f = new Form();
            f.Text = Lang.T("局域网快传 · 使用说明");
            f.Icon = this.Icon;
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Ui.Card;
            f.Font = Font;
            f.ClientSize = new Size(760, 640);
            f.MinimumSize = new Size(560, 420);
            f.MaximizeBox = true;
            f.MinimizeBox = false;

            Label title = new Label();
            title.Text = Lang.T("局域网快传 · 使用说明");
            title.Font = Ui.FTitle();
            title.ForeColor = Ui.Ink;
            title.SetBounds(20, 16, 720, 28);
            title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            f.Controls.Add(title);

            Label sub = new Label();
            sub.Text = Lang.T("v2.0.3 · 先看「两种传法」，再按场景查下面的步骤");
            sub.ForeColor = Ui.Muted;
            sub.SetBounds(20, 46, 720, 20);
            sub.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            f.Controls.Add(sub);

            TextBox body = new TextBox();
            body.Multiline = true;
            body.ReadOnly = true;
            body.BorderStyle = BorderStyle.None;
            body.BackColor = Ui.Card;
            body.ForeColor = Ui.Ink;
            body.Font = new Font("Microsoft YaHei UI", 9.5F);
            body.WordWrap = true;
            body.ScrollBars = ScrollBars.Vertical;
            body.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            body.SetBounds(20, 76, 720, 490);
            body.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            f.Controls.Add(body);

            if (hasDoc)
            {
                FlatButton open = new FlatButton();
                open.Text = Lang.T("用记事本打开");
                open.Kind = BtnKind.Secondary;
                open.SetBounds(20, 586, 120, 34);
                open.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
                open.Click += delegate
                {
                    try { System.Diagnostics.Process.Start("notepad.exe", "\"" + doc + "\""); }
                    catch { }
                };
                f.Controls.Add(open);
            }

            FlatButton close = new FlatButton();
            close.Text = Lang.T("关闭");
            close.Kind = BtnKind.Primary;
            close.SetBounds(640, 586, 100, 34);
            close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            close.Click += delegate { f.Close(); };
            f.Controls.Add(close);
            f.AcceptButton = close;

            DlgScale(f);
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            if (f.Width > wa.Width - 24) f.Width = wa.Width - 24;
            if (f.Height > wa.Height - 24) f.Height = wa.Height - 24;
            if (DlgShot) ShotDialog(f, "dlg_help");
            f.ShowDialog(this);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (transferring)
            {
                if (Msg.Show(Lang.T("传输仍在进行，确定退出？\n（已完成的文件会保留，下次可续传）"),
                    Lang.T("正在传输"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true; return;
                }
                if (engine != null) engine.Stop();
            }
            try
            {
                if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
                if (discovery != null) { discovery.Dispose(); discovery = null; }
            }
            catch { }
        }

        private static string Prompt(string caption, string label, string def)
        {
            Form f = new Form();
            f.BackColor = Ui.Card;
            f.Text = caption;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.ClientSize = new Size(360, 120);
            f.MaximizeBox = false; f.MinimizeBox = false;
            Label l = new Label(); l.Text = label; l.SetBounds(14, 16, 320, 20); f.Controls.Add(l);
            TextBox t = new TextBox(); t.SetBounds(14, 40, 330, 24); t.Text = def; f.Controls.Add(t);
            FlatButton ok = new FlatButton(); ok.Text = Lang.T("确定"); ok.Kind = BtnKind.Primary; ok.SetBounds(176, 78, 76, 28); f.Controls.Add(ok);
            FlatButton ca = new FlatButton(); ca.Text = Lang.T("取消"); ca.SetBounds(262, 78, 76, 28); f.Controls.Add(ca);
            string val = null;
            ok.Click += delegate { val = t.Text.Trim(); f.Close(); };
            ca.Click += delegate { f.Close(); };
            f.ShowDialog();
            return val;
        }

        public static string Human(long n)
        {
            double v = n;
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (v >= 1024 && i < 4) { v /= 1024; i++; }
            return (i == 0) ? string.Format("{0} {1}", (long)v, u[i]) : string.Format("{0:0.00} {1}", v, u[i]);
        }

        public static string Hms(double sec)
        {
            if (sec <= 0 || sec > 86400 * 30) return "--:--";
            int s = (int)sec;
            int h = s / 3600, m = (s % 3600) / 60, ss = s % 60;
            if (h > 0) return string.Format("{0}:{1:00}:{2:00}", h, m, ss);
            return string.Format("{0:00}:{1:00}", m, ss);
        }
    }

    static partial class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string lpString);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private static Mutex singleMutex;

        // 第二个实例不直接“找窗口”，而是广播一条注册消息：
        // 即使主窗口已经隐藏到托盘、MainWindowHandle 为 0，窗口句柄仍然存在，仍然能收到广播。
        internal static readonly int ActivateMessage = RegisterWindowMessage("LanExpress.Activate.v2");

        static void ActivateExisting()
        {
            bool sent = false;
            try
            {
                if (ActivateMessage != 0)
                {
                    // 主窗口可能还在构造中；连续广播几次，避免第二次启动抢跑丢消息。
                    for (int i = 0; i < 8; i++)
                    {
                        PostMessage(new IntPtr(0xffff), ActivateMessage, IntPtr.Zero, IntPtr.Zero);
                        sent = true;
                        Thread.Sleep(120);
                    }
                }
            }
            catch { }
            if (sent) return;

            // 注册消息不可用时的兜底：只对仍然可见的主窗口生效。
            try
            {
                string me = Path.GetFileNameWithoutExtension(Application.ExecutablePath);
                foreach (Process p in Process.GetProcessesByName(me))
                {
                    if (p.Id == Process.GetCurrentProcess().Id) continue;
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    ShowWindowAsync(p.MainWindowHandle, 9); // SW_RESTORE
                    SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
            }
            catch { }
        }

        [STAThread]
        static void Main()
        {
            string[] args = Environment.GetCommandLineArgs();
#if DEV
            if (args.Length > 1 && args[1] == "--selftest") { SelfTest(); return; }
            if (args.Length > 1 && args[1] == "--recvtest") { RecvTest(); return; }
            if (args.Length > 1 && args[1] == "--packtest") { PackTest(); return; }
            if (args.Length > 1 && args[1] == "--failtest") { FailoverTest(); return; }
            if (args.Length > 1 && args[1] == "--credtest") { CredTest(); return; }
            if (args.Length > 1 && args[1] == "--midtest") { MidTest(args.Length > 2 ? args[2] : "python"); return; }
            if (args.Length > 1 && args[1] == "--sftptest") { SftpTest(args.Length > 2 ? args[2] : "python"); return; }
#endif
            if (args.Length > 1 && args[1] == "--tmpdlg") { MainForm.AutoCloseTmpDialog = true; Application.Run(new MainForm()); return; }
            if (args.Length > 1 && args[1] == "--tmpdeltest") { MainForm.AutoCloseTmpDialog = true; MainForm.AutoConfirmTmpDelete = true; Application.Run(new MainForm()); return; }
            if (args.Length > 1 && args[1] == "--dlgtest") { MainForm.DlgShot = true; SetProcessDPIAware(); Application.Run(new MainForm()); return; }
            if (args.Length > 1 && args[1] == "--mainshot") { MainForm.DlgShot = true; MainForm.MainShot = true; SetProcessDPIAware(); Application.Run(new MainForm()); return; }
            if (args.Length > 1 && args[1] == "--recvshot") { MainForm.RecvShot = true; SetProcessDPIAware(); Application.Run(new MainForm()); return; }
            if (args.Length > 1 && args[1] == "--helpshot") { MainForm.DlgShot = true; MainForm.HelpShot = true; SetProcessDPIAware(); Application.Run(new MainForm()); return; }
            if (args.Length > 1 && args[1] == "--seltest") { MainForm.SelTest = true; SetProcessDPIAware(); Application.Run(new MainForm()); return; }
            #if DEV
            if (args.Length > 2 && args[1] == "--benchtest") { string ov = (args.Length > 4 && args[3] == "--host") ? args[4] : null; BenchTest(args[2], ov); return; }
            if (args.Length > 1 && args[1] == "--benchtest") { BenchTest(null, null); return; }
#endif
            try { SetProcessDPIAware(); }
            catch { }
            bool created = false;
            try
            {
                singleMutex = new Mutex(true, "Local\\LanExpress.SingleInstance", out created);
                if (!created)
                {
                    ActivateExisting();
                    return;
                }
            }
            catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try { Application.Run(new MainForm()); }
            catch (Exception e)
            {
                try
                {
                    File.WriteAllText(Path.Combine(Cfg.Dir, "startup_error.txt"), e.ToString(), Encoding.UTF8);
                }
                catch { }
                Msg.Show(Lang.T("启动失败：\n") + e.ToString(), Lang.T("错误"));
            }
        }
    }
}
