# Technology Stack

Windows BitTorrent desktop client: C#/.NET 11, WinUI, MonoTorrent and local JSON persistence (`src/NiTorrent.App/NiTorrent.App.csproj`).

**Generated:** 2026-11-27T23:17:27Z
**Graph:** not-used (status script invokes inaccessible WindowsApps python3; source inspection fallback).

## Languages & Runtime
- **Primary:** C# with nullable reference types and implicit usings; selected projects use `LangVersion=latest` (`src/Modules/Desktop/Presentation/NiTorrent.Presentation.csproj`).
- **UI:** XAML and C# code-behind (`src/Modules/Desktop/WinUI/Views/Torrents/TorrentDetailsPanel.xaml`).
- **Runtime:** .NET 11; SDK 11.0.100, latestFeature roll-forward, prerelease disabled (`global.json`).
- **Targets:** core libraries use net11.0; Windows projects use net11.0-windows10.0.26100.0 (`src/NiTorrent.App/NiTorrent.App.csproj`, `src/Modules/Torrents/Application/NiTorrent.Application.csproj`).
- **Packages:** NuGet PackageReference entries live in individual project files (`src/Modules/Torrents/Infrastructure/NiTorrent.Infrastructure.csproj`).

## Frameworks
- WinUI / Microsoft.WindowsAppSDK 2.7.0; WinUIEx 2.9.3; DevWinUI 11.1.0 (`src/NiTorrent.App/NiTorrent.App.csproj`).
- Microsoft.Extensions.Hosting/DI/Logging 11.0.0 compose the desktop host (`src/NiTorrent.App/App.xaml.cs`, `src/NiTorrent.App/NiTorrent.App.csproj`).
- CommunityToolkit.Mvvm 8.4.2 generates observable properties/commands (`src/Modules/Desktop/Presentation/NiTorrent.Presentation.csproj`).

## Key Dependencies
- MonoTorrent 3.0.2 is confined to its engine adapter (`src/Modules/Torrents/Engines/MonoTorrent/NiTorrent.Torrents.MonoTorrent.csproj`).
- System.Text.Json handles catalog records (`src/Modules/Torrents/Infrastructure/Torrents/JsonTorrentRepository.cs`).
- Newtonsoft.Json 13.0.4 and Nucs.JsonSettings 2.3.2 support settings (`src/Modules/Torrents/Infrastructure/NiTorrent.Infrastructure.csproj`).
- H.NotifyIcon.WinUI 2.4.1 provides tray support (`src/NiTorrent.App/NiTorrent.App.csproj`).
- xUnit 2.9.3, runner.visualstudio 4.0.1 and Microsoft.NET.Test.Sdk 18.12.0 (`tests/NiTorrent.Lifecycle.Tests/NiTorrent.Lifecycle.Tests.csproj`).

## External Integrations
- BitTorrent network operations belong to `src/Modules/Torrents/Engines/MonoTorrent/`.
- Updates currently query Ghost1372/DevWinUI GitHub releases, not NiTorrent releases (`src/Modules/Updates/Windows/DevWinUiUpdateService.cs`).
- Local storage is JSON/files; no server database is configured in the inspected registration (`src/Modules/Torrents/Infrastructure/DI/DependencyInjection.cs`).

## Configuration
- SDK/solution: `global.json`, `NiTorrent.slnx`; formatting: `.editorconfig`, `settings.xamlstyler`.
- No root .env files found; no environment-file contents were read.
- Optional `NITORRENT_DATA_ROOT` isolates diagnostics; normal storage uses package LocalFolder or LocalAppData/NiTorrent/LocalState (`src/NiTorrent.App/Services/AppStorageService.cs`).
- Catalog: Torrents/torrent_downloads.json; settings: torrent_settings.json under the storage root (`src/Modules/Torrents/Infrastructure/Torrents/JsonTorrentRepository.cs`, `src/Modules/Torrents/Infrastructure/Settings/SettingsRepository.cs`).

## Platform
- Development/verification requires Windows, matching .NET SDK and Windows SDK (`README.md`, `.github/workflows/architecture.yml`).
- Release workflow publishes unpackaged self-contained win-x64, ZIP and Inno Setup; AOT/trim disabled in that workflow (`.github/workflows/release.yml`, `installer/NiTorrent.iss`).
- App project declares x86/x64/ARM64 and MSIX/AOT properties; declarations alone do not prove validated distributions (`src/NiTorrent.App/NiTorrent.App.csproj`).
