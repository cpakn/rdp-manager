using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace RdpManager
{
    /// <summary>
    /// Opens a saved connection in the built-in Windows client (mstsc.exe) as a separate,
    /// full-screen window. Credentials are passed via a short-lived .rdp file whose password
    /// is DPAPI-encrypted for the current user (the same format mstsc itself writes); the file
    /// is deleted a few seconds after mstsc has read it.
    /// </summary>
    internal static class NativeRdp
    {
        public static void Launch(RdpConnection c, bool fullScreen = true)
        {
            string dir = Path.Combine(Path.GetTempPath(), "RdpManager");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".rdp");
            WriteRdpFile(c, file, fullScreen);

            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "mstsc.exe"),
                Arguments = "\"" + file + "\"",
                UseShellExecute = false
            };
            Process.Start(psi);
            RdpSession.Log("NativeRdp: launched mstsc for " + c.Host);

            // Remove the temp file once mstsc has had time to read it.
            Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ =>
            {
                try { File.Delete(file); } catch { }
            });
        }

        public static void WriteRdpFile(RdpConnection c, string file, bool fullScreen)
        {
            string address = c.Host + (c.Port != 3389 ? ":" + c.Port : "");
            var sb = new StringBuilder();
            sb.AppendLine("full address:s:" + address);
            if (!string.IsNullOrEmpty(c.Username))
                sb.AppendLine("username:s:" + c.Username);
            string pwd = c.Password;
            if (!string.IsNullOrEmpty(pwd))
            {
                sb.AppendLine("password 51:b:" + Dpapi.ProtectForRdpFile(pwd));
                sb.AppendLine("prompt for credentials:i:0");
            }
            sb.AppendLine("screen mode id:i:" + (fullScreen ? "2" : "1"));
            sb.AppendLine("use multimon:i:0");
            sb.AppendLine("session bpp:i:32");
            sb.AppendLine("smart sizing:i:1");
            sb.AppendLine("dynamic resolution:i:1");
            sb.AppendLine("displayconnectionbar:i:1");
            sb.AppendLine("enablecredsspsupport:i:1");
            sb.AppendLine("authentication level:i:0");
            sb.AppendLine("autoreconnection enabled:i:1");
            sb.AppendLine("redirectclipboard:i:1");

            // mstsc reads .rdp files as UTF-16 LE with BOM (that's what it writes itself).
            File.WriteAllText(file, sb.ToString(), new UnicodeEncoding(false, true));
        }

        /// <summary>Best-effort cleanup of leftovers (e.g. if the app closed before the delete ran).</summary>
        public static void CleanupTemp()
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "RdpManager");
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, "*.rdp"))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }
}
