# Architecture

Modular monolith with Torrents, Desktop and Updates; the app composes modules and explicitly chooses MonoTorrent (`src/NiTorrent.App/App.xaml.cs`).

**Generated:** 2026-11-27T23:17:27Z
**Graph:** not-used (status script invokes inaccessible WindowsApps python3; source inspection fallback).

## Pattern
**Overall:** module contracts plus layered torrent core; Desktop separates platform UI from presentation (`NiTorrent.slnx`).

## Layers
- **Contracts:** detached list items, commands, observations/settings interfaces (`src/Modules/Torrents/Contracts/ITorrentsModule.cs`, `src/Modules/Torrents/Contracts/TorrentObservation.cs`).
- **Domain:** torrent state/rules; depends on Contracts (`src/Modules/Torrents/Domain/NiTorrent.Domain.csproj`).
- **Application:** session, use cases and ports; depends on Domain/Contracts (`src/Modules/Torrents/Application/NiTorrent.Application.csproj`).
- **Infrastructure:** JSON state, settings and hosted services; depends on Application (`src/Modules/Torrents/Infrastructure/NiTorrent.Infrastructure.csproj`).
- **Engine:** MonoTorrent adapter depends on Application; public registration selects internal implementations (`src/Modules/Torrents/Engines/MonoTorrent/DependencyInjection.cs`).
- **Desktop:** Presentation references module contracts; WinUI owns windows/XAML/platform services (`src/Modules/Desktop/Presentation/NiTorrent.Presentation.csproj`, `src/Modules/Desktop/WinUI/DependencyInjection.cs`).
- **Updates:** contract plus Windows DevWinUI adapter (`src/Modules/Updates/Windows/DependencyInjection.cs`).

## Data Flow
1. Single-instance activation enters `src/NiTorrent.App/Program.cs`; secondary processes redirect activation.
2. Host/module composition occurs in `src/NiTorrent.App/App.xaml.cs`; lifecycle coordination lives in `src/NiTorrent.App/Services/AppLifecycle/NiTorrentApplication.cs`.
3. UI calls `ITorrentsModule`; `src/Modules/Torrents/Application/Torrents/TorrentsModule.cs` copies input/output data and dispatches use cases.
4. `src/Modules/Torrents/Application/Torrents/TorrentSession.cs` persists accepted intent, queues reconciliation and coordinates engine work/cancellation.
5. `src/Modules/Torrents/Infrastructure/Torrents/JsonTorrentRepository.cs` owns durable records; engine operations use Application ports.
6. `src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs` collects on demand; callbacks receive bounded current snapshots.
7. `src/Modules/Desktop/Presentation/Features/Torrents/TorrentPeersViewModel.cs` owns peer leases while visible and rejects stale callbacks by generation.

## Directory Structure
- `src/NiTorrent.App/` — process/host composition, storage paths and logging.
- `src/Modules/Torrents/{Contracts,Domain,Application,Infrastructure,Engines/MonoTorrent}/` — torrent core and adapters.
- `src/Modules/Desktop/{Contracts,Presentation,WinUI}/` — desktop ports, state and platform UI.
- `src/Modules/Updates/{Contracts,Windows}/` — update boundary and adapter.
- `tests/` — active Lifecycle/Architecture plus historical projects (`NiTorrent.slnx`).
- `docs/analysis/` — current documentation; `tools/startup-baseline/` — isolated diagnostics.

## Entry Points
- `src/NiTorrent.App/Program.cs` — STA startup and activation redirection.
- `src/NiTorrent.App/App.xaml.cs` — host/service composition and application launch.
- `src/Modules/Torrents/Infrastructure/DI/DependencyInjection.cs` — storage/session/observation host order, sequential stop and 10-second timeout.
- `src/Modules/Torrents/Infrastructure/Torrents/CoreHostedServices.cs` — storage load/flush, session lifetime and clean-shutdown conditions.

## Where to Add
- **Torrent scenario:** `src/Modules/Torrents/Application/Torrents/UseCase/`; expose cross-module data through `src/Modules/Torrents/Contracts/`.
- **Presentation behavior:** `src/Modules/Desktop/Presentation/Features/`; platform views/adapters belong in `src/Modules/Desktop/WinUI/`.
- **Engine adapter:** follow `src/Modules/Torrents/Engines/MonoTorrent/`; register explicitly in `src/NiTorrent.App/App.xaml.cs`.
- **Module boundaries:** update the explicit policy in `tests/NiTorrent.Architecture.Tests/ArchitecturePolicy.cs` when intentionally changing module dependencies.

## Cross-cutting
- **Logging:** ILogger, debug output and file provider (`src/NiTorrent.App/App.xaml.cs`).
- **Errors:** exceptions for command failures; observation states retain last data on disconnect (`src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs`).
- **Boundaries:** assembly/project checks enforce policy; namespaces can retain historical names (`tests/NiTorrent.Architecture.Tests/ModuleArchitectureTests.cs`, `src/Modules/Torrents/Contracts/ITorrentsModule.cs`).
