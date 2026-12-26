using System.Text.Json;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed partial class LibtorrentEngine
{
    internal bool HasPreparedRegistration(Guid id)
    {
        lock (_gate) return _selectionApplied.Contains(id);
    }

    internal IReadOnlyList<TorrentPeerSnapshot> ReadPeers(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = Call("peers", new() { ["id"] = id.ToString() });
        ct.ThrowIfCancellationRequested();
        return MapPeers(id, response);
    }

    internal IReadOnlyList<TorrentTrackerSnapshot> ReadTrackers(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = Call("trackers", new() { ["id"] = id.ToString() });
        ct.ThrowIfCancellationRequested();
        return MapTrackers(id, response);
    }

    internal static IReadOnlyList<TorrentPeerSnapshot> MapPeers(Guid id, JsonElement response)
    {
        ValidateObservationId(id, response);
        return Array.AsReadOnly(response.GetProperty("items").EnumerateArray().Select(row =>
        {
            var endpoint = row.GetProperty("endpoint").GetString()!;
            var progress = row.GetProperty("progressPercent");
            return new TorrentPeerSnapshot(endpoint, endpoint, row.GetProperty("client").GetString(),
                progress.ValueKind == JsonValueKind.Null ? null : progress.GetDouble(),
                row.GetProperty("downloadSpeed").GetInt64(), row.GetProperty("uploadSpeed").GetInt64(),
                row.GetProperty("isSeeder").GetBoolean(), row.GetProperty("isInterested").GetBoolean(),
                row.GetProperty("isChoking").GetBoolean())
            {
                Protocol = row.TryGetProperty("protocol", out var protocol) && protocol.ValueKind == JsonValueKind.String
                    ? protocol.GetString() : null,
                IsIncoming = row.TryGetProperty("isIncoming", out var incoming) && incoming.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? incoming.GetBoolean() : null
            };
        }).ToArray());
    }

    internal static IReadOnlyList<TorrentTrackerSnapshot> MapTrackers(Guid id, JsonElement response)
    {
        ValidateObservationId(id, response);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        return Array.AsReadOnly(response.GetProperty("items").EnumerateArray().Select(row =>
        {
            var uri = row.GetProperty("uri").GetString()!;
            var tier = row.GetProperty("tier").GetInt32();
            var identity = $"{tier}:{uri.Length}:{uri}";
            var occurrence = occurrences.GetValueOrDefault(identity);
            occurrences[identity] = occurrence + 1;
            var status = row.GetProperty("status").GetString() switch
            {
                "connecting" => TorrentTrackerStatus.Connecting,
                "working" => TorrentTrackerStatus.Working,
                "offline" => TorrentTrackerStatus.Offline,
                "invalidResponse" => TorrentTrackerStatus.InvalidResponse,
                _ => TorrentTrackerStatus.Unknown
            };
            var next = row.GetProperty("nextAnnounceInSeconds");
            return new TorrentTrackerSnapshot($"{identity}:{occurrence}", uri, tier, status, null,
                next.ValueKind == JsonValueKind.Null ? null : TimeSpan.FromSeconds(next.GetInt64()),
                row.GetProperty("failure").GetString(), row.GetProperty("warning").GetString());
        }).ToArray());
    }

    private static void ValidateObservationId(Guid id, JsonElement response)
    {
        if (response.GetProperty("id").GetGuid() != id)
            throw new InvalidOperationException("The native observation has an unexpected torrent id.");
    }
}
