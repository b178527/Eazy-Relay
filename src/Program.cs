using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Eazy Relay")]
[assembly: AssemblyDescription("Local relay for easynet traffic with subscription nodes and a bundled mihomo core")]
[assembly: AssemblyProduct("Eazy Relay")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace EasyNetRelay
{
    internal static class Program
    {
        public const string Version = "1.0.0";

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        private static string appDir;
        private static string exePath;
        private static string configPath;
        private static string logPath;
        private static volatile Config currentConfig;
        private static RelayServer relay;
        private static NodeCore nodeCore;
        private static NotifyIcon notify;
        private static MenuForm currentMenu;
        private static SettingsForm settingsForm;
        private static System.Windows.Forms.Timer statusTimer;
        private static EventWaitHandle openEvent;
        private static Control uiInvoker;
        private static bool exiting;
        private static string lastTrayKey = "";
        private static readonly object logLock = new object();

        public static Icon IconOn { get; private set; }
        public static Icon IconOff { get; private set; }
        public static Bitmap Logo { get; private set; }

        public static Config CurrentConfig
        {
            get { return currentConfig; }
        }

        public static event Action ConfigChanged;

        [STAThread]
        private static void Main(string[] args)
        {
            int autoExitSeconds = 0;
            int showMenuSeconds = 0;
            bool openSettingsOnStart = false;
            bool openNodeSettingsOnStart = false;
            bool testNode = false;
            bool testLatency = false;
            bool testStability = false;
            string testSubUrl = null;
            string switchMode = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--auto-exit" && i + 1 < args.Length)
                {
                    int.TryParse(args[i + 1], out autoExitSeconds);
                }
                else if (a == "--show-menu" && i + 1 < args.Length)
                {
                    int.TryParse(args[i + 1], out showMenuSeconds);
                }
                else if (a == "--settings")
                {
                    openSettingsOnStart = true;
                }
                else if (a == "--node-settings")
                {
                    openNodeSettingsOnStart = true;
                }
                else if (a == "--test-node")
                {
                    testNode = true;
                }
                else if (a == "--test-latency")
                {
                    testLatency = true;
                }
                else if (a == "--test-stability")
                {
                    testStability = true;
                }
                else if (a == "--test-sub" && i + 1 < args.Length)
                {
                    testSubUrl = args[++i];
                }
                else if (a == "--switch-mode" && i + 1 < args.Length)
                {
                    switchMode = args[++i];
                }
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
            }
            catch { }

            try
            {
                uint dpi = GetDpiForSystem();
                if (dpi > 0) Ui.Dpi = dpi / 96f;
            }
            catch { Ui.Dpi = 1f; }

            appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            exePath = Application.ExecutablePath;
            configPath = Path.Combine(appDir, "config.json");
            logPath = Path.Combine(appDir, "relay.log");
            ConfigStore.FilePath = configPath;

            currentConfig = ConfigStore.Load();
            if (!File.Exists(configPath))
            {
                ConfigStore.Save(currentConfig);
            }

            if (testSubUrl != null)
            {
                string subErr;
                List<NodeInfo> subNodes = NodeCore.DownloadSubscription(testSubUrl, out subErr);
                StringBuilder outSb = new StringBuilder();
                if (subNodes == null)
                {
                    outSb.AppendLine("FAIL " + subErr);
                }
                else
                {
                    outSb.AppendLine("OK " + subNodes.Count + " nodes");
                    foreach (NodeInfo n in subNodes) outSb.AppendLine(n.Type + " | " + n.Name);
                }
                try { File.WriteAllText(Path.Combine(appDir, "sub-test.txt"), outSb.ToString(), new UTF8Encoding(false)); } catch { }
                return;
            }

            if (testNode || testLatency || testStability)
            {
                InitLog();
                if (NodeCore.Migrate(currentConfig, Log))
                {
                    ConfigStore.Save(currentConfig);
                }
                if (testNode)
                {
                    bool ok;
                    string message = NodeCore.Test(currentConfig, out ok);
                    try
                    {
                        File.WriteAllText(
                            Path.Combine(appDir, "node-test.txt"),
                            (ok ? "OK" : "FAIL") + " " + message,
                            new UTF8Encoding(false));
                    }
                    catch { }
                    return;
                }
                if (testStability)
                {
                    string prof = File.Exists(NodeCore.CacheProfilePath) ? NodeCore.CacheProfilePath : currentConfig.profilePath;
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("profile=" + prof);
                    sb.AppendLine("attempts=" + NodeCore.StabilityAttempts + " timeoutMs=" + NodeCore.StabilityProbeTimeoutMs);
                    string lerr;
                    List<NodeInfo> nodes = NodeCore.LoadNodesFromFile(prof, out lerr);
                    if (nodes == null)
                    {
                        sb.AppendLine("FAIL " + lerr);
                    }
                    else
                    {
                        Dictionary<string, NodeStabilityResult> results = new Dictionary<string, NodeStabilityResult>();
                        string terr;
                        Stopwatch sw = Stopwatch.StartNew();
                        NodeCore.TestStabilityAllNodes(prof, NodeCore.StabilityAttempts, NodeCore.StabilityProbeTimeoutMs, delegate(string name, NodeStabilityResult r)
                        {
                            lock (results) { results[name] = r; }
                        }, out terr);
                        sw.Stop();
                        sb.AppendLine("elapsed=" + sw.ElapsedMilliseconds + "ms nodes=" + nodes.Count + " err=" + (terr ?? ""));
                        foreach (NodeInfo n in nodes)
                        {
                            NodeStabilityResult r;
                            if (results.TryGetValue(n.Name, out r))
                            {
                                sb.AppendLine(r.LossPercent + "% | " + (r.AvgDelay > 0 ? (r.AvgDelay + " ms") : "timeout")
                                    + " | min=" + r.MinDelay + " max=" + r.MaxDelay + " ok=" + r.Successes + "/" + r.Attempts
                                    + " | " + n.Type + " | " + n.Name);
                            }
                            else
                            {
                                sb.AppendLine("MISSING | " + n.Type + " | " + n.Name);
                            }
                        }
                    }
                    try { File.WriteAllText(Path.Combine(appDir, "stability-test.txt"), sb.ToString(), new UTF8Encoding(false)); } catch { }
                    return;
                }
                if (testLatency)
                {
                    string prof = File.Exists(NodeCore.CacheProfilePath) ? NodeCore.CacheProfilePath : currentConfig.profilePath;
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("profile=" + prof);
                    string lerr;
                    List<NodeInfo> nodes = NodeCore.LoadNodesFromFile(prof, out lerr);
                    if (nodes == null)
                    {
                        sb.AppendLine("FAIL " + lerr);
                    }
                    else
                    {
                        Dictionary<string, int> results = new Dictionary<string, int>();
                        string terr;
                        Stopwatch sw = Stopwatch.StartNew();
                        NodeCore.TestAllNodes(prof, 5000, delegate(string name, int delay)
                        {
                            lock (results) { results[name] = delay; }
                        }, out terr);
                        sw.Stop();
                        sb.AppendLine("elapsed=" + sw.ElapsedMilliseconds + "ms nodes=" + nodes.Count + " err=" + (terr ?? ""));
                        foreach (NodeInfo n in nodes)
                        {
                            int d;
                            results.TryGetValue(n.Name, out d);
                            sb.AppendLine(d > 0 ? (d + " ms | " + n.Type + " | " + n.Name) : ("TIMEOUT | " + n.Type + " | " + n.Name));
                        }
                    }
                    try { File.WriteAllText(Path.Combine(appDir, "latency-test.txt"), sb.ToString(), new UTF8Encoding(false)); } catch { }
                    return;
                }
                return;
            }

            string mutexName = "Local\\EazyRelay-" + currentConfig.listenPort;
            string eventName = "Local\\EazyRelay-open-" + currentConfig.listenPort;

            bool createdNew;
            Mutex mutex = new Mutex(true, mutexName, out createdNew);
            if (!createdNew)
            {
                try
                {
                    using (EventWaitHandle ev = EventWaitHandle.OpenExisting(eventName))
                    {
                        ev.Set();
                    }
                }
                catch { }
                return;
            }

            try
            {
                openEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);

                InitLog();
                if (NodeCore.Migrate(currentConfig, Log))
                {
                    ConfigStore.Save(currentConfig);
                }
                Log("Eazy Relay v" + Version + " | mode=" + ModeName(currentConfig)
                    + " | listen=127.0.0.1:" + currentConfig.listenPort
                    + " | target=" + currentConfig.TargetUrl
                    + " | upstream=" + currentConfig.UpstreamLabel);

                SyncAutoStart(currentConfig.autoStart);

                IconOn = LoadEmbeddedIcon("eazy.ico");
                IconOff = LoadEmbeddedIcon("eazy-off.ico");
                Logo = LoadEmbeddedBitmap("eazy-logo.png");

                string startError = null;
                nodeCore = new NodeCore(null);
                if (currentConfig.IsNode)
                {
                    string nodeErr;
                    if (!nodeCore.Start(currentConfig, out nodeErr))
                    {
                        startError = "独立节点启动失败：" + nodeErr;
                        Log("ERR " + startError);
                    }
                }
                relay = new RelayServer(delegate { return currentConfig; }, Log);
                try
                {
                    relay.Start();
                }
                catch (Exception ex)
                {
                    startError = "无法监听 127.0.0.1:" + currentConfig.listenPort + "：" + RootMessage(ex);
                    Log("ERR " + startError);
                }

                notify = new NotifyIcon();
                notify.Icon = (IsOperational() ? IconOn : IconOff);
                notify.Text = BuildTrayText();
                notify.Visible = true;
                notify.MouseUp += delegate(object s, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Right)
                    {
                        ShowMenu();
                    }
                    else if (e.Button == MouseButtons.Left)
                    {
                        OpenSettings();
                    }
                };

                uiInvoker = new Control();
                IntPtr unused = uiInvoker.Handle;

                UpdateTray();

                statusTimer = new System.Windows.Forms.Timer();
                statusTimer.Interval = 2000;
                statusTimer.Tick += delegate { UpdateTray(); };
                statusTimer.Start();

                ThreadPool.RegisterWaitForSingleObject(
                    openEvent,
                    delegate
                    {
                        try
                        {
                            if (exiting || uiInvoker == null || uiInvoker.IsDisposed) return;
                            uiInvoker.BeginInvoke(new Action(delegate { OpenSettings(); }));
                        }
                        catch { }
                    },
                    null,
                    Timeout.Infinite,
                    false);

                if (openSettingsOnStart)
                {
                    System.Windows.Forms.Timer openTimer = new System.Windows.Forms.Timer();
                    openTimer.Interval = 300;
                    openTimer.Tick += delegate
                    {
                        openTimer.Stop();
                        openTimer.Dispose();
                        OpenSettings();
                    };
                    openTimer.Start();
                }

                if (openNodeSettingsOnStart)
                {
                    System.Windows.Forms.Timer nodeTimer = new System.Windows.Forms.Timer();
                    nodeTimer.Interval = 350;
                    nodeTimer.Tick += delegate
                    {
                        nodeTimer.Stop();
                        nodeTimer.Dispose();
                        try
                        {
                            using (NodeSettingsForm f = new NodeSettingsForm(currentConfig))
                            {
                                f.ShowDialog();
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("ERR node settings: " + ex.Message);
                        }
                    };
                    nodeTimer.Start();
                }

                if (!string.IsNullOrEmpty(switchMode))
                {
                    string modeToSwitch = switchMode;
                    System.Windows.Forms.Timer modeTimer = new System.Windows.Forms.Timer();
                    modeTimer.Interval = 600;
                    modeTimer.Tick += delegate
                    {
                        modeTimer.Stop();
                        modeTimer.Dispose();
                        Log("TEST switch mode -> " + modeToSwitch);
                        SetMode(modeToSwitch);
                    };
                    modeTimer.Start();
                }

                if (startError != null)
                {
                    System.Windows.Forms.Timer errTimer = new System.Windows.Forms.Timer();
                    errTimer.Interval = 500;
                    errTimer.Tick += delegate
                    {
                        errTimer.Stop();
                        errTimer.Dispose();
                        try { notify.ShowBalloonTip(4000, "Eazy Relay", startError, ToolTipIcon.Error); } catch { }
                        OpenSettings();
                    };
                    errTimer.Start();
                }

                if (showMenuSeconds > 0)
                {
                    System.Windows.Forms.Timer showTimer = new System.Windows.Forms.Timer();
                    showTimer.Interval = 700;
                    showTimer.Tick += delegate
                    {
                        showTimer.Stop();
                        showTimer.Dispose();
                        ShowMenu();
                    };
                    showTimer.Start();

                    System.Windows.Forms.Timer hideTimer = new System.Windows.Forms.Timer();
                    hideTimer.Interval = showMenuSeconds * 1000;
                    hideTimer.Tick += delegate
                    {
                        hideTimer.Stop();
                        hideTimer.Dispose();
                        if (currentMenu != null)
                        {
                            try { currentMenu.Close(); } catch { }
                        }
                    };
                    hideTimer.Start();
                }

                if (autoExitSeconds > 0)
                {
                    System.Windows.Forms.Timer autoTimer = new System.Windows.Forms.Timer();
                    autoTimer.Interval = autoExitSeconds * 1000;
                    autoTimer.Tick += delegate
                    {
                        autoTimer.Stop();
                        autoTimer.Dispose();
                        ExitApp();
                    };
                    autoTimer.Start();
                }

                Application.Run();
            }
            catch (Exception ex)
            {
                try { Log("FATAL " + ex); } catch { }
                try { MessageBox.Show(ex.Message, "Eazy Relay"); } catch { }
            }
            finally
            {
                Cleanup();
                try { mutex.ReleaseMutex(); } catch { }
                try { mutex.Dispose(); } catch { }
            }
        }

        private static Icon LoadEmbeddedIcon(string name)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                {
                    if (s != null) return new Icon(s);
                }
            }
            catch { }
            return SystemIcons.Application;
        }

        private static Bitmap LoadEmbeddedBitmap(string name)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                {
                    if (s == null) return null;
                    using (Bitmap src = new Bitmap(s))
                    {
                        return new Bitmap(src);
                    }
                }
            }
            catch { return null; }
        }

        private static void InitLog()
        {
            try { File.WriteAllText(logPath, ""); } catch { }
        }

        public static void Log(string message)
        {
            lock (logLock)
            {
                try
                {
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine;
                    File.AppendAllText(logPath, line, new UTF8Encoding(false));
                }
                catch { }
            }
        }

        private static string BuildTrayText()
        {
            bool running = IsOperational();
            string mode = ModeLabel(currentConfig);
            if (running)
            {
                return "Eazy Relay :" + currentConfig.listenPort + " · " + mode;
            }
            if (currentConfig.IsNode)
            {
                return "Eazy Relay :" + currentConfig.listenPort + " · 节点未就绪";
            }
            return "Eazy Relay :" + currentConfig.listenPort + " · 启动失败";
        }

        private static bool IsOperational()
        {
            if (relay == null || !relay.IsRunning) return false;
            if (currentConfig != null && currentConfig.IsNode)
            {
                return nodeCore != null && nodeCore.IsRunning;
            }
            return true;
        }

        internal static string ModeName(Config cfg)
        {
            if (cfg.IsDirect) return "direct";
            if (cfg.IsNode) return "node";
            return "proxy";
        }

        internal static string ModeLabel(Config cfg)
        {
            if (cfg.IsDirect) return "直连";
            if (cfg.IsNode) return "独立节点";
            return "代理";
        }

        private static void UpdateTray()
        {
            if (notify == null) return;
            bool running = IsOperational();
            string key = (running ? "on" : "off") + "|" + ModeName(currentConfig);
            if (key != lastTrayKey)
            {
                notify.Icon = running ? IconOn : IconOff;
                lastTrayKey = key;
            }
            try { notify.Text = BuildTrayText(); } catch { }
        }

        public static void OpenSettings()
        {
            if (exiting) return;
            try
            {
                if (settingsForm != null && !settingsForm.IsDisposed)
                {
                    if (settingsForm.WindowState == FormWindowState.Minimized)
                    {
                        settingsForm.WindowState = FormWindowState.Normal;
                    }
                    settingsForm.Activate();
                    settingsForm.BringToFront();
                    return;
                }
                SettingsForm f = new SettingsForm(currentConfig);
                settingsForm = f;
                f.FormClosed += delegate
                {
                    if (settingsForm == f) settingsForm = null;
                };
                f.Show();
                f.Activate();
            }
            catch (Exception ex)
            {
                Log("ERR open settings: " + ex.Message);
            }
        }

        public static void ShowMenu()
        {
            try
            {
                if (currentMenu != null)
                {
                    try { currentMenu.Close(); } catch { }
                    currentMenu = null;
                }
                MenuForm m = new MenuForm();
                currentMenu = m;
                m.FormClosed += delegate
                {
                    if (currentMenu == m) currentMenu = null;
                };
                m.ShowAt(Cursor.Position);
            }
            catch (Exception ex)
            {
                Log("ERR menu: " + ex.Message);
            }
        }

        public static void SetMode(string mode)
        {
            if (mode != "proxy" && mode != "direct" && mode != "node") return;
            if (string.Equals(currentConfig.mode, mode, StringComparison.OrdinalIgnoreCase)) return;
            if (mode == "node" && string.IsNullOrEmpty(currentConfig.nodeName))
            {
                Notify("请先在设置里选择独立节点");
                OpenSettings();
                return;
            }
            Config next = currentConfig.Clone();
            next.mode = mode;
            string err = ApplyConfig(next);
            if (err == null)
            {
                Notify("已切换为" + ModeLabel(next) + "模式");
            }
            else
            {
                Log("ERR set mode: " + err);
                Notify(err);
                OpenSettings();
            }
        }

        private static string ProfileStamp(Config cfg)
        {
            try
            {
                string p = null;
                if (!string.IsNullOrEmpty(cfg.subscriptionUrl) && File.Exists(NodeCore.CacheProfilePath))
                {
                    p = NodeCore.CacheProfilePath;
                }
                else if (!string.IsNullOrEmpty(cfg.profilePath) && File.Exists(cfg.profilePath))
                {
                    p = cfg.profilePath;
                }
                if (p == null) return "";
                FileInfo fi = new FileInfo(p);
                return p + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { return ""; }
        }

        public static string ApplyConfig(Config next)
        {
            string error;
            if (!ConfigStore.Validate(next, out error))
            {
                return error;
            }

            if (next.IsDirect)
            {
                next.mode = "direct";
            }
            else if (next.IsNode)
            {
                next.mode = "node";
            }
            else
            {
                next.mode = "proxy";
            }
            next.proxyHost = ConfigStore.CleanHost(next.proxyHost);
            next.targetHost = ConfigStore.CleanHost(next.targetHost);
            next.subscriptionUrl = (next.subscriptionUrl ?? "").Trim();
            next.profilePath = (next.profilePath ?? "").Trim().Trim('"');
            next.mihomoPath = (next.mihomoPath ?? "").Trim().Trim('"');
            if (!ConfigStore.Validate(next, out error))
            {
                return error;
            }

            Config prev = currentConfig;
            bool upstreamChanged =
                !string.Equals(prev.mode, next.mode, StringComparison.OrdinalIgnoreCase)
                || prev.listenPort != next.listenPort
                || prev.proxyHost != next.proxyHost
                || prev.proxyPort != next.proxyPort
                || prev.targetHost != next.targetHost
                || prev.targetPort != next.targetPort
                || prev.nodeName != next.nodeName
                || prev.subscriptionUrl != next.subscriptionUrl
                || prev.profilePath != next.profilePath
                || prev.mihomoPath != next.mihomoPath
                || prev.nodeListenPort != next.nodeListenPort
                || prev.nodeControllerPort != next.nodeControllerPort
                || (next.IsNode && prev.IsNode && ProfileStamp(next) != ProfileStamp(prev));

            if (!upstreamChanged)
            {
                currentConfig = next;
            }
            else
            {
                // Keep the local relay listening while only the upstream changes
                // (mode / node / proxy). Disposing clients here cancels in-flight
                // model requests and causes a brief ECONNREFUSED window for clients
                // such as DSH that retry after ~1s.
                bool listenerChanged = prev.listenPort != next.listenPort;
                bool restartRelay = listenerChanged || relay == null || !relay.IsRunning;
                if (restartRelay)
                {
                    try { relay.Stop(); } catch { }
                    try { relay.DisposeClients(); } catch { }
                }
                try { if (nodeCore != null) nodeCore.Stop(); } catch { }
                currentConfig = next;

                if (next.IsNode)
                {
                    string nodeErr;
                    if (!nodeCore.Start(next, out nodeErr))
                    {
                        string msg = "独立节点启动失败：" + nodeErr;
                        RollbackAfterFailure(prev, msg);
                        return msg;
                    }
                }

                if (restartRelay)
                {
                    try
                    {
                        relay.Start();
                    }
                    catch (Exception ex)
                    {
                        string msg = "无法监听 127.0.0.1:" + next.listenPort + "：" + RootMessage(ex);
                        try { if (nodeCore != null) nodeCore.Stop(); } catch { }
                        RollbackAfterFailure(prev, msg);
                        return msg;
                    }
                }
            }

            if (!ConfigStore.Save(next))
            {
                Log("ERR 无法写入 config.json");
            }

            try
            {
                SyncAutoStart(next.autoStart);
            }
            catch (Exception ex)
            {
                Log("ERR 开机自启设置失败: " + ex.Message);
            }

            Log("settings applied | mode=" + ModeName(next)
                + " | listen=127.0.0.1:" + next.listenPort
                + " | target=" + next.TargetUrl
                + " | upstream=" + next.UpstreamLabel);

            UpdateTray();
            Action h = ConfigChanged;
            if (h != null)
            {
                try { h(); } catch { }
            }
            return null;
        }

        private static void RollbackAfterFailure(Config prev, string message)
        {
            try { if (relay != null) { relay.Stop(); relay.DisposeClients(); } } catch { }
            try { if (nodeCore != null) nodeCore.Stop(); } catch { }
            currentConfig = prev;

            if (prev.IsNode && nodeCore != null)
            {
                string nodeErr;
                try
                {
                    if (!nodeCore.Start(prev, out nodeErr)) Log("ERR rollback node: " + nodeErr);
                }
                catch (Exception ex) { Log("ERR rollback node: " + ex.Message); }
            }
            try { if (relay != null) relay.Start(); } catch (Exception ex) { Log("ERR rollback relay: " + ex.Message); }

            Log("ERR " + message);
            UpdateTray();
            Action h = ConfigChanged;
            if (h != null)
            {
                try { h(); } catch { }
            }
        }

        public static void Notify(string text)
        {
            try
            {
                if (notify != null) notify.ShowBalloonTip(1800, "Eazy Relay", text, ToolTipIcon.Info);
            }
            catch { }
        }

        public static void CopyLocalAddress()
        {
            try
            {
                string url = currentConfig.LocalBaseUrl;
                Clipboard.SetText(url);
                Notify("已复制 " + url);
            }
            catch (Exception ex)
            {
                Log("ERR copy: " + ex.Message);
            }
        }

        public static void OpenLog()
        {
            try
            {
                if (!File.Exists(logPath))
                {
                    File.WriteAllText(logPath, "", Encoding.UTF8);
                }
                Process.Start("notepad.exe", "\"" + logPath + "\"");
            }
            catch (Exception ex)
            {
                Log("ERR open log: " + ex.Message);
            }
        }

        private static void SyncAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    // Remove values written by older names so only one entry remains.
                    key.DeleteValue("EasyNetRelay", false);
                    key.DeleteValue("EasyRelay", false);
                    if (enable)
                    {
                        key.SetValue("EazyRelay", "\"" + exePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue("EazyRelay", false);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("ERR registry: " + ex.Message);
            }
        }

        public static string TestConnection(Config cfg, out bool ok)
        {
            ok = false;
            try
            {
                if (cfg.IsNode)
                {
                    return NodeCore.Test(cfg, out ok);
                }
                if (cfg.IsDirect)
                {
                    using (TcpClient c = ConnectTcp(cfg.targetHost, cfg.targetPort, 6000))
                    {
                        if (c == null)
                        {
                            return "无法直连 " + cfg.targetHost + ":" + cfg.targetPort;
                        }
                        ok = true;
                        return "连接正常：可直连 " + cfg.targetHost + ":" + cfg.targetPort;
                    }
                }

                using (TcpClient c = ConnectTcp(cfg.proxyHost, cfg.proxyPort, 3000))
                {
                    if (c == null)
                    {
                        return "无法连接代理 " + cfg.proxyHost + ":" + cfg.proxyPort;
                    }
                    NetworkStream ns = c.GetStream();
                    ns.ReadTimeout = 6000;
                    ns.WriteTimeout = 6000;
                    string hostPort = cfg.targetHost + ":" + cfg.targetPort;
                    string req = "CONNECT " + hostPort + " HTTP/1.1\r\nHost: " + hostPort + "\r\nProxy-Connection: keep-alive\r\n\r\n";
                    byte[] bytes = Encoding.ASCII.GetBytes(req);
                    ns.Write(bytes, 0, bytes.Length);
                    ns.Flush();
                    string line = ReadAsciiLine(ns);
                    if (string.IsNullOrEmpty(line))
                    {
                        return "代理已连接，但未返回响应";
                    }
                    if (line.IndexOf(" 200", StringComparison.Ordinal) < 0)
                    {
                        return "代理已连接，但转发失败：" + line.Trim();
                    }
                    ok = true;
                    return "连接正常：代理 " + cfg.proxyHost + ":" + cfg.proxyPort + " → " + cfg.targetHost;
                }
            }
            catch (Exception ex)
            {
                return "测试失败：" + RootMessage(ex);
            }
        }

        private static TcpClient ConnectTcp(string host, int port, int timeoutMs)
        {
            TcpClient client = new TcpClient();
            try
            {
                IAsyncResult ar = client.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false))
                {
                    client.Close();
                    return null;
                }
                client.EndConnect(ar);
                return client;
            }
            catch
            {
                try { client.Close(); } catch { }
                return null;
            }
        }

        private static string ReadAsciiLine(NetworkStream ns)
        {
            StringBuilder sb = new StringBuilder();
            byte[] buf = new byte[1];
            while (sb.Length < 4096)
            {
                int n;
                try { n = ns.Read(buf, 0, 1); }
                catch { break; }
                if (n <= 0) break;
                if (buf[0] == '\n') break;
                if (buf[0] != '\r') sb.Append((char)buf[0]);
            }
            return sb.ToString();
        }

        public static void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            try
            {
                if (statusTimer != null)
                {
                    statusTimer.Stop();
                    statusTimer.Dispose();
                    statusTimer = null;
                }
            }
            catch { }
            try { if (currentMenu != null) currentMenu.Close(); } catch { }
            try { if (settingsForm != null) settingsForm.Close(); } catch { }
            try { if (nodeCore != null) nodeCore.Stop(); } catch { }
            try { if (relay != null) { relay.Stop(); relay.DisposeClients(); } } catch { }
            try
            {
                if (notify != null)
                {
                    notify.Visible = false;
                    notify.Dispose();
                    notify = null;
                }
            }
            catch { }
            try { if (openEvent != null) openEvent.Close(); } catch { }
            Application.Exit();
        }

        private static void Cleanup()
        {
            try { if (statusTimer != null) { statusTimer.Stop(); statusTimer.Dispose(); statusTimer = null; } } catch { }
            try { if (currentMenu != null) { currentMenu.Close(); currentMenu = null; } } catch { }
            try { if (settingsForm != null) { settingsForm.Close(); settingsForm = null; } } catch { }
            try { if (nodeCore != null) { nodeCore.Stop(); nodeCore = null; } } catch { }
            try { if (relay != null) { relay.Stop(); relay.DisposeClients(); relay = null; } } catch { }
            try
            {
                if (notify != null)
                {
                    notify.Visible = false;
                    notify.Dispose();
                    notify = null;
                }
            }
            catch { }
            try { if (openEvent != null) { openEvent.Close(); openEvent = null; } } catch { }
            try { if (uiInvoker != null) { uiInvoker.Dispose(); uiInvoker = null; } } catch { }
        }

        private static string RootMessage(Exception ex)
        {
            Exception cur = ex;
            while (cur is AggregateException && cur.InnerException != null)
            {
                cur = cur.InnerException;
            }
            if (cur is System.Net.Http.HttpRequestException && cur.InnerException != null)
            {
                cur = cur.InnerException;
            }
            return cur.Message;
        }
    }
}
