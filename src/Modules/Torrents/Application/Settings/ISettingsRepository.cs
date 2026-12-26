namespace NiTorrent.Application.Settings;

public interface ISettingsRepository
{
    Task<AppSettings> GetAsync(CancellationToken ct);
    /// <summary>Interactive saves disable deferral so a failed draft cannot be flushed after cancellation.</summary>
    Task SaveAsync(AppSettings newSettings, CancellationToken ct, bool allowDeferredWrite = true);
    Task FlushAsync(CancellationToken ct);
}
