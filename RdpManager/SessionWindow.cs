using System;
using System.Drawing;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>
    /// A desktop pulled out of the main window. It hosts the very same live session, so nothing
    /// reconnects. Closing the window (or dropping it on the server list) puts the desktop back.
    /// </summary>
    internal sealed class SessionWindow : Form
    {
        private readonly PaneBar _bar;
        private bool _moving;

        public RdpSession Session { get; }
        public event Action ReturnRequested, CloseSessionRequested, TypeRequested, FullScreenRequested;
        /// <summary>The user is dragging the window by its title (screen point); true once released.</summary>
        public event Action<Point, bool> Moved;

        public SessionWindow(RdpSession session, Rectangle clientOnScreen)
        {
            Session = session;
            Text = session.Connection.Name;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            BackColor = Theme.SessionBg;
            Font = Ui.Text;
            MinimumSize = new Size(480, 340);
            StartPosition = FormStartPosition.Manual;
            HandleCreated += (s, e) => Theme.DarkTitleBar(Handle);

            _bar = new PaneBar { Dock = DockStyle.Top };
            _bar.AddButton("\uE711", () => L.T("Отключиться", "Disconnect"), () => CloseSessionRequested?.Invoke());
            _bar.AddButton("\uE740", () => L.T("Во весь экран", "Full screen"), () => FullScreenRequested?.Invoke());
            _bar.AddButton("\uE765", () => L.T("Ввести текст клавишами", "Type text as keystrokes"), () => TypeRequested?.Invoke());
            _bar.AddButton("\uE8A0", () => L.T("Вернуть в программу", "Return to the main window"), () => ReturnRequested?.Invoke());
            Controls.Add(_bar);

            ClientSize = clientOnScreen.Size;
            Location = clientOnScreen.Location;
        }

        /// <summary>Take the session's window over from its current parent.</summary>
        public void Attach()
        {
            Session.Dock = DockStyle.Fill;
            Controls.Add(Session);
            Session.Visible = true;
            Session.BringToFront();     // Fill goes in front of the Top bar
        }

        public void Retranslate() => _bar.Retranslate();

        public void UpdateInfo(string state, Color dot)
        {
            Text = Session.Connection.Name;
            // The name is already in the title bar.
            var c = Session.Connection;
            _bar.SetInfo(c.Host + (c.Port != 3389 ? ":" + c.Port : ""), state, dot, true);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.CloseReason == CloseReason.UserClosing && Controls.Contains(Session))
            {
                e.Cancel = true;
                BeginInvoke((Action)(() => ReturnRequested?.Invoke()));
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOVING = 0x0216, WM_EXITSIZEMOVE = 0x0232;
            base.WndProc(ref m);
            if (m.Msg == WM_MOVING) { _moving = true; Moved?.Invoke(Cursor.Position, false); }
            else if (m.Msg == WM_EXITSIZEMOVE && _moving) { _moving = false; Moved?.Invoke(Cursor.Position, true); }
        }
    }
}
