using NiTorrent.Application.Settings.Enums;

namespace NiTorrent.Application.Settings;

public enum EngineProfile { MonoTorrent, Libtorrent }

/// <summary>Limits in bytes per second. Zero means unlimited.</summary>
public abstract record TorrentEngineSettings
{
    public int MaximumDownloadRate { get; set; }
    public int MaximumUploadRate { get; set; }
    public bool AllowDht { get; set; } = true;
    public bool AllowPortForwarding { get; set; } = true;
    public bool AllowLocalPeerDiscovery { get; set; } = true;
    public int MaximumConnections { get; set; } = 200;
    public int MaximumOpenFiles { get; set; } = 100;
    public bool AutoSaveLoadFastResume { get; set; } = true;
}

public sealed record MonoTorrentSettings : TorrentEngineSettings
{
    public int MaximumDiskReadRate { get; set; }
    public int MaximumDiskWriteRate { get; set; }
    public bool AutoSaveLoadMagnetLinkMetadata { get; set; } = true;
    public TorrentFastResumeMode FastResumeMode { get; set; } = TorrentFastResumeMode.BestEffort;
}

public sealed record LibtorrentSettings : TorrentEngineSettings
{
    public const int DefaultFastResumeIntervalMinutes = 5;
    public static IReadOnlyList<int> FastResumeIntervals { get; } = Array.AsReadOnly<int>([0, 1, 5, 10, 15, 30]);

    /// <summary>Minutes between background saves. Zero saves only at shutdown.</summary>
    public int FastResumeIntervalMinutes { get; set; } = DefaultFastResumeIntervalMinutes;

    public static LibtorrentSettings FromLegacy(MonoTorrentSettings value) => new()
    {
        MaximumDownloadRate = value.MaximumDownloadRate,
        MaximumUploadRate = value.MaximumUploadRate,
        AllowDht = value.AllowDht,
        AllowPortForwarding = value.AllowPortForwarding,
        AllowLocalPeerDiscovery = value.AllowLocalPeerDiscovery,
        MaximumConnections = value.MaximumConnections,
        MaximumOpenFiles = value.MaximumOpenFiles,
        AutoSaveLoadFastResume = value.AutoSaveLoadFastResume
    };
}
