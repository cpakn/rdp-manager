using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RdpManager
{
    public sealed partial class MainForm : Form
    {
        private readonly AppConfig _cfg;
        private readonly Dictionary<string, RdpSession> _sessions = new Dictionary<string, RdpSession>();
        private string _activeId;
        private string _selectedId;

        // Layout controls (rebuilt on layout change)
        private Panel _body;
        private Panel _sessionHost;
        private BackdropControl _backdrop;
        private SplitContainer _split;
        private ListBox _list;
        private FlowLayoutPanel _tabStrip;
        private Label _statusLabel;
        private Label _sessionsLabel;
        private Label _listCaption;
        private IconButton _sidebarToggle;
        private ToolTip _tip;
        private int _hoverIndex = -1;

        private const int CollapsedSidebarWidth = 52;
        private const string GCollapse = "\uE76B", GExpand = "\uE76C";
        private const string GWindow = "\uE8A7", GReturn = "\uE8A0", GFull = "\uE740", GType = "\uE765",
                             GBeside = "\uE89A", GMenu = "\uE700";

        private Panel _bar;
        private ToolButton _btnAdd, _btnEdit, _btnDelete, _btnConnect;
        private ToolButton _btnBeside, _btnWindow, _btnType, _btnFull, _btnMenu;

        private readonly Reachability _reach;
        private readonly DragOut _drag;

        public MainForm()
        {
            _cfg = Store.Load();
            L.Use(_cfg.Language ?? UiLanguage.Auto);
            RdpSession.KeepAliveEnabled = _cfg.KeepSessionsAlive;
            RdpSession.Quality = _cfg.Quality;
            NativeRdp.CleanupTemp();   // leftovers from a previous run
            Shown += (s, e) =>
            {
                bool restoring = _cfg.RestoreSessions && _cfg.OpenSessionIds?.Count > 0;
                if (!restoring) RdpSession.WarmUp();
                RestoreOpenSessions();
            };
            _reach = new Reachability(() => WindowState == FormWindowState.Minimized
                ? Enumerable.Empty<RdpConnection>() : _cfg.Connections);
            _reach.Changed += OnReachChanged;
            InitForm();
            BuildToolbar();
            BuildStatusBar();

            _body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            Controls.Add(_body);
            _body.BringToFront();

            var sink = new Control { Size = new Size(1, 1), Location = new Point(-10, -10) };
            Controls.Add(sink);
            _drag = new DragOut(sink, HitTestDrop);
            _drag.Started += OnDragStarted;
            _drag.Dropped += OnDropped;
            InitPanes();

            BuildBody();

            if (_cfg.Connections.Count > 0)
                SetSelected(_cfg.Connections[0].Id);

            UpdateButtons();
            UpdateStatus();
            _reach.Enabled = _cfg.CheckReachability;
        }

        // ---------- Form chrome ----------

        private void InitForm()
        {
            Text = "RDP Manager";
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = new Font("Segoe UI", 9.5F);
            MinimumSize = new Size(760, 480);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Math.Max(760, _cfg.WindowWidth), Math.Max(480, _cfg.WindowHeight));
            if (_cfg.WindowMaximized) WindowState = FormWindowState.Maximized;

            HandleCreated += (s, e) => Theme.DarkTitleBar(Handle);
            FormClosing += OnClosing;

            // Drop an exported .rdpm file onto the window to import it.
            AllowDrop = true;
            DragEnter += (s, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Length == 1 &&
                    f[0].EndsWith(Transfer.Extension, StringComparison.OrdinalIgnoreCase))
                    e.Effect = DragDropEffects.Copy;
            };
            DragDrop += (s, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Length == 1)
                    BeginInvoke((Action)(() => { if (Transfer.ImportFile(this, _cfg, f[0])) AfterImport(); }));
            };
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            _cfg.WindowMaximized = WindowState == FormWindowState.Maximized;
            if (WindowState == FormWindowState.Normal)
            {
                _cfg.WindowWidth = ClientSize.Width;
                _cfg.WindowHeight = ClientSize.Height;
            }
            if (_split != null && _cfg.Layout == AppLayout.LeftList && !_cfg.SidebarCollapsed)
            {
                try { _cfg.SidebarWidth = _split.SplitterDistance; } catch { }
            }
            // Remember what was open, in the order it was opened, to reopen it next time.
            _cfg.OpenSessionIds = _sessions
                .Where(kv => kv.Value.State == SessionState.Connected || kv.Value.State == SessionState.Connecting)
                .Select(kv => kv.Key).ToList();
            _cfg.LastActiveId = _activeId;
            Store.Save(_cfg);

            // Disconnecting takes a moment; the user shouldn't have to watch it.
            Hide();
            foreach (var w in _windows.Values) w.Hide();
            _reach.Dispose();
            _drag.Dispose();
            foreach (var s in _sessions.Values)
            {
                s.Changed -= Session_Changed;
                try { s.Disconnect(); } catch { }
            }
        }

        // ---------- Toolbar ----------

        private void BuildToolbar()
        {
            _bar = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Surface };
            _tip = new ToolTip { InitialDelay = 400, ReshowDelay = 100 };

            _btnAdd = Tool(Ui.GAdd, L.T("Добавить", "Add"), L.T("Новый сервер", "New server"), AddConnection);
            _btnEdit = Tool(Ui.GEdit, L.T("Изменить", "Edit"), L.T("Изменить сервер", "Edit server"), EditConnection, compact: true);
            _btnDelete = Tool(Ui.GDelete, L.T("Удалить", "Delete"), L.T("Удалить сервер", "Delete server"), DeleteConnection, compact: true);
            _btnConnect = Tool(Ui.GPlay, L.T("Подключить", "Connect"), null, () =>
            {
                if (IsLive(_selectedId)) CloseSession(_selectedId); else ConnectOrActivate(_selectedId);
            });

            _btnBeside = Tool(GBeside, L.T("Рядом", "Side by side"), L.T("Показать два стола рядом", "Show two desktops side by side"), ToggleBeside);
            _btnWindow = Tool(GWindow, L.T("В окно", "To window"), L.T("Вынести стол в отдельное окно (или просто вытащите его из списка мышкой)", "Move the desktop to its own window (or just drag it out of the list)"), ToggleWindow);
            _btnType = Tool(GType, L.T("Ввести текст", "Type text"), L.T("Набрать текст на удалённом столе клавишами, если вставка не работает", "Type text on the remote desktop as keystrokes when pasting doesn't work"), () => TypeInto(_selectedId));
            _btnFull = Tool(GFull, L.T("Весь экран", "Full screen"), L.T("Открыть стол во весь экран", "Open the desktop in full screen"), () => FullScreen(_selectedId));
            _btnMenu = Tool(GMenu, L.T("Меню", "Menu"), L.T("Настройки, перенос серверов, лог", "Settings, server export and import, log"), ShowMainMenu, compact: true);

            _bar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border))
                {
                    e.Graphics.DrawLine(pen, 0, _bar.Height - 1, _bar.Width, _bar.Height - 1);
                    foreach (int x in _barLines) e.Graphics.DrawLine(pen, x, 11, x, _bar.Height - 12);
                }
            };
            _bar.Resize += (s, e) => LayoutBar();
            Controls.Add(_bar);
            LayoutBar();
        }

        private readonly List<int> _barLines = new List<int>();

        /// <summary>List actions on the left, actions for the desktop on the right; captions go away when it's tight.</summary>
        private void LayoutBar()
        {
            if (_btnMenu == null) return;
            var right = new[] { _btnBeside, _btnWindow, _btnType, _btnFull };
            foreach (var b in right) b.Compact = _bar.Width < 900;
            _barLines.Clear();
            int x = 6;
            foreach (var b in new[] { _btnAdd, _btnEdit, _btnDelete }) { b.Location = new Point(x, 5); x = b.Right; }
            _barLines.Add(x + 5);
            _btnConnect.Location = new Point(x + 11, 5);

            x = _bar.Width - 6 - _btnMenu.Width;
            _btnMenu.Location = new Point(x, 5);
            _barLines.Add(x - 6);
            x -= 12;
            foreach (var b in right.Reverse()) { x -= b.Width; b.Location = new Point(x, 5); }
            _bar.Invalidate();
        }

        private ToolButton Tool(string glyph, string text, string tip, Action onClick, bool compact = false)
        {
            var b = new ToolButton(glyph, text, compact);
            b.Click += (s, e) => onClick();
            if (tip != null) _tip.SetToolTip(b, tip);
            _bar.Controls.Add(b);
            return b;
        }

        private void ShowMainMenu()
        {
            var m = Menus.Create();
            m.Items.Add(Menus.Item(L.T("Настройки…", "Settings…"), Ui.GSettings, OpenSettings));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Menus.Item(L.T("Экспорт серверов…", "Export servers…"), "\uEDE1", () => Transfer.ExportUi(this, _cfg), _cfg.Connections.Count > 0));
            m.Items.Add(Menus.Item(L.T("Импорт серверов…", "Import servers…"), "\uE8B5", () => { if (Transfer.ImportUi(this, _cfg)) AfterImport(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Menus.Item(L.T("Показать лог", "Show log"), Ui.GLog, ShowLog));
            m.Closed += (s2, e2) => BeginInvoke((Action)m.Dispose);
            m.Show(_btnMenu, new Point(_btnMenu.Width, _btnMenu.Height), ToolStripDropDownDirection.BelowLeft);
        }

        private void BuildStatusBar()
        {
            var strip = new Panel { Dock = DockStyle.Bottom, Height = 24, BackColor = Theme.Surface };
            strip.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border))
                    e.Graphics.DrawLine(pen, 0, 0, strip.Width, 0);
            };
            _sessionsLabel = new Label
            {
                Dock = DockStyle.Right,
                Width = 220,
                TextAlign = ContentAlignment.MiddleRight,
                Padding = new Padding(0, 0, 12, 0),
                ForeColor = Theme.FgDim,
                Font = Ui.TextSmall,
                Text = ""
            };
            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 0, 0),
                ForeColor = Theme.FgDim,
                Font = Ui.TextSmall,
                Text = L.T("Готово", "Ready")
            };
            strip.Controls.Add(_statusLabel);
            strip.Controls.Add(_sessionsLabel);
            Controls.Add(strip);
        }

        // ---------- Body / layout ----------

        private void BuildBody()
        {
            if (_sessionHost == null)
            {
                _sessionHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SessionBg };
                _backdrop = new BackdropControl();
                _sessionHost.Controls.Add(_backdrop);
                HookSessionHost();
            }
            else if (_sessionHost.Parent != null)
            {
                _sessionHost.Parent.Controls.Remove(_sessionHost);
            }

            var old = _body.Controls.Cast<Control>().ToArray();
            _body.Controls.Clear();
            foreach (var c in old)
                if (!ReferenceEquals(c, _sessionHost)) c.Dispose();
            _split = null; _list = null; _tabStrip = null;

            if (_cfg.Layout == AppLayout.LeftList)
            {
                _split = new SplitContainer
                {
                    Dock = DockStyle.Fill,
                    BackColor = Theme.Border,      // splitter colour
                    FixedPanel = FixedPanel.Panel1,
                    SplitterWidth = 3
                };
                _split.Panel1.BackColor = Theme.Surface2;
                _split.Panel2.BackColor = Theme.SessionBg;

                var header = new Panel { Dock = DockStyle.Top, Height = 32, BackColor = Theme.Surface2 };
                _listCaption = new Label
                {
                    Dock = DockStyle.Fill,
                    Font = Ui.TextSmall,
                    ForeColor = Theme.FgDim,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(9, 0, 0, 0)
                };
                _sidebarToggle = new IconButton(GCollapse) { Dock = DockStyle.Right, Width = 34 };
                _sidebarToggle.Click += (s, e) => ToggleSidebar();
                _tip.SetToolTip(_sidebarToggle, L.T("Свернуть список", "Collapse the list"));
                // Docking: first added = front = docked last. Fill caption must be docked last.
                header.Controls.Add(_listCaption);
                header.Controls.Add(_sidebarToggle);

                _list = BuildList();
                _split.Panel1.Controls.Add(header);
                _split.Panel1.Controls.Add(_list);
                _list.BringToFront();   // Fill in front so it docks below the Top header

                _sessionHost.Dock = DockStyle.Fill;
                _split.Panel2.Controls.Add(_sessionHost);

                _body.Controls.Add(_split);
                _splitConfigured = false;
                _split.SizeChanged += Split_SizeChanged;
                Split_SizeChanged(_split, EventArgs.Empty);
            }
            else
            {
                _sessionHost.Dock = DockStyle.Fill;
                _body.Controls.Add(_sessionHost);

                _tabStrip = new FlowLayoutPanel
                {
                    Dock = DockStyle.Top,
                    Height = 33,
                    WrapContents = false,
                    AutoScroll = true,
                    BackColor = Theme.Surface2,
                    Padding = Padding.Empty
                };
                Theme.DarkScrollBars(_tabStrip);
                var strip = _tabStrip;
                strip.Paint += (s, e) =>
                {
                    using (var pen = new Pen(Theme.Border))
                        e.Graphics.DrawLine(pen, 0, strip.Height - 1, strip.Width, strip.Height - 1);
                };
                _body.Controls.Add(_tabStrip);
                // WinForms docks from the back of the z-order to the front: the Top strip must be
                // behind and the Fill host in front, otherwise Fill takes the whole area and the
                // tab strip overlaps the top of the remote desktop.
                _tabStrip.SendToBack();
                _sessionHost.BringToFront();
            }

            RefreshConnectionsUi();
            LayoutPanes();
        }

        // Remove and dispose the WebView2 backdrop so it never coexists with an RDP ActiveX control.
        private void KillBackdrop()
        {
            if (_backdrop == null) return;
            try
            {
                RdpSession.Log("UI: KillBackdrop");
                if (_sessionHost != null) _sessionHost.Controls.Remove(_backdrop);
                _backdrop.Dispose();
            }
            catch (Exception ex) { RdpSession.Log("UI: KillBackdrop error " + ex.Message); }
            _backdrop = null;
        }

        // Recreate the backdrop once no sessions remain.
        private void EnsureBackdrop()
        {
            if (_backdrop != null || _sessionHost == null) return;
            try
            {
                RdpSession.Log("UI: EnsureBackdrop");
                _backdrop = new BackdropControl();
                _sessionHost.Controls.Add(_backdrop);
                _backdrop.SendToBack();
            }
            catch (Exception ex) { RdpSession.Log("UI: EnsureBackdrop error " + ex.Message); }
        }

        private bool _splitConfigured;

        private void Split_SizeChanged(object sender, EventArgs e)
        {
            if (_splitConfigured || _split == null) return;
            if (_split.Width < 420) return; // wait until the control has a real docked size
            try
            {
                _split.Panel2MinSize = 220;
                _splitConfigured = true;
                ApplySidebarMode();
            }
            catch { }
        }

        private void ToggleSidebar()
        {
            if (_split == null) return;
            if (!_cfg.SidebarCollapsed)
            {
                try { _cfg.SidebarWidth = _split.SplitterDistance; } catch { }
            }
            _cfg.SidebarCollapsed = !_cfg.SidebarCollapsed;
            ApplySidebarMode();
            Store.Save(_cfg);
        }

        /// <summary>Full sidebar (names + details) or a narrow strip (status dot + short label).</summary>
        private void ApplySidebarMode()
        {
            if (_split == null || !_splitConfigured) return;
            bool c = _cfg.SidebarCollapsed;
            try
            {
                if (c)
                {
                    _split.Panel1MinSize = 48;          // lower the minimum first…
                    _split.SplitterDistance = CollapsedSidebarWidth;
                    _split.IsSplitterFixed = true;
                }
                else
                {
                    _split.IsSplitterFixed = false;
                    int w = Math.Min(Math.Max(_cfg.SidebarWidth, 150), _split.Width - 220);
                    _split.SplitterDistance = w;        // …and raise it only after widening
                    _split.Panel1MinSize = 150;
                }
            }
            catch (Exception ex) { RdpSession.Log("ApplySidebarMode: " + ex.Message); }

            if (_listCaption != null) _listCaption.Visible = !c;
            if (_sidebarToggle != null)
            {
                _sidebarToggle.Glyph = c ? GExpand : GCollapse;
                _sidebarToggle.Dock = c ? DockStyle.Fill : DockStyle.Right;
                _tip?.SetToolTip(_sidebarToggle, c ? L.T("Развернуть список", "Expand the list") : L.T("Свернуть список", "Collapse the list"));
            }
            if (!c && _list != null) _tip?.SetToolTip(_list, null);
            _list?.Invalidate();
        }

        /// <summary>Short label for the collapsed strip: last IP octet or first letters of the name.</summary>
        private static string ShortLabel(RdpConnection c)
        {
            string n = (c.Name ?? c.Host ?? "").Trim();
            if (System.Net.IPAddress.TryParse(n, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                return "." + n.Substring(n.LastIndexOf('.') + 1);
            var letters = new string(n.Where(char.IsLetterOrDigit).Take(2).ToArray());
            return letters.Length == 0 ? "?" : letters.ToUpperInvariant();
        }

        private ListBox BuildList()
        {
            var lb = new ListBox
            {
                Dock = DockStyle.Fill,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 44,
                IntegralHeight = false,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface2,
                ForeColor = Theme.Fg
            };
            lb.DrawItem += List_DrawItem;
            Theme.DarkScrollBars(lb);
            lb.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left || e.Clicks > 1) return;
                int i = lb.IndexFromPoint(e.Location);
                if (i >= 0 && i < lb.Items.Count && lb.GetItemRectangle(i).Contains(e.Location) && lb.Items[i] is RdpConnection c)
                    _drag.Arm(c.Id, c.Name);
            };

            // Hover highlight.
            lb.MouseMove += (s, e) =>
            {
                int i = lb.IndexFromPoint(e.Location);
                if (i >= 0 && !lb.GetItemRectangle(i).Contains(e.Location)) i = -1;
                if (i != _hoverIndex)
                {
                    int old = _hoverIndex;
                    _hoverIndex = i;
                    // In the collapsed strip, show the full name in a tooltip.
                    if (_cfg.SidebarCollapsed && _tip != null)
                    {
                        if (i >= 0 && lb.Items[i] is RdpConnection hc)
                            _tip.SetToolTip(lb, hc.Name + "\n" +
                                (string.IsNullOrEmpty(hc.Username) ? "" : hc.Username + "@") + hc.Host);
                        else _tip.SetToolTip(lb, null);
                    }
                    if (old >= 0 && old < lb.Items.Count) lb.Invalidate(lb.GetItemRectangle(old));
                    if (i >= 0) lb.Invalidate(lb.GetItemRectangle(i));
                }
            };
            lb.MouseLeave += (s, e) =>
            {
                if (_hoverIndex >= 0 && _hoverIndex < lb.Items.Count) lb.Invalidate(lb.GetItemRectangle(_hoverIndex));
                _hoverIndex = -1;
            };

            // Right-click: select the item under the cursor and show its actions menu.
            lb.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                int i = lb.IndexFromPoint(e.Location);
                if (i < 0 || i >= lb.Items.Count || !lb.GetItemRectangle(i).Contains(e.Location)) return;
                var conn = (RdpConnection)lb.Items[i];
                SetSelected(conn.Id);
                ShowConnectionMenu(conn, lb, e.Location);
            };
            lb.SelectedIndexChanged += (s, e) =>
            {
                // Ignore selection changes caused by our own list rebuild — reacting to them made
                // RefreshConnectionsUi -> SelectedIndexChanged -> Activate -> RefreshConnectionsUi
                // recurse forever (stack overflow) as soon as a session was Connecting.
                if (_refreshingUi || _drag.Dragging) return;
                if (lb.SelectedItem is RdpConnection c)
                {
                    SetSelected(c.Id);
                    // Instant switch between already-open sessions (only if it's a different one).
                    if ((c.Id != _activeId || _windows.ContainsKey(c.Id)) &&
                        _sessions.TryGetValue(c.Id, out var sess) &&
                        (sess.State == SessionState.Connected || sess.State == SessionState.Connecting))
                        Activate(c.Id);
                }
            };
            lb.DoubleClick += (s, e) => ConnectOrActivate(_selectedId);
            lb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { ConnectOrActivate(_selectedId); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete) { DeleteConnection(); e.Handled = true; }
            };
            return lb;
        }

        private void List_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _list.Items.Count || e.Bounds.Width <= 0) return;
            // Drawn off-screen first: a ListBox repaints item by item and would flicker.
            using (var bmp = new Bitmap(e.Bounds.Width, e.Bounds.Height))
            {
                using (var g = Graphics.FromImage(bmp))
                    DrawRow(g, new Rectangle(Point.Empty, bmp.Size), (RdpConnection)_list.Items[e.Index],
                        (e.State & DrawItemState.Selected) != 0, e.Index == _hoverIndex);
                e.Graphics.DrawImageUnscaled(bmp, e.Bounds.Location);
            }
        }

        private void DrawRow(Graphics g, Rectangle r, RdpConnection conn, bool selected, bool hover)
        {
            Color back = selected ? Theme.SelBg : hover ? Theme.RowHover : Theme.Surface2;
            g.Clear(back);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            _sessions.TryGetValue(conn.Id, out var sess);
            var (dot, hollow) = DotFor(conn);

            if (_cfg.SidebarCollapsed)
            {
                Ui.Dot(g, dot, r.Width / 2f, 11, hollow);
                TextRenderer.DrawText(g, ShortLabel(conn), sess != null ? Ui.TextSemibold : Ui.Text,
                    new Rectangle(0, 17, r.Width, 22), sess != null || selected ? Theme.Fg : Theme.FgIcon,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                return;
            }

            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            Ui.Dot(g, dot, 17, 13, hollow);
            int left = 31, right = r.Width - 10;

            TextRenderer.DrawText(g, conn.Name, sess != null ? Ui.TextSemibold : Ui.Text,
                new Rectangle(left, 2, right - left, 21), Theme.Fg, flags);

            string note = RowNote(conn, sess);
            if (note.Length > 0)
            {
                int w = TextRenderer.MeasureText(note, Ui.TextSmall, Size.Empty, TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(g, note, Ui.TextSmall, new Rectangle(right - w, 21, w, 20), Theme.FgDim, flags);
                right -= w + 8;
            }
            string addr = conn.Host + (conn.Port != 3389 ? ":" + conn.Port : "");
            string sub = conn.Name == addr ? conn.Username
                : string.IsNullOrEmpty(conn.Username) ? addr : addr + ", " + conn.Username;
            TextRenderer.DrawText(g, sub, Ui.TextSmall, new Rectangle(left, 21, right - left, 20), Theme.FgDim, flags);
        }

        /// <summary>Right-hand note: what the session is doing, or how the server answers.</summary>
        private string RowNote(RdpConnection conn, RdpSession sess)
        {
            if (sess != null)
                switch (sess.State)
                {
                    case SessionState.Connected: return _windows.ContainsKey(conn.Id) ? L.T("в окне", "in a window") : L.T("открыт", "open");
                    case SessionState.Connecting: return L.T("подключение", "connecting");
                    case SessionState.Failed: return L.T("ошибка", "error");
                    case SessionState.Disconnected: return L.T("отключён", "disconnected");
                }
            return _reach.Get(conn).Text;
        }

        /// <summary>Session state when there is a session, otherwise whether the server answers.</summary>
        private (Color color, bool hollow) DotFor(RdpConnection conn)
        {
            if (_sessions.TryGetValue(conn.Id, out var s))
                switch (s.State)
                {
                    case SessionState.Connected: return (Theme.Ok, false);
                    case SessionState.Connecting: return (Theme.Busy, false);
                    case SessionState.Failed: return (Theme.Fail, false);
                }
            switch (_reach.Get(conn).State)
            {
                case Reach.Unknown: return (Theme.Idle, true);
                case Reach.Up: return (Theme.Ok, false);
                default: return (Theme.Fail, false);
            }
        }

        private void OnReachChanged()
        {
            if (IsDisposed) return;
            if (_list != null) { _list.Invalidate(); UpdateListCaption(); }
            else if (_tabStrip != null && !_drag.Dragging) RefreshConnectionsUi();
        }

        private void UpdateListCaption()
        {
            if (_listCaption == null) return;
            int n = _cfg.Connections.Count;
            int up = _cfg.Connections.Count(c => _reach.Get(c).State == Reach.Up);
            bool known = _cfg.Connections.Any(c => _reach.Get(c).State != Reach.Unknown);
            _listCaption.Text = known ? L.T("На связи ", "Online: ") + up + L.T(" из ", " of ") + n : L.T("Серверы: ", "Servers: ") + n;
        }

        private bool _refreshingUi;

        private void RefreshConnectionsUi()
        {
            if (_refreshingUi) return;   // re-entrancy guard
            _refreshingUi = true;
            try
            {
                RefreshConnectionsUiCore();
            }
            finally
            {
                _refreshingUi = false;
            }
        }

        private void RefreshConnectionsUiCore()
        {
            if (_cfg.Layout == AppLayout.LeftList && _list != null)
            {
                _list.BeginUpdate();
                if (!_list.Items.Cast<object>().SequenceEqual(_cfg.Connections))
                {
                    _list.Items.Clear();
                    foreach (var c in _cfg.Connections) _list.Items.Add(c);
                }
                int idx = _cfg.Connections.FindIndex(c => c.Id == _selectedId);
                if (idx >= 0 && idx < _list.Items.Count && _list.SelectedIndex != idx) _list.SelectedIndex = idx;
                _list.EndUpdate();
                _list.Invalidate();
                UpdateListCaption();
            }
            else if (_cfg.Layout == AppLayout.TopTabs && _tabStrip != null)
            {
                _tabStrip.SuspendLayout();
                foreach (Control c in _tabStrip.Controls.Cast<Control>().ToArray()) c.Dispose();
                _tabStrip.Controls.Clear();
                foreach (var c in _cfg.Connections)
                    _tabStrip.Controls.Add(BuildTab(c));
                _tabStrip.ResumeLayout();
            }
        }

        private Control BuildTab(RdpConnection conn)
        {
            bool open = _sessions.TryGetValue(conn.Id, out var sess);
            bool active = open && conn.Id == _activeId;
            var (dot, hollow) = DotFor(conn);
            var t = new SessionTab(conn.Id, conn.Name, active, open, dot, hollow);
            t.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left && !t.IsOnClose(e.Location)) _drag.Arm(conn.Id, conn.Name);
            };
            // Deferred: these rebuild the tab strip, which disposes the tab raising the event.
            t.TabClicked += (s, e) => BeginInvoke((Action)(() => { SetSelected(conn.Id); ConnectOrActivate(conn.Id); }));
            t.CloseClicked += (s, e) => BeginInvoke((Action)(() => CloseSession(conn.Id)));
            t.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                SetSelected(conn.Id);
                ShowConnectionMenu(conn, t, e.Location);
            };
            return t;
        }

        // ---------- Right-click actions ----------

        private void ShowConnectionMenu(RdpConnection conn, Control owner, Point at)
        {
            string id = conn.Id;
            _sessions.TryGetValue(id, out var sess);
            bool open = sess != null;
            bool live = open && (sess.State == SessionState.Connected || sess.State == SessionState.Connecting);

            var menu = Menus.Create();
            if (live && (id != _activeId || _windows.ContainsKey(id)))
                menu.Items.Add(Menus.Item(L.T("Перейти к сессии", "Go to session"), Ui.GPlay, () => Activate(id)));
            else if (!live)
                menu.Items.Add(Menus.Item(L.T("Подключить", "Connect"), Ui.GPlay, () => { SetSelected(id); ConnectOrActivate(id); }));
            if (_windows.ContainsKey(id))
                menu.Items.Add(Menus.Item(L.T("Вернуть в программу", "Return to the main window"), GReturn, () => ReturnToMain(id)));
            else
            {
                menu.Items.Add(Menus.Item(L.T("В отдельное окно", "Open in its own window"), GWindow, () => Detach(id, null)));
                if (CanBeside(id))
                    menu.Items.Add(Menus.Item(L.T("Рядом с открытым", "Beside the open one"), GBeside, () => OpenBeside(id, 1)));
            }
            menu.Items.Add(Menus.Item(L.T("Во весь экран", "Full screen"), GFull, () => FullScreen(id)));
            menu.Items.Add(Menus.Item(L.T("Ввести текст…", "Type text…"), GType, () => TypeInto(id), open && sess.IsConnected));
            menu.Items.Add(Menus.Item(L.T("Открыть в mstsc", "Open in mstsc"), null, () => OpenNative(conn)));
            menu.Items.Add(new ToolStripSeparator());
            if (open)
                menu.Items.Add(Menus.Item(L.T("Переподключить", "Reconnect"), "", () => Reconnect(id)));
            menu.Items.Add(Menus.Item(L.T("Отключить", "Disconnect"), Ui.GStop, () => CloseSession(id), enabled: open));

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Menus.Item(L.T("Изменить…", "Edit…"), Ui.GEdit, () => { SetSelected(id); EditConnection(); }));
            menu.Items.Add(Menus.Item(L.T("Дублировать", "Duplicate"), "", () => DuplicateConnection(conn)));
            menu.Items.Add(Menus.Item(L.T("Копировать адрес", "Copy address"), "", () =>
            {
                try { Clipboard.SetText(conn.Host + (conn.Port != 3389 ? ":" + conn.Port : "")); } catch { }
                SetStatus(L.T("Адрес скопирован: ", "Address copied: ") + conn.Host);
            }));

            if (_sessions.Count > 1)
            {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(Menus.Item(L.T("Отключить все (", "Disconnect all (") + _sessions.Count + ")", Ui.GStop, CloseAllSessions));
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Menus.Item(L.T("Удалить", "Delete"), Ui.GDelete, () => { SetSelected(id); DeleteConnection(); },
                color: Theme.Fail));

            menu.Closed += (s, e) => BeginInvoke((Action)(() => menu.Dispose()));
            // Screen coordinates: the owner (a tab) may be rebuilt/disposed by the chosen action.
            menu.Show(owner.PointToScreen(at));
        }

        /// <summary>Embedded session in full screen (connects first if needed).</summary>
        private void FullScreen(string id)
        {
            SetSelected(id);
            if (!_sessions.TryGetValue(id, out var sess) ||
                sess.State == SessionState.Disconnected || sess.State == SessionState.Failed)
            {
                ConnectOrActivate(id);
                _sessions.TryGetValue(id, out sess);
            }
            else Activate(id);
            sess?.EnterFullScreen();
            SetStatus(L.T("Выйти из полного экрана: Ctrl+Alt+Break или панель у верхнего края", "To leave full screen, press Ctrl+Alt+Break or use the bar at the top edge"), Theme.FgDim);
        }

        /// <summary>Open the connection in the built-in Windows client as a separate full-screen window.</summary>
        private void OpenNative(RdpConnection conn)
        {
            // Same server + same account in two clients would keep kicking each other off
            // (our embedded session auto-reconnects), so hand the session over to mstsc.
            if (_sessions.ContainsKey(conn.Id)) CloseSession(conn.Id);
            try
            {
                NativeRdp.Launch(conn, fullScreen: true);
                SetStatus(L.T("Открыто в отдельном окне (mstsc): ", "Opened in a separate window (mstsc): ") + conn.Name, Theme.FgDim);
            }
            catch (Exception ex)
            {
                RdpSession.Log("NativeRdp failed: " + ex.Message);
                MessageBox.Show(this, L.T("Не удалось запустить mstsc:\n", "Couldn't start mstsc:\n") + ex.Message, "RDP Manager",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void Reconnect(string id)
        {
            if (!_sessions.TryGetValue(id, out var sess)) { ConnectOrActivate(id); return; }
            Activate(id);
            try { sess.Disconnect(); } catch { }
            sess.Connect();
        }

        private void CloseAllSessions()
        {
            foreach (var id in _sessions.Keys.ToList()) CloseSession(id);
        }

        private void DuplicateConnection(RdpConnection src)
        {
            var copy = new RdpConnection
            {
                Name = src.Name + L.T(" (копия)", " (copy)"),
                Host = src.Host,
                Port = src.Port,
                Username = src.Username,
                EncryptedPassword = src.EncryptedPassword
            };
            int at = _cfg.Connections.IndexOf(src);
            _cfg.Connections.Insert(at < 0 ? _cfg.Connections.Count : at + 1, copy);
            Store.Save(_cfg);
            RefreshConnectionsUi();
            SetSelected(copy.Id);
        }

        // ---------- Selection / activation ----------

        private void SetSelected(string id)
        {
            _selectedId = id;
            if (_cfg.Layout == AppLayout.LeftList && _list != null)
            {
                int idx = _cfg.Connections.FindIndex(c => c.Id == id);
                // Guard: only select when the item actually exists in the ListBox,
                // otherwise ListBox.SelectedIndex throws ArgumentOutOfRangeException.
                if (idx >= 0 && idx < _list.Items.Count && _list.SelectedIndex != idx)
                    _list.SelectedIndex = idx;
            }
            UpdateButtons();
        }

        private RdpConnection Selected =>
            _cfg.Connections.FirstOrDefault(c => c.Id == _selectedId);

        // ---------- Connect / disconnect ----------

        private void ConnectOrActivate(string id)
        {
            var conn = _cfg.Connections.FirstOrDefault(c => c.Id == id);
            if (conn == null) return;

            if (_sessions.TryGetValue(id, out var existing))
            {
                Activate(id);
                if (existing.State == SessionState.Disconnected || existing.State == SessionState.Failed)
                    existing.Connect();
                return;
            }

            RdpSession.Log("UI: ConnectOrActivate new session " + conn.Host);
            var sess = CreateSession(conn);
            Activate(id);
            sess.Connect();
        }

        private RdpSession CreateSession(RdpConnection conn)
        {
            var sess = new RdpSession(conn) { Visible = false, Dock = DockStyle.None };
            sess.Changed += Session_Changed;
            sess.EditRequested += (s, e) => BeginInvoke((Action)(() => { SetSelected(conn.Id); EditConnection(); }));
            _sessions[conn.Id] = sess;
            _sessionHost.Controls.Add(sess);
            return sess;
        }

        private bool IsLive(string id) => id != null && _sessions.TryGetValue(id, out var s) &&
            (s.State == SessionState.Connected || s.State == SessionState.Connecting);

        private void AfterImport()
        {
            Store.Save(_cfg);
            _reach.CheckNow();
            RefreshConnectionsUi();
            if (_selectedId == null && _cfg.Connections.Count > 0) SetSelected(_cfg.Connections[0].Id);
            UpdateButtons();
            UpdateStatus();
        }

        /// <summary>Reopen last run's sessions, one at a time (each control is created while visible).</summary>
        private void RestoreOpenSessions()
        {
            if (!_cfg.RestoreSessions || _cfg.OpenSessionIds == null) return;
            var queue = new Queue<string>(_cfg.OpenSessionIds
                .Where(id => _cfg.Connections.Any(c => c.Id == id)).Distinct());
            if (queue.Count == 0) return;
            string last = _cfg.LastActiveId;
            SetStatus(L.T("Восстановление сессий: ", "Restoring sessions: ") + queue.Count + " …");

            var t = new System.Windows.Forms.Timer { Interval = 500 };
            t.Tick += (s, e) =>
            {
                if (IsDisposed) { t.Dispose(); return; }
                if (queue.Count > 0)
                {
                    string id = queue.Dequeue();
                    if (!_sessions.ContainsKey(id)) { SetSelected(id); ConnectOrActivate(id); }
                    return;
                }
                t.Stop(); t.Dispose();
                if (last != null && _sessions.ContainsKey(last)) { SetSelected(last); Activate(last); }
            };
            t.Start();
        }

        /// <summary>Dev diagnostic hook (used by --uiconnecttest).</summary>
        internal void DebugConnectFirst()
        {
            if (_cfg.Connections.Count > 0)
            {
                SetSelected(_cfg.Connections[0].Id);
                ConnectOrActivate(_cfg.Connections[0].Id);
            }
        }

        private void CloseSession(string id)
        {
            if (id == null || !_sessions.TryGetValue(id, out var sess)) return;
            try { sess.Disconnect(); } catch { }
            sess.Changed -= Session_Changed;
            sess.Parent?.Controls.Remove(sess);
            if (_windows.Remove(id, out var win)) win.Dispose();
            sess.Dispose();
            _sessions.Remove(id);
            RemoveFromPanes(id);
            LayoutPanes();
            RefreshConnectionsUi();
            UpdateStatus();
            UpdateButtons();
        }

        private void Session_Changed(object sender, EventArgs e)
        {
            // Already marshalled to UI thread by RdpSession.
            if (_drag.Dragging) return;     // refreshed when the drag ends
            RefreshConnectionsUi();
            UpdatePaneInfo();
            UpdateStatus();
            UpdateButtons();
        }

        // ---------- CRUD ----------

        private void AddConnection()
        {
            using (var dlg = new EditConnectionForm(null))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _cfg.Connections.Add(dlg.Result);
                    Store.Save(_cfg);
                    _reach.CheckNow();
                    RefreshConnectionsUi();   // populate the list first…
                    SetSelected(dlg.Result.Id); // …then select the new item (index now valid)
                }
            }
        }

        private void EditConnection()
        {
            var conn = Selected;
            if (conn == null) return;
            using (var dlg = new EditConnectionForm(conn))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    Store.Save(_cfg);
                    _reach.CheckNow();
                    RefreshConnectionsUi();
                    UpdatePaneInfo();
                    if (_sessions.ContainsKey(conn.Id))
                        SetStatus(L.T("Изменения вступят в силу при следующем подключении к «", "The changes will apply the next time you connect to \"") + conn.Name + "».");
                }
            }
        }

        private void DeleteConnection()
        {
            var conn = Selected;
            if (conn == null) return;
            if (MessageBox.Show(L.T("Удалить подключение «", "Delete the connection \"") + conn.Name + "»?", "RDP Manager",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            if (_sessions.ContainsKey(conn.Id)) CloseSession(conn.Id);
            _cfg.Connections.Remove(conn);
            Store.Save(_cfg);
            _selectedId = _cfg.Connections.FirstOrDefault()?.Id;
            RefreshConnectionsUi();
            UpdateButtons();
        }

        private void ShowLog()
        {
            string path = System.IO.Path.Combine(Store.Dir, "rdp.log");
            string text;
            try { text = System.IO.File.ReadAllText(path); }
            catch { text = L.T("(лог пуст или недоступен: ", "(the log is empty or unavailable: ") + path + ")"; }

            using (var dlg = new Form
            {
                Text = L.T("Лог: ", "Log: ") + path,
                Width = 820, Height = 560, StartPosition = FormStartPosition.CenterParent,
                BackColor = Theme.Bg, ForeColor = Theme.Fg
            })
            {
                var box = new TextBox
                {
                    Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
                    ScrollBars = ScrollBars.Both, WordWrap = false,
                    BackColor = Theme.Surface2, ForeColor = Theme.Fg,
                    BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9.5F),
                    Text = text
                };
                Theme.DarkScrollBars(box);
                dlg.HandleCreated += (a, b) => Theme.DarkTitleBar(dlg.Handle);
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = Theme.Surface };
                var copy = new Button { Text = L.T("Копировать всё", "Copy all"), Left = 12, Top = 8, Width = 140, Height = 28 };
                Theme.StyleButton(copy);
                copy.Click += (a, b) => { try { Clipboard.SetText(text); } catch { } };
                var clear = new Button { Text = L.T("Очистить лог", "Clear log"), Left = 160, Top = 8, Width = 130, Height = 28 };
                Theme.StyleButton(clear);
                clear.Click += (a, b) => { try { System.IO.File.WriteAllText(path, ""); box.Text = ""; } catch { } };
                bottom.Controls.Add(copy); bottom.Controls.Add(clear);
                dlg.Controls.Add(box); dlg.Controls.Add(bottom);
                box.Select(text.Length, 0); box.ScrollToCaret();
                dlg.ShowDialog(this);
            }
        }

        private void OpenSettings()
        {
            var before = _cfg.Layout;
            using (var dlg = new SettingsForm(_cfg))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    Store.Save(_cfg);
                    RdpSession.KeepAliveEnabled = _cfg.KeepSessionsAlive;
                    if (RdpSession.Quality != _cfg.Quality && _sessions.Count > 0)
                        SetStatus(L.T("Новое качество применится при следующем подключении (или «Переподключить»).", "The new quality will apply on the next connection (or use \"Reconnect\")."));
                    RdpSession.Quality = _cfg.Quality;
                    _reach.Enabled = _cfg.CheckReachability;
                    bool wasEnglish = L.English;
                    L.Use(_cfg.Language ?? UiLanguage.Auto);
                    if (L.English != wasEnglish) Retranslate();
                    else if (_cfg.Layout != before) BuildBody();
                }
            }
        }

        /// <summary>Rebuild everything that holds interface text. Open desktops are not touched.</summary>
        private void Retranslate()
        {
            Controls.Remove(_bar);
            _bar.Dispose();
            _tip.Dispose();
            BuildToolbar();
            BuildBody();
            foreach (var b in _paneBars) b?.Retranslate();
            foreach (var w in _windows.Values) w.Retranslate();
            UpdateButtons();
            UpdateStatus();
        }

        // ---------- Status / buttons ----------

        private void UpdateStatus()
        {
            if (_activeId != null && _sessions.TryGetValue(_activeId, out var s))
            {
                string name = s.Connection.Name;
                switch (s.State)
                {
                    case SessionState.Connected: SetStatus(L.T("Подключено: ", "Connected: ") + name); break;
                    case SessionState.Connecting: SetStatus(L.T("Подключение: ", "Connecting: ") + name); break;
                    case SessionState.Failed: SetStatus(name + ": " + (s.LastError ?? L.T("ошибка", "error")), Theme.Fail); break;
                    case SessionState.Disconnected: SetStatus(L.T("Отключено: ", "Disconnected: ") + name); break;
                    default: SetStatus(L.T("Готово", "Ready")); break;
                }
            }
            else
            {
                SetStatus(_cfg.Connections.Count == 0
                    ? L.T("Серверов пока нет. Нажмите «Добавить».", "No servers yet. Click \"Add\".")
                    : L.T("Двойной щелчок подключает. Сервер можно вытащить мышкой в отдельное окно.", "Double-click to connect. Drag a server out of the list to open it in its own window."));
            }

            if (_sessionsLabel != null)
            {
                int live = _sessions.Values.Count(x => x.State == SessionState.Connected);
                _sessionsLabel.Text = _sessions.Count == 0
                    ? ""
                    : L.T("Открыто столов: ", "Open desktops: ") + live + (live != _sessions.Count ? L.T(" из ", " of ") + _sessions.Count : "");
            }
        }

        private void SetStatus(string text, Color? color = null)
        {
            _statusLabel.Text = text;
            _statusLabel.ForeColor = color ?? Theme.FgDim;
        }

        private void UpdateButtons()
        {
            bool has = Selected != null;
            bool detached = has && _windows.ContainsKey(_selectedId);
            _btnEdit.Enabled = _btnDelete.Enabled = _btnConnect.Enabled = _btnFull.Enabled = _btnWindow.Enabled = has;
            _btnConnect.Set(IsLive(_selectedId) ? Ui.GStop : Ui.GPlay, IsLive(_selectedId) ? L.T("Отключить", "Disconnect") : L.T("Подключить", "Connect"));
            _btnWindow.Set(detached ? GReturn : GWindow, detached ? L.T("Вернуть", "Return") : L.T("В окно", "To window"));
            _btnType.Enabled = has && _sessions.TryGetValue(_selectedId, out var s) && s.IsConnected;
            _btnBeside.Enabled = IsSplit || (_panes[0] != null && _cfg.Connections.Count > 1);
            _btnBeside.Set(GBeside, IsSplit ? L.T("Один стол", "Single view") : L.T("Рядом", "Side by side"));
            LayoutBar();
        }
    }
}
