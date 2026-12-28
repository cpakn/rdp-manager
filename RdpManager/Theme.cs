using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>Dark theme palette + helpers (dark title bar, recursive apply).</summary>
    internal static class Theme
    {
        // Neutral greys, the same family Explorer uses in dark mode. Colour is reserved for status.
        public static readonly Color Bg        = Color.FromArgb(32, 32, 32);
        public static readonly Color Surface   = Color.FromArgb(43, 43, 43);   // toolbar, status bar, menus
        public static readonly Color Surface2  = Color.FromArgb(32, 32, 32);   // server list, tab strip, inputs
        public static readonly Color SessionBg = Color.FromArgb(20, 20, 20);
        public static readonly Color Fg        = Color.FromArgb(232, 232, 232);
        public static readonly Color FgDim     = Color.FromArgb(158, 158, 158);
        public static readonly Color FgIcon    = Color.FromArgb(200, 200, 200);
        public static readonly Color FgDisabled = Color.FromArgb(102, 102, 102);
        public static readonly Color Border    = Color.FromArgb(60, 60, 60);
        public static readonly Color ButtonBg  = Color.FromArgb(51, 51, 51);
        public static readonly Color ButtonBorder = Color.FromArgb(82, 82, 82);
        public static readonly Color DefaultBg = Color.FromArgb(78, 78, 78);   // default button in a dialog
        public static readonly Color DefaultBorder = Color.FromArgb(120, 120, 120);
        public static readonly Color SelBg     = Color.FromArgb(62, 62, 62);
        public static readonly Color RowHover  = Color.FromArgb(43, 43, 43);
        public static readonly Color HoverBg   = Color.FromArgb(58, 58, 58);
        public static readonly Color PressBg   = Color.FromArgb(72, 72, 72);

        public static readonly Color Ok        = Color.FromArgb(98, 176, 96);
        public static readonly Color Busy      = Color.FromArgb(214, 164, 72);
        public static readonly Color Fail      = Color.FromArgb(222, 98, 90);
        public static readonly Color Idle      = Color.FromArgb(110, 110, 110);

        private static Icon _appIcon;

        /// <summary>The app icon (embedded app.ico), shared by all windows.</summary>
        public static Icon AppIcon
        {
            get
            {
                if (_appIcon == null)
                {
                    try
                    {
                        using (var s = typeof(Theme).Assembly.GetManifestResourceStream("RdpManager.app.ico"))
                            if (s != null) _appIcon = new Icon(s);
                    }
                    catch { }
                }
                return _appIcon;
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

        public static void DarkTitleBar(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            int on = 1;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref on, sizeof(int));
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        private static extern int SetPreferredAppMode(int mode);

        private static bool _darkMode;

        /// <summary>Dark scroll bars for list/text controls (Windows 10 1903+; silently ignored elsewhere).</summary>
        public static void DarkScrollBars(Control c)
        {
            void Set()
            {
                try
                {
                    if (!_darkMode) { _darkMode = true; if (Environment.OSVersion.Version.Build >= 18362) SetPreferredAppMode(2); }
                    SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
                }
                catch { }
            }
            if (c.IsHandleCreated) Set();
            c.HandleCreated += (s, e) => Set();
        }

        /// <summary>Style a flat dialog button; "primary" is the dialog's default action.</summary>
        public static void StyleButton(Button b, bool accent = false)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = accent ? DefaultBorder : ButtonBorder;
            b.BackColor = accent ? DefaultBg : ButtonBg;
            b.ForeColor = Fg;
            b.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(92, 92, 92) : HoverBg;
            b.FlatAppearance.MouseDownBackColor = PressBg;
            b.UseVisualStyleBackColor = false;
        }

        /// <summary>Apply dark colors to a container tree. Safe to call repeatedly.</summary>
        public static void Apply(Control root)
        {
            foreach (Control c in root.Controls)
            {
                switch (c)
                {
                    case Button btn:
                        if (btn.Tag as string != "styled") { StyleButton(btn); }
                        break;
                    case TextBox tb:
                        tb.BackColor = Surface2; tb.ForeColor = Fg; tb.BorderStyle = BorderStyle.FixedSingle;
                        break;
                    case ComboBox cb:
                        cb.BackColor = Surface2; cb.ForeColor = Fg; cb.FlatStyle = FlatStyle.Flat;
                        break;
                    case NumericUpDown nud:
                        nud.BackColor = Surface2; nud.ForeColor = Fg; nud.BorderStyle = BorderStyle.FixedSingle;
                        break;
                    case CheckBox chk:
                        chk.ForeColor = Fg; chk.BackColor = root.BackColor;
                        break;
                    case RadioButton rb:
                        rb.ForeColor = Fg; rb.BackColor = root.BackColor;
                        break;
                    case Label lbl:
                        lbl.ForeColor = Fg; lbl.BackColor = Color.Transparent;
                        break;
                    case ListBox lb:
                        lb.BackColor = Surface2; lb.ForeColor = Fg; lb.BorderStyle = BorderStyle.None;
                        break;
                    case Panel pnl:
                        if (pnl.BackColor == SystemColors.Control) pnl.BackColor = Bg;
                        break;
                    case GroupBox gb:
                        gb.ForeColor = Fg; gb.BackColor = Color.Transparent;
                        break;
                }
                if (c.HasChildren) Apply(c);
            }
        }
    }
}
