using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RdpManager
{
    public enum SessionState { Idle, Connecting, Connected, Disconnected, Failed }

    /// <summary>
    /// A single embedded RDP session: hosts <see cref="RdpAxHost"/> and manages
    /// connect / disconnect / status. The remote desktop is rendered at full screen
    /// resolution and SmartSizing scales it to fill the pane instantly (no clipping,
    /// crisp, no display-mode round-trips). Transient drops auto-reconnect.
    /// </summary>
    public sealed class RdpSession : Panel
    {
        private readonly RdpAxHost _host;
        private readonly System.Windows.Forms.Timer _poll;
        private readonly Label _overlay;
        private dynamic _ocx;
        private DateTime _connectStart;
        private DateTime? _lostAt;
        private bool _everConnected;
        private bool _userClosing;

        // Fit-to-window: SmartSizing scales instantly while resizing; once the size settles the
        // remote resolution is matched to the pane (crisp 1:1). The server accepts display
        // updates at most ~once per second, so calls are debounced and rate-limited.
        private readonly System.Windows.Forms.Timer _settle;
        private Size _applied = Size.Empty;
        private DateTime _lastDisplayCall = DateTime.MinValue;
        private DateTime _connectedAt = DateTime.MinValue;
        private bool _displayUpdateUnsupported;
        private int _displayFailures;

        // Full-screen (the control's own full-screen mode with the connection bar).
        private bool _lastFullScreen;
        private bool _fullScreenWhenConnected;

        // Our own reconnect (with the saved password) when the server drops the session —
        // e.g. idle timeout or a reboot. A fresh logon with credentials also skips the lock screen.
        private int _reconnectAttempts;
        private DateTime _nextReconnectAt;

        // Keep-alive: nudge the remote mouse so the remote machine doesn't idle-lock.
        public static bool KeepAliveEnabled = true;
        private DateTime _lastNudge = DateTime.UtcNow;
        private const double NudgeEverySeconds = 240;

        public RdpConnection Connection { get; private set; }
        public SessionState State { get; private set; } = SessionState.Idle;
        public string LastError { get; private set; }

        public event EventHandler Changed;
        /// <summary>The user pressed "Изменить сервер…" on the error card.</summary>
        public event EventHandler EditRequested;

        private readonly ErrorCard _card;
        private int _logonError;

        public RdpSession(RdpConnection conn)
        {
            Connection = conn;
            Dock = DockStyle.Fill;
            BackColor = Color.Black;

            _overlay = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.FgDim,
                BackColor = Theme.SessionBg,
                Font = new Font("Segoe UI", 11F),
                Text = ""
            };
            Controls.Add(_overlay);

            _card = new ErrorCard { Dock = DockStyle.Fill, Visible = false };
            _card.RetryClicked += () => Connect();
            _card.EditClicked += () => EditRequested?.Invoke(this, EventArgs.Empty);
            Controls.Add(_card);

            _host = new RdpAxHost { Dock = DockStyle.Fill, Visible = false, BackColor = Color.Black };
            _host.Disconnected += OnRdpDisconnected;
            // Don't wait for the next poll tick to show the desktop.
            _host.Connected += PollSoon;
            _host.LogonError += code => { _logonError = code; Log("logon error " + code); };
            _host.FatalError += code =>
            {
                Log("fatal error " + code);
                if (_userClosing) return;
                Fail(L.T("Внутренняя ошибка RDP-клиента", "Internal RDP client error"), L.T("Код ошибки клиента: ", "Client error code: ") + code + L.T(". Попробуйте подключиться ещё раз.", ". Try connecting again."), "fatal " + code);
            };
            Controls.Add(_host);

            _poll = new System.Windows.Forms.Timer { Interval = 700 };
            _poll.Tick += (s, e) => Poll();

            _settle = new System.Windows.Forms.Timer { Interval = 300 };
            _settle.Tick += (s, e) => { _settle.Stop(); ApplyResolution(); };

            SizeChanged += (s, e) =>
            {
                if (State == SessionState.Connected) { _settle.Stop(); _settle.Start(); }
            };
        }

        /// <summary>Match the remote resolution to the pane once resizing has settled.</summary>
        private void ApplyResolution()
        {
            if (_displayUpdateUnsupported || _ocx == null || State != SessionState.Connected) return;
            try
            {
                if (Convert.ToInt32(_ocx.Connected) != 1) return;

                // Give a fresh session a moment to finish initialising before changing its display.
                if ((DateTime.UtcNow - _connectedAt).TotalSeconds < 2.0) { RestartSettle(); return; }
                // Server-side rate limit (~1 call/sec).
                if ((DateTime.UtcNow - _lastDisplayCall).TotalSeconds < 1.2) { RestartSettle(); return; }

                var s = TargetSize();
                if (s == _applied) return;

                _lastDisplayCall = DateTime.UtcNow;
                _ocx.UpdateSessionDisplaySettings(
                    (uint)s.Width, (uint)s.Height, (uint)s.Width, (uint)s.Height, 0u, 100u, 100u);
                _applied = s;
                Log("resolution -> " + s.Width + "x" + s.Height);
            }
            catch (Exception ex)
            {
                // Transient failures happen (e.g. session still settling): retry a few times, then
                // give up — SmartSizing still keeps the desktop filling the window (scaled).
                _displayFailures++;
                Log("UpdateSessionDisplaySettings failed #" + _displayFailures + " (" + ex.Message + ")");
                if (_displayFailures >= 3)
                {
                    _displayUpdateUnsupported = true;
                    Log("display updates disabled - using SmartSizing only");
                }
                else RestartSettle();
            }
        }

        private void RestartSettle() { _settle.Stop(); _settle.Start(); }

        private bool IsFullScreen()
        {
            try { return _ocx != null && Convert.ToBoolean(_ocx.FullScreen); }
            catch { return false; }
        }

        /// <summary>Desired remote resolution: the monitor when full-screen, otherwise the pane.</summary>
        private Size TargetSize()
        {
            if (IsFullScreen())
            {
                try
                {
                    var b = (Screen.FromControl(this) ?? Screen.PrimaryScreen).Bounds.Size;
                    return new Size(Math.Min(b.Width, 8192) & ~1, Math.Min(b.Height, 8192) & ~1);
                }
                catch { }
            }
            return PaneSize();
        }

        public bool IsConnected => State == SessionState.Connected;

        /// <summary>Keyboard focus is inside this desktop.</summary>
        public bool RemoteHasFocus => _host.IsHandleCreated && _host.ContainsFocus;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        /// <summary>Give the remote desktop the keyboard.</summary>
        public void FocusRemote()
        {
            if (!IsConnected) return;
            try
            {
                _host.Focus();
                IntPtr ih = FindInputWindow();
                if (ih != IntPtr.Zero) SetFocus(ih);
            }
            catch (Exception ex) { Log("focus failed: " + ex.Message); }
        }

        /// <summary>
        /// Switch the embedded session to full screen (with the RDP connection bar to restore it).
        /// If it isn't connected yet, goes full screen as soon as it connects.
        /// </summary>
        public void EnterFullScreen()
        {
            if (State != SessionState.Connected || _ocx == null) { _fullScreenWhenConnected = true; return; }
            try
            {
                Try("FullScreenTitle", () => _ocx.FullScreenTitle = Connection.Name + " — RDP Manager");
                _ocx.FullScreen = true;
                Log("full screen ON");
            }
            catch (Exception ex) { Log("full screen failed: " + ex.Message); }
        }

        public void Connect()
        {
            Log("Connect: entered, setting Connecting state");
            SetState(SessionState.Connecting, null, L.T("Подключение к ", "Connecting to ") + Connection.Host + "…");
            Log("Connect: Connecting state set");
            _everConnected = false;
            _lostAt = null;
            _userClosing = false;
            _logonError = 0;
            _connectStart = DateTime.UtcNow;
            try
            {
                Log("Connect: start host=" + Connection.Host + " pane=" + ClientSize.Width + "x" + ClientSize.Height);
                // Must be visible BEFORE CreateControl(), else no window handle -> GetOcx() == null.
                _host.Visible = true;
                _host.BringToFront();
                Log("Connect: creating control");
                if (!_host.IsHandleCreated) _host.CreateControl();
                Log("Connect: control created, getting ocx");
                // Keep the dark "Подключение…" overlay above the (white) control until connected.
                _overlay.BringToFront();
                _ocx = _host.GetOcx();
                if (_ocx == null)
                    throw new InvalidOperationException(L.T("RDP-контрол не инициализировался (нет дескриптора окна).", "The RDP control did not initialise (no window handle)."));

                Log("connect begin " + Connection.Host);
                // Connect at the current pane size (1:1). SmartSizing keeps it filling the window
                // during resizes; ApplyResolution() then re-matches the resolution when it settles.
                var sz = PaneSize();
                _applied = sz;
                _displayUpdateUnsupported = false;
                _displayFailures = 0;
                Configure(_ocx, Connection, sz);

                Log("connect " + Connection.Host + " desktop=" + sz.Width + "x" + sz.Height);
                Update();              // the first Connect() in a process blocks for ~0.3 s: show "connecting" first
                _ocx.Connect();
                Log("connect() returned, polling");
                _poll.Start();
            }
            catch (Exception ex)
            {
                Log("connect FAILED: " + ex.Message);
                Fail(L.T("Не удалось запустить подключение", "Couldn't start the connection"), ex.Message, ex.Message);
            }
        }

        /// <summary>Everything the control has to know before Connect().</summary>
        private static void Configure(dynamic ocx, RdpConnection conn, Size size)
        {
            ocx.Server = conn.Host ?? "";
            ocx.UserName = conn.Username ?? "";
            Try("DesktopSize", () => { ocx.DesktopWidth = size.Width; ocx.DesktopHeight = size.Height; });
            dynamic adv = ocx.AdvancedSettings9;
            Try("ClearTextPassword", () => adv.ClearTextPassword = conn.Password ?? "");
            Try("RDPPort", () => adv.RDPPort = conn.Port);
            Try("EnableCredSspSupport", () => adv.EnableCredSspSupport = true);
            Try("AuthenticationLevel", () => adv.AuthenticationLevel = 0);
            Try("SmartSizing", () => adv.SmartSizing = true);       // scale to fill while resizing
            // Connection bar only appears in full-screen mode (restore/minimize/close buttons).
            Try("DisplayConnectionBar", () => adv.DisplayConnectionBar = true);
            Try("PinConnectionBar", () => adv.PinConnectionBar = false);
            Try("GrabFocusOnConnect", () => adv.GrabFocusOnConnect = false);
            Try("RedirectClipboard", () => adv.RedirectClipboard = true);
            Try("EnableAutoReconnect", () => adv.EnableAutoReconnect = true);
            Try("MaxReconnectAttempts", () => adv.MaxReconnectAttempts = 50);
            // TCP keep-alive so idle connections aren't silently dropped by firewalls/NAT.
            Try("KeepAliveInterval", () => adv.KeepAliveInterval = 60000);
            ApplyPerformance(adv);
            // By default the control sends mouse moves in batches 100 ms apart, so dragging and
            // selecting feel sticky (measured: 58 ms typical delay, 2 ms with this). Not 0: that would
            // let a 1000 Hz mouse flood a slow link.
            Try("minInputSendInterval", () => adv.minInputSendInterval = 10);
            Try("ColorDepth", () => ocx.ColorDepth = 32);
        }

        /// <summary>
        /// Loads the RDP control and compiles the code that sets it up on a background thread, so the
        /// first real connection doesn't freeze the window while that happens.
        /// </summary>
        public static void WarmUp()
        {
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    // Kept loaded: COM would drop the control's DLL again when this thread ends.
                    System.Runtime.InteropServices.NativeLibrary.TryLoad(
                        Path.Combine(Environment.SystemDirectory, "mstscax.dll"), out _);
                    using (var host = new RdpAxHost())
                    {
                        host.CreateControl();
                        dynamic ocx = host.GetOcx();
                        if (ocx == null) return;
                        Configure(ocx, new RdpConnection { Host = "localhost" }, new Size(1024, 768));
                        _ = Convert.ToInt32(ocx.Connected);
                        Log("warm-up done");
                    }
                }
                catch (Exception ex) { Log("warm-up skipped: " + ex.Message); }
            }) { IsBackground = true, Name = "RDP warm-up", Priority = System.Threading.ThreadPriority.BelowNormal };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }

        public void Disconnect()
        {
            _userClosing = true;
            _poll.Stop();
            _settle.Stop();
            try
            {
                if (_ocx != null && Convert.ToInt32(_ocx.Connected) != 0)
                    _ocx.Disconnect();
            }
            catch { }
            _host.Visible = false;
            SetState(SessionState.Disconnected, null, L.T("Отключено", "Disconnected"));
        }

        /// <summary>Poll right after the control's event handler returns.</summary>
        private void PollSoon()
        {
            if (IsDisposed || !IsHandleCreated || _ocx == null) return;
            BeginInvoke((Action)(() => { if (!IsDisposed && !_userClosing) Poll(); }));
        }

        private void Poll()
        {
            try
            {
                int connected;
                try { connected = Convert.ToInt32(_ocx.Connected); }
                catch { return; }

                if (connected == 1)
                {
                    _lostAt = null;
                    if (State != SessionState.Connected)
                    {
                        _everConnected = true;
                        Log("poll: connected=1, entering Connected");
                        if (!_host.Visible) { _host.Visible = true; _host.BringToFront(); }
                        _connectedAt = DateTime.UtcNow;
                        SetState(SessionState.Connected, null, null);
                        Log("poll: Connected state set");
                        RestartSettle();   // if the window changed size while connecting, re-fit
                        if (_fullScreenWhenConnected)
                        {
                            _fullScreenWhenConnected = false;
                            EnterFullScreen();
                        }
                    }
                    else
                    {
                        // Entering/leaving full screen changes the target resolution.
                        bool fs = IsFullScreen();
                        if (fs != _lastFullScreen)
                        {
                            _lastFullScreen = fs;
                            Log("full screen " + (fs ? "entered" : "left"));
                            RestartSettle();
                        }
                        else if (!_displayUpdateUnsupported && _applied != TargetSize() && !_settle.Enabled)
                        {
                            RestartSettle();   // safety net: keep resolution matched to the window
                        }

                        if (KeepAliveEnabled && (DateTime.UtcNow - _lastNudge).TotalSeconds >= NudgeEverySeconds)
                        {
                            _lastNudge = DateTime.UtcNow;
                            NudgeRemote();
                        }
                    }
                }
                else if (connected == 0)
                {
                    if (_userClosing) return;

                    if (_everConnected)
                    {
                        var now = DateTime.UtcNow;
                        if (_lostAt == null)
                        {
                            _lostAt = now;
                            _reconnectAttempts = 0;
                            _nextReconnectAt = now.AddSeconds(1);
                            Log("session lost, ext reason=" + ExtReason());
                        }

                        int reason = ExtReason();
                        if (!IsReconnectable(reason))
                        {
                            Ended(ReasonText(reason), L.T("Нажмите «Подключиться снова», чтобы открыть сеанс заново.", "Click \"Connect again\" to reopen the session."));
                            return;
                        }
                        if ((now - _lostAt.Value).TotalMinutes > 15)
                        {
                            Ended(L.T("Связь с ", "Lost the connection to ") + Connection.Host + L.T(" потеряна", ""),
                                L.T("Программа 15 минут пыталась переподключиться, но компьютер не отвечает. ", "RDP Manager tried to reconnect for 15 minutes, but the computer isn't responding. ") +
                                L.T("Проверьте, включён ли он и есть ли сеть.", "Check that it is on and that the network works."));
                            return;
                        }
                        if (State != SessionState.Connecting)
                            SetState(SessionState.Connecting, null, L.T("Переподключение к ", "Reconnecting to ") + Connection.Host + "…");

                        if (now >= _nextReconnectAt)
                        {
                            _reconnectAttempts++;
                            ReconnectNow();
                            _nextReconnectAt = now.AddSeconds(Math.Min(5 * _reconnectAttempts, 30));
                        }
                    }
                    else if ((DateTime.UtcNow - _connectStart).TotalSeconds > 30)
                    {
                        Fail(L.T("Нет ответа от ", "No response from ") + Connection.Host,
                            L.T("За 30 секунд подключиться не удалось. Проверьте, что компьютер включён, адрес указан ", "Couldn't connect within 30 seconds. Check that the computer is on, the address is ") +
                            L.T("правильно и на нём разрешён удалённый рабочий стол (порт ", "correct and Remote Desktop is enabled on it (port ") + Connection.Port + ").",
                            L.T("таймаут", "timeout"));
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Poll error: " + ex.Message);
            }
        }

        // ---- speed / quality ------------------------------------------------------------

        public static RdpQuality Quality = RdpQuality.Auto;

        // TS_PERF_* flags
        private const int PerfNoWallpaper = 0x01, PerfNoFullWindowDrag = 0x02, PerfNoMenuAnimations = 0x04,
                          PerfNoCursorShadow = 0x20, PerfFontSmoothing = 0x80, PerfDesktopComposition = 0x100;

        private static void ApplyPerformance(dynamic adv)
        {
            // Persistent bitmap cache: screens already seen (desktop, open windows) aren't re-sent.
            Try("BitmapPeristence", () => adv.BitmapPeristence = 1);   // (sic) — the interface's own spelling
            Try("BitmapPersistence", () => adv.BitmapPersistence = 1);
            Try("CachePersistenceActive", () => adv.CachePersistenceActive = 1);
            Try("Compress", () => adv.Compress = 1);

            int net, perf;
            switch (Quality)
            {
                case RdpQuality.Fast:
                    net = 2;   // low-speed broadband profile: no eye candy
                    perf = PerfNoWallpaper | PerfNoFullWindowDrag | PerfNoMenuAnimations | PerfNoCursorShadow | PerfFontSmoothing;
                    break;
                case RdpQuality.Best:
                    net = 6;   // LAN: everything on
                    perf = PerfFontSmoothing | PerfDesktopComposition;
                    break;
                default:
                    net = 7;   // auto-detect: RDP measures bandwidth/latency and adapts on the fly
                    perf = PerfNoMenuAnimations | PerfNoCursorShadow | PerfFontSmoothing | PerfDesktopComposition;
                    break;
            }
            Try("BandwidthDetection", () => adv.BandwidthDetection = (net == 7));
            Try("NetworkConnectionType", () => adv.NetworkConnectionType = (uint)net);
            Try("PerformanceFlags", () => adv.PerformanceFlags = perf);
        }

        // ---- errors -----------------------------------------------------------------------

        /// <summary>The control reported a disconnect (discReason). Before the first successful
        /// connect this means the connection failed: show why, right away.</summary>
        private void OnRdpDisconnected(int reason)
        {
            int ext = ExtReason();
            Log("OnDisconnected reason=" + reason + " ext=" + ext + " logonErr=" + _logonError + (_userClosing ? " (user)" : ""));
            if (_userClosing || IsDisposed) return;

            bool auth = IsAuthError(reason);
            if (_everConnected && !auth) { PollSoon(); return; }   // dropped session: Poll() reconnects

            var (title, hint) = Known(reason);
            string win = WindowsText(reason, ext);
            // Windows explains itself in its own language; with a hint of ours, don't mix two languages.
            if (!string.IsNullOrEmpty(hint) && win != null && win.Any(ch => ch >= 'А' && ch <= 'я') == L.English) win = null;
            string msg = hint;
            if (!string.IsNullOrWhiteSpace(win) && (string.IsNullOrEmpty(hint) || !hint.Contains(win)))
                msg = string.IsNullOrEmpty(hint) ? win : hint + "\n\nWindows: " + win;
            if (string.IsNullOrWhiteSpace(msg))
                msg = L.T("Подключение было прервано. Попробуйте ещё раз или проверьте настройки сервера.", "The connection was interrupted. Try again or check the server settings.");
            Fail(title, msg, L.T("код ", "code ") + reason + (ext > 0 ? L.T(", доп. ", ", extended ") + ext : ""));
        }

        private string WindowsText(int reason, int ext)
        {
            try
            {
                string s = _ocx.GetErrorDescription((uint)reason, (uint)Math.Max(0, ext));
                return s?.Trim();
            }
            catch { return null; }
        }

        private static bool IsAuthError(int r) =>
            r == 2055 || r == 2567 || r == 2823 || r == 3335 || r == 3591 || r == 3847 || r == 4615;

        private (string title, string hint) Known(int r)
        {
            string host = Connection.Host;
            switch (r)
            {
                case 260:
                    return (L.T("Компьютер «", "Computer \"") + host + L.T("» не найден", "\" not found"),
                        L.T("Имя не удалось найти в DNS. Проверьте адрес или укажите IP.", "The name wasn't found in DNS. Check the address or use an IP."));
                case 516:
                case 520:
                    return (L.T("Не удаётся подключиться к ", "Can't connect to ") + host,
                        L.T("Компьютер выключен или недоступен по сети, либо на нём выключен удалённый рабочий стол ", "The computer is off or unreachable, Remote Desktop is disabled on it, ") +
                        L.T("или закрыт порт ", "or it is blocking port ") + Connection.Port + ".");
                case 264:
                    return (L.T("Нет ответа от ", "No response from ") + host, L.T("Время ожидания истекло: компьютер не отвечает.", "Timed out: the computer isn't responding."));
                case 2308:
                    return (L.T("Соединение с ", "The connection to ") + host + L.T(" разорвано", " was closed"), L.T("Сервер закрыл соединение. Попробуйте ещё раз.", "The server closed the connection. Try again."));
                case 2055:
                    return (L.T("Неверный логин или пароль", "Wrong username or password"),
                        L.T("Проверьте имя пользователя (например, ДОМЕН\\имя) и пароль: «Изменить сервер…».", "Check the username (for example, DOMAIN\\name) and the password: \"Edit server…\"."));
                case 2567:
                    return (L.T("Пользователь не найден", "User not found"), L.T("Учётной записи «", "There is no account \"") + Connection.Username + L.T("» нет. Проверьте имя и домен.", "\". Check the name and the domain."));
                case 2823:
                    return (L.T("Учётная запись отключена", "The account is disabled"), L.T("Обратитесь к администратору домена.", "Contact your domain administrator."));
                case 3335:
                    return (L.T("Учётная запись заблокирована", "The account is locked"),
                        L.T("Слишком много неудачных попыток входа. Подождите или попросите администратора разблокировать её.", "Too many failed sign-in attempts. Wait, or ask an administrator to unlock it."));
                case 3591:
                    return (L.T("Срок действия учётной записи истёк", "The account has expired"), L.T("Обратитесь к администратору домена.", "Contact your domain administrator."));
                case 3847:
                case 4615:
                    return (L.T("Нужно сменить пароль", "The password must be changed"),
                        L.T("Срок действия пароля истёк. Смените его (например, войдя через обычный mstsc), затем обновите здесь.", "The password has expired. Change it (for example, by signing in with the regular mstsc), then update it here."));
                default:
                    return (L.T("Не удалось подключиться к ", "Couldn't connect to ") + host, "");
            }
        }

        /// <summary>Connection failed: show the error card.</summary>
        private void Fail(string title, string message, string code)
        {
            _poll.Stop();
            _host.Visible = false;
            _card.SetContent(title, message, code, L.T("Повторить", "Try again"), showEdit: true);
            SetState(SessionState.Failed, title + (string.IsNullOrEmpty(code) ? "" : " (" + code + ")"), null);
        }

        /// <summary>An established session ended for good.</summary>
        private void Ended(string title, string message)
        {
            _poll.Stop();
            _host.Visible = false;
            _card.SetContent(title, message, null, L.T("Подключиться снова", "Connect again"), showEdit: false);
            SetState(SessionState.Disconnected, title, null);
        }

        // ---- auto-reconnect -------------------------------------------------------------

        private int ExtReason()
        {
            try { return Convert.ToInt32(_ocx.ExtendedDisconnectReason); }
            catch { return -1; }
        }

        /// <summary>
        /// Reconnect after network drops (0), server idle timeout (3) and logon timeout (4).
        /// Don't fight a logoff (2, 12), someone else taking the session (5), a disconnect chosen
        /// inside the remote session (1, 11) or the server refusing us (7+).
        /// </summary>
        private static bool IsReconnectable(int reason) =>
            reason == -1 || reason == 0 || reason == 3 || reason == 4;

        private static string ReasonText(int reason)
        {
            switch (reason)
            {
                case 2:
                case 12: return L.T("Выполнен выход из системы", "You were signed out");
                case 5: return L.T("Сеанс занят другим подключением", "The session was taken over by another connection");
                case 1:
                case 11: return L.T("Сеанс отключён на удалённом компьютере", "The session was disconnected on the remote computer");
                case 7: return L.T("Сервер отклонил подключение", "The server refused the connection");
                case 9: return L.T("Недостаточно прав для подключения", "You don't have permission to connect");
                case 10: return L.T("Сервер требует ввести пароль заново", "The server requires the password to be entered again");
                default: return L.T("Сеанс завершён (код ", "The session ended (code ") + reason + ")";
            }
        }

        private void ReconnectNow()
        {
            try
            {
                Log("reconnect attempt #" + _reconnectAttempts);
                var sz = PaneSize();
                _applied = sz;
                Try("DesktopSize", () => { _ocx.DesktopWidth = sz.Width; _ocx.DesktopHeight = sz.Height; });
                dynamic adv = _ocx.AdvancedSettings9;
                Try("ClearTextPassword", () => adv.ClearTextPassword = Connection.Password ?? "");
                _ocx.Connect();
            }
            catch (Exception ex)
            {
                Log("reconnect failed: " + ex.Message);
            }
        }

        // ---- keep-alive -----------------------------------------------------------------

        private const int WM_MOUSEMOVE = 0x0200;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int max);

        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT r);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private static double LocalIdleSeconds()
        {
            var li = new LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref li)) return double.MaxValue;
            return unchecked((uint)Environment.TickCount - li.dwTime) / 1000.0;
        }

        /// <summary>The RDP control's input-handler window (receives mouse/keyboard for the session).</summary>
        private IntPtr FindInputWindow()
        {
            IntPtr found = IntPtr.Zero;
            if (!_host.IsHandleCreated) return found;
            var sb = new System.Text.StringBuilder(64);
            EnumChildWindows(_host.Handle, (h, l) =>
            {
                sb.Clear();
                GetClassName(h, sb, sb.Capacity);
                if (sb.ToString() == "IHWindowClass") { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>
        /// A 1-pixel mouse move and back inside the session, so the remote idle timer (screen lock,
        /// idle disconnect) never fires. Skipped while the user is actively working in this session.
        /// </summary>
        private void NudgeRemote()
        {
            try
            {
                bool userWorkingHere = _host.ContainsFocus && LocalIdleSeconds() < 60;
                if (userWorkingHere) return;
                if ((GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0) return;

                IntPtr ih = FindInputWindow();
                if (ih == IntPtr.Zero) { Log("keep-alive: input window not found"); return; }
                GetClientRect(ih, out var r);
                int x = Math.Max(1, (r.Right - r.Left) / 2), y = Math.Max(1, (r.Bottom - r.Top) / 2);
                PostMessage(ih, WM_MOUSEMOVE, IntPtr.Zero, (IntPtr)(((y + 1) << 16) | ((x + 1) & 0xFFFF)));
                PostMessage(ih, WM_MOUSEMOVE, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xFFFF)));
                Log("keep-alive nudge");
            }
            catch (Exception ex) { Log("keep-alive failed: " + ex.Message); }
        }

        /// <summary>Test hook: a mouse move at a point of the desktop.</summary>
        internal void DebugMouseMove(int x, int y) =>
            PostMessage(FindInputWindow(), WM_MOUSEMOVE, IntPtr.Zero, (IntPtr)((y << 16) | x));

        /// <summary>The current pane size (what the remote connects at); SmartSizing scales to fit on resize.</summary>
        private Size PaneSize()
        {
            var s = ClientSize;
            if (s.Width < 200 || s.Height < 200)
            {
                var p = Parent;
                if (p != null && p.ClientSize.Width >= 200 && p.ClientSize.Height >= 200)
                    s = p.ClientSize;
                else
                {
                    try { s = (Screen.FromControl(this) ?? Screen.PrimaryScreen).WorkingArea.Size; }
                    catch { s = new Size(1280, 800); }
                }
            }
            int w = Math.Min(Math.Max(s.Width, 640), 8192) & ~1;
            int h = Math.Min(Math.Max(s.Height, 480), 8192) & ~1;
            return new Size(w, h);
        }

        private void SetState(SessionState s, string error, string overlayText)
        {
            State = s;
            LastError = error;
            if (overlayText != null && !IsDisposed)
            {
                try { _overlay.Text = overlayText; } catch { }
            }
            bool card = s == SessionState.Failed || s == SessionState.Disconnected;
            if (!card) _card.Clear();
            else if (!_card.HasContent)
                _card.SetContent(overlayText ?? L.T("Отключено", "Disconnected"), "", null, L.T("Подключить", "Connect"), showEdit: false);
            _card.Visible = card;
            if (card) _card.BringToFront();
            _overlay.Visible = !card && s != SessionState.Connected;
            if (_overlay.Visible) _overlay.BringToFront();
            Log("SetState: s=" + s + " overlay set, raising Changed");
            var h = Changed;
            if (h != null)
            {
                if (InvokeRequired) BeginInvoke((Action)(() => h(this, EventArgs.Empty)));
                else h(this, EventArgs.Empty);
                Log("SetState: Changed returned");
            }
        }

        private static void Try(string name, Action a)
        {
            try { a(); }
            catch (Exception ex) { Log(name + " failed: " + ex.Message); }
        }

        private static readonly object _logLock = new object();
        internal static void Log(string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff ") + msg + "\r\n";
            lock (_logLock)
            {
                // %APPDATA%\RdpManager\rdp.log, rotated at 1 MB (one previous file kept).
                try
                {
                    Directory.CreateDirectory(Store.Dir);
                    string path = Path.Combine(Store.Dir, "rdp.log");
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                        File.Move(path, Path.Combine(Store.Dir, "rdp.old.log"), overwrite: true);
                    File.AppendAllText(path, line);
                }
                catch { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _userClosing = true;
                try { _poll?.Stop(); _poll?.Dispose(); } catch { }
                try { _settle?.Stop(); _settle?.Dispose(); } catch { }
                try { if (_ocx != null && Convert.ToInt32(_ocx.Connected) != 0) _ocx.Disconnect(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
