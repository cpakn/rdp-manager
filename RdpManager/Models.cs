using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RdpManager
{
    public enum AppLayout
    {
        LeftList = 0,
        TopTabs = 1
    }

    /// <summary>One saved RDP connection. The password is persisted only as a DPAPI blob.</summary>
    public sealed class RdpConnection
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Host { get; set; } = "";
        public int Port { get; set; } = 3389;
        public string Username { get; set; } = "";

        /// <summary>DPAPI-encrypted, base64. This is what is written to disk.</summary>
        public string EncryptedPassword { get; set; } = "";

        /// <summary>Plain password — never serialized; wraps DPAPI encrypt/decrypt.</summary>
        [JsonIgnore]
        public string Password
        {
            get => Dpapi.Unprotect(EncryptedPassword);
            set => EncryptedPassword = Dpapi.Protect(value ?? "");
        }

        [JsonIgnore]
        public bool HasPassword => !string.IsNullOrEmpty(EncryptedPassword);

        public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Host : Name;
    }

    public sealed class AppConfig
    {
        public AppLayout Layout { get; set; } = AppLayout.LeftList;

        /// <summary>Interface language; null only in configs written before 1.8.</summary>
        public UiLanguage? Language { get; set; }

        public List<RdpConnection> Connections { get; set; } = new List<RdpConnection>();

        // Window placement (nice-to-have persistence)
        public int WindowWidth { get; set; } = 1200;
        public int WindowHeight { get; set; } = 760;
        public bool WindowMaximized { get; set; } = false;
        public int SidebarWidth { get; set; } = 240;
        public bool SidebarCollapsed { get; set; } = false;

        /// <summary>Keep remote sessions from idling into the lock screen (tiny mouse nudge every few minutes).</summary>
        public bool KeepSessionsAlive { get; set; } = true;

        /// <summary>Speed/quality trade-off for remote sessions.</summary>
        public RdpQuality Quality { get; set; } = RdpQuality.Auto;

        /// <summary>Reopen the sessions that were open when the app was closed.</summary>
        public bool RestoreSessions { get; set; } = true;
        public List<string> OpenSessionIds { get; set; } = new List<string>();
        public string LastActiveId { get; set; }

        /// <summary>Check once a minute whether each server's RDP port answers.</summary>
        public bool CheckReachability { get; set; } = true;

        /// <summary>Left half's share of the width in side-by-side mode.</summary>
        public double SplitRatio { get; set; } = 0.5;
    }

    public enum RdpQuality
    {
        /// <summary>RDP measures the network and picks effects/compression itself.</summary>
        Auto = 0,
        /// <summary>No wallpaper, animations, window-drag contents: snappiest over slow links / VPN.</summary>
        Fast = 1,
        /// <summary>Everything on (LAN profile).</summary>
        Best = 2
    }
}
