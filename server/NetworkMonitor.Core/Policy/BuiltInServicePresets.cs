namespace NetworkMonitor.Core.Policy;

public sealed record ServicePresetDefinition(
    string Key,
    string DisplayName,
    string Category,
    string Description,
    IReadOnlyList<string> Domains);

public static class BuiltInServicePresets
{
    public static readonly IReadOnlyList<ServicePresetDefinition> All =
    [
        // Home & Consumer Presets
        new("youtube", "YouTube", "Home", "Video streaming, thumbnails, and Google video CDNs.",
            ["youtube.com", "youtu.be", "googlevideo.com", "ytimg.com", "youtubei.googleapis.com", "youtube-nocookie.com"]),
        new("whatsapp", "WhatsApp", "Home", "Messaging, voice/video calls, and media servers.",
            ["whatsapp.com", "whatsapp.net", "wa.me", "fbcdn.net"]),
        new("netflix", "Netflix", "Home", "Netflix app, API, and video delivery CDNs.",
            ["netflix.com", "nflxvideo.net", "nflximg.net", "nflxso.net", "nflxext.com"]),
        new("github", "GitHub", "Home", "GitHub web, API, Git operations, and container packages.",
            ["github.com", "githubusercontent.com", "githubassets.com", "ghcr.io", "github.io"]),
        new("microsoft", "Microsoft", "Home", "Microsoft accounts, Office 365, and Windows Update.",
            ["microsoft.com", "windowsupdate.com", "microsoftonline.com", "live.com", "office.com", "office365.com", "msftconnecttest.com"]),
        new("apple", "Apple", "Home", "iCloud, App Store, push notifications, and OS updates.",
            ["apple.com", "icloud.com", "mzstatic.com", "cdn-apple.com", "aaplimg.com", "apple-dns.net"]),
        new("google-core", "Google Core", "Home", "Google search, accounts, static assets, and Android services.",
            ["google.com", "googleapis.com", "gstatic.com", "googleusercontent.com", "gvt1.com", "gvt2.com"]),
        new("telegram", "Telegram", "Home", "Telegram messaging, media, and web client.",
            ["telegram.org", "t.me", "telegram.me", "tdesktop.com"]),
        new("zoom", "Zoom", "Home", "Zoom meetings, audio/video relays, and assets.",
            ["zoom.us", "zoom.com", "zoomgov.com", "zoomcdn.com"]),
        new("spotify", "Spotify", "Home", "Spotify streaming, API, and album art CDNs.",
            ["spotify.com", "scdn.co", "spotifycdn.com", "pscdn.co"]),

        // Server / CLI Presets
        new("debian-ubuntu-apt", "Debian / Ubuntu APT", "Server", "OS security patches and package mirrors for Debian & Ubuntu.",
            ["deb.debian.org", "security.debian.org", "archive.ubuntu.com", "security.ubuntu.com", "changelogs.ubuntu.com", "ports.ubuntu.com"]),
        new("docker-hub", "Docker Hub & Registries", "Server", "Pull container images from Docker Hub, Quay, and MCR.",
            ["docker.io", "docker.com", "dockerstatic.com", "mcr.microsoft.com", "quay.io", "gcr.io"]),
        new("proxmox-updates", "Proxmox VE Updates", "Server", "Proxmox VE repositories, Ceph, and container templates.",
            ["proxmox.com", "enterprise.proxmox.com", "download.proxmox.com"]),
        new("ntp-time", "NTP Time Sync", "Server", "Clock synchronization pools for accurate TLS and JWT validation.",
            ["pool.ntp.org", "time.cloudflare.com", "time.google.com", "ntp.ubuntu.com"]),
        new("cloudflare", "Cloudflare Core", "Server", "Cloudflare CDN, API, and tunnel endpoints.",
            ["cloudflare.com", "cloudflareclient.com", "trycloudflare.com"])
    ];

    private static readonly Dictionary<string, ServicePresetDefinition> ByKey =
        All.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);

    public static ServicePresetDefinition? Find(string key) =>
        ByKey.TryGetValue(key, out var preset) ? preset : null;
}
