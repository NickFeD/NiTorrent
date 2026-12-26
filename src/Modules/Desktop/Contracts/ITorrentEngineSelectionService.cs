namespace NiTorrent.Desktop.Contracts;

public enum TorrentEngineChoice
{
    MonoTorrent,
    Libtorrent
}

/// <summary>Process-start selection. Saving a preference never replaces the running engine.</summary>
public interface ITorrentEngineSelectionService
{
    TorrentEngineChoice ActiveEngine { get; }
    TorrentEngineChoice PreferredEngine { get; }
    bool IsLibtorrentAvailable { get; }
    bool IsEnvironmentOverride { get; }
    Task SelectAsync(TorrentEngineChoice engine, CancellationToken ct = default);
}
