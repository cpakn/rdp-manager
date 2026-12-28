using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RdpManager
{
    internal enum DropKind { None, Window, Left, Right, Return }

    /// <summary>
    /// Dragging a server out of the list, a tab or a pane caption. Polls the mouse instead of relying
    /// on the source control's events, because lists and tabs get rebuilt while a drag is going on.
    /// </summary>
    internal sealed class DragOut : IDisposable
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

        private readonly Func<string, Point, (DropKind kind, Rectangle area)> _hitTest;
        private readonly Timer _timer = new Timer { Interval = 15 };
        private readonly Control _capture;
        private DragGhost _ghost;
        private string _id, _name;
        private Point _start;

        public bool Dragging { get; private set; }
        public event Action<string> Started;
        /// <summary>Raised once per started drag; None means it was cancelled.</summary>
        public event Action<string, DropKind, Point> Dropped;

        public DragOut(Control capture, Func<string, Point, (DropKind, Rectangle)> hitTest)
        {
            _capture = capture;
            _hitTest = hitTest;
            _timer.Tick += (s, e) => Track();
        }

        /// <summary>Tests replace these, so they can drag without moving the real mouse.</summary>
        internal static Func<Point> CursorAt = () => Cursor.Position;
        internal static Func<int, bool> Pressed = vk => (GetAsyncKeyState(vk) & 0x8000) != 0;
        private static bool LeftDown => Pressed(SystemInformation.MouseButtonsSwapped ? 2 : 1);

        /// <summary>The left button went down on a server: it becomes a drag if the mouse moves far enough.</summary>
        public void Arm(string id, string name)
        {
            if (Dragging) return;
            _id = id; _name = name; _start = CursorAt();
            _timer.Start();
        }

        private void Track()
        {
            var p = CursorAt();
            if (!Dragging)
            {
                if (!LeftDown) { _timer.Stop(); return; }
                if (Math.Abs(p.X - _start.X) < 8 && Math.Abs(p.Y - _start.Y) < 8) return;
                Dragging = true;
                Started?.Invoke(_id);
                _capture.Capture = true;   // so the list stops tracking and desktops don't see the mouse
                _ghost = new DragGhost(_name);
            }
            if (Pressed(0x1B)) { Finish(DropKind.None, p); return; }
            var hit = _hitTest(_id, p);
            if (!LeftDown) { Finish(hit.kind, p); return; }
            _ghost.Show(hit.kind, hit.area, p);
        }

        private void Finish(DropKind kind, Point p)
        {
            _timer.Stop();
            _capture.Capture = false;
            _ghost?.Dispose(); _ghost = null;
            Dragging = false;
            Dropped?.Invoke(_id, kind, p);
        }

        public void Dispose() { _timer.Dispose(); _ghost?.Dispose(); }
    }

    /// <summary>Translucent preview of where the desktop will go. Never takes focus or mouse input.</summary>
    internal sealed class DragGhost : Form
    {
        private readonly string _name;
        private DropKind _kind;

        public DragGhost(string name)
        {
            _name = name;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Surface;
            Opacity = 0.82;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x20 | 0x80 | 0x8;   // NOACTIVATE | TRANSPARENT | TOOLWINDOW | TOPMOST
                return cp;
            }
        }

        private string Caption => _kind switch
        {
            DropKind.Window => L.T("В отдельное окно", "Open in its own window"),
            DropKind.Left => L.T("Слева, рядом с открытым", "On the left, side by side"),
            DropKind.Right => L.T("Справа, рядом с открытым", "On the right, side by side"),
            DropKind.Return => L.T("Вернуть в программу", "Return to the main window"),
            _ => _name
        };

        public void Show(DropKind kind, Rectangle area, Point cursor)
        {
            var r = kind == DropKind.Window ? new Rectangle(cursor.X - 60, cursor.Y - 12, 300, 190)
                  : kind == DropKind.None ? new Rectangle(cursor.X + 14, cursor.Y + 10, 180, 28)
                  : area;
            if (kind != _kind) { _kind = kind; Invalidate(); }
            if (Bounds != r) Bounds = r;
            if (!Visible) Show();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            using (var pen = new Pen(Theme.DefaultBorder)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            if (_kind == DropKind.None)
            {
                TextRenderer.DrawText(g, _name, Ui.Text, new Rectangle(8, 0, Width - 16, Height), Theme.Fg, flags);
                return;
            }
            using (var b = new SolidBrush(Theme.HoverBg)) g.FillRectangle(b, 1, 1, Width - 2, 26);
            TextRenderer.DrawText(g, _name, Ui.Text, new Rectangle(10, 1, Width - 20, 26), Theme.Fg, flags);
            TextRenderer.DrawText(g, Caption, Ui.Text, new Rectangle(0, 27, Width, Height - 27), Theme.Fg,
                flags | TextFormatFlags.HorizontalCenter);
        }
    }
}
