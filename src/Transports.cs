using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace LanTransfer
{
    // =====================================================================
    // 远端条目 / 测速结果
    // =====================================================================
    public class RemoteItem
    {
        public string Name;
        public bool IsDir;
        public long Size;
        public DateTime Modified;
    }

    public class BenchResult
    {
        public string Protocol = "";
        public bool Ok = false;
        public string Error = "";
        public double Big = 0;      // 大文件 MB/s
        public double Small = 0;    // 小文件 个/秒
        public double StatMs = 0;   // 元数据往返
        public string Summary()
        {
            if (!Ok) return Protocol + Lang.T(" 不可用：") + Error;
            return string.Format(Lang.T("{0}：大文件 {1:0.00} MB/s，小文件 {2:0.0} 个/s，往返 {3:0} ms"),
                Protocol, Big, Small, StatMs);
        }
    }

    // =====================================================================
    // 协议统一接口
    // =====================================================================
    public interface ITransport : IDisposable
    {
        string Name { get; }
        bool CanResume { get; }
        bool CanParallel { get; }
        void Connect();
        void MkDir(string rel);
        bool Exists(string rel);
        long Stat(string rel);
        DateTime StatTime(string rel);
        List<RemoteItem> List(string rel);
        Stream OpenRead(string rel, long offset);
        Stream OpenWrite(string rel, long offset);
        void SetModified(string rel, DateTime utc);
        void Delete(string rel);
    }

    // =====================================================================
    // SMB（系统自带，走 net use + UNC）
    // =====================================================================
    public class SmbTransport : ITransport
    {
        public string Host, Share, User, Pwd, Unc;
        public Action<string> Log;
        private bool mounted = false;

        public SmbTransport(string host, string share, string user, string pwd, Action<string> log)
        {
            Host = host; Share = share; User = user; Pwd = pwd; Log = log;
            Unc = "\\\\" + host + "\\" + share;
        }

        public string Name { get { return "SMB"; } }
        public bool CanResume { get { return true; } }
        public bool CanParallel { get { return true; } }

        private string Map(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return Unc;
            return Unc + "\\" + rel.Replace('/', '\\').Trim('\\');
        }

        public void Connect()
        {
            if (mounted) return;
            string msg;
            if (!NetUtil.Mount(Host, Share, User, Pwd, out msg, Log))
                throw new IOException(Lang.T("SMB 连接失败：") + msg);
            mounted = true;
        }

        public void MkDir(string rel) { Directory.CreateDirectory(Map(rel)); }
        public bool Exists(string rel) { string p = Map(rel); return Directory.Exists(p) || File.Exists(p); }

        public long Stat(string rel)
        {
            try { FileInfo fi = new FileInfo(Map(rel)); return fi.Exists ? fi.Length : -1; }
            catch { return -1; }
        }

        public DateTime StatTime(string rel)
        {
            try { return File.GetLastWriteTimeUtc(Map(rel)); } catch { return DateTime.MinValue; }
        }

        public List<RemoteItem> List(string rel)
        {
            List<RemoteItem> list = new List<RemoteItem>();
            string p = Map(rel);
            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(p))
                {
                    try
                    {
                        FileAttributes a = File.GetAttributes(entry);
                        RemoteItem it = new RemoteItem();
                        it.Name = Path.GetFileName(entry);
                        it.IsDir = (a & FileAttributes.Directory) != 0;
                        if (!it.IsDir) { FileInfo fi = new FileInfo(entry); it.Size = fi.Length; it.Modified = fi.LastWriteTime; }
                        else it.Modified = Directory.GetLastWriteTime(entry);
                        list.Add(it);
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        public Stream OpenRead(string rel, long offset)
        {
            FileStream fs = new FileStream(Map(rel), FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
            if (offset > 0) fs.Seek(offset, SeekOrigin.Begin);
            return fs;
        }

        public Stream OpenWrite(string rel, long offset)
        {
            FileStream fs;
            if (offset > 0)
            {
                fs = new FileStream(Map(rel), FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
                fs.Seek(offset, SeekOrigin.Begin);
            }
            else
            {
                fs = new FileStream(Map(rel), FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
            }
            return fs;
        }

        public void SetModified(string rel, DateTime utc)
        {
            try { File.SetLastWriteTimeUtc(Map(rel), utc); } catch { }
        }

        public void Delete(string rel) { try { File.Delete(Map(rel)); } catch { } }
        public void Dispose() { }
    }

    // =====================================================================
    // FTP / FTPS（FtpWebRequest，显式 TLS）
    // =====================================================================
    public class FtpTransport : ITransport
    {
        public string Host; public int Port; public string Root; public string User, Pwd; public bool Tls;
        public Action<string> Log;

        public FtpTransport(string host, int port, string root, string user, string pwd, bool tls, Action<string> log)
        { Host = host; Port = port; Root = root; User = user; Pwd = pwd; Tls = tls; Log = log; }

        public string Name { get { return Tls ? "FTPS" : "FTP"; } }
        public bool CanResume { get { return true; } }
        public bool CanParallel { get { return false; } }

        private string Url(string rel)
        {
            string root = (Root == null ? "" : Root.Trim('/'));
            StringBuilder sb = new StringBuilder();
            sb.Append("ftp://").Append(Host).Append(":").Append(Port).Append("/");
            if (root.Length > 0) sb.Append(root).Append("/");
            if (!string.IsNullOrEmpty(rel))
            {
                string[] parts = rel.Replace('\\', '/').Trim('/').Split('/');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0) sb.Append("/");
                    sb.Append(Uri.EscapeDataString(parts[i]));
                }
            }
            return sb.ToString();
        }

        private FtpWebRequest Req(string url, string method)
        {
            FtpWebRequest r = (FtpWebRequest)WebRequest.Create(url);
            r.Method = method;
            r.Credentials = new NetworkCredential(User, Pwd);
            r.UsePassive = true;
            r.UseBinary = true;
            r.KeepAlive = false;
            r.Timeout = 30000;
            r.ReadWriteTimeout = 60000;
            if (Tls) { r.EnableSsl = true; }
            return r;
        }

        public void Connect()
        {
            try
            {
                FtpWebRequest r = Req(Url(""), WebRequestMethods.Ftp.ListDirectory);
                using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse()) { }
            }
            catch (Exception ex) { throw new IOException(Lang.T("FTP 连接失败：") + ex.Message); }
        }

        public void MkDir(string rel)
        {
            try
            {
                FtpWebRequest r = Req(Url(rel), WebRequestMethods.Ftp.MakeDirectory);
                using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse()) { }
            }
            catch { }
        }

        public bool Exists(string rel)
        {
            try { return Stat(rel) >= 0; } catch { return false; }
        }

        public long Stat(string rel)
        {
            try
            {
                FtpWebRequest r = Req(Url(rel), WebRequestMethods.Ftp.GetFileSize);
                using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse()) { return resp.ContentLength; }
            }
            catch { return -1; }
        }

        public DateTime StatTime(string rel)
        {
            try
            {
                FtpWebRequest r = Req(Url(rel), WebRequestMethods.Ftp.GetDateTimestamp);
                using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse()) { return resp.LastModified.ToUniversalTime(); }
            }
            catch { return DateTime.MinValue; }
        }

        public List<RemoteItem> List(string rel)
        {
            List<RemoteItem> list = new List<RemoteItem>();
            try
            {
                FtpWebRequest r = Req(Url(rel), WebRequestMethods.Ftp.ListDirectoryDetails);
                using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    byte[] b = ms.ToArray();
                    string text;
                    try { text = new UTF8Encoding(false, true).GetString(b); }  // 严格 UTF-8；失败说明是 GBK
                    catch { text = Encoding.GetEncoding(936).GetString(b); }
                    foreach (string line in text.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        RemoteItem it = ParseListLine(line);
                        if (it != null && it.Name != "." && it.Name != "..") list.Add(it);
                    }
                }
            }
            catch { }
            return list;
        }

        private static RemoteItem ParseListLine(string line)
        {
            if (line == null) return null;
            line = line.TrimEnd();
            if (line.Length == 0) return null;
            RemoteItem it = new RemoteItem();
            try
            {
                string[] p = Regex.Split(line, "\\s+");
                // Unix: drwxr-xr-x 2 owner group 4096 Jan 01 12:00 name
                if (p.Length >= 9 && (p[0].StartsWith("d") || p[0].StartsWith("-") || p[0].StartsWith("l")))
                {
                    it.IsDir = p[0].StartsWith("d");
                    long sz;
                    long.TryParse(p[4], out sz);
                    it.Size = sz;
                    int idx = line.IndexOf(p[8]);
                    it.Name = idx >= 0 ? line.Substring(idx) : p[8];
                    return it;
                }
                // DOS: 01-12-24  12:34PM  <DIR>  name
                if (p.Length >= 4 && (p[2].ToUpper().StartsWith("<DIR>") || p[3].ToUpper().StartsWith("<DIR>")))
                {
                    it.IsDir = true;
                    int di = line.ToUpper().IndexOf("<DIR>");
                    it.Name = line.Substring(di + 5).Trim();
                    return it;
                }
                if (p.Length >= 4)
                {
                    long sz2;
                    if (long.TryParse(p[2], out sz2))
                    {
                        it.Size = sz2;
                        int idx = line.IndexOf(p[3]);
                        it.Name = idx >= 0 ? line.Substring(idx) : p[3];
                        return it;
                    }
                }
            }
            catch { }
            return null;
        }

        public Stream OpenRead(string rel, long offset)
        {
            FtpWebRequest r = Req(Url(rel), WebRequestMethods.Ftp.DownloadFile);
            if (offset > 0) r.ContentOffset = offset;
            FtpWebResponse resp = (FtpWebResponse)r.GetResponse();
            return new FtpStream(resp.GetResponseStream(), resp, false);
        }

        public Stream OpenWrite(string rel, long offset)
        {
            FtpWebRequest r = Req(Url(rel), WebRequestMethods.Ftp.UploadFile);
            if (offset > 0) r.ContentOffset = offset;
            Stream s = r.GetRequestStream();
            return new FtpStream(s, r, true);
        }

        public void SetModified(string rel, DateTime utc) { }   // FtpWebRequest 不支持 MFMT
        public void Delete(string rel)
        {
            try
            {
                FtpWebRequest r = Req(Url(rel), WebRequestMethods.Ftp.DeleteFile);
                using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse()) { }
            }
            catch { }
        }
        public void Dispose() { }

        private class FtpStream : Stream
        {
            private Stream inner; private object holder; private bool upload;
            public FtpStream(Stream s, object h, bool up) { inner = s; holder = h; upload = up; }
            public override bool CanRead { get { return !upload; } }
            public override bool CanWrite { get { return upload; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { try { inner.Flush(); } catch { } }
            public override int Read(byte[] buffer, int offset, int count) { return inner.Read(buffer, offset, count); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { }
            public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); }
            protected override void Dispose(bool disposing)
            {
                try { inner.Close(); } catch { }
                try
                {
                    FtpWebRequest r = holder as FtpWebRequest;
                    if (r != null && upload)
                    {
                        using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse()) { }
                    }
                    else
                    {
                        FtpWebResponse resp = holder as FtpWebResponse;
                        if (resp != null) resp.Close();
                    }
                }
                catch { }
                base.Dispose(disposing);
            }
        }
    }

    // =====================================================================
    // WebDAV（HTTP PUT/PROPFIND/MKCOL）
    // =====================================================================
    public class DavTransport : ITransport
    {
        public string Host; public int Port; public bool Tls; public string Root; public string User, Pwd;
        public Action<string> Log;

        public DavTransport(string host, int port, bool tls, string root, string user, string pwd, Action<string> log)
        { Host = host; Port = port; Tls = tls; Root = root; User = user; Pwd = pwd; Log = log; }

        public string Name { get { return Tls ? "WebDAV(S)" : "WebDAV"; } }
        public bool CanResume { get { return false; } }
        public bool CanParallel { get { return false; } }

        private string Url(string rel)
        {
            string root = (Root == null ? "" : Root.Trim('/'));
            StringBuilder sb = new StringBuilder();
            sb.Append(Tls ? "https://" : "http://").Append(Host).Append(":").Append(Port).Append("/");
            if (root.Length > 0) sb.Append(root).Append("/");
            if (!string.IsNullOrEmpty(rel))
            {
                string[] parts = rel.Replace('\\', '/').Trim('/').Split('/');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0) sb.Append("/");
                    sb.Append(Uri.EscapeDataString(parts[i]));
                }
            }
            return sb.ToString();
        }

        private HttpWebRequest Req(string url, string method)
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.Method = method;
            r.Credentials = new NetworkCredential(User, Pwd);
            r.Timeout = 30000;
            r.ReadWriteTimeout = 120000;
            r.AllowAutoRedirect = false;
            r.KeepAlive = false;
            if (Tls)
            {
                // 只对当前 WebDAV 主机的证书放宽（局域网自签名常见）；
                // 不能把进程级回调写成“永远 return true”，否则所有 HTTPS 都会失去校验。
                ServicePointManager.ServerCertificateValidationCallback = delegate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errors)
                {
                    if (errors == SslPolicyErrors.None) return true;
                    HttpWebRequest req = sender as HttpWebRequest;
                    if (req == null || req.RequestUri == null) return false;
                    string h = req.RequestUri.Host.Trim('[', ']');
                    return string.Equals(h, Host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase);
                };
            }
            return r;
        }

        public void Connect()
        {
            try
            {
                HttpWebRequest r = Req(Url(""), "PROPFIND");
                r.ContentLength = 0;
                r.Headers.Add("Depth", "0");
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) { }
            }
            catch (WebException we)
            {
                HttpWebResponse hr = we.Response as HttpWebResponse;
                if (hr != null && (int)hr.StatusCode == 207) return;
                throw new IOException(Lang.T("WebDAV 连接失败：") + we.Message);
            }
        }

        public void MkDir(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return;
            string[] parts = rel.Replace('\\', '/').Trim('/').Split('/');
            string cur = "";
            for (int i = 0; i < parts.Length; i++)
            {
                cur = (i == 0) ? parts[0] : cur + "/" + parts[i];
                try
                {
                    HttpWebRequest r = Req(Url(cur), "MKCOL");
                    r.ContentLength = 0;
                    using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) { }
                }
                catch { }
            }
        }

        public bool Exists(string rel) { return Stat(rel) >= 0; }

        public long Stat(string rel)
        {
            try
            {
                HttpWebRequest r = Req(Url(rel), "PROPFIND");
                r.ContentLength = 0;
                r.Headers.Add("Depth", "0");
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
                using (Stream s = resp.GetResponseStream())
                {
                    XmlDocument doc = new XmlDocument();
                    doc.Load(s);
                    return ReadLength(doc);
                }
            }
            catch { return -1; }
        }

        private static long ReadLength(XmlDocument doc)
        {
            try
            {
                XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("d", "DAV:");
                XmlNode n = doc.SelectSingleNode("//d:getcontentlength", ns);
                if (n != null)
                {
                    long v; long.TryParse(n.InnerText.Trim(), out v); return v;
                }
            }
            catch { }
            return 0;
        }

        public DateTime StatTime(string rel)
        {
            try
            {
                HttpWebRequest r = Req(Url(rel), "PROPFIND");
                r.ContentLength = 0;
                r.Headers.Add("Depth", "0");
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
                using (Stream s = resp.GetResponseStream())
                {
                    XmlDocument doc = new XmlDocument();
                    doc.Load(s);
                    XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                    ns.AddNamespace("d", "DAV:");
                    XmlNode n = doc.SelectSingleNode("//d:getlastmodified", ns);
                    if (n != null)
                    {
                        DateTime dt;
                        if (DateTime.TryParse(n.InnerText.Trim(), CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
                            return dt;
                    }
                }
            }
            catch { }
            return DateTime.MinValue;
        }

        public List<RemoteItem> List(string rel)
        {
            List<RemoteItem> list = new List<RemoteItem>();
            try
            {
                HttpWebRequest r = Req(Url(rel), "PROPFIND");
                r.ContentLength = 0;
                r.Headers.Add("Depth", "1");
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
                using (Stream s = resp.GetResponseStream())
                {
                    XmlDocument doc = new XmlDocument();
                    doc.Load(s);
                    XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                    ns.AddNamespace("d", "DAV:");
                    string selfPath = new Uri(Url(rel)).AbsolutePath.TrimEnd('/');
                    foreach (XmlNode n in doc.SelectNodes("//d:response", ns))
                    {
                        try
                        {
                            XmlNode href = n.SelectSingleNode("d:href", ns);
                            if (href == null) continue;
                            string raw = href.InnerText.Trim();
                            Uri hu;
                            string hrefPath = Uri.TryCreate(raw, UriKind.Absolute, out hu) ? hu.AbsolutePath : raw;
                            if (string.Equals(Uri.UnescapeDataString(hrefPath).TrimEnd('/'), Uri.UnescapeDataString(selfPath), StringComparison.OrdinalIgnoreCase))
                                continue; // PROPFIND Depth:1 会返回目录自身，不能当成子项
                            string h = Uri.UnescapeDataString(raw.TrimEnd('/'));
                            int slash = h.LastIndexOf('/');
                            string name = slash >= 0 ? h.Substring(slash + 1) : h;
                            if (name.Length == 0) continue;
                            RemoteItem it = new RemoteItem();
                            it.Name = name;
                            it.IsDir = n.SelectSingleNode(".//d:resourcetype/d:collection", ns) != null;
                            XmlNode sz = n.SelectSingleNode(".//d:getcontentlength", ns);
                            if (sz != null) { long v; long.TryParse(sz.InnerText.Trim(), out v); it.Size = v; }
                            list.Add(it);
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return list;
        }

        public Stream OpenRead(string rel, long offset)
        {
            HttpWebRequest r = Req(Url(rel), "GET");
            if (offset > 0) r.AddRange(offset);
            HttpWebResponse resp = (HttpWebResponse)r.GetResponse();
            return resp.GetResponseStream();
        }

        public Stream OpenWrite(string rel, long offset)
        {
            if (offset > 0) throw new NotSupportedException(Lang.T("WebDAV 不支持断点续传"));
            HttpWebRequest r = Req(Url(rel), "PUT");
            Stream s = r.GetRequestStream();
            return new DavPutStream(s, r);
        }

        public void SetModified(string rel, DateTime utc) { }
        public void Delete(string rel)
        {
            try
            {
                HttpWebRequest r = Req(Url(rel), "DELETE");
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) { }
            }
            catch { }
        }
        public void Dispose() { }

        private class DavPutStream : Stream
        {
            private Stream inner; private HttpWebRequest req;
            public DavPutStream(Stream s, HttpWebRequest r) { inner = s; req = r; }
            public override bool CanRead { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { try { inner.Flush(); } catch { } }
            public override int Read(byte[] b, int o, int c) { throw new NotSupportedException(); }
            public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
            public override void SetLength(long v) { }
            public override void Write(byte[] b, int o, int c) { inner.Write(b, o, c); }
            protected override void Dispose(bool disposing)
            {
                try { inner.Close(); } catch { }
                try { using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) { } } catch { }
                base.Dispose(disposing);
            }
        }
    }

    // =====================================================================
    // SFTP（SSH.NET）
    // =====================================================================
    public class SftpTransport : ITransport
    {
        public string Host; public int Port; public string Root; public string User, Pwd;
        public Action<string> Log;
        public string ExpectedHostKey;          // 已保存的 SHA-256 指纹；空=首次 TOFU
        public Action<string> SaveHostKey;      // 首次信任时回写配置
        private SftpClient client;

        public SftpTransport(string host, int port, string root, string user, string pwd, Action<string> log)
        { Host = host; Port = port; Root = root; User = user; Pwd = pwd; Log = log; }

        public string Name { get { return "SFTP"; } }
        public bool CanResume { get { return true; } }
        public bool CanParallel { get { return true; } }

        private string P(string rel)
        {
            string root = (Root == null ? "" : Root.TrimEnd('/'));
            string r = (rel == null ? "" : rel.Replace('\\', '/').Trim('/'));
            if (r.Length == 0) return root.Length == 0 ? "." : root;
            return root.Length == 0 ? r : root + "/" + r;
        }

        public void Connect()
        {
            if (client != null && client.IsConnected) return;
            client = new SftpClient(Host, Port <= 0 ? 22 : Port, User, Pwd);
            client.OperationTimeout = TimeSpan.FromSeconds(25);
            client.HostKeyReceived += delegate(object sender, HostKeyEventArgs e)
            {
                string fp;
                using (SHA256 sha = SHA256.Create())
                    fp = BitConverter.ToString(sha.ComputeHash(e.HostKey)).Replace("-", "").ToLowerInvariant();
                if (string.IsNullOrEmpty(ExpectedHostKey))
                {
                    // TOFU：第一次信任并保存；之后必须完全一致，防止中间人换主机密钥。
                    ExpectedHostKey = fp;
                    e.CanTrust = true;
                    if (SaveHostKey != null) { try { SaveHostKey(fp); } catch { } }
                    if (Log != null) Log(Lang.T("SFTP 首次连接，已保存主机指纹：") + fp.Substring(0, Math.Min(16, fp.Length)) + "…");
                }
                else
                {
                    e.CanTrust = string.Equals(ExpectedHostKey, fp, StringComparison.OrdinalIgnoreCase);
                    if (!e.CanTrust && Log != null)
                        Log(Lang.T("SFTP 主机指纹不匹配，已拒绝连接（可能是服务器换密钥或中间人攻击）。"));
                }
            };
            client.Connect();
        }

        public void MkDir(string rel)
        {
            string[] parts = rel.Replace('\\', '/').Trim('/').Split('/');
            string cur = (Root == null ? "" : Root.TrimEnd('/'));
            for (int i = 0; i < parts.Length; i++)
            {
                cur = cur.Length == 0 ? parts[i] : cur + "/" + parts[i];
                try { if (!client.Exists(cur)) client.CreateDirectory(cur); }
                catch { }
            }
        }

        public bool Exists(string rel) { try { return client.Exists(P(rel)); } catch { return false; } }

        public long Stat(string rel)
        {
            try
            {
                SftpFileAttributes a = client.GetAttributes(P(rel));
                return a.Size;
            }
            catch { return -1; }
        }

        public DateTime StatTime(string rel)
        {
            try { return client.GetLastWriteTimeUtc(P(rel)); } catch { return DateTime.MinValue; }
        }

        public List<RemoteItem> List(string rel)
        {
            List<RemoteItem> list = new List<RemoteItem>();
            try
            {
                foreach (SftpFile f in client.ListDirectory(P(rel)))
                {
                    if (f.Name == "." || f.Name == "..") continue;
                    RemoteItem it = new RemoteItem();
                    it.Name = f.Name;
                    it.IsDir = f.IsDirectory;
                    it.Size = f.Attributes.Size;
                    it.Modified = f.LastWriteTime;
                    list.Add(it);
                }
            }
            catch { }
            return list;
        }

        public Stream OpenRead(string rel, long offset)
        {
            SftpFileStream s = client.OpenRead(P(rel));
            if (offset > 0) s.Seek(offset, SeekOrigin.Begin);
            return s;
        }

        public Stream OpenWrite(string rel, long offset)
        {
            SftpFileStream s;
            if (offset > 0)
            {
                s = client.Open(P(rel), FileMode.OpenOrCreate, FileAccess.Write);
                s.Seek(offset, SeekOrigin.Begin);
            }
            else
            {
                s = client.Open(P(rel), FileMode.Create, FileAccess.Write);
            }
            return s;
        }

        public void SetModified(string rel, DateTime utc)
        {
            try
            {
                SftpFileAttributes a = client.GetAttributes(P(rel));
                a.LastWriteTimeUtc = utc;
                client.SetAttributes(P(rel), a);
            }
            catch { }
        }

        public void Delete(string rel) { try { client.DeleteFile(P(rel)); } catch { } }

        public void Dispose()
        {
            try { if (client != null) client.Dispose(); } catch { }
            client = null;
        }
    }

    // =====================================================================
    // 链路体检 / 协议测速
    // =====================================================================
    public static class Bench
    {
        public static BenchResult Run(ITransport t, int bigMB, int smallCount, int smallKB, Action<string> log)
        {
            BenchResult r = new BenchResult();
            r.Protocol = t.Name;
            string dir = "_ltspeed";
            try
            {
                t.Connect();
                try { t.MkDir(dir); } catch { }
                byte[] buf = new byte[1 << 20];
                new Random(7).NextBytes(buf);

                // 1) 大文件顺序写
                string bigPath = dir + "/bench_big.bin";
                Stopwatch sw = Stopwatch.StartNew();
                using (Stream w = t.OpenWrite(bigPath, 0))
                {
                    for (int i = 0; i < bigMB; i++) w.Write(buf, 0, buf.Length);
                }
                sw.Stop();
                r.Big = bigMB / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                if (log != null) log(string.Format(Lang.T("    {0} 大文件：{1} MB 用时 {2:0.0}s → {3:0.00} MB/s"),
                    r.Protocol, bigMB, sw.Elapsed.TotalSeconds, r.Big));
                try { t.Delete(bigPath); } catch { }

                // 2) 小文件
                byte[] sb = new byte[smallKB * 1024];
                new Random(9).NextBytes(sb);
                sw = Stopwatch.StartNew();
                for (int i = 0; i < smallCount; i++)
                {
                    using (Stream w = t.OpenWrite(dir + "/s" + i + ".bin", 0)) { w.Write(sb, 0, sb.Length); }
                }
                sw.Stop();
                r.Small = smallCount / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                if (log != null) log(string.Format(Lang.T("    {0} 小文件：{1} 个 × {2}KB 用时 {3:0.0}s → {4:0.0} 个/s"),
                    r.Protocol, smallCount, smallKB, sw.Elapsed.TotalSeconds, r.Small));
                for (int i = 0; i < smallCount; i++) { try { t.Delete(dir + "/s" + i + ".bin"); } catch { } }

                // 3) 元数据往返
                sw = Stopwatch.StartNew();
                for (int i = 0; i < 10; i++) t.Stat(dir);
                sw.Stop();
                r.StatMs = sw.Elapsed.TotalMilliseconds / 10.0;
                if (log != null) log(string.Format(Lang.T("    {0} 元数据往返：{1:0} ms"), r.Protocol, r.StatMs));
                r.Ok = true;
            }
            catch (Exception ex)
            {
                r.Ok = false;
                r.Error = ex.Message;
                if (log != null) log(string.Format(Lang.T("    {0} 测速失败：{1}"), r.Protocol, ex.Message));
            }
            return r;
        }
    }

    // =====================================================================
    // 通用文件复制（支持断点续传 / 分块并行），进度为真实写入字节
    // =====================================================================
    public class CopyOutcome
    {
        public bool Ok;
        public bool Skipped;
        public bool Canceled;
        public long Bytes;
        public string Error = "";
    }

    public static class FileCopier
    {
        public static CopyOutcome CopyFile(ITransport t, string localPath, string remoteRel,
            int streams, Action<long> onProgress, Func<bool> canceled, Action<string> log,
            int conflictMode = 0, Func<string, long, ConflictAction> askConflict = null)
        {
            CopyOutcome o = new CopyOutcome();
            try
            {
                FileInfo src = new FileInfo(localPath);
                long total = src.Length;
                long remote = t.Stat(remoteRel);

                if (remote == total)
                {
                    DateTime rt = DateTime.MinValue;
                    try { rt = t.StatTime(remoteRel); } catch { }
                    bool sameTime = rt != DateTime.MinValue &&
                                    Math.Abs((rt - src.LastWriteTimeUtc).TotalSeconds) <= 2;
                    if (sameTime)
                    {
                        o.Ok = true; o.Skipped = true; o.Bytes = total;
                        if (onProgress != null) onProgress(total);
                        return o;
                    }
                }

                // 同名文件策略：覆盖 / 跳过 / 自动改名 / 每次询问
                if (remote >= 0)
                {
                    int mode = conflictMode;
                    ConflictAction action = mode == 1 ? ConflictAction.Skip
                        : (mode == 2 ? ConflictAction.Rename : ConflictAction.Overwrite);
                    if (mode == 3 && askConflict != null)
                    {
                        try { action = askConflict(remoteRel, remote); }
                        catch { action = ConflictAction.Skip; }
                    }
                    if (action == ConflictAction.Skip)
                    {
                        o.Ok = true; o.Skipped = true; o.Bytes = total;
                        if (log != null) log(Lang.T("  目标已存在，按设置跳过：") + remoteRel);
                        if (onProgress != null) onProgress(total);
                        return o;
                    }
                    if (action == ConflictAction.Rename)
                    {
                        string dir = Path.GetDirectoryName(remoteRel);
                        string baseName = Path.GetFileNameWithoutExtension(remoteRel);
                        string ext = Path.GetExtension(remoteRel);
                        string picked = remoteRel;
                        for (int i = 1; i < 1000; i++)
                        {
                            string cand = (string.IsNullOrEmpty(dir) ? "" : dir.Replace('\\', '/') + "/")
                                + baseName + " (" + i + ")" + ext;
                            if (t.Stat(cand) < 0) { picked = cand; break; }
                        }
                        if (picked != remoteRel)
                        {
                            if (log != null) log(Lang.T("  目标已存在，改名为：") + picked);
                            remoteRel = picked;
                            remote = t.Stat(remoteRel);
                        }
                    }
                }

                long start = (remote > 0 && remote < total && t.CanResume) ? remote : 0;
                if (start > 0 && log != null)
                    log(string.Format(Lang.T("  断点续传：从 {0} / {1} 继续"), MainForm.Human(start), MainForm.Human(total)));

                int n = Math.Max(1, streams);
                if (!t.CanParallel) n = 1;
                if (total < 32L * 1024 * 1024) n = 1;
                if (start > 0) n = 1;

                if (n <= 1)
                {
                    using (FileStream fin = new FileStream(localPath, FileMode.Open, FileAccess.Read,
                               FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                    using (Stream fout = t.OpenWrite(remoteRel, start))
                    {
                        if (start > 0) fin.Seek(start, SeekOrigin.Begin);
                        long done = start;
                        byte[] buf = new byte[1 << 20];
                        DateTime lastFlush = DateTime.Now;
                        while (true)
                        {
                            if (canceled != null && canceled()) { o.Canceled = true; o.Bytes = done; return o; }
                            int got = fin.Read(buf, 0, buf.Length);
                            if (got <= 0) break;
                            fout.Write(buf, 0, got);
                            done += got;
                            FlowControl.Wait(got);
                            if (onProgress != null) onProgress(done);
                            if ((DateTime.Now - lastFlush).TotalSeconds >= 1) { try { fout.Flush(); } catch { } lastFlush = DateTime.Now; }
                        }
                        fout.Flush();
                        o.Bytes = done;
                        if (done != total)
                            throw new Exception(string.Format(Lang.T("源文件读取不完整：{0} / {1} 字节"), done, total));
                    }
                }
                else
                {
                    long chunk = total / n;
                    long[] doneArr = new long[n];
                    Exception err = null;
                    int canceledFlag = 0;
                    List<Thread> ths = new List<Thread>();

                    // 关键：先在主线程把目标文件建出来（0 号块用 Create 打开会截断）。
                    // 否则 0 号块若晚于其它块启动，会把已经写好的分块整段清掉，
                    // 最后文件是坏的，却仍然报成功。
                    Stream firstOut = t.OpenWrite(remoteRel, 0);
                    for (int i = 0; i < n; i++)
                    {
                        int idx = i;
                        long begin = i * chunk;
                        long end = (i == n - 1) ? total : (i + 1) * chunk;
                        Thread th = new Thread(delegate()
                        {
                            Stream fout = null;
                            try
                            {
                                using (FileStream fin = new FileStream(localPath, FileMode.Open, FileAccess.Read,
                                           FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                                {
                                    // 0 号块复用主线程已打开的流，绝不能再 Create 一次
                                    fout = (idx == 0) ? firstOut : t.OpenWrite(remoteRel, begin);
                                    fin.Seek(begin, SeekOrigin.Begin);
                                    byte[] buf = new byte[1 << 20];
                                    long pos = begin;
                                    while (pos < end)
                                    {
                                        if (canceled != null && canceled())
                                        {
                                            Interlocked.Exchange(ref canceledFlag, 1);
                                            return;
                                        }
                                        int want = (int)Math.Min(buf.Length, end - pos);
                                        int got = fin.Read(buf, 0, want);
                                        if (got <= 0) break;
                                        fout.Write(buf, 0, got);
                                        pos += got;
                                        FlowControl.Wait(got);
                                        doneArr[idx] = pos - begin;
                                        long sum = 0;
                                        for (int k = 0; k < doneArr.Length; k++) sum += doneArr[k];
                                        if (onProgress != null) onProgress(sum);
                                    }
                                    fout.Flush();
                                    if (pos != end)
                                        throw new Exception(string.Format(Lang.T("分块写入不完整：{0} / {1} 字节"), pos - begin, end - begin));
                                }
                            }
                            catch (Exception ex) { err = ex; }
                            finally
                            {
                                if (fout != null)
                                {
                                    try { fout.Dispose(); }
                                    catch (Exception ex) { if (err == null) err = ex; }
                                }
                            }
                        });
                        th.IsBackground = true;
                        ths.Add(th);
                        th.Start();
                    }
                    foreach (Thread th in ths) th.Join();
                    try { firstOut.Dispose(); } catch { }

                    long totalDone = 0;
                    for (int k = 0; k < doneArr.Length; k++) totalDone += doneArr[k];

                    if (canceledFlag != 0 || (canceled != null && canceled()))
                    {
                        o.Canceled = true;
                        o.Bytes = totalDone + start;
                        return o;
                    }
                    if (err != null) throw err;
                    if (totalDone + start != total)
                        throw new Exception(string.Format(Lang.T("写入不完整：{0} / {1} 字节"), totalDone + start, total));
                    o.Bytes = totalDone + start;
                }

                try { t.SetModified(remoteRel, src.LastWriteTimeUtc); } catch { }
                o.Ok = true;
                return o;
            }
            catch (Exception ex)
            {
                o.Ok = false;
                o.Error = ex.Message;
                if (log != null) log(Lang.T("  复制出错：") + ex.Message);
                return o;
            }
        }
    }
}