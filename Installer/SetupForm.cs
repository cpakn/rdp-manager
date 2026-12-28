using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdpManagerSetup
{
    /// <summary>Dark install / uninstall window with the artwork banner.</summary>
    internal sealed class SetupForm : Form
    {
        private static readonly Color Bg = Color.FromArgb(22, 22, 25);
        private static readonly Color Surface = Color.FromArgb(31, 31, 35);
        private static readonly Color Fg = Color.FromArgb(236, 234, 236);
        private static readonly Color FgDim = Color.FromArgb(150, 146, 152);
        private static readonly Color Accent = Color.FromArgb(214, 42, 64);
        private static readonly Color AccentHover = Color.FromArgb(232, 60, 82);
        private static readonly Color Ok = Color.FromArgb(76, 175, 80);
        private static readonly Color Border = Color.FromArgb(46, 44, 50);

        private readonly bool _uninstall;
        private readonly CheckBox _chkDesktop, _chkLaunch, _chkRemoveData;
        private readonly Label _status;
        private readonly Button _primary, _secondary;
        private bool _done;

        public SetupForm(bool uninstall)
        {
            _uninstall = uninstall;
            Text = uninstall ? L.T("Удаление RDP Manager", "Uninstall RDP Manager") : L.T("Установка RDP Manager", "Install RDP Manager");
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 400);
            BackColor = Bg;
            ForeColor = Fg;
            Font = new Font("Segoe UI", 9.5F);
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui/app.ico"))
                    if (s != null) Icon = new Icon(s);
            }
            catch { }
            HandleCreated += (s, e) => DarkTitleBar(Handle);

            // Banner
            var banner = new PictureBox { Left = 0, Top = 0, Width = 560, Height = 170, SizeMode = PictureBoxSizeMode.StretchImage };
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui/banner.png"))
                    if (s != null) banner.Image = new Bitmap(Image.FromStream(s));
            }
            catch { }
            Controls.Add(banner);

            var title = new Label
            {
                Text = "RDP Manager",
                Font = new Font("Segoe UI Semibold", 16F),
                ForeColor = Fg,
                AutoSize = true,
                Left = 26, Top = 184
            };
            Controls.Add(title);

            string sub;
            if (uninstall) sub = L.T("Версия ", "Version ") + (SetupCore.InstalledVersion ?? SetupCore.Version);
            else if (SetupCore.IsInstalled)
                sub = L.T("Версия ", "Version ") + SetupCore.Version + L.T("  ·  обновление с ", "  ·  updating from ") + (SetupCore.InstalledVersion ?? L.T("предыдущей", "the previous one"));
            else sub = L.T("Версия ", "Version ") + SetupCore.Version + L.T("  ·  менеджер удалённых рабочих столов", "  ·  remote desktop manager");
            Controls.Add(new Label { Text = sub, ForeColor = FgDim, AutoSize = true, Left = 28, Top = 218 });

            var info = new Label
            {
                Left = 28, Top = 248, Width = 504, Height = 40, ForeColor = FgDim,
                Text = uninstall
                    ? L.T("Будут удалены программа, ярлыки и запись в «Приложениях».\nСохранённые серверы останутся, если не отметить пункт ниже.", "Removes the program, its shortcuts and its entry in Apps.\nYour saved servers are kept unless you tick the box below.")
                    : L.T("Папка установки (права администратора не нужны):\n", "Install folder (no administrator rights needed):\n") + SetupCore.InstallDir
            };
            Controls.Add(info);

            int y = 296;
            if (uninstall)
            {
                _chkRemoveData = MakeCheck(L.T("Удалить сохранённые серверы и пароли", "Delete saved servers and passwords"), false, y);
                Controls.Add(_chkRemoveData);
            }
            else
            {
                _chkDesktop = MakeCheck(L.T("Создать ярлык на рабочем столе", "Create a desktop shortcut"), true, y);
                _chkLaunch = MakeCheck(L.T("Запустить после установки", "Launch when finished"), true, y + 26);
                Controls.Add(_chkDesktop);
                Controls.Add(_chkLaunch);
            }

            // Bottom bar
            var bar = new Panel { Left = 0, Top = 352, Width = 560, Height = 48, BackColor = Surface };
            bar.Paint += (s, e) => { using (var p = new Pen(Border)) e.Graphics.DrawLine(p, 0, 0, bar.Width, 0); };
            _status = new Label { Left = 20, Top = 15, Width = 280, Height = 20, ForeColor = FgDim, BackColor = Surface, Text = "" };
            _primary = MakeButton(uninstall ? L.T("Удалить", "Uninstall") : (SetupCore.IsInstalled ? L.T("Обновить", "Update") : L.T("Установить", "Install")), true);
            _primary.Left = 560 - 20 - 130; _primary.Top = 9;
            _secondary = MakeButton(L.T("Отмена", "Cancel"), false);
            _secondary.Left = _primary.Left - 10 - 100; _secondary.Top = 9;
            _primary.Click += async (s, e) => await OnPrimary();
            _secondary.Click += (s, e) => Close();
            bar.Controls.Add(_status);
            bar.Controls.Add(_secondary);
            bar.Controls.Add(_primary);
            Controls.Add(bar);

            AcceptButton = _primary;
            CancelButton = _secondary;
        }

        private CheckBox MakeCheck(string text, bool on, int y) =>
            new CheckBox { Text = text, Checked = on, AutoSize = true, Left = 28, Top = y, ForeColor = Fg, BackColor = Bg, Cursor = Cursors.Hand };

        private Button MakeButton(string text, bool accent)
        {
            var b = new Button
            {
                Text = text,
                Width = accent ? 130 : 100,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = accent ? Accent : Surface,
                ForeColor = accent ? Color.White : Fg,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderSize = accent ? 0 : 1;
            b.FlatAppearance.BorderColor = Border;
            b.FlatAppearance.MouseOverBackColor = accent ? AccentHover : Color.FromArgb(42, 40, 46);
            b.FlatAppearance.MouseDownBackColor = accent ? Color.FromArgb(150, 28, 44) : Color.FromArgb(54, 50, 58);
            return b;
        }

        private async Task OnPrimary()
        {
            if (_done)
            {
                if (!_uninstall && _chkLaunch.Checked)
                {
                    try { SetupCore.LaunchApp(); } catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
                }
                Close();
                return;
            }

            // Files are locked while the app runs from the install folder.
            while (SetupCore.IsAppRunning())
            {
                var r = MessageBox.Show(this, L.T("RDP Manager сейчас запущен. Закройте его и нажмите «Повтор».", "RDP Manager is running. Close it and click \"Retry\"."),
                    Text, MessageBoxButtons.RetryCancel, MessageBoxIcon.Information);
                if (r != DialogResult.Retry) return;
            }

            _primary.Enabled = _secondary.Enabled = false;
            foreach (Control c in Controls) if (c is CheckBox cb) cb.Enabled = false;
            try
            {
                if (_uninstall)
                {
                    bool removeData = _chkRemoveData.Checked;
                    SetStatus(L.T("Удаление …", "Uninstalling …"), FgDim);
                    await Task.Run(() => SetupCore.Uninstall(removeData));
                    SetStatus(L.T("✓  RDP Manager удалён", "✓  RDP Manager removed"), Ok);
                    _primary.Text = L.T("Закрыть", "Close");
                }
                else
                {
                    bool desktop = _chkDesktop.Checked;
                    await Task.Run(() => SetupCore.Install(desktop, msg => BeginInvoke((Action)(() => SetStatus(msg, FgDim)))));
                    SetStatus(L.T("✓  Установлено", "✓  Installed"), Ok);
                    _primary.Text = _chkLaunch.Checked ? L.T("Запустить", "Launch") : L.T("Готово", "Done");
                }
                _done = true;
                _primary.Enabled = true;
                _secondary.Visible = false;
            }
            catch (Exception ex)
            {
                SetStatus(L.T("Ошибка", "Error"), Accent);
                MessageBox.Show(this, (_uninstall ? L.T("Не удалось удалить:\n", "Couldn't uninstall:\n") : L.T("Не удалось установить:\n", "Couldn't install:\n")) + ex.Message,
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                _primary.Enabled = _secondary.Enabled = true;
                foreach (Control c in Controls) if (c is CheckBox cb) cb.Enabled = true;
            }
        }

        private void SetStatus(string text, Color color)
        {
            _status.Text = text;
            _status.ForeColor = color;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private static void DarkTitleBar(IntPtr hwnd)
        {
            int on = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
        }
    }
}
