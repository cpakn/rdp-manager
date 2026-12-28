using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>Shared drawing helpers and icon glyphs (Segoe MDL2 Assets).</summary>
    internal static class Ui
    {
        public const string GAdd = "", GEdit = "", GDelete = "", GPlay = "",
                            GStop = "", GSettings = "", GLog = "", GClose = "";

        public static readonly bool HasIconFont = FontExists("Segoe MDL2 Assets");

        // Listing every installed font just to find one is slow.
        private static bool FontExists(string name)
        {
            try { using (var f = new FontFamily(name)) return f.Name == name; }
            catch (ArgumentException) { return false; }
        }

        public static readonly Font IconFont = HasIconFont ? new Font("Segoe MDL2 Assets", 10F) : null;
        public static readonly Font IconFontSmall = HasIconFont ? new Font("Segoe MDL2 Assets", 7.5F) : null;
        public static readonly Font Text = new Font("Segoe UI", 9.5F);
        public static readonly Font TextSemibold = new Font("Segoe UI Semibold", 9.5F);
        public static readonly Font TextSmall = new Font("Segoe UI", 8.5F);

        /// <summary>Status dot: filled, or just a ring while the state isn't known yet.</summary>
        public static void Dot(Graphics g, Color c, float cx, float cy, bool hollow = false)
        {
            if (hollow)
                using (var p = new Pen(c, 1.2f))
                    g.DrawEllipse(p, cx - 3.4f, cy - 3.4f, 6.8f, 6.8f);
            else
                using (var b = new SolidBrush(c))
                    g.FillEllipse(b, cx - 4, cy - 4, 8, 8);
        }
    }

    /// <summary>Dark colour table for context menus.</summary>
    internal sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Surface;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Theme.HoverBg;
        public override Color MenuItemSelected => Theme.HoverBg;
        public override Color MenuItemSelectedGradientBegin => Theme.HoverBg;
        public override Color MenuItemSelectedGradientEnd => Theme.HoverBg;
        public override Color MenuItemPressedGradientBegin => Theme.PressBg;
        public override Color MenuItemPressedGradientEnd => Theme.PressBg;
        public override Color ImageMarginGradientBegin => Theme.Surface;
        public override Color ImageMarginGradientMiddle => Theme.Surface;
        public override Color ImageMarginGradientEnd => Theme.Surface;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
    }

    /// <summary>Dark context-menu renderer; an item's Tag may hold a custom text colour (e.g. red for Delete).</summary>
    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled) e.TextColor = Theme.FgDisabled;
            else if (e.Item.Tag is Color c) e.TextColor = c;
            else e.TextColor = Theme.Fg;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new Pen(Theme.Border))
                e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
        }
    }

    internal static class Menus
    {
        /// <summary>Renders an MDL2 glyph to a 16×16 image for menu items.</summary>
        public static Image Glyph(string glyph, Color color)
        {
            if (!Ui.HasIconFont || glyph == null) return null;
            var bmp = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var b = new SolidBrush(color))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(glyph, Ui.IconFont, b, new RectangleF(0, 0, 16, 16), sf);
            }
            return bmp;
        }

        public static ContextMenuStrip Create()
        {
            return new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                BackColor = Theme.Surface,
                ForeColor = Theme.Fg,
                Font = Ui.Text,
                ShowImageMargin = true,
                Padding = new Padding(2, 4, 2, 4)
            };
        }

        public static ToolStripMenuItem Item(string text, string glyph, Action onClick, bool enabled = true, Color? color = null)
        {
            var it = new ToolStripMenuItem(text)
            {
                Image = Glyph(glyph, color ?? Theme.FgIcon),
                Enabled = enabled,
                Padding = new Padding(4, 3, 4, 3)
            };
            if (color.HasValue) it.Tag = color.Value;
            it.Click += (s, e) => onClick();
            return it;
        }
    }

    /// <summary>Base for the small owner-drawn controls.</summary>
    internal abstract class FlatControl : Control
    {
        protected bool Hover, Down;

        protected FlatControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected const TextFormatFlags Centered =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        protected const TextFormatFlags LeftMiddle =
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
    }

    /// <summary>Toolbar button: icon + text, or icon only (text goes to the tooltip).</summary>
    internal sealed class ToolButton : FlatControl
    {
        private string _glyph;
        private bool _compact;

        public ToolButton(string glyph, string text, bool compact = false)
        {
            _glyph = Ui.HasIconFont ? glyph : null;
            _compact = compact && _glyph != null;
            Font = Ui.Text;
            Height = 30;
            BackColor = Theme.Surface;
            Text = text;
            Fit();
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Compact
        {
            get => _compact;
            set { value &= _glyph != null; if (_compact == value) return; _compact = value; Fit(); }
        }

        public void Set(string glyph, string text)
        {
            if (Text == text) return;
            if (Ui.HasIconFont) _glyph = glyph;
            Text = text;
            Fit();
        }

        private void Fit()
        {
            Width = _compact ? 34
                : 10 + (_glyph != null ? 22 : 0) + TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width + 10;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Enabled && Down ? Theme.PressBg : Enabled && Hover ? Theme.HoverBg : BackColor);
            Color fg = Enabled ? Theme.Fg : Theme.FgDisabled;
            Color icon = Enabled ? Theme.FgIcon : Theme.FgDisabled;
            if (_compact)
            {
                TextRenderer.DrawText(g, _glyph, Ui.IconFont, ClientRectangle, icon, Centered);
                return;
            }
            int x = 10;
            if (_glyph != null)
            {
                TextRenderer.DrawText(g, _glyph, Ui.IconFont, new Rectangle(x, 0, 16, Height), icon, Centered);
                x += 22;
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x, Height), fg, LeftMiddle);
        }
    }

    /// <summary>Small icon-only button for headers.</summary>
    internal sealed class IconButton : FlatControl
    {
        private string _glyph;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

        public IconButton(string glyph)
        {
            _glyph = glyph;
            Size = new Size(30, 28);
            BackColor = Theme.Surface2;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Enabled && Down ? Theme.PressBg : Enabled && Hover ? Theme.HoverBg : BackColor);
            TextRenderer.DrawText(e.Graphics, _glyph, Ui.IconFontSmall ?? Ui.Text, ClientRectangle,
                !Enabled ? Theme.FgDisabled : Hover ? Theme.Fg : Theme.FgIcon, Centered);
        }
    }

    /// <summary>
    /// Thin caption above a desktop: shown over each half in side-by-side mode and at the top of a
    /// detached window. Holds the server name, state and that desktop's own actions.
    /// </summary>
    internal sealed class PaneBar : FlatControl
    {
        public const int BarHeight = 28;
        private readonly ToolTip _tip = new ToolTip();
        private readonly List<(IconButton button, Func<string> tip)> _tips = new List<(IconButton, Func<string>)>();
        private string _state = "";
        private Color _dot = Theme.Idle;
        private bool _active = true;

        public PaneBar() { Height = BarHeight; BackColor = Theme.Surface; Font = Ui.Text; }

        /// <summary>Buttons are laid out right-to-left in the order they are added.</summary>
        public IconButton AddButton(string glyph, Func<string> tip, Action click)
        {
            var b = new IconButton(glyph) { Dock = DockStyle.Right, Width = 34, BackColor = BackColor };
            b.Click += (s, e) => click();
            _tips.Add((b, tip));
            _tip.SetToolTip(b, tip());
            Controls.Add(b);
            b.BringToFront();      // front = docked last = further to the left
            return b;
        }

        /// <summary>Refresh the tooltips after the interface language has changed.</summary>
        public void Retranslate()
        {
            foreach (var (b, tip) in _tips) _tip.SetToolTip(b, tip());
        }

        public void SetInfo(string name, string state, Color dot, bool active)
        {
            if (Text == name && _state == state && _dot == dot && _active == active) return;
            Text = name; _state = state; _dot = dot; _active = active;
            BackColor = active ? Theme.HoverBg : Theme.Surface;
            foreach (Control c in Controls) c.BackColor = BackColor;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.Dot(g, _dot, 14, Height / 2f);
            int right = Controls.Count == 0 ? Width : Controls.Cast<Control>().Min(c => c.Left);
            int w = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            int x = 26;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Math.Max(0, right - x - 6), Height),
                _active ? Theme.Fg : Theme.FgDim, LeftMiddle);
            x += w + 12;
            if (_state.Length > 0 && x < right - 40)
                TextRenderer.DrawText(g, _state, Ui.TextSmall, new Rectangle(x, 0, right - x - 6, Height), Theme.FgDim, LeftMiddle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Top-layout tab: status dot, name, × when the session is open.</summary>
    internal sealed class SessionTab : FlatControl
    {
        private bool _hoverClose;
        private readonly bool _active, _closable, _hollow;
        private readonly Color _dot;

        public string ConnectionId { get; }
        public event EventHandler TabClicked;
        public event EventHandler CloseClicked;

        public SessionTab(string connectionId, string text, bool active, bool closable, Color dot, bool hollow)
        {
            ConnectionId = connectionId;
            Text = text;
            _active = active; _closable = closable; _dot = dot; _hollow = hollow;
            Font = Ui.Text;
            Height = 32;
            Margin = Padding.Empty;
            BackColor = Theme.Surface2;
            int tw = TextRenderer.MeasureText(text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            Width = 28 + tw + (closable ? 32 : 14);
        }

        private Rectangle CloseRect => new Rectangle(Width - 25, (Height - 18) / 2, 18, 18);

        /// <summary>True when a press at this point is on the close cross (so it isn't a drag).</summary>
        public bool IsOnClose(Point p) => _closable && CloseRect.Contains(p);

        protected override void OnMouseLeave(EventArgs e) { _hoverClose = false; base.OnMouseLeave(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hc = IsOnClose(e.Location);
            if (hc != _hoverClose) { _hoverClose = hc; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_closable && (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && IsOnClose(e.Location))))
                CloseClicked?.Invoke(this, EventArgs.Empty);
            else if (e.Button == MouseButtons.Left)
                TabClicked?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_active ? Theme.SelBg : Hover ? Theme.RowHover : BackColor);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.Dot(g, _dot, 14, Height / 2f, _hollow);
            int right = _closable ? Width - 28 : Width - 6;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(26, 0, right - 26, Height),
                _active || _closable || Hover ? Theme.Fg : Theme.FgDim, LeftMiddle);
            if (_closable)
            {
                if (_hoverClose) using (var b = new SolidBrush(Theme.PressBg)) g.FillRectangle(b, CloseRect);
                TextRenderer.DrawText(g, Ui.HasIconFont ? Ui.GClose : "×", Ui.IconFontSmall ?? Font, CloseRect,
                    _hoverClose ? Theme.Fg : Theme.FgDim, Centered);
            }
        }
    }
}

namespace RdpManager
{
    /// <summary>Check box and radio button drawn for the dark theme (the system ones have white boxes).</summary>
    internal static class DarkToggle
    {
        public static void Paint(Graphics g, ButtonBase c, bool on, bool round, bool hover)
        {
            g.Clear(c.BackColor);
            var box = new Rectangle(1, (c.Height - 15) / 2, 14, 14);
            using (var fill = new SolidBrush(hover ? Theme.HoverBg : Theme.Surface))
            using (var pen = new Pen(on || hover ? Theme.FgDim : Theme.ButtonBorder))
            {
                if (round)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(fill, box); g.DrawEllipse(pen, box);
                    if (on) using (var b = new SolidBrush(Theme.Fg)) g.FillEllipse(b, box.X + 4, box.Y + 4, 6, 6);
                }
                else
                {
                    g.FillRectangle(fill, box); g.DrawRectangle(pen, box);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    if (on) using (var p = new Pen(Theme.Fg, 1.8f))
                        g.DrawLines(p, new[] { new PointF(box.X + 3, box.Y + 7), new PointF(box.X + 6, box.Y + 10.5f), new PointF(box.X + 11.5f, box.Y + 3.5f) });
                }
            }
            var text = new Rectangle(23, 0, c.Width - 23, c.Height);
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, c.Text, c.Font, text, c.Enabled ? c.ForeColor : Theme.FgDisabled, flags);
        }

        public static Size Measure(ButtonBase c)
        {
            var s = TextRenderer.MeasureText(c.Text, c.Font, Size.Empty, TextFormatFlags.NoPadding);
            return new Size(s.Width + 30, Math.Max(s.Height + 4, 20));
        }

        public static void Focus(Graphics g, Control c)
        {
            var s = TextRenderer.MeasureText(c.Text, c.Font, Size.Empty, TextFormatFlags.NoPadding);
            using (var p = new Pen(Theme.FgDim) { DashStyle = DashStyle.Dot })
                g.DrawLine(p, 23, c.Height - 2, 23 + s.Width, c.Height - 2);
        }
    }

    internal sealed class DarkCheckBox : CheckBox
    {
        private bool _hover;
        protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; base.OnMouseLeave(e); Invalidate(); }
        public override Size GetPreferredSize(Size proposed) => DarkToggle.Measure(this);
        protected override void OnPaint(PaintEventArgs e)
        {
            DarkToggle.Paint(e.Graphics, this, Checked, false, _hover);
            if (Focused && ShowFocusCues) DarkToggle.Focus(e.Graphics, this);
        }
    }

    internal sealed class DarkRadioButton : RadioButton
    {
        private bool _hover;
        protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; base.OnMouseLeave(e); Invalidate(); }
        public override Size GetPreferredSize(Size proposed) => DarkToggle.Measure(this);
        protected override void OnPaint(PaintEventArgs e)
        {
            DarkToggle.Paint(e.Graphics, this, Checked, true, _hover);
            if (Focused && ShowFocusCues) DarkToggle.Focus(e.Graphics, this);
        }
    }
}
