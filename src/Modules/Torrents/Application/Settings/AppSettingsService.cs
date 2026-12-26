namespace NiTorrent.Application.Settings;

public sealed class AppSettingsService(ISettingsRepository repository)
{
    public AppSettings Current { get; private set; } = new();

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        Current = (await repository.GetAsync(ct).ConfigureAwait(false)).Copy();
    }

    internal async Task UpdateAsync(AppSettings settings, CancellationToken ct)
    {
        await repository.SaveAsync(settings, ct, allowDeferredWrite: false).ConfigureAwait(false);
        Current = settings;
    }
}
