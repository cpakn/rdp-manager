using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Win32;

namespace RdpManagerSetup
{
    /// <summary>
    /// Per-user install/uninstall of RDP Manager (no admin rights):
    ///   files      → %LOCALAPPDATA%\Programs\RDP Manager
    ///   shortcuts  → Desktop (optional) + Start menu
    ///   uninstall  → HKCU\...\Uninstall\RdpManager  (shows up in Settings → Apps)
    /// User data (%APPDATA%\RdpManager: servers, encrypted passwords) is kept unless asked.
    /// </summary>
    internal static class SetupCore
    {
        public const string AppName = "RDP Manager";
        public const string ExeName = "RdpManager.exe";
        public const string UninstallerName = "Uninstall.exe";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RdpManager";

        private static readonly string[] PayloadFiles = { "RdpManager.exe", "backdrop.frames", "backdrop.png" };

        public static string InstallDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

        public static string InstalledExe => Path.Combine(InstallDir, ExeName);
        public static string DesktopShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
        public static string StartMenuShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
        public static string UserDataDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RdpManager");

        public static string Version =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

        public static bool IsInstalled => File.Exists(InstalledExe);

        public static string InstalledVersion
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                        return k?.GetValue("DisplayVersion") as string;
                }
                catch { return null; }
            }
        }

        /// <summary>True if RDP Manager is running from the install folder (its files would be locked).</summary>
        public static bool IsAppRunning()
        {
            foreach (var p in Process.GetProcessesByName("RdpManager"))
            {
                try
                {
                    string path = p.MainModule?.FileName;
                    if (path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(InstalledExe),
                            StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { /* access denied for other users' processes */ }
                finally { p.Dispose(); }
            }
            return false;
        }

        public static void Install(bool desktopShortcut, Action<string> progress)
        {
            Directory.CreateDirectory(InstallDir);

            var asm = Assembly.GetExecutingAssembly();
            long total = 0;
            foreach (var name in PayloadFiles)
            {
                progress?.Invoke(L.T("Копирование ", "Copying ") + name + " …");
                using (var s = asm.GetManifestResourceStream("payload/" + name))
                {
                    if (s == null) throw new InvalidOperationException(L.T("В установщике нет файла ", "The installer is missing the file ") + name);
                    string dest = Path.Combine(InstallDir, name);
                    string tmp = dest + ".new";
                    using (var f = File.Create(tmp)) s.CopyTo(f);
                    File.Move(tmp, dest, overwrite: true);
                    total += new FileInfo(dest).Length;
                }
            }

            // Keep a copy of this setup as the uninstaller.
            progress?.Invoke(L.T("Регистрация удаления …", "Registering the uninstaller …"));
            string self = Environment.ProcessPath;
            string uninst = Path.Combine(InstallDir, UninstallerName);
            if (self != null && !string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninst), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(self, uninst, overwrite: true);
                total += new FileInfo(uninst).Length;
            }

            progress?.Invoke(L.T("Создание ярлыков …", "Creating shortcuts …"));
            CreateShortcut(StartMenuShortcut, InstalledExe, L.T("Менеджер удалённых рабочих столов", "Remote desktop manager"));
            if (desktopShortcut) CreateShortcut(DesktopShortcut, InstalledExe, L.T("Менеджер удалённых рабочих столов", "Remote desktop manager"));
            else TryDelete(DesktopShortcut);

            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("DisplayIcon", InstalledExe + ",0");
                k.SetValue("Publisher", AppName);
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + uninst + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + uninst + "\" /uninstall /silent");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(total / 1024), RegistryValueKind.DWord);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
            progress?.Invoke(L.T("Готово", "Done"));
        }

        public static void Uninstall(bool removeUserData)
        {
            TryDelete(DesktopShortcut);
            TryDelete(StartMenuShortcut);
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }

            foreach (var name in PayloadFiles) TryDelete(Path.Combine(InstallDir, name));
            if (removeUserData)
            {
                try { if (Directory.Exists(UserDataDir)) Directory.Delete(UserDataDir, true); } catch { }
            }

            // The uninstaller can't delete itself while running: remove the folder right after we exit.
            string self = Environment.ProcessPath ?? "";
            bool runningFromInstallDir = self.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase);
            if (runningFromInstallDir)
            {
                var psi = new ProcessStartInfo("cmd.exe",
                    "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + InstallDir + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetTempPath()
                };
                Process.Start(psi);
            }
            else
            {
                TryDelete(Path.Combine(InstallDir, UninstallerName));
                try { if (Directory.Exists(InstallDir) && !Directory.EnumerateFileSystemEntries(InstallDir).Any()) Directory.Delete(InstallDir); } catch { }
            }
        }

        public static void LaunchApp()
        {
            Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true, WorkingDirectory = InstallDir });
        }

        private static void CreateShortcut(string lnk, string target, string description)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk));
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(t);
            try
            {
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = target;
                sc.WorkingDirectory = Path.GetDirectoryName(target);
                sc.IconLocation = target + ",0";
                sc.Description = description;
                sc.Save();
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
