using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace EasyNetRelay
{
    internal sealed class NodeListBox : ListBox
    {
        public readonly Dictionary<string, int> Latencies = new Dictionary<string, int>();
        public readonly Dictionary<string, int> Losses = new Dictionary<string, int>();
        public readonly HashSet<string> Testing = new HashSet<string>();
        public string TestingLabel = "探测中";

        public NodeListBox()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.None;
            BackColor = Color.White;
            ForeColor = Ui.Text;
            Font = Ui.FontNormal;
            ItemHeight = Ui.Px(34);
            IntegralHeight = false;
            SelectionMode = SelectionMode.One;
            HorizontalScrollbar = false;
        }

        private static string ShortType(string type)
        {
            switch ((type ?? "").ToLowerInvariant())
            {
                case "hysteria2": return "HY2";
                case "vless": return "VLESS";
                case "vmess": return "VMess";
                case "trojan": return "Trojan";
                case "shadowsocks": return "SS";
                case "ss": return "SS";
                case "tuic": return "TUIC";
                default: return (type ?? "?").ToUpperInvariant();
            }
        }

        /// <summary>
        /// Column edges relative to the list client area. Shared by row paint
        /// and the column headers so both stay aligned.
        /// </summary>
        public void GetLayout(
            out int nameLeft, out int nameRight,
            out int typeLeft, out int lossLeft, out int lossRight,
            out int latencyLeft, out int contentRight)
        {
            bool needsScroll = Items.Count * ItemHeight > ClientSize.Height;
            int scrollPad = needsScroll ? SystemInformation.VerticalScrollBarWidth : 0;
            int right = ClientSize.Width - Ui.Px(10) - scrollPad;
            int latencyW = Ui.Px(72);
            int lossW = Ui.Px(60);
            int typeW = Ui.Px(52);
            contentRight = right;
            latencyLeft = right - latencyW;
            lossRight = latencyLeft;
            lossLeft = lossRight - lossW;
            typeLeft = lossLeft - typeW;
            nameLeft = Ui.Px(12);
            nameRight = typeLeft;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            NodeInfo n = Items[e.Index] as NodeInfo;
            if (n == null) return;

            bool sel = ((e.State & DrawItemState.Selected) == DrawItemState.Selected) || e.Index == SelectedIndex;
            using (SolidBrush bg = new SolidBrush(sel ? Color.FromArgb(239, 246, 255) : Color.White))
            {
                e.Graphics.FillRectangle(bg, e.Bounds);
            }

            int nameLeft, nameRight, typeLeft, lossLeft, lossRight, latencyLeft, contentRight;
            GetLayout(out nameLeft, out nameRight, out typeLeft, out lossLeft, out lossRight,
                out latencyLeft, out contentRight);

            Rectangle nameRect = new Rectangle(e.Bounds.X + nameLeft, e.Bounds.Y, Math.Max(Ui.Px(40), nameRight - nameLeft), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics, n.Name, Ui.FontNormal, nameRect,
                sel ? Ui.Accent : Ui.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            Rectangle typeRect = new Rectangle(e.Bounds.X + typeLeft, e.Bounds.Y, lossLeft - typeLeft, e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics, ShortType(n.Type), Ui.FontSmall, typeRect,
                Ui.TextMuted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            bool isTesting = Testing.Contains(n.Name);

            Rectangle lossRect = new Rectangle(e.Bounds.X + lossLeft, e.Bounds.Y, lossRight - lossLeft, e.Bounds.Height);
            string lossText = "-";
            Color lossColor = Ui.TextMuted;
            if (!isTesting)
            {
                int loss;
                if (Losses.TryGetValue(n.Name, out loss))
                {
                    lossText = loss + "%";
                    lossColor = loss == 0 ? Ui.Success
                        : (loss <= 25 ? Color.FromArgb(217, 119, 6) : Ui.Danger);
                }
            }
            TextRenderer.DrawText(
                e.Graphics, lossText, Ui.FontSmall, lossRect,
                lossColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            Rectangle latRect = new Rectangle(e.Bounds.X + latencyLeft, e.Bounds.Y, contentRight - latencyLeft, e.Bounds.Height);
            string latText = "-";
            Color latColor = Ui.TextMuted;
            if (isTesting)
            {
                latText = string.IsNullOrEmpty(TestingLabel) ? "探测中" : TestingLabel;
                latColor = Ui.TextMuted;
            }
            else
            {
                int delay;
                if (Latencies.TryGetValue(n.Name, out delay))
                {
                    if (delay > 0)
                    {
                        latText = delay + " ms";
                        latColor = delay <= 200 ? Ui.Success : (delay <= 500 ? Color.FromArgb(217, 119, 6) : Ui.Danger);
                    }
                    else
                    {
                        latText = "超时";
                        latColor = Ui.Danger;
                    }
                }
            }
            TextRenderer.DrawText(
                e.Graphics, latText, Ui.FontSmall, latRect,
                latColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    internal sealed class NodeSettingsForm : Form
    {
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private readonly Config config;

        private InputBox subscriptionInput;
        private ModernButton importBtn;
        private ModernButton fileBtn;
        private NodeListBox nodeList;
        private ModernButton stableBtn;
        private InputBox mihomoInput;
        private ModernButton mihomoBrowse;
        private InputBox nodePortInput;
        private InputBox controllerPortInput;
        private ModernButton cancelBtn;
        private ModernButton okBtn;
        private CloseButton closeBtn;
        private ToolTip tips;

        private string statusText = "";
        private Color statusColor = Ui.TextSecondary;
        private string testStatusText = "";
        private Color testStatusColor = Ui.TextSecondary;
        private bool loading;
        private bool busy;
        private bool testing;
        private string selectedNodeName = "";
        private string currentProfilePath = "";
        private string currentSubscriptionUrl = "";

        public Config ResultConfig { get; private set; }

        public NodeSettingsForm(Config cfg)
        {
            config = cfg.Clone();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = Color.White;
            Font = Ui.FontNormal;
            Text = "Eazy Relay · 独立节点";
            Icon = Program.IconOn;
            ClientSize = new Size(Ui.Px(560), Ui.Px(752));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            BuildControls();
            InitializeValues();
        }

        private void BuildControls()
        {
            subscriptionInput = new InputBox();
            subscriptionInput.MaxLength = 1200;
            subscriptionInput.SetBounds(Ui.Px(28), Ui.Px(118), Ui.Px(320), Ui.Px(38));
            subscriptionInput.TabIndex = 0;
            subscriptionInput.TextChanged += delegate { if (!loading) ClearTestStatus(); };
            Controls.Add(subscriptionInput);

            importBtn = new ModernButton();
            importBtn.ButtonKind = ModernButton.Kind.Secondary;
            importBtn.Text = "导入";
            importBtn.SetBounds(Ui.Px(356), Ui.Px(118), Ui.Px(84), Ui.Px(38));
            importBtn.TabIndex = 1;
            importBtn.Click += delegate { ImportSubscription(); };
            Controls.Add(importBtn);

            fileBtn = new ModernButton();
            fileBtn.ButtonKind = ModernButton.Kind.Secondary;
            fileBtn.Text = "文件…";
            fileBtn.SetBounds(Ui.Px(448), Ui.Px(118), Ui.Px(84), Ui.Px(38));
            fileBtn.TabIndex = 2;
            fileBtn.Click += delegate { ImportFile(); };
            Controls.Add(fileBtn);

            nodeList = new NodeListBox();
            nodeList.SetBounds(Ui.Px(29), Ui.Px(243), Ui.Px(502), Ui.Px(214));
            nodeList.TabIndex = 3;
            nodeList.SelectedIndexChanged += delegate
            {
                NodeInfo n = nodeList.SelectedItem as NodeInfo;
                if (n != null) selectedNodeName = n.Name;
            };
            Controls.Add(nodeList);

            stableBtn = new ModernButton();
            stableBtn.ButtonKind = ModernButton.Kind.Secondary;
            stableBtn.Text = "稳定优选";
            stableBtn.SetBounds(Ui.Px(436), Ui.Px(184), Ui.Px(96), Ui.Px(34));
            stableBtn.TabIndex = 4;
            stableBtn.Click += delegate { RunStabilityTest(); };
            Controls.Add(stableBtn);

            mihomoInput = new InputBox();
            mihomoInput.MaxLength = 500;
            mihomoInput.SetBounds(Ui.Px(28), Ui.Px(496), Ui.Px(388), Ui.Px(38));
            mihomoInput.TabIndex = 6;
            mihomoInput.TextChanged += delegate { ClearTestStatus(); };
            Controls.Add(mihomoInput);

            mihomoBrowse = new ModernButton();
            mihomoBrowse.ButtonKind = ModernButton.Kind.Secondary;
            mihomoBrowse.Text = "浏览…";
            mihomoBrowse.SetBounds(Ui.Px(424), Ui.Px(496), Ui.Px(108), Ui.Px(38));
            mihomoBrowse.TabIndex = 7;
            mihomoBrowse.Click += delegate { BrowseMihomo(); };
            Controls.Add(mihomoBrowse);

            nodePortInput = new InputBox();
            nodePortInput.DigitsOnly = true;
            nodePortInput.MaxLength = 5;
            nodePortInput.SetBounds(Ui.Px(28), Ui.Px(590), Ui.Px(180), Ui.Px(38));
            nodePortInput.TabIndex = 8;
            nodePortInput.TextChanged += delegate { ClearTestStatus(); };
            Controls.Add(nodePortInput);

            controllerPortInput = new InputBox();
            controllerPortInput.DigitsOnly = true;
            controllerPortInput.MaxLength = 5;
            controllerPortInput.SetBounds(Ui.Px(352), Ui.Px(590), Ui.Px(180), Ui.Px(38));
            controllerPortInput.TabIndex = 9;
            controllerPortInput.TextChanged += delegate { ClearTestStatus(); };
            Controls.Add(controllerPortInput);

            cancelBtn = new ModernButton();
            cancelBtn.ButtonKind = ModernButton.Kind.Secondary;
            cancelBtn.Text = "取消";
            cancelBtn.SetBounds(Ui.Px(340), Ui.Px(686), Ui.Px(84), Ui.Px(38));
            cancelBtn.TabIndex = 10;
            cancelBtn.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancelBtn);

            okBtn = new ModernButton();
            okBtn.ButtonKind = ModernButton.Kind.Primary;
            okBtn.Text = "确定";
            okBtn.SetBounds(Ui.Px(436), Ui.Px(686), Ui.Px(96), Ui.Px(38));
            okBtn.TabIndex = 11;
            okBtn.Click += delegate { Accept(); };
            Controls.Add(okBtn);

            closeBtn = new CloseButton();
            closeBtn.SetBounds(Ui.Px(502), Ui.Px(26), Ui.Px(30), Ui.Px(30));
            closeBtn.TabIndex = 12;
            Controls.Add(closeBtn);

            tips = new ToolTip();
            tips.SetToolTip(stableBtn, "连续探测每个节点 " + NodeCore.StabilityAttempts
                + " 次，按丢包率 → 延迟排序，自动选中最佳节点");
        }

        private void InitializeValues()
        {
            loading = true;
            string url = config.subscriptionUrl ?? "";
            if (string.IsNullOrEmpty(url))
            {
                string clashUrl;
                if (NodeCore.TryReadClashSubscriptionUrl(out clashUrl)) url = clashUrl;
            }
            subscriptionInput.Text = url;
            currentSubscriptionUrl = config.subscriptionUrl ?? "";

            string profile = config.profilePath ?? "";
            if (string.IsNullOrEmpty(profile) || !File.Exists(profile))
            {
                if (File.Exists(NodeCore.CacheProfilePath))
                {
                    profile = NodeCore.CacheProfilePath;
                }
                else
                {
                    string clashProfile = NodeCore.ResolveClashCurrentProfilePath();
                    if (clashProfile != null) profile = clashProfile;
                }
            }
            currentProfilePath = profile;

            string merr;
            string mihomo = NodeCore.ResolveMihomoPath(config, out merr);
            if (mihomo == null)
            {
                mihomo = config.mihomoPath ?? "";
                if (string.IsNullOrEmpty(mihomo))
                {
                    string bundled = NodeCore.BundledKernelPath;
                    if (bundled != null) mihomo = bundled;
                }
            }
            mihomoInput.Text = mihomo;

            nodePortInput.Text = config.nodeListenPort.ToString();
            controllerPortInput.Text = config.nodeControllerPort.ToString();
            selectedNodeName = config.nodeName ?? "";
            loading = false;

            if (!string.IsNullOrEmpty(currentProfilePath) && File.Exists(currentProfilePath))
            {
                int count;
                if (LoadNodes(currentProfilePath, out count))
                {
                    if (NodeCore.IsUnderClash(currentProfilePath) && !string.IsNullOrEmpty(url) && url != currentSubscriptionUrl)
                    {
                        SetStatus("已读取订阅链接（当前 " + count + " 个节点），点击「导入」保存到本程序", Ui.TextSecondary);
                    }
                    else
                    {
                        SetStatus("已载入 " + count + " 个节点", Ui.TextSecondary);
                    }
                }
            }
            else if (!string.IsNullOrEmpty(url))
            {
                SetStatus("已读取订阅链接，点击「导入」下载节点", Ui.TextSecondary);
            }
            else
            {
                SetStatus("粘贴订阅链接后点「导入」，或点「文件…」选择本地 YAML", Ui.TextSecondary);
            }
            UpdateButtons();
        }

        private bool LoadNodes(string path, out int count)
        {
            count = 0;
            string err;
            List<NodeInfo> nodes = NodeCore.LoadNodesFromFile(path, out err);
            if (nodes == null)
            {
                SetStatus(err, Ui.Danger);
                return false;
            }
            ApplyNodes(nodes);
            count = nodes.Count;
            return true;
        }

        private void ApplyNodes(List<NodeInfo> nodes)
        {
            string wanted = selectedNodeName;
            nodeList.BeginUpdate();
            try
            {
                nodeList.Items.Clear();
                foreach (NodeInfo n in nodes) nodeList.Items.Add(n);
            }
            finally
            {
                nodeList.EndUpdate();
            }
            int idx = 0;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].Name == wanted) { idx = i; break; }
            }
            nodeList.SelectedIndex = idx;
            selectedNodeName = nodes[idx].Name;
            nodeList.Latencies.Clear();
            nodeList.Losses.Clear();
            nodeList.Testing.Clear();
            nodeList.TestingLabel = "探测中";
            nodeList.Invalidate();
            ClearTestStatus();
        }

        private void UpdateButtons()
        {
            bool canEdit = !busy && !testing;
            importBtn.Enabled = canEdit;
            fileBtn.Enabled = canEdit;
            stableBtn.Enabled = canEdit;
            okBtn.Enabled = canEdit;
        }

        private void SetStatus(string text, Color color)
        {
            statusText = text ?? "";
            statusColor = color;
            Invalidate();
        }

        private void SetTestStatus(string text, Color color)
        {
            testStatusText = text ?? "";
            testStatusColor = color;
            Invalidate();
        }

        private void ClearTestStatus()
        {
            if (testStatusText.Length == 0) return;
            testStatusText = "";
            Invalidate();
        }

        private void ImportSubscription()
        {
            if (busy || testing) return;
            string url = subscriptionInput.Text.Trim();
            Uri uri;
            if (url.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                SetStatus("请输入 http:// 或 https:// 开头的订阅链接", Ui.Danger);
                return;
            }

            busy = true;
            UpdateButtons();
            SetStatus("正在导入订阅…", Ui.TextSecondary);
            ClearTestStatus();
            Program.Log("subscription import start | host=" + uri.Host);

            ThreadPool.QueueUserWorkItem(delegate
            {
                string err;
                List<NodeInfo> nodes = NodeCore.DownloadSubscription(url, out err);
                if (nodes == null) Program.Log("subscription import failed: " + err);
                else Program.Log("subscription import ok | nodes=" + nodes.Count);
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            busy = false;
                            UpdateButtons();
                            if (IsDisposed) return;
                            if (nodes == null)
                            {
                                SetStatus("导入失败：" + err, Ui.Danger);
                                return;
                            }
                            currentProfilePath = NodeCore.CacheProfilePath;
                            currentSubscriptionUrl = url;
                            ApplyNodes(nodes);
                            SetStatus("已导入 " + nodes.Count + " 个节点 · " + DateTime.Now.ToString("HH:mm"), Ui.Success);
                        }));
                    }
                }
                catch { }
            });
        }

        private void ImportFile()
        {
            if (busy || testing) return;
            string path;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择订阅 YAML 文件";
                dlg.Filter = "YAML 订阅 (*.yaml;*.yml)|*.yaml;*.yml|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                path = dlg.FileName;
            }

            busy = true;
            UpdateButtons();
            SetStatus("正在读取文件…", Ui.TextSecondary);
            ClearTestStatus();

            ThreadPool.QueueUserWorkItem(delegate
            {
                string err;
                List<NodeInfo> nodes = NodeCore.ImportLocalFile(path, out err);
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            busy = false;
                            UpdateButtons();
                            if (IsDisposed) return;
                            if (nodes == null)
                            {
                                SetStatus("导入失败：" + err, Ui.Danger);
                                return;
                            }
                            currentProfilePath = NodeCore.CacheProfilePath;
                            currentSubscriptionUrl = "";
                            loading = true;
                            subscriptionInput.Text = "";
                            loading = false;
                            ApplyNodes(nodes);
                            SetStatus("已从本地文件导入 " + nodes.Count + " 个节点", Ui.Success);
                        }));
                    }
                }
                catch { }
            });
        }

        private void RunStabilityTest()
        {
            if (busy || testing) return;
            if (nodeList.Items.Count == 0)
            {
                SetTestStatus("请先导入订阅", Ui.Danger);
                return;
            }
            if (string.IsNullOrEmpty(currentProfilePath) || !File.Exists(currentProfilePath))
            {
                SetTestStatus("请先导入订阅", Ui.Danger);
                return;
            }

            testing = true;
            UpdateButtons();
            nodeList.Latencies.Clear();
            nodeList.Losses.Clear();
            nodeList.Testing.Clear();
            nodeList.TestingLabel = "探测中";
            foreach (NodeInfo n in nodeList.Items) nodeList.Testing.Add(n.Name);
            nodeList.Invalidate();
            int total = nodeList.Items.Count;
            int done = 0;
            Dictionary<string, NodeStabilityResult> results = new Dictionary<string, NodeStabilityResult>();
            SetTestStatus("稳定性测速中… 0/" + total + "（每节点 " + NodeCore.StabilityAttempts + " 次探测）", Ui.TextSecondary);
            Program.Log("stability test start | nodes=" + total + " | attempts=" + NodeCore.StabilityAttempts
                + " | timeout=" + NodeCore.StabilityProbeTimeoutMs);

            string path = currentProfilePath;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err;
                NodeCore.TestStabilityAllNodes(path, NodeCore.StabilityAttempts, NodeCore.StabilityProbeTimeoutMs,
                    delegate(string name, NodeStabilityResult r)
                    {
                        try
                        {
                            if (!IsDisposed && IsHandleCreated)
                            {
                                BeginInvoke(new Action(delegate
                                {
                                    if (IsDisposed) return;
                                    results[name] = r;
                                    nodeList.Latencies[name] = r.AvgDelay;
                                    nodeList.Losses[name] = r.LossPercent;
                                    nodeList.Testing.Remove(name);
                                    done++;
                                    nodeList.Invalidate();
                                    SetTestStatus("稳定性测速中… " + done + "/" + total
                                        + "（每节点 " + NodeCore.StabilityAttempts + " 次探测）", Ui.TextSecondary);
                                }));
                            }
                        }
                        catch { }
                    }, out err);
                Program.Log("stability test finished | nodes=" + total + " | err=" + (err ?? ""));
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(delegate { FinishStabilityTest(results, err); }));
                    }
                }
                catch { }
            });
        }

        private void FinishStabilityTest(Dictionary<string, NodeStabilityResult> results, string err)
        {
            if (IsDisposed) return;
            testing = false;
            UpdateButtons();
            nodeList.Testing.Clear();
            nodeList.Invalidate();
            if (!string.IsNullOrEmpty(err))
            {
                SetTestStatus(err, Ui.Danger);
                return;
            }

            List<NodeInfo> ordered = new List<NodeInfo>();
            Dictionary<string, int> originalIndex = new Dictionary<string, int>();
            int originalPos = 0;
            foreach (NodeInfo n in nodeList.Items)
            {
                ordered.Add(n);
                originalIndex[n.Name] = originalPos++;
            }
            ordered.Sort(delegate(NodeInfo a, NodeInfo b)
            {
                NodeStabilityResult ra, rb;
                bool ha = results.TryGetValue(a.Name, out ra);
                bool hb = results.TryGetValue(b.Name, out rb);
                int la = ha ? ra.LossPercent : 101;
                int lb = hb ? rb.LossPercent : 101;
                if (la != lb) return la.CompareTo(lb);
                int da = (ha && ra.AvgDelay > 0) ? ra.AvgDelay : int.MaxValue;
                int db = (hb && rb.AvgDelay > 0) ? rb.AvgDelay : int.MaxValue;
                if (da != db) return da.CompareTo(db);
                int ia, ib;
                originalIndex.TryGetValue(a.Name, out ia);
                originalIndex.TryGetValue(b.Name, out ib);
                return ia.CompareTo(ib);
            });

            NodeInfo best = null;
            NodeStabilityResult bestResult = null;
            foreach (NodeInfo n in ordered)
            {
                NodeStabilityResult r;
                if (!results.TryGetValue(n.Name, out r)) continue;
                if (r.Successes <= 0) continue;
                if (bestResult == null
                    || r.LossPercent < bestResult.LossPercent
                    || (r.LossPercent == bestResult.LossPercent && r.AvgDelay < bestResult.AvgDelay))
                {
                    best = n;
                    bestResult = r;
                }
            }

            string selectName = best != null ? best.Name : selectedNodeName;
            nodeList.BeginUpdate();
            try
            {
                nodeList.Items.Clear();
                foreach (NodeInfo n in ordered) nodeList.Items.Add(n);
            }
            finally
            {
                nodeList.EndUpdate();
            }
            int pick = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].Name == selectName) { pick = i; break; }
            }
            nodeList.SelectedIndex = pick;
            selectedNodeName = ordered[pick].Name;
            nodeList.Invalidate();

            if (best == null || bestResult == null)
            {
                SetTestStatus("探测完成：所有节点均超时，未切换当前节点", Ui.Danger);
                Program.Log("stability result: no reachable node");
                return;
            }

            Program.Log("stability result: best=" + best.Name + " | loss=" + bestResult.LossPercent
                + "% | avg=" + bestResult.AvgDelay + "ms | ok=" + bestResult.Successes + "/" + bestResult.Attempts);
            SetStatus("已按丢包率从低到高排序，已自动选中", Ui.Success);
            SetTestStatus("最稳定：" + best.Name + " · 丢包 " + bestResult.LossPercent + "% · 延迟 " + bestResult.AvgDelay + " ms · 点确定生效",
                bestResult.LossPercent == 0 ? Ui.Success : Color.FromArgb(217, 119, 6));
        }

        private void BrowseMihomo()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择 mihomo 内核";
                dlg.Filter = "mihomo (mihomo.exe;verge-mihomo.exe)|mihomo.exe;verge-mihomo.exe|Executable (*.exe)|*.exe";
                string cur = mihomoInput.Text.Trim().Trim('"');
                if (File.Exists(cur))
                {
                    try { dlg.InitialDirectory = Path.GetDirectoryName(cur); } catch { }
                }
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    mihomoInput.Text = dlg.FileName;
                }
            }
        }

        private static bool TryParsePort(string text, out int port)
        {
            port = 0;
            string s = (text ?? "").Trim();
            if (s.Length == 0 || s.Length > 5) return false;
            if (!int.TryParse(s, out port)) return false;
            return port >= 1024 && port <= 65535;
        }

        private void Accept()
        {
            if (busy || testing) return;

            string url = subscriptionInput.Text.Trim();
            if (url.Length > 0 && url != currentSubscriptionUrl)
            {
                SetStatus("订阅链接已修改，请先点击「导入」", Ui.Danger);
                return;
            }
            NodeInfo selected = nodeList.SelectedItem as NodeInfo;
            if (selected == null)
            {
                SetStatus("请选择一个节点", Ui.Danger);
                return;
            }
            if (string.IsNullOrEmpty(currentProfilePath) || !File.Exists(currentProfilePath))
            {
                SetStatus("请先导入订阅", Ui.Danger);
                return;
            }

            string cacheErr;
            if (!string.Equals(Path.GetFullPath(currentProfilePath), Path.GetFullPath(NodeCore.CacheProfilePath), StringComparison.OrdinalIgnoreCase))
            {
                if (!NodeCore.CopyProfileToCache(currentProfilePath, out cacheErr))
                {
                    SetStatus(cacheErr, Ui.Danger);
                    return;
                }
            }

            string mihomo = mihomoInput.Text.Trim().Trim('"');
            if (string.IsNullOrEmpty(mihomo))
            {
                string merr;
                mihomo = NodeCore.ResolveMihomoPath(config, out merr);
            }
            if (string.IsNullOrEmpty(mihomo) || !File.Exists(mihomo))
            {
                SetStatus("找不到 mihomo 内核，请确认 mihomo.exe 与程序同目录", Ui.Danger);
                return;
            }

            int nodePort;
            int controllerPort;
            if (!TryParsePort(nodePortInput.Text, out nodePort))
            {
                SetStatus("节点本地端口需为 1024–65535 之间的数字", Ui.Danger);
                return;
            }
            if (!TryParsePort(controllerPortInput.Text, out controllerPort))
            {
                SetStatus("内核控制端口需为 1024–65535 之间的数字", Ui.Danger);
                return;
            }
            if (nodePort == controllerPort)
            {
                SetStatus("节点本地端口不能和内核控制端口相同", Ui.Danger);
                return;
            }
            if (nodePort == config.listenPort)
            {
                SetStatus("节点本地端口不能和 relay 监听端口相同", Ui.Danger);
                return;
            }

            Config result = config.Clone();
            result.mode = "node";
            result.subscriptionUrl = url;
            result.profilePath = NodeCore.CacheProfilePath;
            result.mihomoPath = mihomo;
            result.nodeName = selected.Name;
            result.nodeListenPort = nodePort;
            result.nodeControllerPort = controllerPort;
            ResultConfig = result;
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;
                cp.ExStyle |= 0x00000080;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = DWMWCP_ROUND;
                int hr = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                if (hr != 0)
                {
                    using (GraphicsPath path = Ui.RoundRect(new Rectangle(0, 0, Width, Height), Ui.Px(14)))
                    {
                        Region = new Region(path);
                    }
                }
            }
            catch
            {
                using (GraphicsPath path = Ui.RoundRect(new Rectangle(0, 0, Width, Height), Ui.Px(14)))
                {
                    Region = new Region(path);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y <= Ui.Px(76))
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter && !(ActiveControl is NodeListBox) && !busy && !testing)
            {
                Accept();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            try { if (tips != null) { tips.Dispose(); tips = null; } } catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            using (GraphicsPath borderPath = Ui.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), Ui.Px(14)))
            using (Pen borderPen = new Pen(Ui.Border, 1f))
            {
                g.DrawPath(borderPen, borderPath);
            }

            try
            {
                if (Program.Logo != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(Program.Logo, new Rectangle(Ui.Px(28), Ui.Px(20), Ui.Px(42), Ui.Px(42)));
                }
                else if (Program.IconOn != null)
                {
                    using (Bitmap bmp = Program.IconOn.ToBitmap())
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(bmp, new Rectangle(Ui.Px(28), Ui.Px(20), Ui.Px(42), Ui.Px(42)));
                    }
                }
            }
            catch { }

            DrawText(g, "Eazy Relay", Ui.FontTitle, Ui.Text, 82, 19);
            DrawText(g, "独立节点 · 订阅链接导入 · 丢包 / 延迟稳定优选", Ui.FontSmall, Ui.TextSecondary, 83, 48);

            DrawText(g, "订阅链接", Ui.FontNormal, Ui.Text, 28, 96);
            if (!string.IsNullOrEmpty(statusText))
            {
                DrawTextEllipsis(g, statusText, Ui.FontSmall, statusColor, 28, 164, 504);
            }

            DrawText(g, "节点", Ui.FontNormal, Ui.Text, 28, 194);

            int nameLeft, nameRight, typeLeft, lossLeft, lossRight, latencyLeft, contentRight;
            nodeList.GetLayout(out nameLeft, out nameRight, out typeLeft, out lossLeft, out lossRight,
                out latencyLeft, out contentRight);
            DrawTextRight(g, "类型", Ui.FontSmall, Ui.TextMuted, nodeList.Left + typeLeft, 220, lossLeft - typeLeft);
            DrawTextRight(g, "丢包率", Ui.FontSmall, Ui.TextMuted, nodeList.Left + lossLeft, 220, lossRight - lossLeft);
            DrawTextRight(g, "延迟", Ui.FontSmall, Ui.TextMuted, nodeList.Left + latencyLeft, 220, contentRight - latencyLeft);

            using (GraphicsPath listPath = Ui.RoundRect(new Rectangle(Ui.Px(28), Ui.Px(242), Ui.Px(504), Ui.Px(216)), Ui.Px(9)))
            using (Pen listPen = new Pen(Ui.Border, 1f))
            {
                g.DrawPath(listPen, listPath);
            }

            DrawText(g, "内核", Ui.FontNormal, Ui.Text, 28, 474);
            DrawText(g, "默认使用程序目录的 mihomo.exe", Ui.FontSmall, Ui.TextSecondary, 28, 540);

            DrawText(g, "节点本地端口", Ui.FontNormal, Ui.Text, 28, 568);
            DrawText(g, "内核控制端口", Ui.FontNormal, Ui.Text, 352, 568);

            if (!string.IsNullOrEmpty(testStatusText))
            {
                DrawTextEllipsis(g, testStatusText, Ui.FontSmall, testStatusColor, 28, 642, 504);
            }
        }

        private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
        {
            TextRenderer.DrawText(
                g, text, font, new Point(Ui.Px(x), Ui.Px(y)), color,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        private static void DrawTextEllipsis(Graphics g, string text, Font font, Color color, float x, float y, float width)
        {
            Rectangle r = new Rectangle(Ui.Px(x), Ui.Px(y), Ui.Px(width), Ui.Px(20));
            TextRenderer.DrawText(
                g, text ?? "", font, r, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        private static void DrawTextRight(Graphics g, string text, Font font, Color color, int x, float y, int width)
        {
            Rectangle r = new Rectangle(x, Ui.Px(y), width, Ui.Px(20));
            TextRenderer.DrawText(
                g, text ?? "", font, r, color,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }
}
