using Microsoft.Extensions.DependencyInjection;
using NiTorrent.Presentation.Features.Settings;
using NiTorrent.Presentation.Features.Shell;
using NiTorrent.Presentation.Features.Torrents;

namespace NiTorrent.Presentation;

public static class DependencyInjection
{
    public static IServiceCollection AddNiTorrentPresentation(this IServiceCollection services)
    {
        services.AddSingleton<DesktopObservationLifetime>();
        // Shell
        services.AddTransient<MainViewModel>();

        // Settings
        services.AddTransient<AboutUsSettingViewModel>();
        services.AddTransient<TorrentSettingsViewModel>();
        services.AddTransient<AppBehaviorSettingsViewModel>();
        services.AddTransient<AppUpdateSettingViewModel>();

        // Torrents
        services.AddTransient<TorrentViewModel>();
        services.AddTransient<ITorrentItemViewModelFactory, TorrentItemViewModelFactory>();
        services.AddTransient<TorrentPreviewViewModel>();
        services.AddTransient<TorrentDetailsViewModel>();
        services.AddTransient<TorrentPeersViewModel>();
        services.AddTransient<TorrentTrackersViewModel>();
        return services;
    }
}
