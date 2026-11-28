# Coding Conventions

Use repository formatting, contract boundaries, cancellable async operations and visibility-owned observation leases (`.editorconfig`, `src/Modules/Desktop/Presentation/Features/Torrents/TorrentPeersViewModel.cs`).

**Generated:** 2026-11-27T23:17:27Z
**Graph:** not-used (status script invokes inaccessible WindowsApps python3; examples inspected directly, no naming statistics).

## Naming
- **Files/types/methods:** follow PascalCase and matching filenames (`src/Modules/Torrents/Application/Torrents/TorrentSession.cs`).
- **Interfaces:** I prefix (`src/Modules/Torrents/Contracts/ITorrentsModule.cs`).
- **Async methods:** Async suffix; pass CancellationToken through operations (`src/Modules/Torrents/Application/Torrents/TorrentSession.cs`).
- **Variables:** camelCase parameters/locals and _camelCase explicit private fields (`src/Modules/Torrents/Infrastructure/Torrents/JsonTorrentRepository.cs`).
- **Namespaces:** preserve existing names unless deliberately migrating; assembly ownership determines boundaries (`src/Modules/Torrents/Contracts/ITorrentsModule.cs`).

## Style
- Follow CRLF, UTF-8 BOM, final newline and trimmed trailing whitespace (`.editorconfig`).
- C#/XAML use four-space indentation; project/XML/JSON files use two spaces (`.editorconfig`).
- Prefer file-scoped namespaces, braces, var and System-first imports; configured severities vary (`.editorconfig`).
- XAML attribute ordering/layout is configured in `settings.xamlstyler`.
- Nullable/implicit usings are enabled in project files; do not infer a strict warnings-as-errors gate (`src/Modules/Desktop/Presentation/NiTorrent.Presentation.csproj`).

## Imports
- Follow System-first directive configuration (`.editorconfig`).
- Reference external modules through Contracts; MonoTorrent types stay in its adapter (`tests/NiTorrent.Architecture.Tests/ModuleArchitectureTests.cs`).
- Add service registrations in module extensions; App chooses adapters (`src/NiTorrent.App/App.xaml.cs`, `src/Modules/Torrents/Engines/MonoTorrent/DependencyInjection.cs`).

## Testing
- **Runner:** xUnit/VSTest with Microsoft.NET.Test.Sdk (`tests/NiTorrent.Lifecycle.Tests/NiTorrent.Lifecycle.Tests.csproj`).
- **Location:** active Lifecycle and Architecture projects under `tests/`; historical Domain/Application/Infrastructure projects are solution File entries (`NiTorrent.slnx`).
- **Naming:** descriptive PascalCase scenario names, [Fact]/[Theory] (`tests/NiTorrent.Lifecycle.Tests/PeerObservationTests.cs`, `tests/NiTorrent.Architecture.Tests/ModuleArchitectureTests.cs`).
- **Doubles:** local providers/inboxes and concrete collector composition model observation behavior (`tests/NiTorrent.Lifecycle.Tests/PeerObservationTests.cs`).
- **Verification:** use checked-in Windows commands and their matching build properties (`README.md`, `.github/workflows/architecture.yml`).
- **Coverage:** no numeric threshold is declared in the inspected verification workflow (`.github/workflows/architecture.yml`); this mapping runs no tests.

## Error Handling
- Propagate cancellation; filter cancellation associated with stopping tokens (`src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs`).
- Isolate observer failures and deliver snapshots serially with one pending latest item (`src/Modules/Torrents/Infrastructure/Torrents/RuntimeObservation.cs`).
- Return explicit Waiting/Connected/Disconnected/Unsupported observation states (`src/Modules/Torrents/Contracts/TorrentObservation.cs`).
- Preserve dirty settings after handled write errors; no automatic rollback is promised (`src/Modules/Torrents/Infrastructure/Settings/SettingsRepository.cs`).

## Comments
- Explain ownership, ordering and cancellation constraints as existing summaries/comments do (`src/Modules/Torrents/Infrastructure/Torrents/RuntimeObservation.cs`, `src/Modules/Torrents/Application/Torrents/TorrentSession.cs`).
- Keep current documentation distinct from historical evidence (`docs/DOCUMENTATION_STATUS.md`, `docs/analysis/OBSERVATIONS.md`).

## Function Design
- Use injected ports and detached contract data at boundaries (`src/Modules/Torrents/Application/Torrents/TorrentsModule.cs`).
- Use ObservableObject/partial ObservableProperty for ViewModels and marshal callbacks through IUiDispatcher (`src/Modules/Desktop/Presentation/Features/Torrents/TorrentPeersViewModel.cs`).
- Dispose observation leases on target/tab/visibility changes and guard late results (`src/Modules/Desktop/Presentation/Features/Torrents/TorrentPeersViewModel.cs`).
