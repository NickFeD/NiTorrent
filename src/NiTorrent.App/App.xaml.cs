using NiTorrent.Updates.Windows;
using NiTorrent.Torrents.Engines.MonoTorrent;
using NiTorrent.Torrents.Engines.Libtorrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NiTorrent.App.Services;
using NiTorrent.App.Services.AppLifecycle;
using NiTorrent.Application;
using NiTorrent.Application.Abstractions;
using NiTorrent.Desktop.Contracts;



using NiTorrent.Infrastructure.DI;

using NiTorrent.Presentation.Abstractions;


using WinUIApplication = Microsoft.UI.Xaml.Application;

namespace NiTorrent.App;

public partial class App : WinUIApplication
{
    private readonly IHost _host;
    private readonly INiTorrentApplication _application;

    public new static App Current => (App)WinUIApplication.Current;

    public IServiceProvider Services { get; }
    public IJsonNavigationService NavService => GetService<IJsonNavigationService>();

    public static T GetService<T>() where T : class
    {
        if ((Current as App)!.Services.GetService(typeof(T)) is not T service)
            throw new ArgumentException($"{typeof(T)} needs to be registered in ConfigureServices within App.xaml.cs.");

        return service;
    }

    public App()
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        _host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices(ConfigureServices)
            .Build();
        EarlyLifecycleLogger.Log($"Host built in {elapsed.ElapsedMilliseconds} ms");

        Services = _host.Services;
        DesktopServices.Initialize(Services);
        _application = new NiTorrentApplication(_host, Services, Exit);
        GetService<AppShutdownService>().Initialize(() => _application.ShutdownAsync(AppShutdownReason.UserRequested, CancellationToken.None));
        elapsed.Restart();
        InitializeComponent();
        EarlyLifecycleLogger.Log($"App resources loaded in {elapsed.ElapsedMilliseconds} ms");
    }

    private static void ConfigureServices(HostBuilderContext context, IServiceCollection services)
    {
        var storage = new AppStorageService();

        services.AddSingleton<IAppStorageService>(storage);

        var logsPath = storage.GetLocalPath(Path.Combine("Logs", $"app-{DateTime.Now:yyyyMMdd}.log"));

        services.AddNiTorrentInfrastructure();
        services.AddTorrentPayloadMetadataReader();
        var engineSelection = new TorrentEngineSelectionService(storage,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64
                && File.Exists(Path.Combine(AppContext.BaseDirectory, "nitorrent_libtorrent.dll")),
            Environment.GetEnvironmentVariable("NITORRENT_ENGINE"));
        services.AddSingleton<ITorrentEngineSelectionService>(engineSelection);
        EarlyLifecycleLogger.Log($"Selected torrent engine: {engineSelection.ActiveEngine}");
        if (engineSelection.ActiveEngine == TorrentEngineChoice.MonoTorrent)
            services.AddMonoTorrentEngine();
        else
            services.AddLibtorrentEngine();
        services.AddNiTorrentDesktop();
        services.AddNiTorrentUpdates();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddDebug();
            builder.AddProvider(new FileLoggerProvider(logsPath));
            builder.SetMinimumLevel(LogLevel.Information);
        });

        services.AddSingleton<IShutdownStateService, ShutdownStateService>();

    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
        => await _application.StartAsync(CancellationToken.None);
}
