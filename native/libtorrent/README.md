# Embedded libtorrent adapter (Windows x64)

Status: Windows x64 bridge and managed adapter built against libtorrent 2.1.3.
Local transfer, metadata, restart and resource-lifetime checks pass. NativeAOT,
MSIX, other architectures and long-running native heap profiling remain unverified.

Install Visual Studio's **Desktop development with C++** workload, including MSVC
headers/libraries, Windows SDK and CMake. The compiler installed for .NET NativeAOT
alone does not provide the C++ standard library. Bootstrap vcpkg outside or inside
the repository and run from the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./native/libtorrent/build.ps1 -VcpkgRoot C:/path/to/vcpkg
dotnet build NiTorrent.slnx -p:Platform=x64 -p:WindowsPackageType=None -p:PublishAot=false -p:PublishTrimmed=false -p:PublishReadyToRun=false
$env:NITORRENT_ENGINE = 'libtorrent'
```

Run the built x64 application. Select the desired engine in Settings →
Торрент-движок. The dropdown saves automatically; fully exit NiTorrent (including
the tray) and launch it again to apply the choice. The active engine stays fixed
for the current process. Selection is stored separately in `torrent-engine.txt`
under the app's local data directory, so other settings pages cannot overwrite it.
Without a saved choice, libtorrent is selected when the x64 bridge DLL is present;
builds without the DLL and other architectures select MonoTorrent.
`NITORRENT_ENGINE=libtorrent` or `NITORRENT_ENGINE=monotorrent` explicitly selects
an engine on the next process start, overriding the saved dropdown choice. The
settings page explains this override when present. A load failure in an explicitly selected
engine is reported. Settings → Профили движков edits each engine's saved values
independently. Saving an inactive profile has no effect on the running session
or the next-start preference.
Static dependencies use the dynamic MSVC runtime; the matching Visual C++ runtime
must be installed. The pinned vcpkg manifest supplies libtorrent and nlohmann-json.

The application project receives the bridge DLL through its engine project.
Build the DLL **before** building/publishing the .NET projects. Native tests in
`LibtorrentAdapterTests` skip explicitly when the DLL is absent and fail normally
if a present DLL cannot load. CI sets `NITORRENT_REQUIRE_NATIVE_TESTS=1`, making
absence a failure too. The shared CI action builds/tests the bridge before .NET
tests and publishing, and static-dependency notices are copied into NativeLicenses.

Verification on 2026-11-28:

- `bridge_loopback` passes: selected-file transfer with byte equality, no excluded
  file, pause, both removal modes, restart/recheck without a peer, magnet metadata
  without payload, and v1/v2/hybrid local metadata preserving hashes/piece layers.
- Lifecycle suite: 109 passed, 0 failed, 0 skipped, including real P/Invoke tests.
  `NativeCompositionSupportsPreviewListPauseAndCatalogRestore` exercises the same
  module contracts as the main screen/preview and verifies saved priorities.
- Full x64 application build succeeds; architecture suite: 14 passed, 0 failed,
  0 skipped. The application output contains the tested DLL and NativeLicenses.
- `RepeatedSessionDisposalReleasesBridgeSessionsAndResponseBuffers` and
  `RepeatedMetadataAndRemovalLeaveNoNativeRegistrations` check bridge counters
  and temporary-file cleanup. Counters describe bridge resources, not all
  allocations inside libtorrent, OpenSSL or their allocators.

Ownership: one SafeHandle owns one native session; destroy joins libtorrent's
workers. Each invoke response is allocated/freed by the same DLL. No callbacks
or unmanaged pointers are exposed to the application. Commands and disposal are
serialized. Metadata requests clean up their temporary registrations and files
on cancellation and failure. Local-file preview parses without adding a torrent.
Runtime add is paused and in upload mode, and both sides require selection before
start, including confirmation that asynchronous file priorities have taken effect.
Native objects use RAII; a failed registration removes the newly added
native torrent. Alerts use libtorrent's bounded queue and are drained on calls.

Pending validation: sustained transfers on external swarms, v2/hybrid payload
transfers, full migration of an existing user's catalog, asynchronous disk-error
reporting during deletion, and long-running native heap profiling.
AOT, MSIX and x86/ARM64 remain unverified.

## Fast resume

Rebuild the x64 bridge when updating the adapter. Fast resume defaults to on
and can be disabled separately in each engine profile. Only MonoTorrent offers
its own resume mode and disk-rate settings.

The libtorrent profile accepts `FastResumeIntervalMinutes` values 1, 5 (default),
10, 15, 30 or 0 (shutdown only). A single worker polls for pause, completion
and check events once a second. At the configured interval it also considers
all prepared downloads. The bridge compares bytes and complete piece counts
with the last published checkpoint. A zero interval suppresses both background
paths. Disabling fast resume also suppresses shutdown snapshots.

The worker captures file attributes and progress before requesting a cache
flush, without pausing transfers. It processes one torrent at a time. On clean
shutdown the worker stops, then `resume_begin` pauses regular torrents and
requests a disk flush for eligible downloads. After a cache-flushed alert,
`resume_poll` writes a temporary file. The adapter publishes it by replacement
under `Torrents/libtorrent/resume/<id>.fastresume` in the application cache.
Polling has a four-second budget per live checkpoint, shared across all pending
downloads on exit. Synchronous filesystem calls may take longer.

The catalog still supplies the source, save path, selection and start policy.
The bridge validates torrent hashes and a checksum over the save path, progress
and file stamps. NTR2 stores presence, size, last write time and Windows change
time in torrent layout order. If a file changed, libtorrent receives only the
piece flags preceding the first affected piece and checks the remaining suffix.
A changed partfile, changed first piece, missing snapshot or failed validation
requires normal checking. Legacy snapshots require a full metadata match.
File attributes cannot detect every form of corruption. Fast resume does not
hash file contents. A usable checkpoint survives restarts until replaced or
removed. Preview and raw magnet requests do not load snapshots. The MonoTorrent
cache is separate.

## Peers and trackers

Rebuild the bridge before running the updated .NET adapter. The `peers` and
`trackers` operations read one registered torrent by ID. They do not initiate
connections, announces, or scrapes. Peer rows describe established IP BitTorrent
connections and exclude web seeds. Tracker rows combine the available network
interfaces and protocol versions for each entry. The next announce is shown
when scheduled. The time of the last announce remains unknown.

The native loopback test observes a connected seed and checks paused tracker
tiers. Lifecycle tests exercise a local HTTP tracker and the same typed
subscriptions used by the desktop tabs.

Before claiming absence of native heap leaks, extend the passing repeated
metadata/cancel/add/remove checks with Windows heap tooling and verify
allocation stacks and worker threads return to baseline after session disposal.
Working-set growth alone cannot distinguish a leak from allocator/disk caches.
