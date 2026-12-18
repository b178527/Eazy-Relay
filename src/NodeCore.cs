using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace EasyNetRelay
{
    internal sealed class NodeInfo
    {
        public string Name;
        public string Type;
        public string Server;
        public string RawBlock;
    }

    internal sealed class NodeStabilityResult
    {
        public string Name;
        public int Attempts;
        public int Successes;
        public int Failures;
        public int LossPercent;
        public int AvgDelay;
        public int MinDelay;
        public int MaxDelay;
        public int Jitter;
    }

    /// <summary>
    /// Owns a private mihomo core that uses one selected subscription node.
    /// The core binary ships next to the app; it never touches Clash Verge.
    /// </summary>
    internal sealed class NodeCore
    {
        public const string SubscriptionUserAgent = "clash-verge/v2.2.0";
        public const string DelayTestUrl = "http://cp.cloudflare.com/generate_204";
        public const int StabilityAttempts = 4;
        public const int StabilityProbeTimeoutMs = 3000;
        private const int StabilityWorkers = 12;

        private readonly string nodeCoreDir;
        private readonly string configPath;
        private readonly string pidPath;
        private Process proc;
        private string runningNode = "";
        private int configuredPort;

        static NodeCore()
        {
            try
            {
                // The subscription endpoint rejects TLS 1.3 negotiation from
                // .NET Framework's HttpWebRequest; TLS 1.2 works.
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                ServicePointManager.Expect100Continue = false;
            }
            catch { }
        }

        public NodeCore(string stateDirOverride)
        {
            nodeCoreDir = string.IsNullOrEmpty(stateDirOverride)
                ? Path.Combine(DataDir, "node-core")
                : stateDirOverride;
            configPath = Path.Combine(nodeCoreDir, "node-core.yaml");
            pidPath = Path.Combine(nodeCoreDir, "mihomo.pid");
        }

        public static string DataDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "EazyRelay");
            }
        }

        /// <summary>State directory used by the original easynet relay build.</summary>
        public static string LegacyDataDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "easynet-relay");
            }
        }

        /// <summary>State directory used by the short-lived "easy relay" rename.</summary>
        public static string EasyRelayDataDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "easy-relay");
            }
        }

        public static string CacheProfilePath
        {
            get { return Path.Combine(DataDir, "subscription.yaml"); }
        }

        public static string BundledKernelPath
        {
            get
            {
                string appDir = AppDomain.CurrentDomain.BaseDirectory;
                string p1 = Path.Combine(appDir, "mihomo.exe");
                if (File.Exists(p1)) return p1;
                string p2 = Path.Combine(appDir, "verge-mihomo.exe");
                if (File.Exists(p2)) return p2;
                return null;
            }
        }

        public bool IsRunning
        {
            get
            {
                if (proc == null) return false;
                try { return !proc.HasExited; } catch { return false; }
            }
        }

        public string RunningNode
        {
            get { return runningNode; }
        }

        public string StateDirectory
        {
            get { return nodeCoreDir; }
        }

        /* ------------------------------------------------------------------ */
        /*  kernel / profile discovery                                         */
        /* ------------------------------------------------------------------ */

        public static string ResolveMihomoPath(Config cfg, out string error)
        {
            error = null;
            string bundled = BundledKernelPath;
            if (bundled != null) return bundled;

            if (cfg != null && !string.IsNullOrEmpty(cfg.mihomoPath))
            {
                string p = Environment.ExpandEnvironmentVariables(cfg.mihomoPath.Trim().Trim('"'));
                if (File.Exists(p)) return p;
            }

            error = "未找到 mihomo 内核，请确认 mihomo.exe 与程序放在同一目录";
            return null;
        }

        public static bool IsUnderClash(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.ToLowerInvariant();
            return p.Contains("clash-verge") || p.Contains("clash verge");
        }

        public static string ResolveClashCurrentProfilePath()
        {
            string[] roots = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "io.github.clash-verge-rev.clash-verge-rev"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "io.github.clash-verge-rev.clash-verge-rev"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "clash-verge")
            };

            foreach (string root in roots)
            {
                string index = Path.Combine(root, "profiles.yaml");
                if (!File.Exists(index)) continue;
                try
                {
                    string text = File.ReadAllText(index, Encoding.UTF8);
                    Match m = Regex.Match(text, @"(?m)^current:\s*(\S+)");
                    if (m.Success)
                    {
                        string profile = Path.Combine(root, "profiles", m.Groups[1].Value + ".yaml");
                        if (File.Exists(profile)) return profile;
                    }
                }
                catch { }
            }
            return null;
        }

        public static bool TryReadClashSubscriptionUrl(out string url)
        {
            url = null;
            string[] roots = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "io.github.clash-verge-rev.clash-verge-rev"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "io.github.clash-verge-rev.clash-verge-rev"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "clash-verge")
            };

            foreach (string root in roots)
            {
                string index = Path.Combine(root, "profiles.yaml");
                if (!File.Exists(index)) continue;
                try
                {
                    string text = File.ReadAllText(index, Encoding.UTF8);
                    Match cur = Regex.Match(text, @"(?m)^current:\s*(\S+)");
                    if (!cur.Success) continue;
                    string uid = cur.Groups[1].Value.Trim();
                    Match block = Regex.Match(text, @"(?ms)^-\s+uid:\s*" + Regex.Escape(uid) + @"\s*$(.*?)(?=^-\s+uid:|\z)");
                    if (!block.Success) continue;
                    Match um = Regex.Match(block.Value, @"(?m)^\s+url:\s*(\S+)\s*$");
                    if (!um.Success) continue;
                    string u = um.Groups[1].Value.Trim().Trim('"', '\'');
                    if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        url = u;
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        /* ------------------------------------------------------------------ */
        /*  subscription import / parsing                                      */
        /* ------------------------------------------------------------------ */

        public static List<NodeInfo> DownloadSubscription(string url, out string error)
        {
            error = null;
            string trimmed = (url ?? "").Trim();
            Uri uri;
            if (trimmed.Length == 0 || !Uri.TryCreate(trimmed, UriKind.Absolute, out uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                error = "订阅链接需以 http:// 或 https:// 开头";
                return null;
            }

            string fetchError;
            byte[] bytes = Fetch(trimmed, null, out fetchError);
            if (bytes == null && IsPortOpen(7897))
            {
                bytes = Fetch(trimmed, new WebProxy("127.0.0.1", 7897), out fetchError);
            }
            if (bytes == null)
            {
                error = "下载订阅失败：" + fetchError;
                return null;
            }

            string text = DecodeText(bytes);
            string yaml;
            string normalizeError;
            if (!NormalizeSubscriptionYaml(text, out yaml, out normalizeError))
            {
                error = normalizeError;
                return null;
            }

            List<NodeInfo> nodes;
            string parseError;
            nodes = ParseNodes(yaml, out parseError);
            if (nodes == null)
            {
                error = parseError;
                return null;
            }

            try
            {
                Directory.CreateDirectory(DataDir);
                WriteAtomic(CacheProfilePath, yaml);
            }
            catch (Exception ex)
            {
                error = "保存订阅失败：" + ex.Message;
                return null;
            }
            return nodes;
        }

        public static List<NodeInfo> ImportLocalFile(string sourcePath, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
                {
                    error = "找不到文件：" + sourcePath;
                    return null;
                }
                string text = DecodeText(File.ReadAllBytes(sourcePath));
                string yaml;
                string normalizeError;
                if (!NormalizeSubscriptionYaml(text, out yaml, out normalizeError))
                {
                    error = normalizeError;
                    return null;
                }
                List<NodeInfo> nodes;
                string parseError;
                nodes = ParseNodes(yaml, out parseError);
                if (nodes == null)
                {
                    error = parseError;
                    return null;
                }
                Directory.CreateDirectory(DataDir);
                WriteAtomic(CacheProfilePath, yaml);
                return nodes;
            }
            catch (Exception ex)
            {
                error = "导入失败：" + ex.Message;
                return null;
            }
        }

        public static List<NodeInfo> LoadNodesFromFile(string profilePath, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(profilePath) || !File.Exists(profilePath))
                {
                    error = "找不到订阅配置文件：" + profilePath;
                    return null;
                }
                string text = DecodeText(File.ReadAllBytes(profilePath));
                return ParseNodes(text, out error);
            }
            catch (Exception ex)
            {
                error = "读取订阅失败：" + ex.Message;
                return null;
            }
        }

        public static bool CopyProfileToCache(string sourcePath, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
                {
                    error = "找不到订阅配置文件";
                    return false;
                }
                Directory.CreateDirectory(DataDir);
                if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(CacheProfilePath), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(sourcePath, CacheProfilePath, true);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "保存订阅失败：" + ex.Message;
                return false;
            }
        }

        public static string EnsureProfile(Config cfg, out string error)
        {
            error = null;
            bool hasUrl = !string.IsNullOrEmpty(cfg.subscriptionUrl);
            bool cacheExists = File.Exists(CacheProfilePath);

            if (hasUrl && cacheExists) return CacheProfilePath;
            if (!string.IsNullOrEmpty(cfg.profilePath) && File.Exists(cfg.profilePath)) return cfg.profilePath;

            if (hasUrl)
            {
                List<NodeInfo> nodes = DownloadSubscription(cfg.subscriptionUrl, out error);
                if (nodes == null) return null;
                return CacheProfilePath;
            }

            error = "未找到订阅配置，请先在节点设置里导入订阅链接";
            return null;
        }

        private static byte[] Fetch(string url, IWebProxy proxy, out string error)
        {
            error = null;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = SubscriptionUserAgent;
                req.Accept = "*/*";
                req.Timeout = 25000;
                req.ReadWriteTimeout = 25000;
                req.AllowAutoRedirect = true;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                req.Proxy = proxy;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch (Exception ex)
            {
                error = RootMessage(ex);
                return null;
            }
        }

        private static string DecodeText(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            int offset = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) offset = 3;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }

        private static bool NormalizeSubscriptionYaml(string text, out string yaml, out string error)
        {
            yaml = null;
            error = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0)
            {
                error = "订阅内容为空";
                return false;
            }

            if (Regex.IsMatch(t, @"(?m)^proxies:\s*$") || Regex.IsMatch(t, @"(?m)^proxies:\s*\S"))
            {
                yaml = t;
                return true;
            }

            // Some providers return base64-encoded YAML when the client sends a generic UA.
            string compact = Regex.Replace(t, @"\s+", "");
            if (compact.Length > 16 && Regex.IsMatch(compact, @"^[A-Za-z0-9+/=_-]+$"))
            {
                try
                {
                    byte[] raw = Convert.FromBase64String(compact);
                    string decoded = DecodeText(raw).Trim();
                    if (Regex.IsMatch(decoded, @"(?m)^proxies:\s*$") || Regex.IsMatch(decoded, @"(?m)^proxies:\s*\S"))
                    {
                        yaml = decoded;
                        return true;
                    }
                    if (decoded.Contains("://"))
                    {
                        error = "该订阅返回的是通用 base64 节点链接，暂只支持 YAML 订阅";
                        return false;
                    }
                }
                catch { }
            }

            error = "订阅内容不是 YAML 订阅（找不到 proxies 段）";
            return false;
        }

        private static void WriteAtomic(string path, string content)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                File.Copy(tmp, path, true);
                File.Delete(tmp);
            }
            else
            {
                File.Move(tmp, path);
            }
        }

        private static List<string> ExtractProxyBlocks(string yaml, out string error)
        {
            error = null;
            List<string> blocks = new List<string>();
            string[] lines = (yaml ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            int start = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (Regex.IsMatch(lines[i], @"^proxies:\s*\[\s*\]\s*$"))
                {
                    error = "订阅里没有节点（proxies 为空）";
                    return blocks;
                }
                if (Regex.IsMatch(lines[i], @"^proxies:\s*$"))
                {
                    start = i + 1;
                    break;
                }
                if (Regex.IsMatch(lines[i], @"^proxies:\s*\S"))
                {
                    error = "暂不支持行内 proxies 写法";
                    return blocks;
                }
            }
            if (start < 0)
            {
                error = "订阅内容里找不到 proxies 段";
                return blocks;
            }

            List<string> body = new List<string>();
            for (int i = start; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length > 0 && line[0] != ' ' && line[0] != '\t' && line[0] != '#' && Regex.IsMatch(line, @"^[A-Za-z0-9_\-]+:"))
                {
                    break;
                }
                body.Add(line);
            }

            int itemIndent = -1;
            List<string> current = null;
            foreach (string line in body)
            {
                string trimmed = line.TrimStart();
                if (trimmed.Length == 0) continue;
                if (trimmed.StartsWith("#")) continue;
                int indent = line.Length - trimmed.Length;
                Match m = Regex.Match(line, @"^(\s*)-\s+(.*)$");
                bool isDash = m.Success;
                if (itemIndent < 0 && isDash) itemIndent = indent;
                if (isDash && indent == itemIndent)
                {
                    if (current != null) blocks.Add(string.Join("\n", current.ToArray()));
                    current = new List<string>();
                    current.Add(line);
                }
                else if (current != null)
                {
                    current.Add(line);
                }
            }
            if (current != null) blocks.Add(string.Join("\n", current.ToArray()));

            if (blocks.Count == 0) error = "订阅里没有解析到节点";
            return blocks;
        }

        private static string MatchFlowValue(string text, string key)
        {
            Match m = Regex.Match(text, @"(?:^|[{,\s])" + Regex.Escape(key) + @":\s*'((?:[^']|'')*)'");
            if (m.Success) return m.Groups[1].Value.Replace("''", "'");
            m = Regex.Match(text, @"(?:^|[{,\s])" + Regex.Escape(key) + @":\s*""((?:[^""\\]|\\.)*)""");
            if (m.Success)
            {
                try { return Regex.Unescape(m.Groups[1].Value); }
                catch { return m.Groups[1].Value; }
            }
            m = Regex.Match(text, @"(?:^|[{,\s])" + Regex.Escape(key) + @":\s*([^,}\r\n]+)");
            if (m.Success) return m.Groups[1].Value.Trim();
            return null;
        }

        private static string UnquoteYaml(string value)
        {
            if (value == null) return null;
            string v = value.Trim();
            if (v.Length >= 2 && v[0] == '\'' && v[v.Length - 1] == '\'')
            {
                return v.Substring(1, v.Length - 2).Replace("''", "'");
            }
            if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"')
            {
                try { return Regex.Unescape(v.Substring(1, v.Length - 2)); }
                catch { return v.Substring(1, v.Length - 2); }
            }
            return v;
        }

        private static NodeInfo ParseProxyBlock(string block)
        {
            if (string.IsNullOrEmpty(block)) return null;
            string[] lines = block.Split('\n');
            string first = lines[0];
            Match dm = Regex.Match(first, @"^\s*-\s+(.*)$");
            if (!dm.Success) return null;
            string content = dm.Groups[1].Value.Trim();

            string name = null;
            string type = null;
            string server = null;

            if (content.StartsWith("{"))
            {
                name = MatchFlowValue(block, "name");
                type = MatchFlowValue(block, "type");
                server = MatchFlowValue(block, "server");
            }
            else
            {
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (line.StartsWith("- ")) line = line.Substring(2).Trim();
                    Match m = Regex.Match(line, @"^([A-Za-z0-9_-]+):\s*(.*)$");
                    if (!m.Success) continue;
                    string key = m.Groups[1].Value;
                    string val = UnquoteYaml(m.Groups[2].Value);
                    if (key == "name" && name == null) name = val;
                    else if (key == "type" && type == null) type = val;
                    else if (key == "server" && server == null) server = val;
                }
            }

            if (string.IsNullOrEmpty(name)) return null;
            NodeInfo n = new NodeInfo();
            n.Name = name;
            n.Type = string.IsNullOrEmpty(type) ? "?" : type;
            n.Server = server ?? "";
            n.RawBlock = block;
            return n;
        }

        private static bool IsPlaceholder(NodeInfo n)
        {
            if (n == null) return true;
            string server = (n.Server ?? "").Trim().ToLowerInvariant();
            if (server == "127.0.0.1" || server == "localhost" || server == "::1") return true;
            string name = n.Name ?? "";
            if (name.Contains("剩余流量") || name.Contains("套餐到期") || name.Contains("距离下次") || name.Contains("流量重置")) return true;
            return false;
        }

        public static List<NodeInfo> ParseNodes(string yaml, out string error)
        {
            error = null;
            List<string> blocks = ExtractProxyBlocks(yaml, out error);
            if (error != null) return null;

            List<NodeInfo> list = new List<NodeInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string block in blocks)
            {
                NodeInfo n = ParseProxyBlock(block);
                if (n == null || IsPlaceholder(n)) continue;
                if (!seen.Add(n.Name)) continue;
                list.Add(n);
            }
            if (list.Count == 0)
            {
                error = "订阅里没有可用节点";
                return null;
            }
            return list;
        }

        /* ------------------------------------------------------------------ */
        /*  config generation                                                  */
        /* ------------------------------------------------------------------ */

        private static string RenameNodeBlock(string rawBlock, string newName)
        {
            string[] lines = rawBlock.Split('\n');
            if (Regex.IsMatch(lines[0], @"^\s*-\s*\{"))
            {
                lines[0] = Regex.Replace(
                    lines[0],
                    @"^(\s*-\s*\{\s*)name:\s*(?:'(?:[^']|'')*'|""(?:[^""\\]|\\.)*""|[^,}]*?)\s*,",
                    "$1name: " + newName + ",");
            }
            else
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    if (Regex.IsMatch(lines[i], @"^\s*-\s+name:\s*"))
                    {
                        lines[i] = Regex.Replace(lines[i], @"^(\s*-\s+name:\s*).*$", "$1" + newName);
                        break;
                    }
                }
            }
            return string.Join("\n", lines);
        }

        private static string BuildHeader(int mixedPort, int controllerPort)
        {
            return "mixed-port: " + mixedPort + "\n"
                + "allow-lan: false\n"
                + "bind-address: 127.0.0.1\n"
                + "mode: rule\n"
                + "log-level: warning\n"
                + "external-controller: 127.0.0.1:" + controllerPort + "\n"
                + "secret: ''\n"
                + "ipv6: false\n"
                + "unified-delay: true\n"
                + "tcp-concurrent: true\n";
        }

        private static string BuildSingleNodeConfig(NodeInfo node, int mixedPort, int controllerPort, string targetHost)
        {
            string renamed = RenameNodeBlock(node.RawBlock, "RELAY_NODE");
            return BuildHeader(mixedPort, controllerPort)
                + "proxies:\n" + renamed + "\n"
                + "rules:\n"
                + "  - DOMAIN-SUFFIX," + targetHost + ",RELAY_NODE\n"
                + "  - MATCH,DIRECT\n";
        }

        private static string BuildAllNodesConfig(List<NodeInfo> nodes, int mixedPort, int controllerPort)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(BuildHeader(mixedPort, controllerPort));
            sb.Append("proxies:\n");
            foreach (NodeInfo n in nodes)
            {
                sb.Append(n.RawBlock).Append("\n");
            }
            sb.Append("rules:\n  - MATCH,DIRECT\n");
            return sb.ToString();
        }

        /* ------------------------------------------------------------------ */
        /*  running node core                                                  */
        /* ------------------------------------------------------------------ */

        public void Stop()
        {
            Process p = proc;
            proc = null;
            runningNode = "";
            if (p != null)
            {
                try
                {
                    if (!p.HasExited) p.Kill();
                    try { p.WaitForExit(1500); } catch { }
                }
                catch { }
                try { p.Dispose(); } catch { }
            }

            try
            {
                if (File.Exists(pidPath))
                {
                    string txt = File.ReadAllText(pidPath).Trim();
                    int pid;
                    if (int.TryParse(txt, out pid))
                    {
                        try
                        {
                            Process stale = Process.GetProcessById(pid);
                            string n = (stale.ProcessName ?? "").ToLowerInvariant();
                            if (n.Contains("mihomo") && !stale.HasExited)
                            {
                                stale.Kill();
                            }
                        }
                        catch { }
                    }
                    try { File.Delete(pidPath); } catch { }
                }
            }
            catch { }

            // The generated YAML contains subscription credentials; keep only while running.
            try { if (File.Exists(configPath)) File.Delete(configPath); } catch { }

            for (int i = 0; i < 10; i++)
            {
                if (!IsPortOpen(configuredPort)) break;
                Thread.Sleep(100);
            }
        }

        private static bool IsPortOpen(int port)
        {
            if (port <= 0) return false;
            TcpClient client = null;
            try
            {
                client = new TcpClient();
                IAsyncResult ar = client.BeginConnect(IPAddress.Loopback, port, null, null);
                bool ok = ar.AsyncWaitHandle.WaitOne(250, false);
                if (ok) client.EndConnect(ar);
                return ok;
            }
            catch { return false; }
            finally { if (client != null) { try { client.Close(); } catch { } } }
        }

        public bool Start(Config cfg, out string error)
        {
            error = null;
            Stop();

            string profilePath = EnsureProfile(cfg, out error);
            if (profilePath == null) return false;

            List<NodeInfo> nodes = LoadNodesFromFile(profilePath, out error);
            if (nodes == null) return false;

            NodeInfo node = null;
            foreach (NodeInfo n in nodes)
            {
                if (n.Name == cfg.nodeName) { node = n; break; }
            }
            if (node == null)
            {
                if (string.IsNullOrEmpty(cfg.nodeName))
                {
                    node = nodes[0];
                }
                else
                {
                    error = "订阅里找不到节点：" + cfg.nodeName;
                    return false;
                }
            }

            string mihomoPath = ResolveMihomoPath(cfg, out error);
            if (mihomoPath == null) return false;

            if (cfg.nodeListenPort == cfg.listenPort)
            {
                error = "节点本地端口不能和 relay 监听端口相同";
                return false;
            }
            if (cfg.nodeControllerPort == cfg.nodeListenPort)
            {
                error = "节点本地端口不能和内核控制端口相同";
                return false;
            }
            if (IsPortOpen(cfg.nodeListenPort))
            {
                error = "节点本地端口 " + cfg.nodeListenPort + " 已被占用，请换一个端口";
                return false;
            }
            if (IsPortOpen(cfg.nodeControllerPort))
            {
                error = "内核控制端口 " + cfg.nodeControllerPort + " 已被占用，请换一个端口";
                return false;
            }

            configuredPort = cfg.nodeListenPort;
            try
            {
                Directory.CreateDirectory(nodeCoreDir);
                string yaml = BuildSingleNodeConfig(node, cfg.nodeListenPort, cfg.nodeControllerPort, cfg.targetHost);
                File.WriteAllText(configPath, yaml, new UTF8Encoding(false));

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = mihomoPath;
                psi.Arguments = "-f \"" + configPath + "\" -d \"" + nodeCoreDir + "\"";
                psi.WorkingDirectory = nodeCoreDir;
                psi.UseShellExecute = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                proc = Process.Start(psi);
                if (proc == null)
                {
                    error = "无法启动 mihomo 内核";
                    return false;
                }
                File.WriteAllText(pidPath, proc.Id.ToString(), Encoding.ASCII);

                bool up = false;
                for (int i = 0; i < 30; i++)
                {
                    Thread.Sleep(200);
                    if (IsPortOpen(cfg.nodeListenPort)) { up = true; break; }
                    try { if (proc.HasExited) break; } catch { }
                }
                if (!up)
                {
                    error = "独立节点内核启动失败（端口 " + cfg.nodeListenPort + " 未监听）";
                    Stop();
                    return false;
                }

                runningNode = node.Name;
                Program.Log("node-core started | node=" + node.Name + " | type=" + node.Type
                    + " | kernel=" + mihomoPath
                    + " | port=127.0.0.1:" + cfg.nodeListenPort
                    + " | controller=127.0.0.1:" + cfg.nodeControllerPort);
                return true;
            }
            catch (Exception ex)
            {
                error = "启动独立节点内核失败：" + ex.Message;
                Stop();
                return false;
            }
        }

        /* ------------------------------------------------------------------ */
        /*  connection / latency tests                                         */
        /* ------------------------------------------------------------------ */

        public static int FindFreePort()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                l.Start();
                return ((IPEndPoint)l.LocalEndpoint).Port;
            }
            finally
            {
                try { l.Stop(); } catch { }
            }
        }

        public static string Test(Config cfg, out bool ok)
        {
            ok = false;
            string error;
            string profilePath = EnsureProfile(cfg, out error);
            if (profilePath == null) return error;
            string mihomoPath = ResolveMihomoPath(cfg, out error);
            if (mihomoPath == null) return error;

            int proxyPort = FindFreePort();
            int controllerPort = FindFreePort();
            while (controllerPort == proxyPort) controllerPort = FindFreePort();

            Config temp = cfg.Clone();
            temp.profilePath = profilePath;
            temp.nodeListenPort = proxyPort;
            temp.nodeControllerPort = controllerPort;

            string tempDir = Path.Combine(Path.GetTempPath(), "eazy-relay-node-test-" + Guid.NewGuid().ToString("N"));
            NodeCore core = new NodeCore(tempDir);
            try
            {
                if (!core.Start(temp, out error)) return "节点测试失败：" + error;
                string connectErr = TestConnect(proxyPort, cfg.targetHost, cfg.targetPort);
                if (connectErr == null)
                {
                    ok = true;
                    return "连接正常：节点 " + (string.IsNullOrEmpty(cfg.nodeName) ? core.RunningNode : cfg.nodeName) + " → " + cfg.targetHost;
                }
                return "节点已启动，但连接目标站点失败：" + connectErr;
            }
            finally
            {
                try { core.Stop(); } catch { }
                TryDeleteDirectory(tempDir);
            }
        }

        /// <summary>
        /// Test latency of every node in the profile. Starts a temporary mihomo
        /// with all nodes, queries its controller, then shuts it down.
        /// </summary>
        public static void TestAllNodes(string profilePath, int timeoutMs, Action<string, int> onResult, out string error)
        {
            error = null;
            RunAllNodesCore(profilePath, delegate(List<NodeInfo> nodes, int controllerPort)
            {
                int total = nodes.Count;
                int next = -1;
                int workers = Math.Min(8, Math.Max(1, total));
                Thread[] threads = new Thread[workers];
                for (int w = 0; w < workers; w++)
                {
                    threads[w] = new Thread(delegate()
                    {
                        while (true)
                        {
                            int idx = Interlocked.Increment(ref next);
                            if (idx >= total) break;
                            NodeInfo n = nodes[idx];
                            int delay = QueryDelay(controllerPort, n.Name, timeoutMs);
                            if (onResult != null)
                            {
                                try { onResult(n.Name, delay); } catch { }
                            }
                        }
                    });
                    threads[w].IsBackground = true;
                    threads[w].Start();
                }
                foreach (Thread t in threads) t.Join();
            }, out error);
        }

        /// <summary>
        /// Probe every node several times and measure its probe loss rate
        /// (timeouts / attempts) plus average delay. Uses the same temporary
        /// all-nodes mihomo core as TestAllNodes.
        /// </summary>
        public static void TestStabilityAllNodes(string profilePath, int attempts, int timeoutMs, Action<string, NodeStabilityResult> onResult, out string error)
        {
            error = null;
            if (attempts < 1) attempts = 1;
            int attemptCount = attempts;
            RunAllNodesCore(profilePath, delegate(List<NodeInfo> nodes, int controllerPort)
            {
                int total = nodes.Count;
                int next = -1;
                int workers = Math.Min(StabilityWorkers, Math.Max(1, total));
                Thread[] threads = new Thread[workers];
                for (int w = 0; w < workers; w++)
                {
                    threads[w] = new Thread(delegate()
                    {
                        while (true)
                        {
                            int idx = Interlocked.Increment(ref next);
                            if (idx >= total) break;
                            NodeInfo n = nodes[idx];
                            NodeStabilityResult r = ProbeStability(controllerPort, n.Name, attemptCount, timeoutMs);
                            if (onResult != null)
                            {
                                try { onResult(n.Name, r); } catch { }
                            }
                        }
                    });
                    threads[w].IsBackground = true;
                    threads[w].Start();
                }
                foreach (Thread t in threads) t.Join();
            }, out error);
        }

        private static NodeStabilityResult ProbeStability(int controllerPort, string nodeName, int attempts, int timeoutMs)
        {
            NodeStabilityResult r = new NodeStabilityResult();
            r.Name = nodeName;
            r.Attempts = attempts;
            int ok = 0;
            int sum = 0;
            int min = int.MaxValue;
            int max = 0;
            for (int i = 0; i < attempts; i++)
            {
                int delay = QueryDelay(controllerPort, nodeName, timeoutMs);
                if (delay > 0)
                {
                    ok++;
                    sum += delay;
                    if (delay < min) min = delay;
                    if (delay > max) max = delay;
                }
            }
            r.Successes = ok;
            r.Failures = attempts - ok;
            r.LossPercent = attempts > 0 ? (int)Math.Round((attempts - ok) * 100.0 / attempts) : 100;
            if (ok > 0)
            {
                r.AvgDelay = (int)Math.Round((double)sum / ok);
                r.MinDelay = min;
                r.MaxDelay = max;
                r.Jitter = max - min;
            }
            else
            {
                r.AvgDelay = -1;
                r.MinDelay = -1;
                r.MaxDelay = -1;
                r.Jitter = -1;
            }
            return r;
        }

        private static void RunAllNodesCore(string profilePath, Action<List<NodeInfo>, int> work, out string error)
        {
            error = null;
            List<NodeInfo> nodes = LoadNodesFromFile(profilePath, out error);
            if (nodes == null) return;

            string mihomoPath = ResolveMihomoPath(null, out error);
            if (mihomoPath == null) return;

            int mixedPort = FindFreePort();
            int controllerPort = FindFreePort();
            while (controllerPort == mixedPort) controllerPort = FindFreePort();

            string tempDir = Path.Combine(Path.GetTempPath(), "eazy-relay-latency-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string cfgPath = Path.Combine(tempDir, "config.yaml");
            Process p = null;
            StringBuilder errBuf = new StringBuilder();
            object errLock = new object();
            try
            {
                File.WriteAllText(cfgPath, BuildAllNodesConfig(nodes, mixedPort, controllerPort), new UTF8Encoding(false));

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = mihomoPath;
                psi.Arguments = "-f \"" + cfgPath + "\" -d \"" + tempDir + "\"";
                psi.WorkingDirectory = tempDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                p = new Process();
                p.StartInfo = psi;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (errLock) { if (errBuf.Length < 4000) errBuf.AppendLine(e.Data); }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (errLock) { if (errBuf.Length < 4000) errBuf.AppendLine(e.Data); }
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                bool ready = false;
                for (int i = 0; i < 60; i++)
                {
                    Thread.Sleep(150);
                    if (p.HasExited) break;
                    if (ControllerReady(controllerPort)) { ready = true; break; }
                }
                if (!ready)
                {
                    string detail;
                    lock (errLock) detail = errBuf.ToString().Trim();
                    error = "测速内核启动失败" + (detail.Length > 0 ? "：" + detail : "");
                    return;
                }

                if (work != null) work(nodes, controllerPort);
            }
            catch (Exception ex)
            {
                error = "测速失败：" + RootMessage(ex);
            }
            finally
            {
                if (p != null)
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    try { p.WaitForExit(1500); } catch { }
                    try { p.Dispose(); } catch { }
                }
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            for (int i = 0; i < 15; i++)
            {
                try
                {
                    if (!Directory.Exists(path)) return;
                    Directory.Delete(path, true);
                    return;
                }
                catch { Thread.Sleep(150); }
            }
        }

        private static bool ControllerReady(int controllerPort)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + controllerPort + "/version");
                req.Proxy = null;
                req.Timeout = 400;
                req.ReadWriteTimeout = 400;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    return (int)resp.StatusCode == 200;
                }
            }
            catch { return false; }
        }

        private static int QueryDelay(int controllerPort, string nodeName, int timeoutMs)
        {
            try
            {
                string url = "http://127.0.0.1:" + controllerPort + "/proxies/" + Uri.EscapeDataString(nodeName)
                    + "/delay?timeout=" + timeoutMs + "&url=" + Uri.EscapeDataString(DelayTestUrl);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Proxy = null;
                req.Timeout = timeoutMs + 3000;
                req.ReadWriteTimeout = timeoutMs + 3000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    Match m = Regex.Match(body, "\"delay\"\\s*:\\s*(\\d+)");
                    if (m.Success)
                    {
                        int d;
                        if (int.TryParse(m.Groups[1].Value, out d) && d > 0) return d;
                    }
                }
            }
            catch { }
            return -1;
        }

        private static string TestConnect(int proxyPort, string targetHost, int targetPort)
        {
            TcpClient client = null;
            try
            {
                client = new TcpClient();
                IAsyncResult ar = client.BeginConnect(IPAddress.Loopback, proxyPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(3000, false))
                {
                    return "连接本机代理端口超时";
                }
                client.EndConnect(ar);
                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = 12000;
                ns.WriteTimeout = 5000;
                string hostPort = targetHost + ":" + targetPort;
                string req = "CONNECT " + hostPort + " HTTP/1.1\r\nHost: " + hostPort + "\r\nProxy-Connection: keep-alive\r\n\r\n";
                byte[] bytes = Encoding.ASCII.GetBytes(req);
                ns.Write(bytes, 0, bytes.Length);
                ns.Flush();

                StringBuilder sb = new StringBuilder();
                byte[] one = new byte[1];
                while (sb.Length < 4096)
                {
                    int n;
                    try { n = ns.Read(one, 0, 1); }
                    catch { break; }
                    if (n <= 0) break;
                    if (one[0] == '\n') break;
                    if (one[0] != '\r') sb.Append((char)one[0]);
                }
                string line = sb.ToString();
                if (string.IsNullOrEmpty(line)) return "代理没有返回响应";
                if (line.IndexOf(" 200", StringComparison.Ordinal) >= 0) return null;
                return line.Trim();
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
            finally
            {
                if (client != null) { try { client.Close(); } catch { } }
            }
        }

        /* ------------------------------------------------------------------ */
        /*  migration from old Clash-based config                              */
        /* ------------------------------------------------------------------ */

        public static bool Migrate(Config cfg, Action<string> log)
        {
            bool changed = false;
            try
            {
                // Carry the subscription cache over from previous data directories
                // (easynet-relay and the short-lived easy-relay name).
                string legacyCache = Path.Combine(LegacyDataDir, "subscription.yaml");
                string easyRelayCache = Path.Combine(EasyRelayDataDir, "subscription.yaml");
                if (!File.Exists(CacheProfilePath))
                {
                    string sourceCache = File.Exists(easyRelayCache) ? easyRelayCache
                        : (File.Exists(legacyCache) ? legacyCache : null);
                    if (sourceCache != null)
                    {
                        try
                        {
                            Directory.CreateDirectory(DataDir);
                            File.Copy(sourceCache, CacheProfilePath, true);
                            if (log != null) log("migrate: legacy subscription cache copied");
                        }
                        catch (Exception ex)
                        {
                            if (log != null) log("WARN migrate cache: " + ex.Message);
                        }
                    }
                }

                string bundled = BundledKernelPath;
                if (bundled != null && (string.IsNullOrEmpty(cfg.mihomoPath) || IsUnderClash(cfg.mihomoPath) || !File.Exists(cfg.mihomoPath)))
                {
                    cfg.mihomoPath = bundled;
                    changed = true;
                    if (log != null) log("migrate: kernel -> bundled mihomo.exe");
                }

                if (string.IsNullOrEmpty(cfg.subscriptionUrl) && !string.IsNullOrEmpty(cfg.profilePath) && IsUnderClash(cfg.profilePath))
                {
                    string url;
                    if (TryReadClashSubscriptionUrl(out url))
                    {
                        cfg.subscriptionUrl = url;
                        changed = true;
                        if (log != null) log("migrate: read subscription url from Clash Verge");
                    }
                }

                if (File.Exists(CacheProfilePath))
                {
                    bool profileIsCache = string.Equals(cfg.profilePath, CacheProfilePath, StringComparison.OrdinalIgnoreCase);
                    bool profileIsLegacyCache = string.Equals(cfg.profilePath, legacyCache, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cfg.profilePath, easyRelayCache, StringComparison.OrdinalIgnoreCase);
                    if (!profileIsCache && (string.IsNullOrEmpty(cfg.profilePath) || IsUnderClash(cfg.profilePath) || profileIsLegacyCache))
                    {
                        cfg.profilePath = CacheProfilePath;
                        changed = true;
                        if (log != null) log("migrate: profile -> subscription cache");
                    }
                }
                else if (!string.IsNullOrEmpty(cfg.subscriptionUrl))
                {
                    string err;
                    List<NodeInfo> nodes = DownloadSubscription(cfg.subscriptionUrl, out err);
                    if (nodes != null)
                    {
                        cfg.profilePath = CacheProfilePath;
                        changed = true;
                        if (log != null) log("migrate: subscription cached, " + nodes.Count + " nodes");
                    }
                    else
                    {
                        if (log != null) log("WARN migrate subscription: " + err);
                    }
                }
            }
            catch (Exception ex)
            {
                if (log != null) log("WARN migrate: " + ex.Message);
            }
            return changed;
        }

        private static string RootMessage(Exception ex)
        {
            Exception cur = ex;
            while (cur is AggregateException && cur.InnerException != null) cur = cur.InnerException;
            return cur.Message;
        }
    }
}
