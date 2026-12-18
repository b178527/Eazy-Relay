using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace EasyNetRelay
{
    internal static class Ui
    {
        public static float Dpi = 1f;

        public static readonly Color Text = Color.FromArgb(17, 24, 39);
        public static readonly Color TextSecondary = Color.FromArgb(107, 114, 128);
        public static readonly Color TextMuted = Color.FromArgb(156, 163, 175);
        public static readonly Color Border = Color.FromArgb(229, 231, 235);
        public static readonly Color BorderStrong = Color.FromArgb(209, 213, 219);
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
        public static readonly Color AccentPressed = Color.FromArgb(30, 64, 175);
        public static readonly Color AccentSoft = Color.FromArgb(239, 246, 255);
        public static readonly Color Danger = Color.FromArgb(220, 38, 38);
        public static readonly Color Success = Color.FromArgb(22, 163, 74);
        public static readonly Color Hover = Color.FromArgb(243, 244, 246);
        public static readonly Color Muted = Color.FromArgb(249, 250, 251);
        public static readonly Color SegBg = Color.FromArgb(243, 244, 246);

        public static readonly Font FontSmall = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font FontNormal = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font FontBold = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
        public static readonly Font FontInput = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font FontTitle = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Point);

        public static int Px(float logical)
        {
            return (int)Math.Round(logical * Dpi);
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int maxRadius = Math.Min(r.Width, r.Height) / 2;
            if (radius > maxRadius) radius = maxRadius;
            if (radius < 0) radius = 0;
            int d = radius * 2;
            if (d <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class ModernButton : Button
    {
        public enum Kind { Primary, Secondary, Ghost }

        public Kind ButtonKind { get; set; }
        private bool hover;
        private bool down;

        public ModernButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Color.Transparent;
            Font = Ui.FontNormal;
            Cursor = Cursors.Hand;
            TabStop = true;
            UseVisualStyleBackColor = false;
            ButtonKind = Kind.Primary;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            down = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            down = true;
            Invalidate();
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            down = false;
            Invalidate();
            base.OnMouseUp(mevent);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBg = (Parent != null) ? Parent.BackColor : Color.White;
            g.Clear(parentBg);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color bg;
            Color fg;
            Color border = Color.Transparent;

            if (ButtonKind == Kind.Primary)
            {
                bg = !Enabled ? Color.FromArgb(147, 197, 253)
                    : down ? Ui.AccentPressed
                    : hover ? Ui.AccentHover
                    : Ui.Accent;
                fg = Color.White;
            }
            else if (ButtonKind == Kind.Secondary)
            {
                bg = !Enabled ? Ui.Muted
                    : down ? Ui.Border
                    : hover ? Ui.Hover
                    : Color.White;
                fg = Ui.Text;
                border = Ui.Border;
            }
            else
            {
                bg = down ? Color.FromArgb(219, 234, 254)
                    : hover ? Ui.AccentSoft
                    : Color.Transparent;
                fg = Ui.Accent;
            }

            using (GraphicsPath path = Ui.RoundRect(r, Ui.Px(8)))
            {
                if (bg != Color.Transparent)
                {
                    using (SolidBrush b = new SolidBrush(bg))
                    {
                        g.FillPath(b, path);
                    }
                }
                if (border != Color.Transparent)
                {
                    using (Pen p = new Pen(border, 1f))
                    {
                        g.DrawPath(p, path);
                    }
                }
            }

            TextRenderer.DrawText(
                g,
                Text,
                Font,
                r,
                Enabled ? fg : Color.FromArgb(156, 163, 175),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    internal sealed class InputBox : Control
    {
        private readonly TextBox textBox;
        private bool interactive = true;
        private bool digitsOnly;

        public InputBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            TabStop = false;

            textBox = new TextBox();
            textBox.BorderStyle = BorderStyle.None;
            textBox.AutoSize = false;
            textBox.Font = Ui.FontInput;
            textBox.BackColor = Color.White;
            textBox.ForeColor = Ui.Text;
            textBox.TabStop = true;
            textBox.GotFocus += delegate { Invalidate(); };
            textBox.LostFocus += delegate { Invalidate(); };
            textBox.TextChanged += delegate
            {
                OnTextChanged(EventArgs.Empty);
                Invalidate();
            };
            textBox.KeyPress += delegate(object s, KeyPressEventArgs e)
            {
                if (digitsOnly && !char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar))
                {
                    e.Handled = true;
                }
            };
            textBox.MouseDown += delegate
            {
                if (!interactive)
                {
                    // Let the click pass through without showing a caret.
                    textBox.Enabled = false;
                }
            };
            Controls.Add(textBox);
        }

        public override string Text
        {
            get { return textBox.Text; }
            set
            {
                string v = value ?? "";
                if (textBox.Text != v)
                {
                    textBox.Text = v;
                }
            }
        }

        public bool DigitsOnly
        {
            get { return digitsOnly; }
            set { digitsOnly = value; }
        }

        public int MaxLength
        {
            get { return textBox.MaxLength; }
            set { textBox.MaxLength = value; }
        }

        public bool Interactive
        {
            get { return interactive; }
        }

        public void SetInteractive(bool value)
        {
            interactive = value;
            textBox.Enabled = value;
            textBox.TabStop = value;
            textBox.BackColor = value ? Color.White : Ui.Muted;
            textBox.ForeColor = value ? Ui.Text : Ui.TextMuted;
            Cursor = value ? Cursors.IBeam : Cursors.Default;
            Invalidate();
        }

        public void FocusInput()
        {
            if (interactive)
            {
                textBox.Focus();
                textBox.SelectAll();
            }
        }

        public bool IsFocused
        {
            get { return textBox.Focused; }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutTextBox();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            LayoutTextBox();
        }

        private void LayoutTextBox()
        {
            if (textBox == null) return;
            int padX = Ui.Px(12);
            int textHeight = Math.Max(Ui.Px(18), TextRenderer.MeasureText("Ag", Ui.FontInput).Height);
            int top = (Height - textHeight) / 2;
            textBox.SetBounds(padX, top, Math.Max(10, Width - padX * 2), textHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBg = (Parent != null) ? Parent.BackColor : Color.White;
            g.Clear(parentBg);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = interactive ? Color.White : Ui.Muted;
            Color border = !interactive ? Ui.Border : (textBox.Focused ? Ui.Accent : Ui.BorderStrong);
            float borderWidth = textBox.Focused ? 1.6f : 1f;

            using (GraphicsPath path = Ui.RoundRect(r, Ui.Px(8)))
            using (SolidBrush b = new SolidBrush(fill))
            {
                g.FillPath(b, path);
                using (Pen p = new Pen(border, borderWidth))
                {
                    g.DrawPath(p, path);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (interactive)
            {
                textBox.Focus();
            }
        }
    }

    internal sealed class SegmentedControl : Control
    {
        private readonly string[] items;
        private int selectedIndex;
        private int hoverIndex = -1;

        public event EventHandler SelectedIndexChanged;

        public SegmentedControl(string[] labels)
        {
            items = labels;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.White;
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Ui.FontNormal;
        }

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                int v = Math.Max(0, Math.Min(items.Length - 1, value));
                if (v != selectedIndex)
                {
                    selectedIndex = v;
                    Invalidate();
                    EventHandler h = SelectedIndexChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        private int SegmentAt(Point p)
        {
            int segW = Width / items.Length;
            int idx = p.X / Math.Max(1, segW);
            if (idx < 0) idx = 0;
            if (idx >= items.Length) idx = items.Length - 1;
            return idx;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = SegmentAt(e.Location);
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

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                SelectedIndex = SegmentAt(e.Location);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                SelectedIndex = (selectedIndex == 0) ? 1 : 0;
                e.Handled = true;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBg = (Parent != null) ? Parent.BackColor : Color.White;
            g.Clear(parentBg);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Ui.RoundRect(r, Ui.Px(10)))
            using (SolidBrush b = new SolidBrush(Ui.SegBg))
            {
                g.FillPath(b, path);
            }

            int segW = Width / items.Length;
            int inset = Ui.Px(3);
            for (int i = 0; i < items.Length; i++)
            {
                Rectangle seg = new Rectangle(i * segW, 0, segW, Height);
                Rectangle inner = new Rectangle(seg.X + inset, seg.Y + inset, seg.Width - inset * 2, seg.Height - inset * 2);
                bool selected = (i == selectedIndex);
                if (selected)
                {
                    using (GraphicsPath pth = Ui.RoundRect(inner, Ui.Px(8)))
                    using (SolidBrush sb = new SolidBrush(Color.White))
                    {
                        g.FillPath(sb, pth);
                        using (Pen p = new Pen(Ui.Border, 1f))
                        {
                            g.DrawPath(p, pth);
                        }
                    }
                }
                Color fg = selected ? Ui.Text : (i == hoverIndex ? Ui.Text : Ui.TextSecondary);
                Font f = selected ? Ui.FontBold : Ui.FontNormal;
                TextRenderer.DrawText(
                    g,
                    items[i],
                    f,
                    inner,
                    fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }
    }

    internal sealed class ToggleSwitch : Control
    {
        private bool isChecked;
        private bool hover;

        public event EventHandler CheckedChanged;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.White;
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked != value)
                {
                    isChecked = value;
                    Invalidate();
                    EventHandler h = CheckedChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                Checked = !Checked;
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space)
            {
                Checked = !Checked;
                e.Handled = true;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBg = (Parent != null) ? Parent.BackColor : Color.White;
            g.Clear(parentBg);

            Rectangle track = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = track.Height / 2;
            Color trackColor;
            Color borderColor;
            if (isChecked)
            {
                trackColor = hover ? Color.FromArgb(29, 78, 216) : Ui.Accent;
                borderColor = Color.FromArgb(37, 99, 235);
            }
            else
            {
                trackColor = hover ? Color.FromArgb(214, 220, 230) : Color.FromArgb(226, 232, 240);
                borderColor = Color.FromArgb(203, 213, 225);
            }

            using (GraphicsPath path = Ui.RoundRect(track, radius))
            using (SolidBrush b = new SolidBrush(trackColor))
            {
                g.FillPath(b, path);
                using (Pen border = new Pen(borderColor, 1f))
                {
                    g.DrawPath(border, path);
                }
            }

            int knobSize = Height - Ui.Px(4);
            int knobX = isChecked ? (Width - knobSize - Ui.Px(2)) : Ui.Px(2);
            int knobY = Ui.Px(2);
            Rectangle knob = new Rectangle(knobX, knobY, knobSize, knobSize);

            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(38, 15, 23, 42)))
            {
                g.FillEllipse(shadow, new Rectangle(knob.X, knob.Y + Ui.Px(1), knob.Width, knob.Height));
            }
            using (SolidBrush white = new SolidBrush(Color.White))
            {
                g.FillEllipse(white, knob);
            }
            using (Pen knobBorder = new Pen(Color.FromArgb(241, 245, 249), 1f))
            {
                g.DrawEllipse(knobBorder, new Rectangle(knob.X, knob.Y, knob.Width - 1, knob.Height - 1));
            }

            if (Focused)
            {
                using (GraphicsPath focusPath = Ui.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), radius))
                using (Pen focusPen = new Pen(Color.FromArgb(147, 197, 253), 2f))
                {
                    g.DrawPath(focusPen, focusPath);
                }
            }
        }
    }

    internal sealed class CloseButton : Control
    {
        private bool hover;

        public CloseButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.White;
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleName = "关闭";
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                FindForm().Close();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Color.White);
            if (hover)
            {
                using (GraphicsPath path = Ui.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), Ui.Px(6)))
                using (SolidBrush b = new SolidBrush(Ui.Hover))
                {
                    g.FillPath(b, path);
                }
            }
            int pad = Ui.Px(9);
            int size = Math.Min(Width, Height) - pad * 2;
            int cx = Width / 2;
            int cy = Height / 2;
            int half = size / 2;
            using (Pen p = new Pen(hover ? Ui.Text : Ui.TextSecondary, 1.6f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLine(p, cx - half, cy - half, cx + half, cy + half);
                g.DrawLine(p, cx + half, cy - half, cx - half, cy + half);
            }
        }
    }
}
