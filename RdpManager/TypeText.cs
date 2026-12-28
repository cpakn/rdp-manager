using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>Types text into a remote desktop as key presses, for places where pasting doesn't work.</summary>
    internal static class KeyTyper
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        // Sized as the native union (its largest member is MOUSEINPUT: 32 bytes on x64).
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint n, INPUT[] inputs, int size);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private const uint KeyUp = 2, Unicode = 4, Scan = 8;
        private const ushort ScShift = 0x2A, ScEnter = 0x1C, ScTab = 0x0F;

        private static readonly Dictionary<char, (ushort sc, bool shift)> Us = BuildUsLayout();

        private static Dictionary<char, (ushort, bool)> BuildUsLayout()
        {
            var d = new Dictionary<char, (ushort, bool)>();
            void Row(int first, string plain, string shifted)
            {
                for (int i = 0; i < plain.Length; i++)
                {
                    d[plain[i]] = ((ushort)(first + i), false);
                    d[shifted[i]] = ((ushort)(first + i), true);
                }
            }
            Row(0x02, "1234567890-=", "!@#$%^&*()_+");
            Row(0x10, "qwertyuiop[]", "QWERTYUIOP{}");
            Row(0x1E, "asdfghjkl;'`", "ASDFGHJKL:\"~");
            Row(0x2B, "\\zxcvbnm,./", "|ZXCVBNM<>?");
            d[' '] = (0x39, false);
            return d;
        }

        private static INPUT Key(ushort code, uint flags) =>
            new INPUT { type = 1, ki = new KEYBDINPUT { wScan = code, dwFlags = flags } };

        private static INPUT[] Press(ushort sc, bool shift) => shift
            ? new[] { Key(ScShift, Scan), Key(sc, Scan), Key(sc, Scan | KeyUp), Key(ScShift, Scan | KeyUp) }
            : new[] { Key(sc, Scan), Key(sc, Scan | KeyUp) };

        /// <summary>
        /// asKeyboard: real key codes of the US layout (consoles, BIOS); otherwise characters are sent
        /// as Unicode and the remote keyboard layout doesn't matter. Stops at once if the desktop loses
        /// focus, so the text can never land in another window. Returns null, or why it stopped.
        /// </summary>
        public static async Task<string> TypeAsync(RdpSession session, string text, bool asKeyboard)
        {
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var form = session.FindForm();
            if (form == null || !session.IsConnected) return L.T("Стол не подключён.", "The desktop isn't connected.");
            form.Activate();
            session.FocusRemote();
            await Task.Delay(250);

            for (int i = 0; i < text.Length; i++)
            {
                if (session.IsDisposed || !session.IsConnected || !session.RemoteHasFocus ||
                    GetForegroundWindow() != (session.FindForm()?.Handle ?? IntPtr.Zero))
                    return L.T("Ввод прерван: стол потерял фокус. Введено символов: ", "Typing stopped: the desktop lost focus. Characters typed: ") + i + L.T(" из ", " of ") + text.Length + ".";

                char c = text[i];
                INPUT[] keys;
                if (c == '\n') keys = Press(ScEnter, false);
                else if (c == '\t') keys = Press(ScTab, false);
                else if (asKeyboard && Us.TryGetValue(c, out var k)) keys = Press(k.sc, k.shift);
                else keys = new[] { Key(c, Unicode), Key(c, Unicode | KeyUp) };

                if (SendInput((uint)keys.Length, keys, Marshal.SizeOf<INPUT>()) != keys.Length)
                    return L.T("Windows не дала отправить нажатия клавиш.", "Windows blocked the keystrokes.");
                await Task.Delay(15);
            }
            return null;
        }

        /// <summary>Characters the "as keyboard" mode has no key for.</summary>
        public static bool HasNonUsChars(string text)
        {
            foreach (char c in text)
                if (c != '\r' && c != '\n' && c != '\t' && !Us.ContainsKey(c)) return true;
            return false;
        }
    }

    /// <summary>Asks what to type; starts with the clipboard's text.</summary>
    internal sealed class TypeTextForm : Form
    {
        private readonly TextBox _text;
        private readonly CheckBox _enter;
        private readonly RadioButton _keyboard;
        private readonly Label _note;

        public string TextToType => _text.Text + (_enter.Checked ? "\n" : "");
        public bool AsKeyboard => _keyboard.Checked;

        public TypeTextForm(string server, string initial)
        {
            Text = L.T("Ввести текст: ", "Type text: ") + server;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(520, 312);
            BackColor = Theme.Bg; ForeColor = Theme.Fg;
            Font = Ui.Text;
            HandleCreated += (s, e) => Theme.DarkTitleBar(Handle);

            Controls.Add(new Label
            {
                Text = L.T("Наберётся на удалённом столе там, где стоит курсор.", "Typed on the remote desktop at the cursor."),
                Left = 16, Top = 14, Width = 488, Height = 20
            });
            _text = new TextBox
            {
                Left = 16, Top = 40, Width = 488, Height = 104, Multiline = true, AcceptsReturn = true,
                ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 10F), Text = initial ?? ""
            };
            Theme.DarkScrollBars(_text);
            Controls.Add(_text);

            var normal = new DarkRadioButton { Text = L.T("Обычный ввод, раскладка не важна", "Normal input, any keyboard layout"), Left = 16, Top = 154, Width = 488, Height = 22, Checked = true };
            _keyboard = new DarkRadioButton { Text = L.T("Как с клавиатуры: консоль виртуалки, BIOS, iLO", "Like a real keyboard: VM console, BIOS, iLO"), Left = 16, Top = 178, Width = 488, Height = 22 };
            _note = new Label { Left = 34, Top = 201, Width = 470, Height = 36 };
            _enter = new DarkCheckBox { Text = L.T("Нажать Enter в конце", "Press Enter at the end"), Left = 16, Top = 238, Width = 300, Height = 22 };
            Controls.AddRange(new Control[] { normal, _keyboard, _note, _enter });

            var ok = new Button { Text = L.T("Ввести", "Type"), DialogResult = DialogResult.OK, Left = 314, Top = 270, Width = 92, Height = 28 };
            var cancel = new Button { Text = L.T("Отмена", "Cancel"), DialogResult = DialogResult.Cancel, Left = 412, Top = 270, Width = 92, Height = 28 };
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;

            Theme.Apply(this);
            Theme.StyleButton(ok, accent: true);
            _note.ForeColor = Theme.FgDim;

            void Update()
            {
                ok.Enabled = _text.TextLength > 0;
                _note.Text = !_keyboard.Checked ? ""
                    : KeyTyper.HasNonUsChars(_text.Text)
                        ? L.T("Русские буквы так не набрать, в консоли они могут потеряться.", "Only US keyboard characters can be typed this way; others may be lost.")
                        : L.T("На удалённом столе должна быть включена английская раскладка.", "The remote desktop must be using the US keyboard layout.");
            }
            _text.TextChanged += (s, e) => Update();
            _keyboard.CheckedChanged += (s, e) => Update();
            Update();
            Shown += (s, e) => { _text.Focus(); _text.SelectAll(); };
        }
    }
}
