namespace NiTorrent.Application.Settings;

public interface IEngineSettingsService
{
    EngineProfile ActiveProfile { get; }
    Task InitializeAsync(CancellationToken ct);
    Task ApplySettingsAsync(TorrentEngineSettings settings, CancellationToken ct);
}
