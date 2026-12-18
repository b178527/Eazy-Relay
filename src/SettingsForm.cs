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
    internal sealed class SettingsForm : Form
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

        private readonly Config initialConfig;

        private SegmentedControl modeSeg;
        private InputBox listenInput;
        private ModernButton copyBtn;
        private InputBox proxyHostInput;
        private InputBox proxyPortInput;
        private InputBox targetHostInput;
        private InputBox targetPortInput;
        private ModernButton nodeButton;
        private ToggleSwitch autoStartToggle;
        private ModernButton testBtn;
        private ModernButton cancelBtn;
        private ModernButton saveBtn;
        private CloseButton closeBtn;

        private string hintText = "";
        private string hintUrl = "";
        private string statusText = "";
        private Color statusColor = Ui.TextSecondary;
        private bool testing;
        private string nodeName = "";
        private string subscriptionUrl = "";
        private string profilePath = "";
        private string mihomoPath = "";
        private int nodeListenPort = 8791;
        private int nodeControllerPort = 9098;
        private int nodeCount = -1;

        public SettingsForm(Config config)
        {
            initialConfig = config.Clone();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = Color.White;
            Font = Ui.FontNormal;
            Text = "Eazy Relay 设置";
            Icon = Program.IconOn;
            ClientSize = new Size(Ui.Px(480), Ui.Px(584));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            BuildControls();
            LoadConfig(initialConfig);
            Program.ConfigChanged += OnProgramConfigChanged;
        }

        private void OnProgramConfigChanged()
        {
            if (IsDisposed) return;
            try
            {
                int target = ModeIndex(Program.CurrentConfig);
                if (modeSeg.SelectedIndex != target)
                {
                    modeSeg.SelectedIndex = target;
                }
                nodeName = Program.CurrentConfig.nodeName ?? "";
                subscriptionUrl = Program.CurrentConfig.subscriptionUrl ?? "";
                profilePath = Program.CurrentConfig.profilePath ?? "";
                mihomoPath = Program.CurrentConfig.mihomoPath ?? "";
                nodeListenPort = Program.CurrentConfig.nodeListenPort;
                nodeControllerPort = Program.CurrentConfig.nodeControllerPort;
                nodeCount = CountNodes(Program.CurrentConfig);
                UpdateModeUi();
            }
            catch { }
        }

        private static int ModeIndex(Config cfg)
        {
            if (cfg.IsDirect) return 0;
            if (cfg.IsNode) return 2;
            return 1;
        }

        private static int CountNodes(Config cfg)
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
                if (p == null) return -1;
                string err;
                List<NodeInfo> nodes = NodeCore.LoadNodesFromFile(p, out err);
                return nodes == null ? -1 : nodes.Count;
            }
            catch { return -1; }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Program.ConfigChanged -= OnProgramConfigChanged;
            base.OnFormClosed(e);
        }

        private void BuildControls()
        {
            modeSeg = new SegmentedControl(new string[] { "直连模式", "代理模式", "独立节点" });
            modeSeg.SetBounds(Ui.Px(28), Ui.Px(96), Ui.Px(424), Ui.Px(42));
            modeSeg.TabIndex = 0;
            modeSeg.SelectedIndexChanged += delegate
            {
                UpdateModeUi();
                ClearStatus();
            };
            Controls.Add(modeSeg);

            listenInput = new InputBox();
            listenInput.DigitsOnly = true;
            listenInput.MaxLength = 5;
            listenInput.SetBounds(Ui.Px(28), Ui.Px(212), Ui.Px(140), Ui.Px(38));
            listenInput.TabIndex = 1;
            listenInput.TextChanged += delegate
            {
                UpdateHint();
                ClearStatus();
            };
            Controls.Add(listenInput);

            copyBtn = new ModernButton();
            copyBtn.ButtonKind = ModernButton.Kind.Ghost;
            copyBtn.Text = "复制";
            copyBtn.SetBounds(Ui.Px(410), Ui.Px(217), Ui.Px(44), Ui.Px(28));
            copyBtn.TabIndex = 12;
            copyBtn.Click += delegate { CopyClientAddress(); };
            Controls.Add(copyBtn);

            proxyHostInput = new InputBox();
            proxyHostInput.MaxLength = 120;
            proxyHostInput.SetBounds(Ui.Px(28), Ui.Px(292), Ui.Px(260), Ui.Px(38));
            proxyHostInput.TabIndex = 2;
            proxyHostInput.TextChanged += delegate { ClearStatus(); };
            Controls.Add(proxyHostInput);

            proxyPortInput = new InputBox();
            proxyPortInput.DigitsOnly = true;
            proxyPortInput.MaxLength = 5;
            proxyPortInput.SetBounds(Ui.Px(312), Ui.Px(292), Ui.Px(118), Ui.Px(38));
            proxyPortInput.TabIndex = 3;
            proxyPortInput.TextChanged += delegate { ClearStatus(); };
            Controls.Add(proxyPortInput);

            targetHostInput = new InputBox();
            targetHostInput.MaxLength = 120;
            targetHostInput.SetBounds(Ui.Px(28), Ui.Px(370), Ui.Px(260), Ui.Px(38));
            targetHostInput.TabIndex = 4;
            targetHostInput.TextChanged += delegate { ClearStatus(); };
            Controls.Add(targetHostInput);

            targetPortInput = new InputBox();
            targetPortInput.DigitsOnly = true;
            targetPortInput.MaxLength = 5;
            targetPortInput.SetBounds(Ui.Px(312), Ui.Px(370), Ui.Px(118), Ui.Px(38));
            targetPortInput.TabIndex = 5;
            targetPortInput.TextChanged += delegate { ClearStatus(); };
            Controls.Add(targetPortInput);

            nodeButton = new ModernButton();
            nodeButton.ButtonKind = ModernButton.Kind.Secondary;
            nodeButton.Text = "选择节点…";
            nodeButton.SetBounds(Ui.Px(306), Ui.Px(280), Ui.Px(146), Ui.Px(38));
            nodeButton.TabIndex = 11;
            nodeButton.Visible = false;
            nodeButton.Click += delegate { OpenNodeSettings(); };
            Controls.Add(nodeButton);

            autoStartToggle = new ToggleSwitch();
            autoStartToggle.SetBounds(Ui.Px(28), Ui.Px(438), Ui.Px(44), Ui.Px(24));
            autoStartToggle.TabIndex = 6;
            autoStartToggle.CheckedChanged += delegate { ClearStatus(); };
            Controls.Add(autoStartToggle);

            testBtn = new ModernButton();
            testBtn.ButtonKind = ModernButton.Kind.Ghost;
            testBtn.Text = "测试连接";
            testBtn.SetBounds(Ui.Px(28), Ui.Px(520), Ui.Px(110), Ui.Px(38));
            testBtn.TabIndex = 7;
            testBtn.Click += delegate { RunTest(); };
            Controls.Add(testBtn);

            cancelBtn = new ModernButton();
            cancelBtn.ButtonKind = ModernButton.Kind.Secondary;
            cancelBtn.Text = "取消";
            cancelBtn.SetBounds(Ui.Px(262), Ui.Px(520), Ui.Px(84), Ui.Px(38));
            cancelBtn.TabIndex = 8;
            cancelBtn.Click += delegate { Close(); };
            Controls.Add(cancelBtn);

            saveBtn = new ModernButton();
            saveBtn.ButtonKind = ModernButton.Kind.Primary;
            saveBtn.Text = "保存";
            saveBtn.SetBounds(Ui.Px(356), Ui.Px(520), Ui.Px(96), Ui.Px(38));
            saveBtn.TabIndex = 9;
            saveBtn.Click += delegate { Save(); };
            Controls.Add(saveBtn);

            closeBtn = new CloseButton();
            closeBtn.SetBounds(Ui.Px(422), Ui.Px(26), Ui.Px(30), Ui.Px(30));
            closeBtn.TabIndex = 10;
            Controls.Add(closeBtn);
        }

        private void LoadConfig(Config cfg)
        {
            modeSeg.SelectedIndex = ModeIndex(cfg);
            listenInput.Text = cfg.listenPort.ToString();
            proxyHostInput.Text = cfg.proxyHost;
            proxyPortInput.Text = cfg.proxyPort.ToString();
            targetHostInput.Text = cfg.targetHost;
            targetPortInput.Text = cfg.targetPort.ToString();
            autoStartToggle.Checked = cfg.autoStart;
            nodeName = cfg.nodeName ?? "";
            subscriptionUrl = cfg.subscriptionUrl ?? "";
            profilePath = cfg.profilePath ?? "";
            mihomoPath = cfg.mihomoPath ?? "";
            nodeListenPort = cfg.nodeListenPort;
            nodeControllerPort = cfg.nodeControllerPort;
            nodeCount = CountNodes(cfg);
            UpdateModeUi();
            UpdateHint();
        }

        private void UpdateModeUi()
        {
            bool proxy = modeSeg.SelectedIndex == 1;
            bool node = modeSeg.SelectedIndex == 2;
            proxyHostInput.Visible = proxy;
            proxyPortInput.Visible = proxy;
            proxyHostInput.SetInteractive(proxy);
            proxyPortInput.SetInteractive(proxy);
            nodeButton.Visible = node;
            Invalidate();
        }

        private void UpdateHint()
        {
            string p = listenInput.Text.Trim();
            int port;
            bool valid = int.TryParse(p, out port) && port >= 1024 && port <= 65535;
            string shown = valid ? port.ToString() : "____";
            hintText = "客户端地址  http://127.0.0.1:" + shown + "/v1";
            hintUrl = valid ? "http://127.0.0.1:" + port + "/v1" : "";
            if (copyBtn != null)
            {
                copyBtn.Enabled = valid;
                Size textSize = TextRenderer.MeasureText(
                    hintText, Ui.FontSmall, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                copyBtn.SetBounds(
                    Ui.Px(180) + textSize.Width + Ui.Px(6),
                    Ui.Px(217), Ui.Px(44), Ui.Px(28));
            }
            Invalidate();
        }

        private void CopyClientAddress()
        {
            if (string.IsNullOrEmpty(hintUrl))
            {
                SetStatus("请先输入有效的监听端口", Ui.Danger);
                return;
            }
            try
            {
                Clipboard.SetText(hintUrl);
                SetStatus("已复制客户端地址：" + hintUrl, Ui.Success);
            }
            catch (Exception ex)
            {
                SetStatus("复制失败：" + ex.Message, Ui.Danger);
            }
        }

        private void SetStatus(string text, Color color)
        {
            statusText = text ?? "";
            statusColor = color;
            Invalidate();
        }

        private void ClearStatus()
        {
            if (testing) return;
            if (statusText.Length == 0) return;
            statusText = "";
            Invalidate();
        }

        private static bool TryParsePort(string text, int min, int max, out int port)
        {
            port = 0;
            string s = (text ?? "").Trim();
            if (s.Length == 0 || s.Length > 5) return false;
            if (!int.TryParse(s, out port)) return false;
            return port >= min && port <= max;
        }

        private Config BuildConfigFromFields(out string error)
        {
            error = null;
            Config cfg = Program.CurrentConfig.Clone();
            int modeIdx = modeSeg.SelectedIndex;
            bool proxy = modeIdx == 1;
            bool node = modeIdx == 2;
            cfg.mode = modeIdx == 0 ? "direct" : (modeIdx == 1 ? "proxy" : "node");

            int listenPort;
            if (!TryParsePort(listenInput.Text, 1024, 65535, out listenPort))
            {
                error = "监听端口需为 1024–65535 之间的数字";
                return null;
            }
            cfg.listenPort = listenPort;

            string ph = ConfigStore.CleanHost(proxyHostInput.Text);
            int pp;
            if (proxy)
            {
                if (string.IsNullOrEmpty(ph))
                {
                    error = "请填写代理服务器地址";
                    return null;
                }
                if (!TryParsePort(proxyPortInput.Text, 1, 65535, out pp))
                {
                    error = "代理端口需为 1–65535 之间的数字";
                    return null;
                }
                cfg.proxyHost = ph;
                cfg.proxyPort = pp;
            }
            else
            {
                if (!string.IsNullOrEmpty(ph)) cfg.proxyHost = ph;
                if (TryParsePort(proxyPortInput.Text, 1, 65535, out pp)) cfg.proxyPort = pp;
            }

            string th = ConfigStore.CleanHost(targetHostInput.Text);
            if (string.IsNullOrEmpty(th))
            {
                error = "请填写目标站点域名";
                return null;
            }
            int tp;
            if (!TryParsePort(targetPortInput.Text, 1, 65535, out tp))
            {
                error = "目标端口需为 1–65535 之间的数字";
                return null;
            }
            cfg.targetHost = th;
            cfg.targetPort = tp;
            if (node)
            {
                if (string.IsNullOrEmpty(nodeName))
                {
                    error = "请先选择独立节点";
                    return null;
                }
                cfg.nodeName = nodeName;
                cfg.subscriptionUrl = subscriptionUrl;
                cfg.profilePath = profilePath;
                cfg.mihomoPath = mihomoPath;
                cfg.nodeListenPort = nodeListenPort;
                cfg.nodeControllerPort = nodeControllerPort;
            }
            cfg.autoStart = autoStartToggle.Checked;
            return cfg;
        }

        private void OpenNodeSettings()
        {
            Config tmp = Program.CurrentConfig.Clone();
            tmp.mode = "node";
            tmp.nodeName = nodeName;
            tmp.subscriptionUrl = subscriptionUrl;
            tmp.profilePath = profilePath;
            tmp.mihomoPath = mihomoPath;
            tmp.nodeListenPort = nodeListenPort;
            tmp.nodeControllerPort = nodeControllerPort;
            tmp.listenPort = Program.CurrentConfig.listenPort;

            using (NodeSettingsForm f = new NodeSettingsForm(tmp))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    nodeName = f.ResultConfig.nodeName;
                    subscriptionUrl = f.ResultConfig.subscriptionUrl;
                    profilePath = f.ResultConfig.profilePath;
                    mihomoPath = f.ResultConfig.mihomoPath;
                    nodeListenPort = f.ResultConfig.nodeListenPort;
                    nodeControllerPort = f.ResultConfig.nodeControllerPort;
                    nodeCount = CountNodes(f.ResultConfig);
                    ClearStatus();
                    Invalidate();
                }
            }
        }

        private void Save()
        {
            if (testing) return;
            string error;
            Config cfg = BuildConfigFromFields(out error);
            if (error != null)
            {
                SetStatus(error, Ui.Danger);
                return;
            }
            bool portChanged = cfg.listenPort != Program.CurrentConfig.listenPort;
            string applyError = Program.ApplyConfig(cfg);
            if (applyError != null)
            {
                SetStatus(applyError, Ui.Danger);
                return;
            }
            Program.Notify(portChanged
                ? "设置已保存，监听端口已切换为 " + cfg.listenPort + "（" + cfg.LocalBaseUrl + "）"
                : "设置已保存");
            Close();
        }

        private void RunTest()
        {
            if (testing) return;
            string error;
            Config cfg = BuildConfigFromFields(out error);
            if (error != null)
            {
                SetStatus(error, Ui.Danger);
                return;
            }
            testing = true;
            testBtn.Enabled = false;
            SetStatus("正在测试连接…", Ui.TextSecondary);

            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok;
                string message = Program.TestConnection(cfg, out ok);
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            testing = false;
                            if (IsDisposed) return;
                            testBtn.Enabled = true;
                            SetStatus(message, ok ? Ui.Success : Ui.Danger);
                        }));
                    }
                }
                catch { }
            });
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
                    ApplyRoundRegion();
                }
            }
            catch
            {
                ApplyRoundRegion();
            }
        }

        private void ApplyRoundRegion()
        {
            using (GraphicsPath path = Ui.RoundRect(new Rectangle(0, 0, Width, Height), Ui.Px(14)))
            {
                Region = new Region(path);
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
                Close();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                if (ActiveControl is ModernButton || ActiveControl is CloseButton)
                {
                    base.OnKeyDown(e);
                    return;
                }
                Save();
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

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            // outer border
            using (GraphicsPath borderPath = Ui.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), Ui.Px(14)))
            using (Pen borderPen = new Pen(Ui.Border, 1f))
            {
                g.DrawPath(borderPen, borderPath);
            }

            // header logo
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
                        Rectangle iconRect = new Rectangle(Ui.Px(28), Ui.Px(20), Ui.Px(42), Ui.Px(42));
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(bmp, iconRect);
                    }
                }
            }
            catch { }

            DrawText(g, "Eazy Relay", Ui.FontTitle, Ui.Text, 82, 19);
            DrawText(g, "本地模型代理 · v" + Program.Version, Ui.FontSmall, Ui.TextSecondary, 83, 48);

            int modeIdx = modeSeg != null ? modeSeg.SelectedIndex : 1;
            bool proxy = modeIdx == 1;
            bool node = modeIdx == 2;
            string desc = proxy ? "通过本地 HTTP 代理转发请求"
                : (node ? "使用订阅中的指定节点，独立内核" : "直接连接目标站点，不经过代理");
            DrawText(g, desc,
                Ui.FontSmall, Ui.TextSecondary, 28, 147);

            using (Pen line = new Pen(Color.FromArgb(243, 244, 246), 1f))
            {
                g.DrawLine(line, Ui.Px(28), Ui.Px(176), Width - Ui.Px(28), Ui.Px(176));
            }

            DrawText(g, "本地监听端口", Ui.FontNormal, Ui.Text, 28, 190);
            DrawText(g, hintText, Ui.FontSmall, Ui.TextSecondary, 180, 221);

            if (proxy)
            {
                DrawText(g, "代理服务器", Ui.FontNormal, Ui.Text, 28, 270);
                DrawText(g, ":", Ui.FontNormal, Ui.Text, 295, 299);
            }
            else if (node)
            {
                DrawText(g, "独立节点", Ui.FontNormal, Ui.Text, 28, 270);
                string nodeLabel = string.IsNullOrEmpty(nodeName) ? "未选择节点（点击右侧按钮）" : nodeName;
                DrawTextEllipsis(g, nodeLabel, Ui.FontNormal,
                    string.IsNullOrEmpty(nodeName) ? Ui.TextMuted : Ui.Text,
                    28, 292, 268);
                string sub = string.IsNullOrEmpty(profilePath)
                    ? "点击右侧按钮导入订阅链接"
                    : (string.IsNullOrEmpty(subscriptionUrl)
                        ? ("本地订阅" + (nodeCount > 0 ? " · " + nodeCount + " 个节点" : ""))
                        : ("订阅已导入" + (nodeCount > 0 ? " · " + nodeCount + " 个节点" : "") + " · 可更换节点"));
                DrawTextEllipsis(g, sub, Ui.FontSmall, Ui.TextSecondary, 28, 325, 420);
            }
            DrawText(g, "目标站点", Ui.FontNormal, Ui.Text, 28, 348);
            DrawText(g, ":", Ui.FontNormal, Ui.TextSecondary, 295, 377);

            DrawText(g, "开机自动启动", Ui.FontNormal, Ui.Text, 84, 430);
            DrawText(g, "登录 Windows 后自动在托盘运行", Ui.FontSmall, Ui.TextSecondary, 84, 451);

            if (!string.IsNullOrEmpty(statusText))
            {
                DrawText(g, statusText, Ui.FontNormal, statusColor, 28, 486);
            }
        }

        private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
        {
            TextRenderer.DrawText(
                g,
                text,
                font,
                new Point(Ui.Px(x), Ui.Px(y)),
                color,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        private static void DrawTextEllipsis(Graphics g, string text, Font font, Color color, float x, float y, float width)
        {
            Rectangle r = new Rectangle(Ui.Px(x), Ui.Px(y), Ui.Px(width), Ui.Px(22));
            TextRenderer.DrawText(
                g,
                text ?? "",
                font,
                r,
                color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }
}
