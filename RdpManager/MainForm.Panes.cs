using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RdpManager
{
    // Where desktops are shown: one or two panes in the main window, and detached windows.
    public sealed partial class MainForm
    {
        private const int PaneGap = 5;

        /// <summary>Connection ids shown in the main window. [1] is null unless side by side.</summary>
        private readonly string[] _panes = new string[2];
        private readonly PaneBar[] _paneBars = new PaneBar[2];
        private readonly Dictionary<string, SessionWindow> _windows = new Dictionary<string, SessionWindow>();
        private System.Windows.Forms.Timer _focusWatch;
        private DragGhost _returnGhost;
        private bool _draggingGap;

        private bool IsSplit => _panes[1] != null;

        private void InitPanes()
        {
            // Clicks inside a remote desktop don't raise WinForms events, so watch where the focus is.
            _focusWatch = new System.Windows.Forms.Timer { Interval = 250 };
            _focusWatch.Tick += (s, e) =>
            {
                if (!IsSplit || _drag.Dragging) return;
                foreach (var id in _panes)
                    if (id != _activeId && _sessions.TryGetValue(id, out var sess) && sess.RemoteHasFocus)
                    {
                        SetActivePane(id);
                        return;
                    }
            };
            _focusWatch.Start();
        }

        private void HookSessionHost()
        {
            for (int i = 0; i < 2; i++)
            {
                int side = i;
                var bar = _paneBars[i] = new PaneBar { Visible = false };
                bar.AddButton(Ui.GClose, () => L.T("Убрать с экрана (стол останется подключён)", "Hide (the desktop stays connected)"), () => HidePane(side));
                bar.AddButton(GWindow, () => L.T("В отдельное окно", "Open in its own window"), () => { if (_panes[side] != null) Detach(_panes[side], null); });
                bar.AddButton(GType, () => L.T("Ввести текст клавишами", "Type text as keystrokes"), () => TypeInto(_panes[side]));
                bar.MouseDown += (s, e) =>
                {
                    if (e.Button != MouseButtons.Left || _panes[side] == null) return;
                    SetActivePane(_panes[side]);
                    _drag.Arm(_panes[side], bar.Text);
                };
                _sessionHost.Controls.Add(bar);
            }

            _sessionHost.Resize += (s, e) => LayoutPanes();
            // The gap between the panes is the host panel itself.
            _sessionHost.MouseMove += (s, e) =>
            {
                _sessionHost.Cursor = IsSplit ? Cursors.VSplit : Cursors.Default;
                if (!_draggingGap) return;
                _cfg.SplitRatio = Math.Min(0.8, Math.Max(0.2, (double)e.X / Math.Max(1, _sessionHost.Width)));
                LayoutPanes();
            };
            _sessionHost.MouseDown += (s, e) => _draggingGap = IsSplit && e.Button == MouseButtons.Left;
            _sessionHost.MouseUp += (s, e) => _draggingGap = false;
            _sessionHost.MouseDoubleClick += (s, e) => { if (IsSplit) { _cfg.SplitRatio = 0.5; LayoutPanes(); } };
        }

        /// <summary>The whole cell of a pane, caption included.</summary>
        private Rectangle CellRect(int side)
        {
            var all = _sessionHost.ClientRectangle;
            if (!IsSplit) return all;
            int x = (int)(all.Width * _cfg.SplitRatio) - PaneGap / 2;
            return side == 0 ? new Rectangle(0, 0, x, all.Height)
                             : new Rectangle(x + PaneGap, 0, all.Width - x - PaneGap, all.Height);
        }

        private Rectangle DesktopRect(int side)
        {
            var r = CellRect(side);
            return IsSplit ? new Rectangle(r.X, PaneBar.BarHeight, r.Width, r.Height - PaneBar.BarHeight) : r;
        }

        private void LayoutPanes()
        {
            if (_sessionHost == null || _sessionHost.Width < 50 || _sessionHost.Height < 50) return; // minimised
            if (_panes[0] == null) EnsureBackdrop(); else KillBackdrop();
            _sessionHost.BackColor = IsSplit ? Theme.Border : Theme.SessionBg;

            foreach (var kv in _sessions)
            {
                if (_windows.ContainsKey(kv.Key)) continue;
                int side = Array.IndexOf(_panes, kv.Key);
                // Hidden desktops keep the size they'd get, so switching to them needs no rescaling.
                kv.Value.Bounds = DesktopRect(side >= 0 ? side : ActiveSide);
                if (side >= 0 && !kv.Value.Visible) kv.Value.Visible = true;
            }
            foreach (var kv in _sessions)
                if (!_windows.ContainsKey(kv.Key) && !_panes.Contains(kv.Key)) kv.Value.Visible = false;

            for (int i = 0; i < 2; i++)
            {
                var c = CellRect(i);
                _paneBars[i].Bounds = new Rectangle(c.X, 0, c.Width, PaneBar.BarHeight);
                _paneBars[i].Visible = IsSplit;
                if (IsSplit) _paneBars[i].BringToFront();
            }
            UpdatePaneInfo();
        }

        private int ActiveSide => IsSplit && _activeId == _panes[1] ? 1 : 0;

        private void UpdatePaneInfo()
        {
            for (int i = 0; i < 2; i++)
                if (IsSplit && _sessions.TryGetValue(_panes[i], out var s))
                    _paneBars[i].SetInfo(s.Connection.Name, StateText(s), DotFor(s.Connection).color, _panes[i] == _activeId);
            foreach (var kv in _windows)
                kv.Value.UpdateInfo(StateText(kv.Value.Session), DotFor(kv.Value.Session.Connection).color);
        }

        private static string StateText(RdpSession s) => s.State switch
        {
            SessionState.Connecting => L.T("подключение", "connecting"),
            SessionState.Failed => L.T("ошибка", "error"),
            SessionState.Disconnected => L.T("отключён", "disconnected"),
            _ => ""
        };

        private void SetActivePane(string id)
        {
            if (_activeId == id) return;
            _activeId = id;
            SetSelectedQuietly(id);
            UpdatePaneInfo();
            UpdateStatus();
            if (_tabStrip != null) RefreshConnectionsUi();
        }

        /// <summary>Move the list selection without the "open what was clicked" reaction.</summary>
        private void SetSelectedQuietly(string id)
        {
            bool was = _refreshingUi;
            _refreshingUi = true;
            try { SetSelected(id); } finally { _refreshingUi = was; }
        }

        /// <summary>Bring an existing session up: its window, its pane, or in place of the active pane.</summary>
        private void Activate(string id)
        {
            if (id != null && _windows.TryGetValue(id, out var win))
            {
                if (win.WindowState == FormWindowState.Minimized) win.WindowState = FormWindowState.Normal;
                win.Activate();
            }
            else
            {
                if (!_panes.Contains(id)) _panes[ActiveSide] = id;
                _activeId = id;
                LayoutPanes();
            }
            RefreshConnectionsUi();
            UpdateStatus();
            UpdateButtons();
        }

        /// <summary>Take a session off the main window; another open one fills an empty window.</summary>
        private void RemoveFromPanes(string id)
        {
            if (_panes[0] == id) { _panes[0] = _panes[1]; _panes[1] = null; }
            else if (_panes[1] == id) _panes[1] = null;
            if (_panes[0] == null)
                _panes[0] = _sessions.Keys.FirstOrDefault(k => k != id && !_windows.ContainsKey(k));
            if (_activeId == id || !_panes.Contains(_activeId)) _activeId = _panes[0];
        }

        private void HidePane(int side)
        {
            if (!IsSplit) return;
            string keep = _panes[1 - side];
            _panes[0] = keep; _panes[1] = null;
            _activeId = keep;
            SetSelectedQuietly(keep);
            LayoutPanes();
            RefreshConnectionsUi();
            UpdateStatus();
            UpdateButtons();
        }

        // ---------- Side by side ----------

        private bool CanBeside(string id) =>
            _panes[0] != null && !_panes.Contains(id) || IsSplit && _windows.ContainsKey(id);

        private void ToggleBeside()
        {
            if (IsSplit) { HidePane(1 - ActiveSide); return; }
            var menu = Menus.Create();
            foreach (var c in _cfg.Connections.Where(c => c.Id != _panes[0]).OrderByDescending(c => _sessions.ContainsKey(c.Id)))
            {
                string id = c.Id;
                var item = Menus.Item(c.Name.Replace("&", "&&"), null, () => OpenBeside(id, 1));
                if (_sessions.ContainsKey(id)) item.ShortcutKeyDisplayString = _windows.ContainsKey(id) ? L.T("в окне", "in a window") : L.T("открыт", "open");
                menu.Items.Add(item);
            }
            menu.MaximumSize = new Size(0, 600);
            menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
            menu.Show(_btnBeside, new Point(0, _btnBeside.Height));
        }

        /// <summary>Show a server on the given side (0 left, 1 right), next to what's open now.</summary>
        private void OpenBeside(string id, int side)
        {
            var conn = _cfg.Connections.FirstOrDefault(c => c.Id == id);
            if (conn == null) return;
            string other = IsSplit ? _panes[1 - side] : _panes[0];
            if (other == id) other = IsSplit ? _panes[side] : null;   // dropped on the opposite half: swap

            if (_windows.ContainsKey(id)) TakeBack(id);
            var sess = _sessions.TryGetValue(id, out var ex) ? ex : CreateSession(conn);
            if (other == null) { _panes[0] = id; _panes[1] = null; }
            else { _panes[side] = id; _panes[1 - side] = other; }
            _activeId = id;
            LayoutPanes();
            if (!IsLive(id)) sess.Connect();
            SetSelectedQuietly(id);
            RefreshConnectionsUi();
            UpdateStatus();
            UpdateButtons();
        }

        // ---------- Detached windows ----------

        private void ToggleWindow()
        {
            if (_selectedId == null) return;
            if (_windows.ContainsKey(_selectedId)) ReturnToMain(_selectedId);
            else Detach(_selectedId, null);
        }

        /// <summary>Move a desktop to its own window (connecting first if needed); the live session goes along.</summary>
        private void Detach(string id, Point? dropAt)
        {
            if (_windows.ContainsKey(id)) { Activate(id); return; }
            var conn = _cfg.Connections.FirstOrDefault(c => c.Id == id);
            if (conn == null) return;
            var sess = _sessions.TryGetValue(id, out var ex) ? ex : CreateSession(conn);

            var screen = Screen.FromPoint(dropAt ?? _sessionHost.PointToScreen(Point.Empty)).WorkingArea;
            var size = new Size(Math.Min(_sessionHost.Width, screen.Width * 4 / 5),
                                Math.Min(_sessionHost.Height + PaneBar.BarHeight, screen.Height * 4 / 5));
            size = new Size(Math.Max(size.Width, 640), Math.Max(size.Height, 480));
            var at = dropAt.HasValue ? new Point(dropAt.Value.X - 60, dropAt.Value.Y - 12)
                                     : _sessionHost.PointToScreen(new Point(40, 40));
            at.X = Math.Max(screen.Left, Math.Min(at.X, screen.Right - size.Width - 16));
            at.Y = Math.Max(screen.Top, Math.Min(at.Y, screen.Bottom - size.Height - 40));

            var win = new SessionWindow(sess, new Rectangle(at, size));
            win.ReturnRequested += () => ReturnToMain(id);
            win.CloseSessionRequested += () => BeginInvoke((Action)(() => CloseSession(id)));
            win.TypeRequested += () => TypeInto(id);
            win.FullScreenRequested += () => sess.EnterFullScreen();
            win.Moved += (p, released) => OnWindowMoved(id, conn.Name, p, released);

            RemoveFromPanes(id);
            _windows[id] = win;
            win.Show();             // the window must exist before the desktop moves into it
            win.Attach();
            LayoutPanes();
            if (!IsLive(id)) sess.Connect();
            RdpSession.Log("detached " + conn.Host);
            SetSelectedQuietly(id);
            RefreshConnectionsUi();
            UpdatePaneInfo();
            UpdateStatus();
            UpdateButtons();
        }

        private void ReturnToMain(string id)
        {
            if (!_windows.ContainsKey(id)) return;
            TakeBack(id);
            Activate(id);
            SetSelectedQuietly(id);
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        /// <summary>Move the desktop from its window into the main one, then drop the empty window.</summary>
        private void TakeBack(string id)
        {
            var win = _windows[id];
            var sess = _sessions[id];
            _windows.Remove(id);
            sess.Dock = DockStyle.None;
            _sessionHost.Controls.Add(sess);
            win.Dispose();
            RdpSession.Log("returned " + sess.Connection.Host);
        }

        /// <summary>Dropping a detached window on the server list (or tabs) puts it back.</summary>
        private void OnWindowMoved(string id, string name, Point p, bool released)
        {
            Control home = (Control)_list ?? _tabStrip;
            bool over = home != null && WindowState != FormWindowState.Minimized &&
                        home.RectangleToScreen(home.ClientRectangle).Contains(p);
            if (over && !released)
            {
                _returnGhost ??= new DragGhost(name);
                _returnGhost.Show(DropKind.Return, home.RectangleToScreen(home.ClientRectangle), p);
                return;
            }
            _returnGhost?.Dispose();
            _returnGhost = null;
            if (over) BeginInvoke((Action)(() => ReturnToMain(id)));
        }

        // ---------- Dragging ----------

        private (DropKind, Rectangle) HitTestDrop(string id, Point p)
        {
            var host = _sessionHost.RectangleToScreen(_sessionHost.ClientRectangle);
            if (host.Contains(p))
            {
                bool beside = IsSplit || (_panes[0] != null && _panes[0] != id);
                int half = host.Width / 2;
                if (beside && p.X < host.Left + host.Width / 4)
                    return (DropKind.Left, new Rectangle(host.Left, host.Top, half, host.Height));
                if (beside && p.X > host.Right - host.Width / 4)
                    return (DropKind.Right, new Rectangle(host.Right - half, host.Top, half, host.Height));
                return (DropKind.Window, Rectangle.Empty);
            }
            return (Bounds.Contains(p) ? DropKind.None : DropKind.Window, Rectangle.Empty);
        }

        private void OnDragStarted(string id) => SetSelectedQuietly(id);

        private void OnDropped(string id, DropKind kind, Point p)
        {
            SetSelectedQuietly(id);
            switch (kind)
            {
                case DropKind.Window: Detach(id, p); break;
                case DropKind.Left: OpenBeside(id, 0); break;
                case DropKind.Right: OpenBeside(id, 1); break;
                default:                       // cancelled: catch up on changes skipped meanwhile
                    RefreshConnectionsUi(); UpdatePaneInfo(); UpdateStatus(); UpdateButtons();
                    break;
            }
        }

        // ---------- Typing ----------

        private async void TypeInto(string id)
        {
            if (id == null || !_sessions.TryGetValue(id, out var sess) || !sess.IsConnected) return;
            string clip = "";
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            string text; bool asKeyboard;
            using (var dlg = new TypeTextForm(sess.Connection.Name, clip))
            {
                if (dlg.ShowDialog(sess.FindForm()) != DialogResult.OK) return;
                text = dlg.TextToType; asKeyboard = dlg.AsKeyboard;
            }
            try
            {
                SetStatus(L.T("Ввожу текст: ", "Typing text: ") + sess.Connection.Name);
                string error = await KeyTyper.TypeAsync(sess, text, asKeyboard);
                if (!IsDisposed) SetStatus(error ?? L.T("Текст введён", "Text typed"), error != null ? Theme.Fail : (Color?)null);
            }
            catch (Exception ex) { RdpSession.Log("typing failed: " + ex.GetType().Name); }
        }
    }
}
