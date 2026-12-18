using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace EasyNetRelay
{
    internal sealed class MenuEntry
    {
        public string Text;
        public Action Action;
        public bool IsSeparator;
        public string Mode;
        public Rectangle Bounds;
        public Size TextSize;
    }

    internal sealed class MenuForm : Form
    {
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private readonly List<MenuEntry> entries = new List<MenuEntry>();
        private readonly Font menuFont;
        private int padLeft;
        private int padRight;
        private int checkArea;
        private int itemHeight;
        private int sepHeight;
        private int topPad;
        private int bottomPad;
        private int hoverIndex = -1;

        public MenuForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = Color.White;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer, true);

            menuFont = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
            BuildEntries();
            LayoutMenu();
        }

        private void BuildEntries()
        {
            entries.Add(new MenuEntry { Text = "设置...", Action = Program.OpenSettings });
            entries.Add(new MenuEntry { Text = "复制本地地址", Action = Program.CopyLocalAddress });
            entries.Add(new MenuEntry { Text = "打开日志", Action = Program.OpenLog });
            entries.Add(new MenuEntry { IsSeparator = true });
            entries.Add(new MenuEntry { Text = "直连模式", Mode = "direct", Action = delegate { Program.SetMode("direct"); } });
            entries.Add(new MenuEntry { Text = "代理模式", Mode = "proxy", Action = delegate { Program.SetMode("proxy"); } });
            entries.Add(new MenuEntry { Text = "独立节点", Mode = "node", Action = delegate { Program.SetMode("node"); } });
            entries.Add(new MenuEntry { IsSeparator = true });
            entries.Add(new MenuEntry { Text = "退出", Action = Program.ExitApp });
        }

        private void LayoutMenu()
        {
            padLeft = Ui.Px(22f);
            padRight = Ui.Px(16f);
            checkArea = Ui.Px(26f);
            itemHeight = Ui.Px(36f);
            sepHeight = Ui.Px(9f);
            topPad = Ui.Px(6f);
            bottomPad = Ui.Px(6f);

            int maxTextWidth = 0;
            TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            foreach (MenuEntry entry in entries)
            {
                if (entry.IsSeparator) continue;
                entry.TextSize = TextRenderer.MeasureText(entry.Text, menuFont, new Size(int.MaxValue, int.MaxValue), measureFlags);
                if (entry.TextSize.Width > maxTextWidth) maxTextWidth = entry.TextSize.Width;
            }

            int width = maxTextWidth + padLeft + padRight + checkArea;
            int y = topPad;
            foreach (MenuEntry entry in entries)
            {
                if (entry.IsSeparator)
                {
                    entry.Bounds = new Rectangle(0, y, width, sepHeight);
                    y += sepHeight;
                }
                else
                {
                    entry.Bounds = new Rectangle(0, y, width, itemHeight);
                    y += itemHeight;
                }
            }
            ClientSize = new Size(width, y + bottomPad);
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
                if (hr != 0) ApplyRoundRegion();
            }
            catch
            {
                ApplyRoundRegion();
            }
        }

        private void ApplyRoundRegion()
        {
            using (GraphicsPath path = Ui.RoundRect(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height), Ui.Px(10)))
            {
                Region = new Region(path);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.White);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (GraphicsPath borderPath = Ui.RoundRect(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), Ui.Px(10)))
            using (Pen borderPen = new Pen(Ui.Border, 1f))
            {
                g.DrawPath(borderPen, borderPath);
            }

            string currentMode = Program.CurrentConfig.IsDirect ? "direct"
                : (Program.CurrentConfig.IsNode ? "node" : "proxy");

            for (int i = 0; i < entries.Count; i++)
            {
                MenuEntry entry = entries[i];
                if (entry.IsSeparator)
                {
                    int y = entry.Bounds.Y + entry.Bounds.Height / 2;
                    using (Pen pen = new Pen(Color.FromArgb(235, 236, 240), 1f))
                    {
                        g.DrawLine(pen, 0, y, ClientSize.Width, y);
                    }
                    continue;
                }

                if (i == hoverIndex)
                {
                    Rectangle h = new Rectangle(
                        Ui.Px(5f),
                        entry.Bounds.Y + Ui.Px(2f),
                        ClientSize.Width - Ui.Px(10f),
                        entry.Bounds.Height - Ui.Px(4f));
                    using (GraphicsPath path = Ui.RoundRect(h, Ui.Px(7f)))
                    using (SolidBrush brush = new SolidBrush(Ui.Hover))
                    {
                        g.FillPath(brush, path);
                    }
                }

                Point textPoint = new Point(padLeft, entry.Bounds.Y + (entry.Bounds.Height - entry.TextSize.Height) / 2);
                TextRenderer.DrawText(
                    g,
                    entry.Text,
                    menuFont,
                    textPoint,
                    Ui.Text,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                bool checkedItem = entry.Mode != null && entry.Mode == currentMode;
                if (checkedItem)
                {
                    DrawCheck(g, entry.Bounds);
                }
            }
        }

        private void DrawCheck(Graphics g, Rectangle row)
        {
            float s = 6.5f * Ui.Dpi;
            float cx = ClientSize.Width - padRight - checkArea / 2f;
            float cy = row.Y + row.Height / 2f;
            PointF[] points = new PointF[]
            {
                new PointF(cx - s * 0.50f, cy + s * 0.05f),
                new PointF(cx - s * 0.12f, cy + s * 0.42f),
                new PointF(cx + s * 0.55f, cy - s * 0.38f)
            };
            using (Pen pen = new Pen(Ui.Text, 1.8f * Ui.Dpi))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, points);
            }
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                MenuEntry entry = entries[i];
                if (!entry.IsSeparator && entry.Bounds.Contains(p)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.Location);
            if (idx != hoverIndex)
            {
                hoverIndex = idx;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverIndex != -1)
            {
                hoverIndex = -1;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitTest(e.Location);
            if (idx >= 0 && entries[idx].Action != null)
            {
                Action act = entries[idx].Action;
                Close();
                act();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                if (hoverIndex >= 0 && entries[hoverIndex].Action != null)
                {
                    Action act = entries[hoverIndex].Action;
                    Close();
                    act();
                }
                e.Handled = true;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Close();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            SetForegroundWindow(Handle);
        }

        public void ShowAt(Point point)
        {
            Rectangle wa = Screen.FromPoint(point).WorkingArea;
            int x = point.X;
            int y = point.Y;
            if (x + Width > wa.Right) x = wa.Right - Width;
            if (y + Height > wa.Bottom) y = point.Y - Height;
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            Location = new Point(x, y);
            Show();
            Activate();
            SetForegroundWindow(Handle);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            try { menuFont.Dispose(); } catch { }
        }
    }
}
