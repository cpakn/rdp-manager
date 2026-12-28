using System;
using System.Drawing;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>
    /// Shown in a session pane when connecting failed or the session ended:
    /// a clear title, the reason with a hint, the error code and Retry / Edit buttons.
    /// </summary>
    internal sealed class ErrorCard : Panel
    {
        private readonly Panel _box;
        private readonly Label _title, _message, _code;
        private readonly Button _retry, _edit;

        public event Action RetryClicked;
        public event Action EditClicked;

        public bool HasContent { get; private set; }

        public ErrorCard()
        {
            BackColor = Theme.SessionBg;
            DoubleBuffered = true;

            _box = new Panel { Width = 520, Height = 260, BackColor = Theme.SessionBg };
            _title = new Label
            {
                Left = 0, Top = 4, Width = 560, Height = 34,
                Font = new Font("Segoe UI", 14F), ForeColor = Theme.Fg, AutoEllipsis = true
            };
            _message = new Label
            {
                Left = 0, Top = 46, Width = 560, Height = 120,
                Font = new Font("Segoe UI", 10F), ForeColor = Theme.FgDim
            };
            _code = new Label
            {
                Left = 0, Top = 170, Width = 560, Height = 20,
                Font = Ui.TextSmall, ForeColor = Theme.FgDisabled
            };
            _retry = new Button { Left = 0, Top = 200, Width = 170, Height = 34 };
            _edit = new Button { Left = 180, Top = 200, Width = 200, Height = 34 };
            Theme.StyleButton(_retry, accent: true);
            Theme.StyleButton(_edit, accent: false);
            _retry.Click += (s, e) => RetryClicked?.Invoke();
            _edit.Click += (s, e) => EditClicked?.Invoke();

            _box.Controls.AddRange(new Control[] { _title, _message, _code, _retry, _edit });
            Controls.Add(_box);
            Resize += (s, e) => Layout2();
        }

        public void SetContent(string title, string message, string code, string retryText, bool showEdit)
        {
            HasContent = true;
            _title.Text = title ?? "";
            _message.Text = message ?? "";
            _code.Text = string.IsNullOrEmpty(code) ? "" : code;
            _retry.Text = retryText;
            _edit.Text = L.T("Изменить сервер…", "Edit server…");
            _edit.Visible = showEdit;
            Layout2();
        }

        public void Clear() => HasContent = false;

        /// <summary>Size the message to its text and center the block in the pane.</summary>
        private void Layout2()
        {
            int textW = Math.Min(560, Math.Max(240, Width - 120));
            _title.Width = _message.Width = _code.Width = textW;
            _box.Width = textW;

            var sz = TextRenderer.MeasureText(_message.Text.Length == 0 ? " " : _message.Text, _message.Font,
                new Size(textW, int.MaxValue), TextFormatFlags.WordBreak);
            _message.Height = Math.Min(sz.Height + 6, 360);
            int y = _message.Top + _message.Height + 8;
            _code.Top = y;
            _code.Visible = _code.Text.Length > 0;
            if (_code.Visible) y += 26;
            _retry.Top = _edit.Top = y + 6;
            _box.Height = _retry.Bottom + 4;

            _box.Left = Math.Max(16, (Width - _box.Width) / 2);
            _box.Top = Math.Max(16, (Height - _box.Height) / 2);
        }
    }
}
