# Codebase Concerns

Current limits include incomplete detail flows, settings persistence/apply semantics and unverified deployment/performance scenarios (`docs/analysis/OBSERVATIONS.md`).

**Generated:** 2026-11-27T23:17:27Z
**Graph:** not-used (status script invokes inaccessible WindowsApps python3; representative source inspection fallback).

## Tech Debt
**Details and adapter capabilities:**
- MonoTorrent peers and trackers are implemented through optional providers and active-tab leases; other adapters may return Unsupported (`src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs`).
- The separate details page retains commented loading; selected-item AddedAtText is a placeholder (`src/Modules/Desktop/WinUI/Views/Torrents/TorrentDetailsPage.xaml.cs`, `src/Modules/Desktop/Presentation/Features/Torrents/TorrentItemViewModel.cs`).
- Update checks target Ghost1372/DevWinUI; clarify the intended product update source before changing behavior (`src/Modules/Updates/Windows/DevWinUiUpdateService.cs`).

**Settings commit semantics:**
- New state is saved before engine application; write failures can leave in-memory settings dirty for retry, without rollback (`src/Modules/Torrents/Application/Settings/UpdateSettingsUseCase.cs`, `src/Modules/Torrents/Infrastructure/Settings/SettingsRepository.cs`).
- Define confirmation/error UX before promising transactional Apply (`docs/analysis/QUESTIONS.md`, Q-09).

## Known Bugs
- No new runtime bug was reproduced during mapping; documentary observations are not fresh execution evidence (`docs/analysis/OBSERVATIONS.md`).
- Factory sets FileEntries without assigning Size; a transient zero size is a hypothesis requiring reproduction (`src/Modules/Torrents/Infrastructure/TorrentDownloadFactory.cs`, `docs/analysis/OBSERVATIONS.md`).
- Preview and creation each extract metadata; duplicate InfoHash is checked before Add, while repository identity is Guid. Concurrent-duplicate behavior requires a focused scenario (`src/Modules/Torrents/Application/Torrents/UseCase/PreviewTorrentContentsUseCase.cs`, `src/Modules/Torrents/Application/Torrents/UseCase/CreateTorrentDownloadUseCase.cs`, `src/Modules/Torrents/Infrastructure/Torrents/JsonTorrentRepository.cs`).

## Security Considerations
- Diagnostic artifacts may contain copies of real catalog paths/names; do not publish them as anonymized data (`tools/startup-baseline/README.md`).
- Use the documented isolated data-root option for diagnostics instead of assuming a run is read-only (`src/NiTorrent.App/Services/AppStorageService.cs`, `tools/startup-baseline/README.md`).

## Performance Hotspots
- Collection observation materializes a full status dictionary; peer groups are read sequentially once per torrent per pass (`src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs`).
- Delivery is bounded to one pending snapshot and collection stops without demand; preserve these constraints when extending streams (`src/Modules/Torrents/Infrastructure/Torrents/RuntimeObservation.cs`, `src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs`).
- Measure representative full startup before setting budgets; storage-only baselines exclude first frame, engine/network readiness and hashing (`tools/startup-baseline/README.md`, `docs/analysis/QUESTIONS.md`).

## Fragile Areas
- Session admission, persistence-before-runtime, deletion tombstones and shutdown cancellation interact; preserve ordering while changing lifecycle (`src/Modules/Torrents/Application/Torrents/TorrentSession.cs`).
- Peer subscriptions depend on visibility/selection/generation guards; preserve lease disposal and stale callback rejection (`src/Modules/Desktop/Presentation/Features/Torrents/TorrentPeersViewModel.cs`).
- Architecture checks consume built app assemblies from a configuration-specific path; use matching builds when assessing current boundaries (`tests/NiTorrent.Architecture.Tests/ModuleArchitectureTests.cs`).
- Existing uncommitted peer/UI changes are part of this map; later edits can invalidate it (`src/Modules/Desktop/Presentation/Features/Torrents/TorrentPeersViewModel.cs`, `tests/NiTorrent.Lifecycle.Tests/PeerObservationTests.cs`).

## Test Coverage Gaps
- Managed x64 reports do not establish AOT/MSIX, x86/ARM64, real network transfer, external engines or large-collection validation (`docs/analysis/OBSERVATIONS.md`).
- Three historical test projects are not active solution projects; do not count them as executed by current solution checks (`NiTorrent.slnx`).
- Mapping ran no builds, tests, UI scenarios or numeric coverage collection; prior reported results remain historical (`docs/analysis/CURRENT_CODE.md`).

## Scaling Limits
- Polling waits about one second between passes; shutdown is configured for 10 seconds. These are operational settings, not measured capacity guarantees (`src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs`, `src/Modules/Torrents/Infrastructure/DI/DependencyInjection.cs`).
- A second engine/server and multiwindow close policy remain decisions, not validated compatibility (`docs/analysis/QUESTIONS.md`, Q-15/Q-17/Q-18).
