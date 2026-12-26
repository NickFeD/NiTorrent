using Microsoft.Extensions.DependencyInjection;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Torrents.Abstract;

namespace NiTorrent.Torrents.Engines.Libtorrent;

public static class LibtorrentRegistration
{
    public static IServiceCollection AddLibtorrentEngine(this IServiceCollection services)
    {
        services.AddSingleton<LibtorrentEngine>();
        services.AddSingleton<ITorrentEngineLifecycle, LibtorrentLifecycle>();
        services.AddSingleton<ITorrentRuntimeGateway>(s => s.GetRequiredService<LibtorrentEngine>());
        services.AddSingleton<ITorrentMetadataProvider, LibtorrentMetadataProvider>();
        services.AddSingleton<ITorrentRuntimeStatusProvider, LibtorrentStatusProvider>();
        services.AddSingleton<IEngineSettingsService, LibtorrentSettingsService>();
        return services;
    }
}
