using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>
    /// Export / import of saved servers to a portable .rdpm file.
    /// Stored passwords are DPAPI-bound to this Windows account and PC, so for export they are
    /// re-encrypted with a passphrase (PBKDF2-SHA256 → AES-256-GCM). Without a passphrase the
    /// file carries no passwords at all.
    /// </summary>
    internal static class Transfer
    {
        public const string Extension = ".rdpm";
        private const string Magic = "rdpmanager-export";
        private const int Iterations = 300_000;
        private const string CheckText = "RDPM-OK";

        private sealed class FileModel
        {
            public string Format { get; set; }
            public int Version { get; set; }
            public string Salt { get; set; }        // null → no passwords in the file
            public int Iterations { get; set; }
            public string Check { get; set; }       // encrypted CheckText: verifies the passphrase
            public List<Item> Connections { get; set; } = new List<Item>();
        }

        private sealed class Item
        {
            public string Name { get; set; }
            public string Host { get; set; }
            public int Port { get; set; }
            public string Username { get; set; }
            public string Password { get; set; }    // AES-GCM: base64(nonce|cipher|tag), or null
        }

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        // ---- core (UI-free, used by tests too) -------------------------------------------

        /// <summary>Serialize connections. passphrase == null → passwords are left out.</summary>
        public static string Export(IEnumerable<RdpConnection> conns, string passphrase)
        {
            var m = new FileModel { Format = Magic, Version = 1 };
            byte[] key = null;
            if (!string.IsNullOrEmpty(passphrase))
            {
                byte[] salt = RandomNumberGenerator.GetBytes(16);
                m.Salt = Convert.ToBase64String(salt);
                m.Iterations = Iterations;
                key = DeriveKey(passphrase, salt, Iterations);
                m.Check = Seal(key, CheckText);
            }
            foreach (var c in conns)
            {
                m.Connections.Add(new Item
                {
                    Name = c.Name, Host = c.Host, Port = c.Port, Username = c.Username,
                    Password = key != null && c.HasPassword ? Seal(key, c.Password ?? "") : null
                });
            }
            return JsonSerializer.Serialize(m, Json);
        }

        /// <summary>True if the file's passwords need a passphrase.</summary>
        public static bool NeedsPassphrase(string json) => !string.IsNullOrEmpty(Parse(json).Salt);

        /// <summary>Parse a file into new connections (passwords re-encrypted with DPAPI for this user).</summary>
        public static List<RdpConnection> Import(string json, string passphrase)
        {
            var m = Parse(json);
            byte[] key = null;
            if (!string.IsNullOrEmpty(m.Salt))
            {
                if (string.IsNullOrEmpty(passphrase)) throw new InvalidDataException(L.T("Нужна парольная фраза.", "A passphrase is required."));
                key = DeriveKey(passphrase, Convert.FromBase64String(m.Salt), m.Iterations > 0 ? m.Iterations : Iterations);
                string check;
                try { check = Open(key, m.Check); } catch { check = null; }
                if (check != CheckText) throw new WrongPassphraseException();
            }
            var list = new List<RdpConnection>();
            foreach (var it in m.Connections ?? new List<Item>())
            {
                if (string.IsNullOrWhiteSpace(it.Host)) continue;
                var c = new RdpConnection
                {
                    Name = it.Name ?? "", Host = it.Host.Trim(),
                    Port = it.Port > 0 ? it.Port : 3389, Username = it.Username ?? ""
                };
                if (key != null && !string.IsNullOrEmpty(it.Password)) c.Password = Open(key, it.Password);
                list.Add(c);
            }
            return list;
        }

        /// <summary>Merge into the config: same host+port+user updates the existing entry. Returns (added, updated).</summary>
        public static (int added, int updated) Merge(AppConfig cfg, List<RdpConnection> incoming)
        {
            int added = 0, updated = 0;
            foreach (var n in incoming)
            {
                var ex = cfg.Connections.FirstOrDefault(c =>
                    string.Equals(c.Host, n.Host, StringComparison.OrdinalIgnoreCase) && c.Port == n.Port &&
                    string.Equals(c.Username, n.Username, StringComparison.OrdinalIgnoreCase));
                if (ex == null) { cfg.Connections.Add(n); added++; }
                else
                {
                    if (!string.IsNullOrWhiteSpace(n.Name)) ex.Name = n.Name;
                    if (n.HasPassword) ex.EncryptedPassword = n.EncryptedPassword;
                    updated++;
                }
            }
            return (added, updated);
        }

        private sealed class WrongPassphraseException : Exception
        {
            public WrongPassphraseException() : base(L.T("Неверная парольная фраза.", "Wrong passphrase.")) { }
        }

        private static FileModel Parse(string json)
        {
            FileModel m;
            try { m = JsonSerializer.Deserialize<FileModel>(json, Json); }
            catch { throw new InvalidDataException(L.T("Это не файл экспорта RDP Manager.", "This is not an RDP Manager export file.")); }
            if (m == null || m.Format != Magic) throw new InvalidDataException(L.T("Это не файл экспорта RDP Manager.", "This is not an RDP Manager export file."));
            return m;
        }

        private static byte[] DeriveKey(string pass, byte[] salt, int iterations) =>
            Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pass), salt, iterations, HashAlgorithmName.SHA256, 32);

        private static string Seal(byte[] key, string plain)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] pt = Encoding.UTF8.GetBytes(plain);
            byte[] ct = new byte[pt.Length];
            byte[] tag = new byte[16];
            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, pt, ct, tag);
            return Convert.ToBase64String(nonce.Concat(ct).Concat(tag).ToArray());
        }

        private static string Open(byte[] key, string blob)
        {
            byte[] all = Convert.FromBase64String(blob);
            if (all.Length < 28) throw new CryptographicException("short");
            byte[] nonce = all.AsSpan(0, 12).ToArray();
            byte[] tag = all.AsSpan(all.Length - 16).ToArray();
            byte[] ct = all.AsSpan(12, all.Length - 28).ToArray();
            byte[] pt = new byte[ct.Length];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, ct, tag, pt);
            return Encoding.UTF8.GetString(pt);
        }

        // ---- UI ---------------------------------------------------------------------------

        public static void ExportUi(IWin32Window owner, AppConfig cfg)
        {
            if (cfg.Connections.Count == 0)
            {
                MessageBox.Show(owner, L.T("Нет сохранённых серверов для экспорта.", "There are no saved servers to export."), L.T("Экспорт", "Export"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string pass;
            using (var dlg = new PassphraseForm(export: true))
            {
                if (dlg.ShowDialog(owner) != DialogResult.OK) return;
                pass = dlg.IncludePasswords ? dlg.Passphrase : null;
            }
            using (var sfd = new SaveFileDialog
            {
                Title = L.T("Экспорт серверов", "Export servers"),
                Filter = L.T("Серверы RDP Manager (*.rdpm)|*.rdpm", "RDP Manager servers (*.rdpm)|*.rdpm"),
                FileName = "RDP_servers_" + DateTime.Now.ToString("yyyy-MM-dd") + Extension
            })
            {
                if (sfd.ShowDialog(owner) != DialogResult.OK) return;
                File.WriteAllText(sfd.FileName, Export(cfg.Connections, pass), new UTF8Encoding(false));
                MessageBox.Show(owner,
                    L.T("Сохранено серверов: ", "Servers saved: ") + cfg.Connections.Count + (pass != null ? L.T(" (с паролями).", " (with passwords).") : L.T(" (без паролей).", " (without passwords).")) +
                    L.T("\n\nНа другом компьютере: Меню → Импорт серверов…", "\n\nOn the other computer: Menu → Import servers…"),
                    L.T("Экспорт", "Export"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        /// <summary>Returns true if the config changed.</summary>
        public static bool ImportUi(IWin32Window owner, AppConfig cfg)
        {
            string path;
            using (var ofd = new OpenFileDialog { Title = L.T("Импорт серверов", "Import servers"), Filter = L.T("Серверы RDP Manager (*.rdpm)|*.rdpm|Все файлы|*.*", "RDP Manager servers (*.rdpm)|*.rdpm|All files|*.*") })
            {
                if (ofd.ShowDialog(owner) != DialogResult.OK) return false;
                path = ofd.FileName;
            }
            return ImportFile(owner, cfg, path);
        }

        public static bool ImportFile(IWin32Window owner, AppConfig cfg, string path)
        {
            try
            {
                string json = File.ReadAllText(path);
                List<RdpConnection> items;
                if (NeedsPassphrase(json))
                {
                    while (true)
                    {
                        string pass;
                        using (var dlg = new PassphraseForm(export: false))
                        {
                            if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
                            pass = dlg.Passphrase;
                        }
                        try { items = Import(json, pass); break; }
                        catch (WrongPassphraseException ex)
                        {
                            MessageBox.Show(owner, ex.Message, L.T("Импорт", "Import"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                }
                else items = Import(json, null);

                var (added, updated) = Merge(cfg, items);
                MessageBox.Show(owner, L.T("Добавлено: ", "Added: ") + added + L.T("\nОбновлено: ", "\nUpdated: ") + updated, L.T("Импорт", "Import"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return added + updated > 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, L.T("Не удалось импортировать:\n", "Import failed:\n") + ex.Message, L.T("Импорт", "Import"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
    }

    /// <summary>Asks for the passphrase protecting passwords in an export file.</summary>
    internal sealed class PassphraseForm : Form
    {
        private readonly bool _export;
        private readonly CheckBox _include;
        private readonly TextBox _p1, _p2;
        private readonly Label _err;

        public bool IncludePasswords => !_export || _include.Checked;
        public string Passphrase => _p1.Text;

        public PassphraseForm(bool export)
        {
            _export = export;
            Text = export ? L.T("Экспорт серверов", "Export servers") : L.T("Импорт серверов", "Import servers");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            BackColor = Theme.Bg; ForeColor = Theme.Fg;
            Font = new Font("Segoe UI", 9.5F);
            ClientSize = new Size(400, export ? 268 : 178);
            HandleCreated += (s, e) => Theme.DarkTitleBar(Handle);

            int y = 16;
            Controls.Add(new Label
            {
                Left = 18, Top = y, Width = 366, Height = 40, ForeColor = Theme.FgDim,
                Text = export
                    ? L.T("Пароли в файле шифруются вашей парольной фразой.\nЕё спросят при импорте на другом компьютере.", "Passwords in the file are encrypted with your passphrase.\nYou will need it to import them on another computer.")
                    : L.T("Файл защищён парольной фразой.\nВведите ту, что задали при экспорте.", "This file is protected by a passphrase.\nEnter the one set when it was exported.")
            });
            y += 50;

            if (export)
            {
                _include = new DarkCheckBox { Text = L.T("Включить пароли", "Include passwords"), Left = 18, Top = y, AutoSize = true, Checked = true };
                Controls.Add(_include);
                y += 34;
            }

            Controls.Add(new Label { Text = L.T("Парольная фраза", "Passphrase"), Left = 18, Top = y + 3, Width = 130 });
            _p1 = new TextBox { Left = 152, Top = y, Width = 230, UseSystemPasswordChar = true };
            Controls.Add(_p1);
            y += 36;

            if (export)
            {
                Controls.Add(new Label { Text = L.T("Ещё раз", "Repeat"), Left = 18, Top = y + 3, Width = 130 });
                _p2 = new TextBox { Left = 152, Top = y, Width = 230, UseSystemPasswordChar = true };
                Controls.Add(_p2);
                y += 34;
                _include.CheckedChanged += (s, e) => _p1.Enabled = _p2.Enabled = _include.Checked;
            }

            _err = new Label { Left = 18, Top = y, Width = 366, Height = 20, ForeColor = Theme.Fail };
            Controls.Add(_err);

            var ok = new Button { Text = export ? L.T("Далее", "Next") : L.T("Импорт", "Import"), Width = 110, Height = 30, Left = 160, Top = ClientSize.Height - 44 };
            var cancel = new Button { Text = L.T("Отмена", "Cancel"), DialogResult = DialogResult.Cancel, Width = 100, Height = 30, Left = 282, Top = ClientSize.Height - 44 };
            ok.Click += (s, e) =>
            {
                if (IncludePasswords)
                {
                    if (_p1.Text.Length < 4) { _err.Text = L.T("Минимум 4 символа.", "At least 4 characters."); return; }
                    if (_export && _p1.Text != _p2.Text) { _err.Text = L.T("Фразы не совпадают.", "The passphrases don't match."); return; }
                }
                DialogResult = DialogResult.OK;
            };
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;

            Theme.Apply(this);
            Theme.StyleButton(ok, accent: true);
            Shown += (s, e) => _p1.Focus();
        }
    }
}
