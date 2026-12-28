using System;
using System.IO;
using System.Windows.Forms;

namespace RdpManager
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                RdpSession.Log("UNHANDLED: " + (ex?.GetType().Name) + ": " + ex?.Message);
                Log(ex);
            };
            Application.ThreadException += (s, e) =>
            {
                RdpSession.Log("THREADEXCEPTION: " + e.Exception.GetType().Name + ": " + e.Exception.Message +
                               "\r\n" + e.Exception.StackTrace);
                Log(e.Exception);
            };
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            // Diagnostic: log every managed exception the instant it is thrown (even if later
            // swallowed), but only ones that pass through our own code, to keep the noise down.
            AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
            {
                try
                {
                    var st = e.Exception.StackTrace;
                    if (st != null && st.Contains("RdpManager"))
                        RdpSession.Log("FIRSTCHANCE: " + e.Exception.GetType().Name + ": " + e.Exception.Message);
                }
                catch { }
            };

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args != null && Array.IndexOf(args, "--selftest") >= 0)
            {
                SelfTest.Run();
                return;
            }

            // Dev diagnostic: real main window, auto-connects the first saved connection after 1.5s,
            // closes after 15s. Reproduces the full UI connect path.
            if (args != null && Array.IndexOf(args, "--uiconnecttest") >= 0)
            {
                var f = new MainForm();
                f.Shown += (s, e) =>
                {
                    var t = new System.Windows.Forms.Timer { Interval = 1500 };
                    t.Tick += (a, b) => { t.Stop(); RdpSession.Log("UIT: auto-connect"); f.DebugConnectFirst(); };
                    t.Start();
                    var m = new System.Windows.Forms.Timer { Interval = 5000 };
                    m.Tick += (a, b) => { m.Stop(); RdpSession.Log("UIT: maximize"); f.WindowState = FormWindowState.Maximized; };
                    m.Start();
                    var q = new System.Windows.Forms.Timer { Interval = 15000 };
                    q.Tick += (a, b) => { q.Stop(); RdpSession.Log("UIT: still alive after 15s"); f.Close(); };
                    q.Start();
                };
                Application.Run(f);
                return;
            }

            // Dev diagnostic: --uitest <outdir> — see UiTest.cs. Refuses to run on the real config.
            if (args != null && args.Length >= 2 && args[0] == "--uitest")
            {
                UiTest.Run(args[1]);
                return;
            }

            // Dev diagnostic: --perftest <outdir>
            if (args != null && args.Length >= 2 && args[0] == "--perftest")
            {
                PerfTest.Run(args[1]);
                return;
            }

            // Dev diagnostic: --transfertest <outdir> — export/import round-trip with fake data.
            if (args != null && args.Length >= 2 && args[0] == "--transfertest")
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    var a = new RdpConnection { Name = "Test A", Host = "10.0.0.1", Username = "u1" }; a.Password = "pw-ä1";
                    var b = new RdpConnection { Name = "Test B", Host = "10.0.0.2", Port = 3390, Username = "u2" };
                    string json = Transfer.Export(new[] { a, b }, "phrase1");
                    File.WriteAllText(Path.Combine(args[1], "t.rdpm"), json);
                    sb.AppendLine("plaintext pw in file: " + json.Contains("pw-ä1"));
                    var back = Transfer.Import(json, "phrase1");
                    sb.AppendLine("count=" + back.Count + " pwA=" + (back[0].Password == "pw-ä1") + " B.hasPw=" + back[1].HasPassword + " B.port=" + back[1].Port);
                    try { Transfer.Import(json, "wrong"); sb.AppendLine("wrong phrase: ACCEPTED (bad)"); }
                    catch (InvalidDataException ex) { sb.AppendLine("wrong phrase: rejected (" + ex.Message + ")"); }
                    string noPw = Transfer.Export(new[] { a }, null);
                    sb.AppendLine("nopw needsPass=" + Transfer.NeedsPassphrase(noPw) + " hasPw=" + Transfer.Import(noPw, null)[0].HasPassword);
                    var cfg = new AppConfig(); cfg.Connections.Add(new RdpConnection { Name = "old", Host = "10.0.0.1", Username = "U1" });
                    var r = Transfer.Merge(cfg, back);
                    sb.AppendLine("merge added=" + r.added + " updated=" + r.updated + " total=" + cfg.Connections.Count + " name=" + cfg.Connections[0].Name);
                    using (var f = new PassphraseForm(true))
                    {
                        f.Show(); Application.DoEvents();
                        using (var bmp = new System.Drawing.Bitmap(f.Width, f.Height))
                        { f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(args[1], "pass.png")); }
                    }
                }
                catch (Exception ex) { sb.AppendLine("ERROR " + ex); }
                File.WriteAllText(Path.Combine(args[1], "transfer.txt"), sb.ToString());
                return;
            }

            // Dev diagnostic: --settingsshot <png> renders the settings dialog to an image.
            if (args != null && args.Length >= 2 && args[0] == "--settingsshot")
            {
                using (var f = new SettingsForm(new AppConfig()))
                {
                    f.Show();
                    Application.DoEvents();
                    using (var bmp = new System.Drawing.Bitmap(f.Width, f.Height))
                    {
                        f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(args[1]);
                    }
                }
                return;
            }

            // Dev diagnostic: --rdpfiletest <outfile> <host> <user> <pass> [launch]
            if (args != null && args.Length >= 5 && args[0] == "--rdpfiletest")
            {
                var c = new RdpConnection { Name = "test", Host = args[2], Username = args[3] };
                c.Password = args[4];
                if (args.Length >= 6 && args[5] == "launch") NativeRdp.Launch(c, true);
                else NativeRdp.WriteRdpFile(c, args[1], true);
                return;
            }

            // Dev diagnostic: --connecttest <host> <user> <pass> [port]
            if (args != null && args.Length >= 4 && args[0] == "--connecttest")
            {
                int port = args.Length >= 5 && int.TryParse(args[4], out var p) ? p : 3389;
                SelfTest.ConnectTest(args[1], args[2], args[3], port);
                return;
            }

            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                Log(ex);
                throw;
            }
        }

        private static void Log(Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RdpManager");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.log"),
                    DateTime.Now + "\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }
    }
}
