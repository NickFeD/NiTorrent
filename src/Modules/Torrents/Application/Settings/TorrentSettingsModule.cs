using NiTorrent.Application.Settings.Enums;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Settings;

public sealed class TorrentSettingsModule(AppSettingsService settings, GetSettingsQuery query,
    UpdateSettingsUseCase update) : ITorrentSettings
{
    public EngineProfile ActiveProfile => update.ActiveProfile;
    public AppSettings Current => settings.Current.Copy();
    public async Task<AppSettings> GetAsync(CancellationToken ct = default) =>
        (await query.ExecuteAsync(ct).ConfigureAwait(false)).Copy();

    public Task SaveProfileAsync(TorrentEngineSettings profile, CancellationToken ct = default) =>
        update.SaveProfileAsync(profile, ct);

    public Task SaveCloseBehaviorAsync(AppCloseBehavior behavior, CancellationToken ct = default) =>
        update.SaveCloseBehaviorAsync(behavior, ct);
}
