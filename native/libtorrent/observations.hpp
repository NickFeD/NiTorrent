#pragma once

#include <libtorrent/announce_entry.hpp>
#include <libtorrent/error_code.hpp>
#include <libtorrent/peer_info.hpp>
#include <libtorrent/torrent_status.hpp>
#include <nlohmann/json.hpp>
#include <algorithm>
#include <string>
#include <vector>

namespace observations {
namespace lt = libtorrent;
using json = nlohmann::json;

inline json peers(std::vector<lt::peer_info> const& connections) {
    json rows = json::array();
    for (auto const& peer : connections) {
        using info = lt::peer_info;
        if (peer.connection_type != info::standard_bittorrent
            || bool(peer.flags & (info::connecting | info::handshake | info::i2p_socket))) continue;
        auto const endpoint = peer.remote_endpoint();
        auto const address = endpoint.address();
        auto const host = address.is_v6() ? "[" + address.to_string() + "]" : address.to_string();
        bool const seed = bool(peer.flags & info::seed);
        json progress = nullptr;
        if (seed) progress = 100.0;
        else if (!peer.pieces.empty()) progress = peer.progress_ppm / 10000.0;
        rows.push_back({
            {"endpoint", host + ":" + std::to_string(endpoint.port())},
            {"client", peer.client.empty() ? json(nullptr) : json(peer.client)},
            {"progressPercent", progress},
            {"downloadSpeed", peer.payload_down_speed}, {"uploadSpeed", peer.payload_up_speed},
            {"isSeeder", seed}, {"isInterested", bool(peer.flags & info::remote_interested)},
            {"isChoking", bool(peer.flags & info::remote_choked)},
            {"protocol", bool(peer.flags & info::utp_socket) ? "\u00b5TP" : "TCP"},
            {"isIncoming", !bool(peer.flags & info::outgoing_connection)}
        });
    }
    return rows;
}

inline bool invalid_response(lt::error_code const& error) {
    using namespace lt::errors;
    return error == invalid_tracker_response || error == invalid_tracker_response_length
        || error == invalid_tracker_transaction_id || error == invalid_tracker_action
        || error == invalid_peer_dict || error == invalid_peers_entry || error == invalid_bencoding;
}

inline json tracker(lt::announce_entry const& entry, lt::torrent_status const& torrent, lt::time_point now) {
    // A tracker can be contacted from several local interfaces, for v1 and v2.
    // A failed route must not mark the whole tracker offline while another works.
    bool updating = false;
    bool working = false;
    lt::announce_infohash const* failed = nullptr;
    json warning = nullptr;
    auto next = (lt::time_point32::max)();
    for (auto const& endpoint : entry.endpoints) {
        if (!endpoint.enabled) continue;
        for (auto const version : lt::all_versions) {
            if (!torrent.info_hashes.has(version)) continue;
            auto const& state = endpoint.info_hashes[version];
            if (state.updating) {
                updating = true;
                continue;
            }
            if (state.last_error || state.fails > 0) {
                if (!failed || invalid_response(state.last_error)) failed = &state;
            } else if (state.start_sent) {
                working = true;
                if (!state.message.empty()) warning = state.message;
            } else continue; // An untried route is not evidence of success or a scheduled retry.
            if (state.next_announce != (lt::time_point32::min)())
                next = (std::min)(next, (std::max)(state.next_announce, state.min_announce));
        }
    }

    char const* status = "unknown";
    json failure = nullptr;
    if (updating) status = "connecting";
    else if (working) status = "working";
    else if (failed) {
        status = invalid_response(failed->last_error) ? "invalidResponse" : "offline";
        if (!failed->message.empty()) failure = failed->message;
        else if (failed->last_error) failure = failed->last_error.message();
    }

    json remaining = nullptr;
    if (!updating && !torrent.errc && !bool(torrent.flags & lt::torrent_flags::paused)
        && torrent.announcing_to_trackers && next != (lt::time_point32::max)())
        remaining = (std::max)(std::int64_t{0}, lt::total_seconds(next - now));
    return {{"uri", entry.url}, {"tier", static_cast<int>(entry.tier) + 1},
        {"status", status}, {"nextAnnounceInSeconds", remaining}, {"failure", failure}, {"warning", warning}};
}
} // namespace observations
