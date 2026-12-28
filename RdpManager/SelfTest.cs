using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>
    /// Diagnostic mode (run with --selftest): instantiates the RDP ActiveX control and
    /// verifies every dynamic property path used by RdpSession actually binds. Writes a
    /// report to %APPDATA%\RdpManager\selftest.log. Not used in normal operation.
    /// </summary>
    internal static class SelfTest
    {
        private static readonly StringBuilder Sb = new StringBuilder();

        public static void Run()
        {
            var form = new Form { Text = "RDP self-test", Width = 900, Height = 650 };
            var host = new RdpAxHost { Dock = DockStyle.Fill };
            form.Controls.Add(host);

            form.Shown += (s, e) =>
            {
                try { Probe(host); }
                catch (Exception ex) { Line("FATAL: " + ex.Message); }

                var t = new System.Windows.Forms.Timer { Interval = 6000 };
                t.Tick += (ss, ee) =>
                {
                    try { Line("Connected(after wait) = " + Convert.ToInt32(((dynamic)host.GetOcx()).Connected)); } catch (Exception ex) { Line("Connected read FAIL: " + ex.Message); }
                    t.Stop();
                    Flush();
                    form.Close();
                };
                t.Start();
            };

            Application.Run(form);
        }

        /// <summary>
        /// Diagnostic: host a real RdpSession exactly like the app, connect to the given host,
        /// maximize after 8s, quit after 20s. Every lifecycle step is written to rdp.log so a
        /// native crash leaves the last successful step as the final line. Dev use only.
        /// </summary>
        public static void ConnectTest(string host, string user, string pass, int port)
        {
            RdpSession.Log("=== ConnectTest start host=" + host + " port=" + port + " ===");
            var form = new Form
            {
                Text = "RDP connect test",
                StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new System.Drawing.Size(1000, 700)
            };
            // "-" means empty (to reach a non-NLA logon screen without credentials).
            if (user == "-") user = "";
            if (pass == "-") pass = "";
            var conn = new RdpConnection { Name = "ct", Host = host, Username = user, Port = port };
            conn.Password = pass; // in-memory only
            var sess = new RdpSession(conn) { Dock = DockStyle.Fill, Visible = true };
            form.Controls.Add(sess);

            form.Shown += (s, e) =>
            {
                RdpSession.Log("CT: form shown, calling Connect()");
                try { sess.Connect(); }
                catch (Exception ex) { RdpSession.Log("CT: Connect threw " + ex); }

                var tMax = new System.Windows.Forms.Timer { Interval = 8000 };
                tMax.Tick += (a, b) =>
                {
                    tMax.Stop();
                    RdpSession.Log("CT: maximizing (state=" + sess.State + ")");
                    form.WindowState = FormWindowState.Maximized;
                };
                tMax.Start();

                var tQuit = new System.Windows.Forms.Timer { Interval = 20000 };
                tQuit.Tick += (a, b) =>
                {
                    tQuit.Stop();
                    RdpSession.Log("CT: done, final state=" + sess.State + " err=" + (sess.LastError ?? "-"));
                    string shot = Environment.GetEnvironmentVariable("RDPM_SHOT");
                    if (!string.IsNullOrEmpty(shot))
                    {
                        try
                        {
                            using (var bmp = new System.Drawing.Bitmap(sess.Width, sess.Height))
                            {
                                sess.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, sess.Width, sess.Height));
                                bmp.Save(shot);
                            }
                        }
                        catch (Exception ex) { RdpSession.Log("CT: shot failed " + ex.Message); }
                    }
                    form.Close();
                };
                tQuit.Start();
            };

            Application.Run(form);
            RdpSession.Log("=== ConnectTest end ===");
        }

        private static void Probe(RdpAxHost host)
        {
            if (!host.IsHandleCreated) host.CreateControl();
            dynamic ocx = host.GetOcx();
            Line("OCX type: " + ((object)ocx).GetType().Name);

            Check("Server", () => ocx.Server = "198.51.100.1");
            Check("UserName", () => ocx.UserName = "tester");

            dynamic adv = null;
            Check("AdvancedSettings9 get", () => adv = ocx.AdvancedSettings9);
            Check("ClearTextPassword", () => adv.ClearTextPassword = "secret");
            Check("RDPPort", () => adv.RDPPort = 3389);
            Check("EnableCredSspSupport", () => adv.EnableCredSspSupport = true);
            Check("AuthenticationLevel", () => adv.AuthenticationLevel = 0);
            Check("SmartSizing", () => adv.SmartSizing = true);
            Check("DisplayConnectionBar", () => adv.DisplayConnectionBar = false);
            Check("GrabFocusOnConnect", () => adv.GrabFocusOnConnect = false);
            Check("RedirectClipboard", () => adv.RedirectClipboard = true);
            Check("ColorDepth", () => ocx.ColorDepth = 32);
            Check("DesktopWidth/Height", () => { ocx.DesktopWidth = 1024; ocx.DesktopHeight = 768; });
            Check("Connect()", () => ocx.Connect());
            Check("Connected get", () => Line("   Connected = " + Convert.ToInt32(ocx.Connected)));
        }

        private static void Check(string name, Action a)
        {
            try { a(); Line("OK   " + name); }
            catch (Exception ex) { Line("FAIL " + name + "  -> " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static void Line(string s) { Sb.AppendLine(s); }

        private static void Flush()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RdpManager");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "selftest.log"), Sb.ToString());
            }
            catch { }
        }
    }
}
