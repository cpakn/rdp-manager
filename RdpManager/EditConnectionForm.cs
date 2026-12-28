using System;
using System.Drawing;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>Add / edit a single RDP connection.</summary>
    public sealed class EditConnectionForm : Form
    {
        private readonly RdpConnection _conn;
        private readonly bool _isNew;

        private TextBox _name, _host, _user, _pass;
        private TextBox _port;
        private CheckBox _showPass;

        public RdpConnection Result => _conn;

        public EditConnectionForm(RdpConnection existing)
        {
            _isNew = existing == null;
            _conn = existing ?? new RdpConnection();
            BuildUi();
            LoadValues();
            Theme.Apply(this);
            Theme.StyleButton((Button)AcceptButton, accent: true);
        }

        private void BuildUi()
        {
            Text = _isNew ? L.T("Новое подключение", "New connection") : L.T("Изменить подключение", "Edit connection");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            ClientSize = new Size(420, 314);
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = new Font("Segoe UI", 9.5F);

            HandleCreated += (s, e) => Theme.DarkTitleBar(Handle);

            int lx = 18, fx = 130, fw = 272, y = 20, row = 40;

            Controls.Add(MakeLabel(L.T("Название:", "Name:"), lx, y + 3));
            _name = MakeText(fx, y, fw); Controls.Add(_name); y += row;

            Controls.Add(MakeLabel(L.T("Адрес:", "Address:"), lx, y + 3));
            _host = MakeText(fx, y, 155); Controls.Add(_host);
            Controls.Add(MakeLabel(L.T("Порт:", "Port:"), fx + 162, y + 3));
            _port = MakeText(fx + 208, y, 64); _port.MaxLength = 5;
            Controls.Add(_port); y += row;

            Controls.Add(MakeLabel(L.T("Пользователь:", "Username:"), lx, y + 3));
            _user = MakeText(fx, y, fw); Controls.Add(_user); y += row;

            Controls.Add(MakeLabel(L.T("Пароль:", "Password:"), lx, y + 3));
            _pass = MakeText(fx, y, fw); _pass.UseSystemPasswordChar = true; Controls.Add(_pass); y += 30;

            _showPass = new DarkCheckBox { Text = L.T("Показать пароль", "Show password"), Left = fx, Top = y, AutoSize = true };
            _showPass.CheckedChanged += (s, e) => _pass.UseSystemPasswordChar = !_showPass.Checked;
            Controls.Add(_showPass); y += 40;

            var hint = new Label
            {
                Left = lx, Top = y, Width = 384, Height = 44,
                ForeColor = Theme.FgDim,
                Text = L.T("Пароль хранится зашифрованным, прочитать его\nможно только под вашей учёткой на этом ПК.", "The password is stored encrypted. It can only be read\nunder your account on this PC.")
            };
            Controls.Add(hint);

            var ok = new Button { Text = L.T("Сохранить", "Save"), DialogResult = DialogResult.OK, Width = 110, Height = 30, Left = 180, Top = 272 };
            var cancel = new Button { Text = L.T("Отмена", "Cancel"), DialogResult = DialogResult.Cancel, Width = 90, Height = 30, Left = 300, Top = 272 };
            ok.Click += OnOk;
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
        }

        private void LoadValues()
        {
            _name.Text = _conn.Name;
            _host.Text = _conn.Host;
            _port.Text = _conn.Port.ToString();
            _user.Text = _conn.Username;
            _pass.Text = _conn.Password;
        }

        private void OnOk(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_host.Text))
            {
                MessageBox.Show(L.T("Укажите адрес сервера.", "Enter the server address."), "RDP Manager",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }
            if (!int.TryParse(_port.Text.Trim(), out int port) || port < 1 || port > 65535)
            {
                MessageBox.Show(L.T("Порт: число от 1 до 65535, обычно 3389.", "Port must be a number from 1 to 65535, usually 3389."), "RDP Manager",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }
            _conn.Name = string.IsNullOrWhiteSpace(_name.Text) ? _host.Text.Trim() : _name.Text.Trim();
            _conn.Host = _host.Text.Trim();
            _conn.Port = port;
            _conn.Username = _user.Text.Trim();
            _conn.Password = _pass.Text;
        }

        private static Label MakeLabel(string t, int x, int y) =>
            new Label { Text = t, Left = x, Top = y, AutoSize = true, ForeColor = Theme.Fg };

        private static TextBox MakeText(int x, int y, int w) =>
            new TextBox { Left = x, Top = y, Width = w };
    }
}
