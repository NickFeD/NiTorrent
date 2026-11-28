# Tracker observation — 2026-11-28

- The selected torrent sidebar now supports Trackers through ITorrentTrackersProvider.
- The active visible tab owns the lease; switching tab/torrent, hiding the panel or tray suspends it.
- The collector groups detailed requests by (Kind, TorrentId), isolates failures and keeps detached last snapshots.
- Reading tracker state does not announce/scrape or start a torrent; unknown times remain absent.
- Only the active tier tracker has a next interval while the torrent is running.
- Final managed x64 Debug build succeeded; Lifecycle 94/94, Architecture 13/13, no skips/failures.
- Native TrackerViewRendersAndReleasesSubscription passed with dynamic code disabled.
- Real MonoTorrent Tracker/TrackerManager tests use controlled connections; public network and Native AOT publish were not checked.
- Evidence and test names: docs/analysis/CURRENT_CODE.md; reports: artifacts/trackers/.
- Parallel engine research in status.md/research.md was preserved.
