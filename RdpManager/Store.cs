using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RdpManager
{
    /// <summary>Loads/saves the app config to %APPDATA%\RdpManager\config.json.</summary>
    internal static class Store
    {
        private static readonly JsonSerializerOptions Opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>Settings folder; RDPM_HOME redirects it so tests never touch the real config.</summary>
        public static string Dir =>
            Environment.GetEnvironmentVariable("RDPM_HOME") is string home && home.Length > 0 ? home :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RdpManager");

        public static string ConfigPath => Path.Combine(Dir, "config.json");

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var cfg = JsonSerializer.Deserialize<AppConfig>(json, Opts);
                    if (cfg != null)
                    {
                        cfg.Language ??= UiLanguage.Ru;    // versions before 1.8 were Russian only
                        cfg.Connections ??= new System.Collections.Generic.List<RdpConnection>();
                        return cfg;
                    }
                }
            }
            catch { /* fall through to default */ }
            return new AppConfig { Language = UiLanguage.Auto };
        }

        public static void Save(AppConfig cfg)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string json = JsonSerializer.Serialize(cfg, Opts);
                File.WriteAllText(ConfigPath, json);
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(
                    L.T("Не удалось сохранить настройки:\n", "Couldn't save the settings:\n") + ex.Message,
                    "RDP Manager", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning);
            }
        }
    }
}
