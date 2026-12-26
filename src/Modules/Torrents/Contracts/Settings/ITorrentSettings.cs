using NiTorrent.Application.Settings;
using NiTorrent.Application.Settings.Enums;

namespace NiTorrent.Torrents.Contracts;

public interface ITorrentSettings
{
    EngineProfile ActiveProfile { get; }
    AppSettings Current { get; }
    Task<AppSettings> GetAsync(CancellationToken ct = default);
    Task SaveProfileAsync(TorrentEngineSettings profile, CancellationToken ct = default);
    Task SaveCloseBehaviorAsync(AppCloseBehavior behavior, CancellationToken ct = default);
}

/// <summary>The profile was persisted, but the running engine could not apply it.</summary>
public sealed class EngineProfileApplyException(Exception innerException)
    : Exception("Профиль сохранён, но движок не смог применить настройки. Повторите попытку или перезапустите NiTorrent.", innerException);
