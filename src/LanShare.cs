using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LanTransfer
{
    // =====================================================================
    // 接收端：内置一个很小的 HTTP 服务，另一台 LanExpress 输入配对码即可发文件
    // 不依赖 SMB/FTP，不需要在 Windows 上开共享
    // =====================================================================
    public class ReceiverServer : IDisposable
    {
        public int Port;
        public string Code;
        public string SaveRoot;
        public Action<string> Log;

        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool running;
        private readonly object clientsLock = new object();
        private readonly List<TcpClient> clients = new List<TcpClient>();
        private static readonly object commitLock = new object();

        public ReceiverServer(string saveRoot, Action<string> log)
        {
            SaveRoot = saveRoot;
            Log = log;
            Code = NewCode();
        }

        private static string NewCode()
        {
            // 6 位数字；用 CSPRNG 而不是 Random，避免同一秒启动时码可预测。
            byte[] b = new byte[4];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            uint v = BitConverter.ToUInt32(b, 0);
            return (100000 + (int)(v % 900000)).ToString();
        }

        public bool Start(out string error)
        {
            error = "";
            try { Directory.CreateDirectory(SaveRoot); }
            catch (Exception ex) { error = Lang.T("无法创建接收目录：") + ex.Message; return false; }

            for (int p = 50515; p <= 50540; p++)
            {
                TcpListener l = null;
                try
                {
                    try
                    {
                        l = new TcpListener(IPAddress.IPv6Any, p);
                        l.Server.DualMode = true;
                        l.Start();
                    }
                    catch
                    {
                        if (l != null) { try { l.Stop(); } catch { } }
                        l = new TcpListener(IPAddress.Any, p);
                        l.Start();
                    }
                    listener = l;
                    Port = p;
                    running = true;
                    acceptThread = new Thread(AcceptLoop);
                    acceptThread.IsBackground = true;
                    acceptThread.Start();
                    if (Log != null) Log(Lang.T("接收端已启动，端口 ") + p + Lang.T("，配对码 ") + Code);
                    return true;
                }
                catch
                {
                    try { if (l != null) l.Stop(); } catch { }
                }
            }
            error = Lang.T("50515-50540 端口都被占用，无法启动接收端。");
            return false;
        }

        public void Stop()
        {
            bool wasRunning = running;
            running = false;
            try { if (listener != null) listener.Stop(); } catch { }
            listener = null;
            // 停在 listener 只能挡住新连接；已经进来的上传必须主动断开，
            // 否则关闭接收窗口后它还会继续写盘。
            lock (clientsLock)
            {
                foreach (TcpClient c in clients)
                {
                    try { c.Close(); } catch { }
                }
                clients.Clear();
            }
            if (wasRunning && Log != null) Log(Lang.T("接收端已停止。"));
        }

        public void Dispose()
        {
            Stop();
        }

        private void AcceptLoop()
        {
            while (running)
            {
                TcpClient c = null;
                try { c = listener.AcceptTcpClient(); }
                catch { if (!running) break; continue; }
                lock (clientsLock) { if (running) clients.Add(c); else { try { c.Close(); } catch { } continue; } }
                Thread th = new Thread(delegate() { HandleClient(c); });
                th.IsBackground = true;
                th.Start();
            }
        }

        private static string ReadHeader(NetworkStream ns)
        {
            MemoryStream ms = new MemoryStream();
            int match = 0;
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && ms.Length < 32768)
            {
                int b = ns.ReadByte();
                if (b < 0) break;
                ms.WriteByte((byte)b);
                if ((match == 0 && b == '\r') || (match == 1 && b == '\n') ||
                    (match == 2 && b == '\r') || (match == 3 && b == '\n'))
                {
                    match++;
                    if (match == 4) break;
                }
                else match = (b == '\r') ? 1 : 0;
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 30000;
                    NetworkStream ns = client.GetStream();
                    string header = ReadHeader(ns);
                    if (string.IsNullOrEmpty(header)) return;
                    string[] lines = header.Replace("\r\n", "\n").Split('\n');
                    string first = lines.Length > 0 ? lines[0].Trim() : "";
                    Dictionary<string, string> hs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int p = lines[i].IndexOf(':');
                        if (p > 0) hs[lines[i].Substring(0, p).Trim()] = lines[i].Substring(p + 1).Trim();
                    }

                    if (first.StartsWith("GET /ping", StringComparison.OrdinalIgnoreCase))
                    {
                        string q = QueryValue(first, "code");
                        string hc = hs.ContainsKey("X-LanExpress-Code") ? hs["X-LanExpress-Code"] : "";
                        if ((q != "" && q == Code) || (hc != "" && hc == Code)) SendText(ns, 200, "LANEXPRESS " + Code);
                        else SendText(ns, 403, "BAD CODE");
                        return;
                    }

                    if (first.StartsWith("GET / ", StringComparison.OrdinalIgnoreCase) ||
                        first.StartsWith("GET /?", StringComparison.OrdinalIgnoreCase))
                    {
                        // 这个页面不需要配对码，所以绝不能把配对码或保存目录放进来。
                        // 配对码只显示在接收端的本机窗口里，发送方必须由接收方口述/输入。
                        string html = Lang.T("<!doctype html><meta charset=\"utf-8\"><title>局域网快传 - 接收端</title>")
                            + "<body style=\"font-family:Segoe UI,Microsoft YaHei;background:#f6f5fb;color:#2b2b3a;padding:40px\">"
                            + Lang.T("<h2>局域网快传 · 接收端</h2>")
                            + Lang.T("<p>接收端已启动。请在接收端的本机窗口中查看 6 位配对码，")
                            + Lang.T("再在另一台电脑的 LanExpress 里选择“发送到接收端”。</p>")
                            + Lang.T("<p style=\"color:#777\">本页面不显示配对码，也不显示保存路径；传输只应在同一局域网内进行。</p></body>");
                        SendText(ns, 200, html, "text/html; charset=utf-8");
                        return;
                    }

                    bool upload = first.StartsWith("POST /upload", StringComparison.OrdinalIgnoreCase);
                    bool mkdir = first.StartsWith("POST /mkdir", StringComparison.OrdinalIgnoreCase);
                    if (!upload && !mkdir) { SendText(ns, 404, "NOT FOUND"); return; }

                    string code = hs.ContainsKey("X-LanExpress-Code") ? hs["X-LanExpress-Code"] : QueryValue(first, "code");
                    if (code != Code) { SendText(ns, 403, "BAD CODE"); return; }
                    string rel = hs.ContainsKey("X-LanExpress-Path") ? hs["X-LanExpress-Path"] : QueryValue(first, "path");
                    try { rel = Uri.UnescapeDataString(rel); } catch { }
                    string full;
                    string err;
                    if (!SafePath(rel, out full, out err)) { SendText(ns, 400, err); return; }

                    if (mkdir)
                    {
                        Directory.CreateDirectory(full);
                        SendText(ns, 200, "OK");
                        return;
                    }

                    long len = 0;
                    if (!hs.ContainsKey("Content-Length") || !long.TryParse(hs["Content-Length"], out len) || len < 0)
                    {
                        SendText(ns, 411, "LENGTH REQUIRED");
                        return;
                    }
                    string dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    // 每个上传用自己的 .part，避免两个同名文件同时写同一个临时文件。
                    string part = full + "." + Guid.NewGuid().ToString("N") + ".part";
                    long done = 0;
                    byte[] buf = new byte[1 << 20];
                    try
                    {
                        using (FileStream fs = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            while (done < len)
                            {
                                if (!running) throw new IOException(Lang.T("接收端已停止"));
                                int want = (int)Math.Min(buf.Length, len - done);
                                int got = ns.Read(buf, 0, want);
                                if (got <= 0) throw new IOException(Lang.T("连接中断，已收 ") + done + " / " + len);
                                fs.Write(buf, 0, got);
                                done += got;
                            }
                        }
                        string final;
                        lock (commitLock)
                        {
                            final = UniqueDestination(full);
                            File.Move(part, final);
                        }
                        if (!string.Equals(final, full, StringComparison.OrdinalIgnoreCase))
                        {
                            if (Log != null) Log(Lang.T("同名文件已存在，接收为：") + Path.GetFileName(final));
                        }
                        try { File.SetLastWriteTime(final, DateTime.Now); } catch { }
                        if (Log != null) Log(Lang.T("已接收：") + rel + "（" + MainForm.Human(len) + "）");
                        SendText(ns, 200, "OK " + done);
                    }
                    catch
                    {
                        try { if (File.Exists(part)) File.Delete(part); } catch { }
                        throw;
                    }
                }
            }
            catch (Exception ex)
            {
                try { if (Log != null) Log(Lang.T("接收失败：") + ex.Message); } catch { }
            }
            finally
            {
                lock (clientsLock) { try { clients.Remove(client); } catch { } }
            }
        }

        private static string UniqueDestination(string full)
        {
            if (!File.Exists(full) && !Directory.Exists(full)) return full;
            string dir = Path.GetDirectoryName(full);
            string name = Path.GetFileNameWithoutExtension(full);
            string ext = Path.GetExtension(full);
            for (int i = 1; i < 10000; i++)
            {
                string cand = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(cand) && !Directory.Exists(cand)) return cand;
            }
            return Path.Combine(dir, name + " (" + Guid.NewGuid().ToString("N").Substring(0, 8) + ")" + ext);
        }

        private bool SafePath(string rel, out string full, out string error)
        {
            full = ""; error = "";
            rel = (rel ?? "").Replace('\\', '/').Trim();
            if (rel == "") { error = "EMPTY PATH"; return false; }
            string[] parts = rel.Split('/');
            foreach (string p in parts)
            {
                if (p == "" || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    error = "BAD PATH";
                    return false;
                }
            }
            string root = Path.GetFullPath(SaveRoot).TrimEnd('\\') + "\\";
            full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', '\\')));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                error = "BAD PATH";
                return false;
            }
            return true;
        }

        private static string QueryValue(string firstLine, string key)
        {
            int q = firstLine.IndexOf('?');
            if (q < 0) return "";
            string query = firstLine.Substring(q + 1);
            int sp = query.IndexOf(' ');
            if (sp >= 0) query = query.Substring(0, sp);
            foreach (string kv in query.Split('&'))
            {
                int eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(kv.Substring(0, eq), key, StringComparison.OrdinalIgnoreCase))
                {
                    string v = kv.Substring(eq + 1);
                    try { return Uri.UnescapeDataString(v); } catch { return v; }
                }
            }
            return "";
        }

        private static void SendText(NetworkStream ns, int code, string text, string type = "text/plain; charset=utf-8")
        {
            try
            {
                byte[] body = Encoding.UTF8.GetBytes(text ?? "");
                string reason = code == 200 ? "OK" : (code == 403 ? "Forbidden" : (code == 404 ? "Not Found" : "Bad Request"));
                string head = "HTTP/1.1 " + code + " " + reason + "\r\n"
                    + "Content-Type: " + type + "\r\n"
                    + "Content-Length: " + body.Length + "\r\n"
                    + "Connection: close\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(head);
                ns.Write(hb, 0, hb.Length);
                ns.Write(body, 0, body.Length);
                ns.Flush();
            }
            catch { }
        }
    }

    // =====================================================================
    // UDP 发现：同一局域网内广播一下，装了 LanExpress 的机器会应答
    // =====================================================================
    public class LanDiscoveryResponder : IDisposable
    {
        public const int DiscoverPort = 50555;
        public const string Magic = "LANEXPRESS_DISCOVER_V1";
        private UdpClient udp;
        private Thread th;
        private volatile bool running;
        private Func<int> receiverPort;

        public LanDiscoveryResponder(Func<int> recvPort)
        {
            receiverPort = recvPort;
        }

        public bool Start()
        {
            try
            {
                udp = new UdpClient();
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoverPort));
                udp.EnableBroadcast = true;
                running = true;
                th = new Thread(Loop);
                th.IsBackground = true;
                th.Start();
                return true;
            }
            catch { return false; }
        }

        public void Dispose()
        {
            running = false;
            try { if (udp != null) udp.Close(); } catch { }
            udp = null;
        }

        private void Loop()
        {
            IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
            while (running)
            {
                try
                {
                    byte[] data = udp.Receive(ref ep);
                    string s = Encoding.UTF8.GetString(data);
                    if (s != Magic) continue;
                    int rp = 0;
                    try { rp = receiverPort == null ? 0 : receiverPort(); } catch { }
                    string reply = "LANEXPRESS|" + Environment.MachineName + "|" + LocalIpFor(ep.Address) + "|" + rp;
                    byte[] outb = Encoding.UTF8.GetBytes(reply);
                    udp.Send(outb, outb.Length, ep);
                }
                catch { if (!running) break; }
            }
        }

        private static string LocalIpFor(IPAddress peer)
        {
            try
            {
                using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(peer, 9);
                    return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                }
            }
            catch { return "127.0.0.1"; }
        }
    }

    public static class LanDiscovery
    {
        public static List<string[]> Discover(int timeoutMs)
        {
            List<string[]> found = new List<string[]>();
            HashSet<string> seen = new HashSet<string>();
            try
            {
                using (UdpClient udp = new UdpClient())
                {
                    udp.EnableBroadcast = true;
                    udp.Client.ReceiveTimeout = 300;
                    byte[] msg = Encoding.UTF8.GetBytes(LanDiscoveryResponder.Magic);
                    foreach (IPAddress bc in Broadcasts())
                    {
                        try { udp.Send(msg, msg.Length, new IPEndPoint(bc, LanDiscoveryResponder.DiscoverPort)); }
                        catch { }
                    }
                    DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    while (DateTime.UtcNow < end)
                    {
                        try
                        {
                            IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                            byte[] data = udp.Receive(ref ep);
                            string s = Encoding.UTF8.GetString(data);
                            string[] parts = s.Split('|');
                            if (parts.Length < 4 || parts[0] != "LANEXPRESS") continue;
                            if (seen.Contains(parts[2])) continue;
                            seen.Add(parts[2]);
                            found.Add(parts);
                        }
                        catch (SocketException) { }
                    }
                }
            }
            catch { }
            return found;
        }

        private static List<IPAddress> Broadcasts()
        {
            List<IPAddress> list = new List<IPAddress>();
            list.Add(IPAddress.Broadcast);
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        byte[] ip = ua.Address.GetAddressBytes();
                        byte[] mask = ua.IPv4Mask.GetAddressBytes();
                        if (mask.Length != 4) continue;
                        byte[] bc = new byte[4];
                        for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | (mask[i] ^ 255));
                        IPAddress a = new IPAddress(bc);
                        bool dup = false;
                        foreach (IPAddress x in list) if (x.Equals(a)) dup = true;
                        if (!dup) list.Add(a);
                    }
                }
            }
            catch { }
            return list;
        }
    }

    // =====================================================================
    // 发送端：把文件 POST 到接收端
    // =====================================================================
    public static class LanSender
    {
        public static string Url(string host, int port, string path)
        {
            string h = host.Trim();
            if (h.StartsWith("[") && h.EndsWith("]")) h = h.Substring(1, h.Length - 2);
            if (h.Contains(":")) h = "[" + h + "]";
            return "http://" + h + ":" + port + path;
        }

        public static bool Ping(string host, int port, string code, out string error)
        {
            error = "";
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Url(host, port, "/ping?code=" + Uri.EscapeDataString(code)));
                req.Method = "GET";
                req.Timeout = 4000;
                req.ReadWriteTimeout = 4000;
                req.Proxy = null;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    if (resp.StatusCode == HttpStatusCode.OK) return true;
                    error = body;
                    return false;
                }
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool MkDir(string host, int port, string code, string rel, out string error)
        {
            error = "";
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Url(host, port, "/mkdir"));
                req.Method = "POST";
                req.ContentLength = 0;
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;
                req.Proxy = null;
                req.Headers["X-LanExpress-Code"] = code;
                req.Headers["X-LanExpress-Path"] = Uri.EscapeDataString(rel);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    if (resp.StatusCode == HttpStatusCode.OK) return true;
                    error = "HTTP " + (int)resp.StatusCode;
                    return false;
                }
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool SendFile(string host, int port, string code, string localPath, string rel,
            Action<long> progress, Func<bool> canceled, Action<string> log, out string error)
        {
            error = "";
            try
            {
                FileInfo fi = new FileInfo(localPath);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Url(host, port, "/upload"));
                req.Method = "POST";
                req.ContentType = "application/octet-stream";
                req.ContentLength = fi.Length;
                req.AllowWriteStreamBuffering = false;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 30000;
                req.Proxy = null;
                req.ServicePoint.Expect100Continue = false;
                req.Headers["X-LanExpress-Code"] = code;
                req.Headers["X-LanExpress-Path"] = Uri.EscapeDataString(rel);

                using (Stream os = req.GetRequestStream())
                using (FileStream fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] buf = new byte[1 << 20];
                    long done = 0;
                    while (true)
                    {
                        if (canceled != null && canceled()) { error = Lang.T("已取消"); return false; }
                        int n = fs.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        os.Write(buf, 0, n);
                        done += n;
                        if (progress != null) progress(done);
                    }
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    if (resp.StatusCode == HttpStatusCode.OK) return true;
                    error = body;
                    return false;
                }
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
    }
}