using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace EasyNetRelay
{
    internal sealed class RequestHead
    {
        public string Method;
        public string Target;
        public string Version;
        public readonly List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
        public long ContentLength = -1;
        public bool Chunked;
        public bool ExpectContinue;
    }

    internal sealed class RequestReader
    {
        private readonly NetworkStream ns;
        private readonly byte[] buf;
        private int pos;
        private int len;

        public RequestReader(NetworkStream ns, byte[] initial)
        {
            this.ns = ns;
            int size = 8192;
            if (initial != null && initial.Length > size) size = initial.Length;
            buf = new byte[size];
            if (initial != null && initial.Length > 0)
            {
                Buffer.BlockCopy(initial, 0, buf, 0, initial.Length);
                len = initial.Length;
            }
        }

        private bool Fill()
        {
            if (pos < len) return true;
            pos = 0;
            len = 0;
            int n = ns.Read(buf, 0, buf.Length);
            if (n <= 0) return false;
            len = n;
            return true;
        }

        public int ReadByte()
        {
            if (!Fill()) return -1;
            return buf[pos++];
        }

        public string ReadLine()
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                int b = ReadByte();
                if (b < 0) throw new IOException("unexpected eof");
                if (b == '\n') break;
                if (b != '\r') sb.Append((char)b);
                if (sb.Length > 8192) throw new IOException("line too long");
            }
            return sb.ToString();
        }

        public byte[] ReadExact(long count)
        {
            if (count < 0 || count > 256L * 1024 * 1024) throw new IOException("body too large");
            byte[] result = new byte[count];
            int off = 0;
            while (off < count)
            {
                if (pos >= len && !Fill()) throw new IOException("unexpected eof");
                int avail = len - pos;
                int take = (int)Math.Min(avail, count - off);
                Buffer.BlockCopy(buf, pos, result, off, take);
                pos += take;
                off += take;
            }
            return result;
        }
    }

    internal sealed class RelayServer
    {
        private readonly Func<Config> configProvider;
        private readonly Action<string> log;
        private readonly object clientLock = new object();
        private readonly List<HttpClient> allClients = new List<HttpClient>();
        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool running;
        private HttpClient httpClient;
        private string clientKey;

        static RelayServer()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.DefaultConnectionLimit = 100;
            }
            catch { }
        }

        public RelayServer(Func<Config> configProvider, Action<string> log)
        {
            this.configProvider = configProvider;
            this.log = log;
        }

        public bool IsRunning
        {
            get { return running; }
        }

        public void Start()
        {
            if (running) return;
            Config cfg = configProvider();
            TcpListener l = new TcpListener(IPAddress.Loopback, cfg.listenPort);
            l.Start();
            listener = l;
            running = true;
            acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Name = "relay-accept";
            acceptThread.Start();
            Log("map  http://127.0.0.1:" + cfg.listenPort + "  ->  " + cfg.TargetUrl + "  (upstream=" + cfg.UpstreamLabel + ")");
        }

        public void Stop()
        {
            running = false;
            TcpListener l = listener;
            listener = null;
            if (l != null)
            {
                try { l.Stop(); } catch { }
            }
            Thread t = acceptThread;
            acceptThread = null;
            if (t != null && t != Thread.CurrentThread)
            {
                try { t.Join(1000); } catch { }
            }
        }

        public void DisposeClients()
        {
            lock (clientLock)
            {
                foreach (HttpClient c in allClients)
                {
                    try { c.Dispose(); } catch { }
                }
                allClients.Clear();
                httpClient = null;
                clientKey = null;
            }
        }

        private void Log(string message)
        {
            try { log(message); } catch { }
        }

        private void AcceptLoop()
        {
            TcpListener l = listener;
            while (running && l != null)
            {
                TcpClient client;
                try
                {
                    client = l.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (!running) break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }
                catch (Exception)
                {
                    if (!running) break;
                    continue;
                }
                TcpClient c = client;
                ThreadPool.QueueUserWorkItem(delegate { HandleClient(c); });
            }
        }

        private void HandleClient(TcpClient client)
        {
            bool headersSent = false;
            try
            {
                client.NoDelay = true;
                using (client)
                {
                    NetworkStream ns = client.GetStream();
                    ns.ReadTimeout = 60000;
                    ns.WriteTimeout = 120000;

                    byte[] leftover;
                    RequestHead head = ReadRequestHead(ns, out leftover);
                    if (head == null) return;

                    Config cfg = configProvider();
                    if (head.ExpectContinue)
                    {
                        byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                        ns.Write(cont, 0, cont.Length);
                        ns.Flush();
                    }

                    byte[] body = ReadBody(ns, head, leftover);
                    Forward(ns, head, body, cfg, ref headersSent);
                }
            }
            catch (IOException ex)
            {
                if (headersSent)
                {
                    Log("ABORT " + ex.Message);
                }
                else if (ex.Message != "unexpected eof")
                {
                    Log("ERR " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                Log("ERR " + ex.Message);
            }
        }

        private static RequestHead ReadRequestHead(NetworkStream ns, out byte[] leftover)
        {
            leftover = null;
            byte[] buf = new byte[8192];
            using (MemoryStream ms = new MemoryStream())
            {
                int headerEnd = -1;
                while (headerEnd < 0)
                {
                    int n = ns.Read(buf, 0, buf.Length);
                    if (n <= 0) return null;
                    ms.Write(buf, 0, n);
                    if (ms.Length > 128 * 1024) throw new IOException("request header too large");
                    byte[] data = ms.GetBuffer();
                    headerEnd = FindHeaderEnd(data, (int)ms.Length);
                }

                byte[] all = ms.ToArray();
                int headEnd = headerEnd + 4;
                string headText = Encoding.GetEncoding(28591).GetString(all, 0, headerEnd);
                int rest = all.Length - headEnd;
                leftover = new byte[rest > 0 ? rest : 0];
                if (rest > 0) Buffer.BlockCopy(all, headEnd, leftover, 0, rest);

                RequestHead head = ParseHead(headText);
                if (head == null) throw new IOException("bad request");
                return head;
            }
        }

        private static int FindHeaderEnd(byte[] data, int len)
        {
            for (int i = 0; i + 3 < len; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                {
                    return i;
                }
            }
            return -1;
        }

        private static RequestHead ParseHead(string headText)
        {
            string[] lines = headText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            string[] parts = lines[0].Split(' ');
            if (parts.Length < 3) return null;

            RequestHead head = new RequestHead();
            head.Method = parts[0].Trim().ToUpperInvariant();
            head.Target = parts[1].Trim();
            head.Version = parts[2].Trim();

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                string name = line.Substring(0, idx).Trim();
                string value = line.Substring(idx + 1).Trim();
                head.Headers.Add(new KeyValuePair<string, string>(name, value));

                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    long cl;
                    if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out cl))
                    {
                        head.ContentLength = cl;
                    }
                }
                else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0) head.Chunked = true;
                }
                else if (name.Equals("Expect", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0) head.ExpectContinue = true;
                }
            }
            return head;
        }

        private static byte[] ReadBody(NetworkStream ns, RequestHead head, byte[] leftover)
        {
            RequestReader reader = new RequestReader(ns, leftover);
            if (head.Chunked)
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    while (true)
                    {
                        string line = reader.ReadLine();
                        int semi = line.IndexOf(';');
                        if (semi >= 0) line = line.Substring(0, semi);
                        line = line.Trim();
                        int size;
                        if (!int.TryParse(line, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out size) || size < 0)
                        {
                            throw new IOException("bad chunk size");
                        }
                        if (size == 0)
                        {
                            while (true)
                            {
                                string trailer = reader.ReadLine();
                                if (trailer.Length == 0) break;
                            }
                            break;
                        }
                        byte[] chunk = reader.ReadExact(size);
                        ms.Write(chunk, 0, chunk.Length);
                        reader.ReadLine();
                        if (ms.Length > 256L * 1024 * 1024) throw new IOException("body too large");
                    }
                    return ms.ToArray();
                }
            }
            if (head.ContentLength > 0) return reader.ReadExact(head.ContentLength);
            return new byte[0];
        }

        private HttpClient GetClient(Config cfg)
        {
            string key;
            string proxyHost = null;
            int proxyPort = 0;
            if (cfg.IsDirect)
            {
                key = "direct";
            }
            else if (cfg.IsNode)
            {
                proxyHost = "127.0.0.1";
                proxyPort = cfg.nodeListenPort;
                key = "node|" + cfg.nodeListenPort;
            }
            else
            {
                proxyHost = cfg.proxyHost;
                proxyPort = cfg.proxyPort;
                key = "proxy|" + cfg.proxyHost + "|" + cfg.proxyPort;
            }
            lock (clientLock)
            {
                if (httpClient != null && clientKey == key)
                {
                    return httpClient;
                }

                HttpClientHandler handler = new HttpClientHandler();
                handler.UseCookies = false;
                handler.AllowAutoRedirect = false;
                handler.AutomaticDecompression = DecompressionMethods.None;
                handler.MaxConnectionsPerServer = 64;
                if (cfg.IsDirect)
                {
                    handler.UseProxy = false;
                    handler.Proxy = null;
                }
                else
                {
                    handler.UseProxy = true;
                    handler.Proxy = new WebProxy(proxyHost, proxyPort);
                }

                HttpClient client = new HttpClient(handler, true);
                client.Timeout = Timeout.InfiniteTimeSpan;
                allClients.Add(client);
                httpClient = client;
                clientKey = key;
                return client;
            }
        }

        private static bool IsHopByHop(string name)
        {
            return name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase)
                || name.Equals("TE", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Trailer", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// While the node core is being switched, new requests are accepted by
        /// the relay but the local proxy port is briefly closed. Wait for it
        /// to come back instead of failing with an upstream connection error.
        /// </summary>
        private static void WaitForLocalPort(int port, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                TcpClient probe = null;
                try
                {
                    probe = new TcpClient();
                    IAsyncResult ar = probe.BeginConnect(IPAddress.Loopback, port, null, null);
                    if (ar.AsyncWaitHandle.WaitOne(150, false))
                    {
                        probe.EndConnect(ar);
                        return;
                    }
                }
                catch { }
                finally
                {
                    if (probe != null) { try { probe.Close(); } catch { } }
                }
                if (DateTime.UtcNow >= deadline) return;
                Thread.Sleep(100);
            }
        }

        private struct StreamSegment
        {
            public int Start;
            public int Length;
        }

        /// <summary>
        /// Splits one upstream read into SSE-safe units. A raw read almost never
        /// ends on a line boundary (HTTP chunking lands wherever it lands), so
        /// flushing each read would emit half a "data: {...}" line. Writes are
        /// still flushed immediately when a line or blank line completes, which
        /// keeps token-by-token streaming intact.
        /// </summary>
        private static int ScanStream(byte[] buf, int count, StreamSegment[] segments)
        {
            int segCount = 0;
            int start = 0;
            for (int i = 0; i < count; i++)
            {
                byte b = buf[i];
                if (b == 13)
                {
                    if (i + 1 >= count) break; // "\r\n" split across reads: wait for more
                    if (buf[i + 1] != 10) continue;
                    if (segCount < segments.Length)
                    {
                        segments[segCount].Start = start;
                        segments[segCount].Length = i + 2 - start;
                    }
                    segCount++;
                    start = i + 2;
                    i += 1;
                    continue;
                }
                if (b == 10)
                {
                    if (segCount < segments.Length)
                    {
                        segments[segCount].Start = start;
                        segments[segCount].Length = i + 1 - start;
                    }
                    segCount++;
                    start = i + 1;
                }
            }
            if (start < count)
            {
                // Trailing partial line (or a lone "\r"): safest is to keep it
                // for the downstream parser, it will join the next read.
                if (segCount < segments.Length)
                {
                    segments[segCount].Start = start;
                    segments[segCount].Length = count - start;
                }
                segCount++;
            }
            return segCount;
        }

        private void Forward(NetworkStream ns, RequestHead head, byte[] body, Config cfg, ref bool headersSent)
        {
            DateTime started = DateTime.UtcNow;
            string path = head.Target;
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Uri abs;
                if (Uri.TryCreate(path, UriKind.Absolute, out abs))
                {
                    path = abs.PathAndQuery;
                }
            }
            if (string.IsNullOrEmpty(path) || path[0] != '/')
            {
                path = "/" + path;
            }

            string url = cfg.TargetUrl + path;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                WriteError(ns, 400, "bad request path", ref headersSent);
                return;
            }

            if (cfg.IsNode)
            {
                WaitForLocalPort(cfg.nodeListenPort, 5000);
            }

            string hostHeader = (cfg.targetPort == 443) ? cfg.targetHost : (cfg.targetHost + ":" + cfg.targetPort);
            HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(head.Method), uri);
            ByteArrayContent content = null;
            if (body.Length > 0 || head.Method == "POST" || head.Method == "PUT" || head.Method == "PATCH")
            {
                content = new ByteArrayContent(body);
                req.Content = content;
            }

            foreach (KeyValuePair<string, string> kv in head.Headers)
            {
                string name = kv.Key;
                if (IsHopByHop(name)) continue;
                if (name.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Equals("Expect", StringComparison.OrdinalIgnoreCase)) continue;
                bool added = req.Headers.TryAddWithoutValidation(name, kv.Value);
                if (!added && content != null)
                {
                    content.Headers.TryAddWithoutValidation(name, kv.Value);
                }
            }
            req.Headers.Host = hostHeader;
            // A fresh connection per request avoids reusing a keep-alive socket that
            // the upstream or Clash has already closed (which fails POST requests).
            req.Headers.ConnectionClose = true;
            req.Headers.ExpectContinue = false;

            HttpResponseMessage resp = null;
            try
            {
                HttpClient client = GetClient(cfg);
                resp = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                string message = RootMessage(ex);
                Log("ERR " + head.Method + " " + cfg.targetHost + path + " :: " + message);
                WriteError(ns, 502, "upstream error: " + message, ref headersSent);
                try { req.Dispose(); } catch { }
                return;
            }

            try
            {
                int status = (int)resp.StatusCode;
                string reason = resp.ReasonPhrase;
                if (string.IsNullOrEmpty(reason)) reason = "OK";

                StringBuilder sb = new StringBuilder();
                sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, IEnumerable<string>> h in resp.Headers)
                {
                    AppendRespHeader(sb, seen, h.Key, h.Value);
                }
                foreach (KeyValuePair<string, IEnumerable<string>> h in resp.Content.Headers)
                {
                    AppendRespHeader(sb, seen, h.Key, h.Value);
                }
                sb.Append("Connection: close\r\n\r\n");

                byte[] headBytes = Encoding.GetEncoding(28591).GetBytes(sb.ToString());
                ns.Write(headBytes, 0, headBytes.Length);
                ns.Flush();
                headersSent = true;

                Stream upStream = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                try
                {
                    bool sse = false;
                    string contentType;
                    try { contentType = resp.Content.Headers.ContentType != null ? (resp.Content.Headers.ContentType.MediaType ?? "") : ""; }
                    catch { contentType = ""; }
                    if (contentType.IndexOf("text/event-stream", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        sse = true;
                    }

                    byte[] buf = new byte[16384];
                    StreamSegment[] segments = new StreamSegment[256];
                    int n;
                    while ((n = upStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (!sse)
                        {
                            ns.Write(buf, 0, n);
                            ns.Flush();
                            continue;
                        }

                        // SSE: write whole lines (or the trailing partial line) in
                        // order, flushing right after each unit that ends a line so
                        // downstream parsers never see a half "data:" payload.
                        int segCount = ScanStream(buf, n, segments);
                        for (int s = 0; s < segCount; s++)
                        {
                            ns.Write(buf, segments[s].Start, segments[s].Length);
                            ns.Flush();
                        }
                    }
                }
                finally
                {
                    try { upStream.Dispose(); } catch { }
                }

                long elapsed = (long)(DateTime.UtcNow - started).TotalMilliseconds;
                string logPath = path.Length > 160 ? path.Substring(0, 160) + "…" : path;
                Log(head.Method + " " + cfg.targetHost + logPath + " " + status + " " + elapsed + "ms");
            }
            catch (IOException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log("ERR " + head.Method + " " + cfg.targetHost + path + " :: " + ex.Message);
                if (!headersSent)
                {
                    WriteError(ns, 502, "relay error: " + ex.Message, ref headersSent);
                }
            }
            finally
            {
                try { resp.Dispose(); } catch { }
                try { req.Dispose(); } catch { }
            }
        }

        private static void AppendRespHeader(StringBuilder sb, HashSet<string> seen, string name, IEnumerable<string> values)
        {
            if (IsHopByHop(name)) return;
            if (!seen.Add(name)) return;
            foreach (string v in values)
            {
                if (v == null) continue;
                sb.Append(name).Append(": ").Append(v).Append("\r\n");
            }
        }

        private void WriteError(NetworkStream ns, int status, string message, ref bool headersSent)
        {
            try
            {
                string reason = (status == 502) ? "Bad Gateway" : "Bad Request";
                string safe = (message ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
                string body = "{\"error\":{\"message\":\"" + safe + "\",\"type\":\"relay_error\"}}";
                byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                string head = "HTTP/1.1 " + status + " " + reason + "\r\n"
                    + "Content-Type: application/json; charset=utf-8\r\n"
                    + "Content-Length: " + bodyBytes.Length + "\r\n"
                    + "Connection: close\r\n\r\n";
                byte[] headBytes = Encoding.ASCII.GetBytes(head);
                ns.Write(headBytes, 0, headBytes.Length);
                ns.Write(bodyBytes, 0, bodyBytes.Length);
                ns.Flush();
                headersSent = true;
            }
            catch { }
        }

        private static string RootMessage(Exception ex)
        {
            Exception cur = ex;
            while (cur is AggregateException && cur.InnerException != null)
            {
                cur = cur.InnerException;
            }
            if (cur is HttpRequestException && cur.InnerException != null)
            {
                cur = cur.InnerException;
            }
            return cur.Message;
        }
    }
}
