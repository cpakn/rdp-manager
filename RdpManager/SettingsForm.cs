using System;
using System.Drawing;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>App settings: language, layout, connection speed/quality, keep-alive, session restore.</summary>
    public sealed class SettingsForm : Form
    {
        private readonly AppConfig _cfg;
        private RadioButton _left, _top;
        private RadioButton _qAuto, _qFast, _qBest;
        private RadioButton[] _lang;
        private CheckBox _keepAlive, _restore, _reach;

        public SettingsForm(AppConfig cfg)
        {
            _cfg = cfg;
            BuildUi();
            Theme.Apply(this);
            Theme.StyleButton((Button)AcceptButton, accent: true);
        }

        private int _y = 16;

        private void Heading(string text)
        {
            Controls.Add(new Label { Text = text, Left = 18, Top = _y, Width = 464, Height = 20, Font = Ui.TextSemibold });
            _y += 24;
        }

        /// <summary>Radio buttons in their own panel, so each set is exclusive on its own.</summary>
        private RadioButton[] Choice(int selected, params string[] texts)
        {
            var p = new Panel { Left = 18, Top = _y, Width = 464, Height = texts.Length * 25, BackColor = Theme.Bg };
            var r = new RadioButton[texts.Length];
            for (int i = 0; i < texts.Length; i++)
            {
                r[i] = new DarkRadioButton { Text = texts[i], Left = 0, Top = i * 25, Width = 464, Height = 23, Checked = i == selected };
                p.Controls.Add(r[i]);
            }
            Controls.Add(p);
            _y += p.Height + 14;
            return r;
        }

        private CheckBox Check(string text, bool on)
        {
            var c = new DarkCheckBox { Text = text, Left = 18, Top = _y, Width = 464, Height = 23, Checked = on };
            Controls.Add(c);
            _y += 26;
            return c;
        }

        private void BuildUi()
        {
            Text = L.T("Настройки", "Settings");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = Ui.Text;
            HandleCreated += (s, e) => Theme.DarkTitleBar(Handle);

            Heading(L.T("Язык", "Language"));
            _lang = Choice((int)(_cfg.Language ?? UiLanguage.Auto), L.T("Как в Windows", "Same as Windows"), "Русский", "English");

            Heading(L.T("Список серверов", "Server list"));
            var layout = Choice(_cfg.Layout == AppLayout.TopTabs ? 1 : 0, L.T("Слева", "On the left"), L.T("Вкладками сверху", "As tabs at the top"));
            _left = layout[0]; _top = layout[1];

            Heading(L.T("Картинка", "Picture"));
            var q = Choice((int)_cfg.Quality, L.T("Подстраивать под сеть", "Adapt to the network"),
                L.T("Быстрее: без обоев и анимаций (VPN, слабый интернет)", "Faster: no wallpaper or animations (VPN, slow internet)"), L.T("Лучше: всё включено (локальная сеть)", "Better: everything on (local network)"));
            _qAuto = q[0]; _qFast = q[1]; _qBest = q[2];

            Heading(L.T("Работа", "Behaviour"));
            _keepAlive = Check(L.T("Не давать столам блокироваться от бездействия", "Keep desktops from locking when idle"), _cfg.KeepSessionsAlive);
            _restore = Check(L.T("При запуске открывать столы, открытые в прошлый раз", "Reopen the last session's desktops at startup"), _cfg.RestoreSessions);
            _reach = Check(L.T("Раз в минуту проверять, отвечают ли серверы", "Check once a minute whether servers respond"), _cfg.CheckReachability);

            _y += 14;
            var ok = new Button { Text = L.T("Сохранить", "Save"), DialogResult = DialogResult.OK, Width = 100, Height = 28, Left = 280, Top = _y };
            var cancel = new Button { Text = L.T("Отмена", "Cancel"), DialogResult = DialogResult.Cancel, Width = 92, Height = 28, Left = 386, Top = _y };
            ok.Click += (s, e) =>
            {
                _cfg.Layout = _top.Checked ? AppLayout.TopTabs : AppLayout.LeftList;
                _cfg.Language = (UiLanguage)Array.FindIndex(_lang, r => r.Checked);
                _cfg.Quality = _qFast.Checked ? RdpQuality.Fast : _qBest.Checked ? RdpQuality.Best : RdpQuality.Auto;
                _cfg.KeepSessionsAlive = _keepAlive.Checked;
                _cfg.RestoreSessions = _restore.Checked;
                _cfg.CheckReachability = _reach.Checked;
            };
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            ClientSize = new Size(496, _y + 44);
        }
    }
}
