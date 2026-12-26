using DevWinUI;
using NiTorrent.Application.Abstractions;

namespace NiTorrent.Updates.Windows;

public sealed class DevWinUiUpdateService : IUpdateService
{
    private const string Owner = "NickFeD";
    private const string Repo = "NiTorrent";

    public Uri GetDefaultReleasesUri() => new($"https://github.com/{Owner}/{Repo}/releases");

    public async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!NetworkHelper.IsNetworkAvailable())
            return new(false, "Нет подключения к сети.", null, null);

        var update = await UpdateHelper.CheckUpdateAsync(Owner, Repo, currentVersion);
        ct.ThrowIfCancellationRequested();
        var stable = update.StableRelease;
        if (!stable.IsExistNewVersion)
            return new(false, "Новая стабильная версия не найдена.", null, null);

        return new(true, $"Доступна версия NiTorrent {stable.TagName}", stable.Changelog,
            new Uri($"{GetDefaultReleasesUri()}/tag/{Uri.EscapeDataString(stable.TagName)}"));
    }
}
