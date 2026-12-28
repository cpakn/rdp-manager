using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>
    /// Drives the real main window against tools/test_rdp_server.py: panes, detaching, dragging, typing.
    /// The first three saved servers must point at it. Captures only this program's own windows.
    /// </summary>
    internal static class UiTest
    {
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);

        public static void Run(string dir)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RDPM_HOME"))) return;
            var f = new MainForm();
            f.Shown += async (s, e) =>
            {
                var log = new StringBuilder();
                try { await f.RunUiTest(dir, log); }
                catch (Exception ex) { log.AppendLine("ERROR " + ex); }
                File.WriteAllText(Path.Combine(dir, "uitest.txt"), log.ToString());
                f.Close();
            };
            Application.Run(f);
        }

        public static void Shot(Form f, string path)
        {
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr dc = g.GetHdc();
                    PrintWindow(f.Handle, dc, 2);
                    g.ReleaseHdc(dc);
                }
                bmp.Save(path);
            }
        }
    }

    public sealed partial class MainForm
    {
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        internal async Task RunUiTest(string dir, StringBuilder log)
        {
            void Check(string what, bool ok) => log.AppendLine((ok ? "ok    " : "FAIL  ") + what);
            string Png(string n) => Path.Combine(dir, n + ".png");
            async Task<bool> Until(Func<bool> f, int ms = 8000)
            {
                for (int t = 0; t < ms; t += 50) { if (f()) return true; await Task.Delay(50); }
                return f();
            }
            string a = _cfg.Connections[0].Id, b = _cfg.Connections[1].Id, c = _cfg.Connections[2].Id;
            RdpSession S(string id) => _sessions[id];
            bool Up(string id) => _sessions.TryGetValue(id, out var x) && x.IsConnected;

            Check("servers probed", await Until(() => _cfg.Connections.All(x => _reach.Get(x).State != Reach.Unknown), 12000));
            foreach (var x in _cfg.Connections) log.AppendLine("      " + x.Name + ": " + _reach.Get(x).State + " " + _reach.Get(x).Text);
            UiTest.Shot(this, Png("1_idle"));

            RdpSession.WarmUp();        // connecting while the background warm-up is still going
            SetSelected(a); ConnectOrActivate(a);
            bool first = await Until(() => Up(a));
            Check("A connected", first);
            if (!first) return;     // nothing below makes sense without a server
            await Task.Delay(700);
            UiTest.Shot(this, Png("2_one"));
            IntPtr handleA = S(a).Handle;

            OpenBeside(b, 1);
            Check("B connected beside", await Until(() => Up(b)));
            await Task.Delay(700);
            Check("both visible, A still up", S(a).Visible && S(b).Visible && Up(a) && S(a).Right < S(b).Left);
            UiTest.Shot(this, Png("3_split"));

            // Drag server C out of the list into the middle: real list messages, simulated pointer.
            Point pos = default; bool down = false, esc = false;
            DragOut.CursorAt = () => pos;
            DragOut.Pressed = vk => vk == 0x1B ? esc : down;
            async Task Drag(string id, Point to, bool cancel = false, string shot = null)
            {
                var r = _list.GetItemRectangle(_cfg.Connections.FindIndex(x => x.Id == id));
                var at = new Point(r.Left + 60, r.Top + 12);
                pos = _list.PointToScreen(at); down = true;
                IntPtr lp = (IntPtr)((at.Y << 16) | at.X);
                SendMessage(_list.Handle, 0x201, (IntPtr)1, lp);
                await Task.Delay(60);
                pos = new Point((pos.X + to.X) / 2, (pos.Y + to.Y) / 2); await Task.Delay(60);
                pos = to; await Task.Delay(80);
                if (cancel) { esc = true; await Task.Delay(60); esc = false; }
                down = false; await Task.Delay(120);
                SendMessage(_list.Handle, 0x202, IntPtr.Zero, lp);
            }
            var host = _sessionHost.RectangleToScreen(_sessionHost.ClientRectangle);
            var middle = new Point(host.Left + host.Width / 2, host.Top + host.Height / 2);

            await Drag(c, middle, cancel: true);
            Check("Esc cancels the drag", !_sessions.ContainsKey(c) && IsSplit);
            await Drag(c, middle);
            Check("C dragged out into a window", _windows.ContainsKey(c));
            Check("C connected in its window", await Until(() => Up(c)));
            await Drag(a, middle);
            Check("live A dragged out", _windows.ContainsKey(a) && !IsSplit && _panes[0] == b);
            await Task.Delay(1500);
            Check("A kept its window handle and session", S(a).Handle == handleA && Up(a) && S(a).FindForm() == _windows[a]);
            UiTest.Shot(_windows[a], Png("4_window"));
            UiTest.Shot(this, Png("5_main_after_detach"));

            string err = await KeyTyper.TypeAsync(S(a), "Ab1! Привет\n", false);
            Check("typed as text: " + (err ?? "done"), err == null);
            err = await KeyTyper.TypeAsync(S(a), "Ab1!", true);
            Check("typed as keys: " + (err ?? "done"), err == null);
            await Task.Delay(300);

            _windows[a].Close();
            await Until(() => !_windows.ContainsKey(a), 2000);
            await Task.Delay(1500);
            Check("closing the window returned A, still up", !_windows.ContainsKey(a) && _panes[0] == a && Up(a) && S(a).Handle == handleA);

            await Drag(b, new Point(host.Left + 20, middle.Y));
            Check("B dropped on the left half", IsSplit && _panes[0] == b && _panes[1] == a);
            HidePane(0);
            Check("hidden B stays connected", !IsSplit && _activeId == a && Up(b) && !S(b).Visible);

            WindowState = FormWindowState.Maximized; await Task.Delay(400);
            host = _sessionHost.RectangleToScreen(_sessionHost.ClientRectangle);
            await Drag(a, new Point(host.Left + host.Width / 2, host.Top + host.Height / 2));
            Check("drag out works when maximised", _windows.ContainsKey(a));
            CloseSession(a);
            Check("closing a detached session closes its window", !_windows.ContainsKey(a) && !_sessions.ContainsKey(a));
            WindowState = FormWindowState.Normal; await Task.Delay(300);

            ToggleSidebar(); await Task.Delay(200);
            UiTest.Shot(this, Png("6_collapsed"));
            ToggleSidebar();
            _cfg.Layout = AppLayout.TopTabs; BuildBody(); await Task.Delay(400);
            Check("sessions survive a layout change", Up(b) && Up(c));
            UiTest.Shot(this, Png("7_tabs"));

            using (var d = new TypeTextForm(L.T("Файловый", "File server"), L.T("Пример-текст 123", "Sample text 123"))) { d.Show(this); await Task.Delay(150); UiTest.Shot(d, Png("8_type")); }
            using (var d = new SettingsForm(_cfg)) { d.Show(this); await Task.Delay(150); UiTest.Shot(d, Png("9_settings")); }
            using (var d = new EditConnectionForm(null)) { d.Show(this); await Task.Delay(150); UiTest.Shot(d, Png("10_edit")); }

            _cfg.Layout = AppLayout.LeftList; BuildBody();
            var onList = _list.PointToScreen(new Point(40, 200));
            OnWindowMoved(c, "C", onList, false);
            Check("window over the list shows the hint", _returnGhost != null);
            OnWindowMoved(c, "C", onList, true); await Task.Delay(300);
            Check("window dropped on the list came back", !_windows.ContainsKey(c) && Up(c) && _returnGhost == null);

            using (var gh = new DragGhost(L.T("Файловый", "File server"))) { gh.Show(DropKind.Window, default, new Point(400, 300)); await Task.Delay(150); UiTest.Shot(gh, Png("11_ghost")); }
            bool english = L.English;
            L.Use(english ? UiLanguage.Ru : UiLanguage.En); Retranslate(); await Task.Delay(300);
            Check("language switches live, sessions survive", _btnAdd.Text == L.T("Добавить", "Add") && L.English != english && Up(b) && Up(c));
            UiTest.Shot(this, Png("13_other_language"));
            L.Use(english ? UiLanguage.En : UiLanguage.Ru); Retranslate();
            foreach (bool ex in new[] { true, false })
                using (var d = new PassphraseForm(ex)) { d.Show(this); await Task.Delay(150); UiTest.Shot(d, Png(ex ? "14_export" : "15_import")); }

            _cfg.Layout = AppLayout.LeftList; BuildBody();
            string bad = _cfg.Connections[3].Id;
            ConnectOrActivate(bad);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Check("closed port shows the error card", await Until(() => S(bad).State == SessionState.Failed, 32000));
            log.AppendLine("      after " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s: " + S(bad).LastError);
            await Task.Delay(200);
            UiTest.Shot(this, Png("12_error"));

            CloseAllSessions();
            Check("all closed, backdrop back", _sessions.Count == 0 && _windows.Count == 0 && _backdrop != null);
        }
    }
}
