using NiTorrent.Application.Settings.Enums;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Settings;

public sealed class UpdateSettingsUseCase(AppSettingsService settings, IEngineSettingsService engine, ITorrentSession session)
{
    // All editors share this singleton. Keep live application in the same order as writes.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public EngineProfile ActiveProfile => engine.ActiveProfile;

    public Task SaveProfileAsync(TorrentEngineSettings profile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var draft = profile with { };
        if (draft.MaximumConnections < 1 || draft.MaximumOpenFiles < 1 ||
            draft.MaximumDownloadRate < 0 || draft.MaximumUploadRate < 0)
            throw new ArgumentOutOfRangeException(nameof(profile));

        return draft switch
        {
            MonoTorrentSettings mono when mono.MaximumDiskReadRate >= 0 && mono.MaximumDiskWriteRate >= 0
                && Enum.IsDefined(mono.FastResumeMode) =>
                SaveAsync(current => current with { MonoTorrent = mono }, EngineProfile.MonoTorrent, ct),
            LibtorrentSettings lib when LibtorrentSettings.FastResumeIntervals.Contains(lib.FastResumeIntervalMinutes) =>
                SaveAsync(current => current with { Libtorrent = lib }, EngineProfile.Libtorrent, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
    }

    public Task SaveCloseBehaviorAsync(AppCloseBehavior behavior, CancellationToken ct)
    {
        if (!Enum.IsDefined(behavior)) throw new ArgumentOutOfRangeException(nameof(behavior));
        return SaveAsync(current => current with { CloseBehavior = behavior }, null, ct);
    }

    private async Task SaveAsync(Func<AppSettings, AppSettings> edit, EngineProfile? target, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var next = edit(settings.Current.Copy());
            await settings.UpdateAsync(next, ct).ConfigureAwait(false);
            if (target is null || target != ActiveProfile) return;

            try
            {
                await session.UseEngineAsync(async token =>
                {
                    await engine.ApplySettingsAsync(next.GetProfile(target.Value) with { }, token).ConfigureAwait(false);
                    return true;
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                throw new EngineProfileApplyException(ex);
            }
        }
        finally { _gate.Release(); }
    }
}
