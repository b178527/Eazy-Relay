using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace EasyNetRelay
{
    public sealed class Config
    {
        public string mode { get; set; }
        public int listenPort { get; set; }
        public string proxyHost { get; set; }
        public int proxyPort { get; set; }
        public string targetHost { get; set; }
        public int targetPort { get; set; }
        public bool autoStart { get; set; }
        public string nodeName { get; set; }
        public string subscriptionUrl { get; set; }
        public string profilePath { get; set; }
        public string mihomoPath { get; set; }
        public int nodeListenPort { get; set; }
        public int nodeControllerPort { get; set; }

        public Config()
        {
            mode = "proxy";
            listenPort = 8790;
            proxyHost = "127.0.0.1";
            proxyPort = 7897;
            targetHost = "www.easynet.cc";
            targetPort = 443;
            autoStart = false;
            nodeName = "";
            subscriptionUrl = "";
            profilePath = "";
            mihomoPath = "";
            nodeListenPort = 8791;
            nodeControllerPort = 9098;
        }

        public Config Clone()
        {
            Config c = new Config();
            c.mode = mode;
            c.listenPort = listenPort;
            c.proxyHost = proxyHost;
            c.proxyPort = proxyPort;
            c.targetHost = targetHost;
            c.targetPort = targetPort;
            c.autoStart = autoStart;
            c.nodeName = nodeName;
            c.subscriptionUrl = subscriptionUrl;
            c.profilePath = profilePath;
            c.mihomoPath = mihomoPath;
            c.nodeListenPort = nodeListenPort;
            c.nodeControllerPort = nodeControllerPort;
            return c;
        }

        public bool IsDirect
        {
            get { return string.Equals(mode, "direct", StringComparison.OrdinalIgnoreCase); }
        }

        public bool IsNode
        {
            get { return string.Equals(mode, "node", StringComparison.OrdinalIgnoreCase); }
        }

        public bool IsLocalProxy
        {
            get { return !IsDirect && !IsNode; }
        }

        public string LocalBaseUrl
        {
            get { return "http://127.0.0.1:" + listenPort + "/v1"; }
        }

        public string ProxyUrl
        {
            get { return "http://" + proxyHost + ":" + proxyPort; }
        }

        public string UpstreamLabel
        {
            get
            {
                if (IsDirect) return "DIRECT";
                if (IsNode) return "node:" + (nodeName ?? "") + " @ 127.0.0.1:" + nodeListenPort;
                return ProxyUrl;
            }
        }

        public string TargetUrl
        {
            get
            {
                string port = (targetPort == 443) ? "" : (":" + targetPort);
                return "https://" + targetHost + port;
            }
        }
    }

    public static class ConfigStore
    {
        public static string FilePath;

        public static Config Load()
        {
            Config defaults = new Config();
            try
            {
                if (!File.Exists(FilePath))
                {
                    return defaults;
                }
                string raw = File.ReadAllText(FilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return defaults;
                }
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> map = serializer.Deserialize<Dictionary<string, object>>(raw);
                if (map == null)
                {
                    return defaults;
                }
                Config c = defaults;
                c.mode = ReadString(map, "mode", c.mode).Trim().ToLowerInvariant();
                if (c.mode != "proxy" && c.mode != "direct" && c.mode != "node") c.mode = defaults.mode;
                c.listenPort = ReadInt(map, "listenPort", c.listenPort);
                c.proxyHost = CleanHost(ReadString(map, "proxyHost", c.proxyHost));
                c.proxyPort = ReadInt(map, "proxyPort", c.proxyPort);
                c.targetHost = CleanHost(ReadString(map, "targetHost", c.targetHost));
                c.targetPort = ReadInt(map, "targetPort", c.targetPort);
                c.autoStart = ReadBool(map, "autoStart", c.autoStart);
                c.nodeName = ReadString(map, "nodeName", c.nodeName);
                c.subscriptionUrl = ReadString(map, "subscriptionUrl", c.subscriptionUrl);
                c.profilePath = ReadString(map, "profilePath", c.profilePath);
                c.mihomoPath = ReadString(map, "mihomoPath", c.mihomoPath);
                c.nodeListenPort = ReadInt(map, "nodeListenPort", c.nodeListenPort);
                c.nodeControllerPort = ReadInt(map, "nodeControllerPort", c.nodeControllerPort);

                if (c.listenPort < 1024 || c.listenPort > 65535) c.listenPort = defaults.listenPort;
                if (string.IsNullOrEmpty(c.proxyHost)) c.proxyHost = defaults.proxyHost;
                if (c.proxyPort < 1 || c.proxyPort > 65535) c.proxyPort = defaults.proxyPort;
                if (string.IsNullOrEmpty(c.targetHost)) c.targetHost = defaults.targetHost;
                if (c.targetPort < 1 || c.targetPort > 65535) c.targetPort = defaults.targetPort;
                if (c.nodeListenPort < 1024 || c.nodeListenPort > 65535) c.nodeListenPort = defaults.nodeListenPort;
                if (c.nodeControllerPort < 1024 || c.nodeControllerPort > 65535) c.nodeControllerPort = defaults.nodeControllerPort;
                return c;
            }
            catch
            {
                return defaults;
            }
        }

        public static bool Save(Config c)
        {
            try
            {
                string json = ToJson(c);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(FilePath))
                {
                    File.Copy(tmp, FilePath, true);
                    File.Delete(tmp);
                }
                else
                {
                    File.Move(tmp, FilePath);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool Validate(Config c, out string error)
        {
            error = null;
            if (c == null)
            {
                error = "配置无效";
                return false;
            }
            if (c.mode != "proxy" && c.mode != "direct" && c.mode != "node")
            {
                error = "连接模式无效";
                return false;
            }
            if (c.listenPort < 1024 || c.listenPort > 65535)
            {
                error = "监听端口需在 1024–65535 之间";
                return false;
            }
            if (c.mode == "proxy")
            {
                if (string.IsNullOrEmpty(c.proxyHost))
                {
                    error = "请填写代理服务器地址";
                    return false;
                }
                if (c.proxyPort < 1 || c.proxyPort > 65535)
                {
                    error = "代理端口需在 1–65535 之间";
                    return false;
                }
            }
            if (c.mode == "node")
            {
                if (string.IsNullOrEmpty(c.nodeName))
                {
                    error = "请先在节点设置里选择订阅节点";
                    return false;
                }
                if (c.nodeListenPort < 1024 || c.nodeListenPort > 65535)
                {
                    error = "节点本地端口需在 1024–65535 之间";
                    return false;
                }
                if (c.nodeControllerPort < 1024 || c.nodeControllerPort > 65535)
                {
                    error = "内核控制端口需在 1024–65535 之间";
                    return false;
                }
                if (c.nodeListenPort == c.listenPort)
                {
                    error = "节点本地端口不能和 relay 监听端口相同";
                    return false;
                }
                if (c.nodeControllerPort == c.nodeListenPort)
                {
                    error = "节点本地端口不能和内核控制端口相同";
                    return false;
                }
            }
            if (string.IsNullOrEmpty(c.targetHost))
            {
                error = "请填写目标站点";
                return false;
            }
            if (c.targetPort < 1 || c.targetPort > 65535)
            {
                error = "目标端口需在 1–65535 之间";
                return false;
            }
            return true;
        }

        public static string CleanHost(string value)
        {
            if (value == null) return "";
            string s = value.Trim();
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(7);
            }
            else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(8);
            }
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);
            s = s.Trim().TrimEnd('.');
            return s;
        }

        public static string ToJson(Config c)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"mode\": \"").Append(Escape(c.mode)).Append("\",\n");
            sb.Append("  \"listenPort\": ").Append(c.listenPort.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"proxyHost\": \"").Append(Escape(c.proxyHost)).Append("\",\n");
            sb.Append("  \"proxyPort\": ").Append(c.proxyPort.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"targetHost\": \"").Append(Escape(c.targetHost)).Append("\",\n");
            sb.Append("  \"targetPort\": ").Append(c.targetPort.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"autoStart\": ").Append(c.autoStart ? "true" : "false").Append(",\n");
            sb.Append("  \"nodeName\": \"").Append(Escape(c.nodeName)).Append("\",\n");
            sb.Append("  \"subscriptionUrl\": \"").Append(Escape(c.subscriptionUrl)).Append("\",\n");
            sb.Append("  \"profilePath\": \"").Append(Escape(c.profilePath)).Append("\",\n");
            sb.Append("  \"mihomoPath\": \"").Append(Escape(c.mihomoPath)).Append("\",\n");
            sb.Append("  \"nodeListenPort\": ").Append(c.nodeListenPort.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"nodeControllerPort\": ").Append(c.nodeControllerPort.ToString(CultureInfo.InvariantCulture)).Append("\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        private static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string ReadString(Dictionary<string, object> map, string key, string fallback)
        {
            object v;
            if (map.TryGetValue(key, out v) && v != null)
            {
                string s = Convert.ToString(v, CultureInfo.InvariantCulture);
                if (s != null) return s;
            }
            return fallback;
        }

        private static int ReadInt(Dictionary<string, object> map, string key, int fallback)
        {
            object v;
            if (map.TryGetValue(key, out v) && v != null)
            {
                try
                {
                    return Convert.ToInt32(v, CultureInfo.InvariantCulture);
                }
                catch { }
            }
            return fallback;
        }

        private static bool ReadBool(Dictionary<string, object> map, string key, bool fallback)
        {
            object v;
            if (map.TryGetValue(key, out v) && v != null)
            {
                try
                {
                    return Convert.ToBoolean(v, CultureInfo.InvariantCulture);
                }
                catch { }
            }
            return fallback;
        }
    }
}
