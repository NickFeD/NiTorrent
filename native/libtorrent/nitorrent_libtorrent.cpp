#include "nitorrent_libtorrent.h"
#include "observations.hpp"
#include "fast_resume.hpp"
#include <libtorrent/session.hpp>
#include <libtorrent/session_params.hpp>
#include <libtorrent/settings_pack.hpp>
#include <libtorrent/add_torrent_params.hpp>
#include <libtorrent/torrent_info.hpp>
#include <libtorrent/torrent_status.hpp>
#include <libtorrent/torrent_flags.hpp>
#include <libtorrent/magnet_uri.hpp>
#include <libtorrent/load_torrent.hpp>
#include <libtorrent/write_resume_data.hpp>
#include <libtorrent/bencode.hpp>
#include <libtorrent/hex.hpp>
#include <libtorrent/alert_types.hpp>
#include <libtorrent/version.hpp>
#include <nlohmann/json.hpp>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <set>
#include <stdexcept>
#include <string>
#include <vector>

namespace lt = libtorrent;
using json = nlohmann::json;
namespace {
std::atomic<int> live_sessions{0};
std::atomic<int> live_responses{0};
struct torrent_entry {
    lt::torrent_handle handle;
    std::string metadata_path;
    bool temporary = false;
    bool selection_applied = false;
    std::unique_ptr<lt::add_torrent_params> local_params;
    std::vector<lt::download_priority_t> priorities;
    std::string save_path;
    bool resume_loaded = false;
    std::int64_t saved_bytes = -1;
    int saved_pieces = -1;
    std::string comment;
    std::string creator;
    std::time_t created_at = 0;
};
lt::settings_pack defaults() {
    lt::settings_pack settings;
    settings.set_str(lt::settings_pack::user_agent, "NiTorrent/libtorrent");
    settings.set_int(lt::settings_pack::alert_mask, static_cast<int>(static_cast<std::uint32_t>(lt::alert_category::error | lt::alert_category::status)));
    // The lifecycle applies persisted preferences after construction. Avoid discovery before that.
    settings.set_bool(lt::settings_pack::enable_dht, false);
    settings.set_bool(lt::settings_pack::enable_upnp, false);
    settings.set_bool(lt::settings_pack::enable_natpmp, false);
    settings.set_bool(lt::settings_pack::enable_lsd, false);
    return settings;
}
struct pending_resume {
    int flushes = 0;
    bool closing = false;
    std::vector<char> progress;
    std::int64_t bytes = 0;
    int pieces = 0;
};
struct bridge_session {
    lt::session session{defaults()};
    std::map<std::string, torrent_entry> torrents;
    std::map<lt::torrent_handle, pending_resume> resume_flushes;
    std::set<lt::torrent_handle> resume_events;
};
std::string normalize(std::string value) {
    std::replace(value.begin(), value.end(), '\\', '/');
    return value;
}
std::string relative_path(lt::torrent_info const& info, lt::file_index_t index) {
    auto path = normalize(info.layout().file_path(index));
    auto const prefix = info.name() + "/";
    if (path.rfind(prefix, 0) == 0) path.erase(0, prefix.size());
    return path;
}
lt::add_torrent_params parameters(json const& request) {
    const auto source = request.at("source").get<std::string>();
    lt::add_torrent_params params;
    if (source.rfind("magnet:", 0) == 0) params = lt::parse_magnet_uri(source);
    else params = lt::load_torrent_file(source);
    params.save_path = request.at("savePath").get<std::string>();
    params.flags &= ~lt::torrent_flags::auto_managed;
    params.flags |= lt::torrent_flags::duplicate_is_error;
    return params;
}
torrent_entry& find(bridge_session& bridge, json const& request) {
    auto const it = bridge.torrents.find(request.at("id").get<std::string>());
    if (it == bridge.torrents.end()) throw std::invalid_argument("Torrent is not registered in this session");
    return it->second;
}
json metadata(torrent_entry& entry) {
    auto const info = entry.local_params ? std::shared_ptr<lt::torrent_info const>(entry.local_params->ti) : entry.handle.torrent_file();
    if (!info) return {{"ok", true}, {"ready", false}};
    auto const& files = info->layout();
    json rows = json::array();
    for (auto index : files.file_range()) {
        auto path = relative_path(*info, index);
        rows.push_back({{"index", static_cast<int>(index)}, {"path", path},
            {"size", files.file_size(index)}, {"pad", files.pad_file_at(index)}});
    }
    if (!entry.metadata_path.empty()) {
        // torrent_info alone does not retain v2 piece layers, trackers and web seeds.
        auto const params = entry.local_params ? *entry.local_params
            : entry.handle.get_resume_data(lt::torrent_handle::save_info_dict);
        auto const bytes = lt::write_torrent_file_buf(params, lt::write_flags::allow_missing_piece_layer);
        const auto path = std::filesystem::u8path(entry.metadata_path);
        std::filesystem::create_directories(path.parent_path());
        std::ofstream output(path, std::ios::binary | std::ios::trunc);
        output.exceptions(std::ios::badbit | std::ios::failbit);
        output.write(bytes.data(), static_cast<std::streamsize>(bytes.size()));
    }
    auto const hashes = info->info_hashes();
    const auto hash = hashes.has_v1() ? lt::aux::to_hex(hashes.v1) : lt::aux::to_hex(hashes.v2);
    return {{"ok", true}, {"ready", true}, {"name", info->name()}, {"infoHash", hash},
        {"files", rows}, {"torrentFile", entry.metadata_path}};
}
json status(std::string const& id, torrent_entry const& entry) {
    auto const state = entry.handle.status();
    std::string label = "preparing";
    if (state.errc) label = "error";
    else if (bool(state.flags & lt::torrent_flags::paused)) label = "paused";
    else if (state.state == lt::torrent_status::checking_files || state.state == lt::torrent_status::checking_resume_data) label = "checking";
    else if (state.is_finished) label = "seeding";
    else if (state.has_metadata) label = "downloading";
    double progress = state.total_wanted == 0 ? (state.is_finished ? 100.0 : 0.0)
        : 100.0 * static_cast<double>(state.total_wanted_done) / static_cast<double>(state.total_wanted);
    return {{"id", id}, {"state", label}, {"error", state.errc ? json(state.errc.message()) : json(nullptr)},
        {"downloadSpeed", state.download_payload_rate}, {"uploadSpeed", state.upload_payload_rate}, {"progress", progress},
        {"resumeLoaded", entry.resume_loaded}};
}
bool selection_ready(torrent_entry const& entry) {
    auto const state = entry.handle.status();
    if (state.errc) throw std::runtime_error(state.errc.message());
    return entry.selection_applied && (state.is_seeding || entry.handle.get_file_priorities() == entry.priorities);
}
bool begin_resume(bridge_session& bridge, torrent_entry const& entry, bool closing = false) {
    if (!entry.selection_applied || !fast_resume::eligible(entry.handle)) return false;
    auto const state = entry.handle.status({});
    auto& pending = bridge.resume_flushes[entry.handle];
    // On exit the handle is paused, so we can collect all stamps after flush.
    // During transfer we must freeze both the stamps and progress before flush.
    pending.progress = closing ? std::vector<char>{} : fast_resume::capture(entry.handle, entry.save_path);
    pending.closing = closing;
    pending.bytes = state.total_done;
    pending.pieces = state.num_pieces;
    // A previous cancelled request may still have an alert in flight.
    entry.handle.flush_cache();
    ++pending.flushes;
    bridge.resume_events.erase(entry.handle);
    return true;
}

bool drain_alerts(bridge_session& bridge, lt::torrent_handle const* removal = nullptr) {
    // Any command may drain the queue between requesting a flush and polling it.
    std::vector<lt::alert*> alerts;
    bridge.session.pop_alerts(&alerts);
    bool removed = false;
    for (auto const alert : alerts) {
        if (auto const flushed = lt::alert_cast<lt::cache_flushed_alert>(alert)) {
            auto const pending = bridge.resume_flushes.find(flushed->handle);
            if (pending != bridge.resume_flushes.end() && pending->second.flushes > 0) --pending->second.flushes;
        } else if (auto const done = lt::alert_cast<lt::torrent_finished_alert>(alert)) {
            if (done->handle.in_session()) bridge.resume_events.insert(done->handle);
        } else if (auto const checked = lt::alert_cast<lt::torrent_checked_alert>(alert)) {
            if (checked->handle.in_session()) bridge.resume_events.insert(checked->handle);
        } else if (auto const completed = lt::alert_cast<lt::torrent_removed_alert>(alert)) {
            if (removal != nullptr && completed->handle == *removal) removed = true;
        }
    }
    return removed;
}

json invoke(bridge_session& bridge, std::string const& operation, json const& request) {
    drain_alerts(bridge);
    if (operation == "resume_reset") {
        for (auto& [id, entry] : bridge.torrents) {
            if (entry.temporary) continue;
            entry.saved_bytes = -1;
            entry.saved_pieces = -1;
            bridge.resume_events.insert(entry.handle);
        }
        return {{"ok", true}};
    }
    if (operation == "resume_candidates") {
        bool const periodic = request.at("periodic").get<bool>();
        json ids = json::array();
        if (periodic || !bridge.resume_events.empty()) {
            for (auto const& [id, entry] : bridge.torrents) {
                if (entry.temporary || !entry.selection_applied) continue;
                bool const signalled = bridge.resume_events.count(entry.handle) != 0;
                if (!periodic && !signalled) continue;
                if (!fast_resume::eligible(entry.handle)) continue;
                auto const state = entry.handle.status({});
                if (state.total_done == entry.saved_bytes && state.num_pieces == entry.saved_pieces) {
                    bridge.resume_events.erase(entry.handle);
                    continue;
                }
                ids.push_back(id);
            }
        }
        return {{"ok", true}, {"ids", std::move(ids)}};
    }
    if (operation == "resume_capture") {
        auto const& entry = find(bridge, request);
        return {{"ok", true}, {"started", !entry.temporary && begin_resume(bridge, entry)}};
    }
    if (operation == "resume_begin") {
        json ids = json::array();
        for (auto const& [id, entry] : bridge.torrents) {
            if (entry.temporary) continue;
            entry.handle.pause();
            if (begin_resume(bridge, entry, true)) ids.push_back(id);
        }
        return {{"ok", true}, {"ids", std::move(ids)}};
    }
    if (operation == "resume_poll") {
        auto const& entry = find(bridge, request);
        auto const pending = bridge.resume_flushes.find(entry.handle);
        if (pending == bridge.resume_flushes.end()) throw std::invalid_argument("No pending resume snapshot");
        if (pending->second.flushes != 0) return {{"ok", true}, {"ready", false}};
        auto snapshot = std::move(pending->second);
        bridge.resume_flushes.erase(pending);
        if (snapshot.closing && fast_resume::eligible(entry.handle))
            snapshot.progress = fast_resume::capture(entry.handle, entry.save_path);
        bool const saved = fast_resume::save(entry.handle, entry.save_path,
            std::filesystem::u8path(request.at("path").get<std::string>()), snapshot.progress);
        return {{"ok", true}, {"ready", true}, {"saved", saved}, {"bytes", snapshot.bytes}, {"pieces", snapshot.pieces}};
    }
    if (operation == "resume_committed") {
        auto& entry = find(bridge, request);
        entry.saved_bytes = request.at("bytes").get<std::int64_t>();
        entry.saved_pieces = request.at("pieces").get<int>();
        return {{"ok", true}};
    }
    if (operation == "version") return {{"ok", true}, {"abi", 1}, {"version", LIBTORRENT_VERSION}, {"workspace", true}};
    if (operation == "diagnostics") {
        auto const temporary = std::count_if(bridge.torrents.begin(), bridge.torrents.end(),
            [](auto const& item) { return item.second.temporary; });
        return {{"ok", true}, {"registrations", bridge.torrents.size()}, {"metadataRegistrations", temporary},
            {"listenPort", bridge.session.listen_port()}, {"liveSessions", live_sessions.load()},
            {"outstandingResponses", live_responses.load()}};
    }
    if (operation == "add" || operation == "metadata_begin") {
        auto const id = request.at("id").get<std::string>();
        if (bridge.torrents.count(id)) throw std::invalid_argument("Torrent id is already registered");
        auto params = parameters(request);
        const bool temporary = operation == "metadata_begin";
        if (temporary && params.ti) {
            // Local preview needs no live torrent, connection, or duplicate hash registration.
            bridge.torrents.emplace(id, torrent_entry{{}, request.value("metadataPath", ""), true, false,
                std::make_unique<lt::add_torrent_params>(std::move(params))});
            return {{"ok", true}};
        }
        params.flags |= lt::torrent_flags::upload_mode;
        if (temporary) {
            // upload_mode prevents all payload requests while allowing magnet metadata.
            params.flags &= ~lt::torrent_flags::paused;
            params.flags |= lt::torrent_flags::default_dont_download;
        } else {
            params.flags |= lt::torrent_flags::paused;
        }
        bool const resumed = !temporary && fast_resume::load(params, request.value("resumePath", ""));
        auto handle = bridge.session.add_torrent(params);
        try {
            bridge.torrents.emplace(id, torrent_entry{handle, request.value("metadataPath", ""), temporary, false, {}, {},
                params.save_path, resumed, -1, -1, std::move(params.comment), std::move(params.created_by), params.creation_date});
        } catch (...) {
            bridge.session.remove_torrent(handle);
            throw;
        }
        return {{"ok", true}, {"resumeLoaded", resumed}};
    }
    if (operation == "metadata_poll") {
        auto& entry = find(bridge, request);
        if (!entry.local_params) {
            auto state = entry.handle.status();
            if (state.errc) throw std::runtime_error(state.errc.message());
        }
        return metadata(entry);
    }
    if (operation == "detach_payload") {
        const auto id = request.at("id").get<std::string>();
        auto const it = bridge.torrents.find(id);
        if (it == bridge.torrents.end() || it->second.temporary || !it->second.handle.in_session())
            throw std::invalid_argument("Active payload registration required");

        auto const handle = it->second.handle;
        bridge.session.remove_torrent(handle);
        bridge.resume_flushes.erase(handle);
        bridge.resume_events.erase(handle);
        bridge.torrents.erase(it);
        // In libtorrent 2.1.3, on_torrent_aborted posts this alert after async_stop_torrent.
        // A cache_flushed_alert may belong to an earlier checkpoint or be emitted on error.
        auto const deadline = std::chrono::steady_clock::now() + std::chrono::seconds(3);
        while (true) {
            if (drain_alerts(bridge, &handle)) return {{"ok", true}};
            auto const remaining = deadline - std::chrono::steady_clock::now();
            if (remaining <= std::chrono::steady_clock::duration::zero())
                throw std::runtime_error("Timed out waiting for payload storage to stop");
            bridge.session.wait_for_alert(std::chrono::duration_cast<lt::time_duration>(remaining));
        }
    }
    if (operation == "payload_paths") {
        auto const& entry = find(bridge, request);
        auto const info = entry.handle.torrent_file();
        if (entry.temporary || !entry.selection_applied || !info)
            throw std::invalid_argument("Prepared payload registration required");

        auto const& files = info->layout();
        auto rows = json::array();
        for (auto index : files.file_range()) {
            if (files.pad_file_at(index)) continue;
            if (files.file_absolute_path(index) || bool(files.file_flags(index) & lt::file_storage::flag_symlink))
                throw std::invalid_argument("Payload layout contains an absolute or symbolic path");
            rows.push_back({{"path", relative_path(*info, index)},
                {"file", files.file_path(index, entry.save_path)}, {"size", files.file_size(index)}});
        }
        return {{"ok", true}, {"files", std::move(rows)}};
    }
    if (operation == "metadata_end" || operation == "remove") {
        const auto id = request.at("id").get<std::string>();
        auto const it = bridge.torrents.find(id);
        if (it != bridge.torrents.end()) {
            bridge.resume_flushes.erase(it->second.handle);
            bridge.resume_events.erase(it->second.handle);
            if (it->second.handle.is_valid())
                bridge.session.remove_torrent(it->second.handle,
                    request.value("deleteFiles", false) ? lt::session::delete_files : lt::remove_flags_t{});
            bridge.torrents.erase(it);
        }
        return {{"ok", true}};
    }
    if (operation == "workspace" || operation == "limits") {
        auto const& entry = find(bridge, request);
        if (entry.temporary) throw std::invalid_argument("Cannot access the workspace of a metadata preview");
        if (operation == "limits") {
            auto const download = request.at("download").get<int>();
            auto const upload = request.at("upload").get<int>();
            auto const connections = request.at("connections").get<int>();
            if (download < 0 || upload < 0 || connections < 0 || connections == 1 || connections >= (1 << 24) - 1)
                throw std::invalid_argument("Invalid torrent transfer limits");
            entry.handle.set_download_limit(download);
            entry.handle.set_upload_limit(upload);
            entry.handle.set_max_connections(connections == 0 ? -1 : connections);
            return {{"ok", true}};
        }
        auto const info = entry.handle.torrent_file();
        auto const status = entry.handle.status(lt::torrent_handle::query_pieces);
        json result{{"ok", true}, {"hasMetadata", bool(info)}, {"files", json::array()},
            {"downloadLimit", std::max(0, entry.handle.download_limit())},
            {"uploadLimit", std::max(0, entry.handle.upload_limit())},
            {"connectionLimit", std::max(0, entry.handle.max_connections())},
            {"downloaded", status.all_time_download}, {"uploaded", status.all_time_upload},
            {"downloadRate", status.download_rate}, {"uploadRate", status.upload_rate},
            {"seeds", status.num_seeds}, {"peers", std::max(0, status.num_peers - status.num_seeds)}};
        if (status.download_payload_rate > 0 && status.total_wanted > status.total_wanted_done)
            result["secondsRemaining"] = (status.total_wanted - status.total_wanted_done - 1) / status.download_payload_rate + 1;
        if (!info) return result;
        auto const progress = entry.handle.file_progress(lt::torrent_handle::piece_granularity);
        auto const priorities = entry.handle.get_file_priorities();
        for (auto index : info->layout().file_range()) {
            if (info->layout().pad_file_at(index)) continue;
            auto const offset = static_cast<std::size_t>(static_cast<int>(index));
            auto const size = info->layout().file_size(index);
            auto const priority = offset < priorities.size() ? priorities[offset] : lt::default_priority;
            json row{{"path", relative_path(*info, index)}, {"size", size},
                {"priority", static_cast<std::uint8_t>(priority)}};
            if (offset < progress.size()) row["completed"] = std::clamp(progress[offset], std::int64_t{0}, size);
            result["files"].push_back(std::move(row));
        }
        if (status.pieces.size() == info->num_pieces()) {
            std::string pieces;
            pieces.reserve(status.pieces.size());
            for (auto const piece : status.pieces) pieces.push_back(piece ? '1' : '0');
            result["pieces"] = std::move(pieces);
            result["pieceSize"] = info->piece_length();
            auto const queue = entry.handle.get_download_queue();
            std::string downloading(status.pieces.size(), '0');
            for (auto const& piece : queue) {
                // The queue owns no block storage. Copy only the scalar counters and index.
                auto const index = static_cast<int>(piece.piece_index);
                if (index >= 0 && index < status.pieces.size() && !status.pieces[piece.piece_index]
                    && (piece.requested > 0 || piece.writing > 0 || piece.finished > 0)) downloading[index] = '1';
            }
            result["downloadingPieces"] = std::move(downloading);
        }
        if (!entry.comment.empty()) result["comment"] = entry.comment;
        if (!entry.creator.empty()) result["createdBy"] = entry.creator;
        if (entry.created_at > 0) result["createdAt"] = entry.created_at;
        result["private"] = info->priv();
        return result;
    }
    if (operation == "selection") {
        auto& entry = find(bridge, request);
        const auto info = entry.handle.torrent_file();
        if (!info) throw std::runtime_error("Metadata must be available before setting file selection");
        std::map<std::string, int> selections;
        for (auto const& row : request.at("files")) {
            int const priority = row.at("priority").get<int>();
            if (priority < 0 || priority > 7) throw std::invalid_argument("File priority must be between 0 and 7");
            selections[normalize(row.at("path").get<std::string>())] = priority;
        }
        std::vector<lt::download_priority_t> priorities(info->num_files(), lt::dont_download);
        std::set<std::string> relative_paths;
        for (auto index : info->layout().file_range()) relative_paths.insert(relative_path(*info, index));
        for (auto index : info->layout().file_range()) {
            auto const path = relative_path(*info, index);
            auto it = selections.find(path);
            if (it == selections.end()) {
                auto const full_path = normalize(info->layout().file_path(index));
                if (relative_paths.count(full_path) == 0) it = selections.find(full_path);
            }
            if (it != selections.end() && !info->layout().pad_file_at(index)) {
                priorities[static_cast<int>(index)] = lt::download_priority_t{static_cast<std::uint8_t>(it->second)};
                selections.erase(it);
            } else if (it != selections.end()) selections.erase(it);
        }
        if (!selections.empty()) throw std::invalid_argument("File selection contains an unknown torrent path");
        entry.priorities = std::move(priorities);
        entry.handle.prioritize_files(entry.priorities);
        entry.selection_applied = true;
        return {{"ok", true}};
    }
    if (operation == "selection_ready")
        return {{"ok", true}, {"ready", selection_ready(find(bridge, request))}};
    if (operation == "start") {
        auto& entry = find(bridge, request);
        if (entry.temporary || !selection_ready(entry)) throw std::runtime_error("Wait for file selection to apply before starting a torrent");
        entry.handle.unset_flags(lt::torrent_flags::upload_mode);
        entry.handle.resume();
        return {{"ok", true}};
    }
    if (operation == "pause") {
        auto const& entry = find(bridge, request);
        entry.handle.pause();
        if (!entry.temporary) bridge.resume_events.insert(entry.handle);
        return {{"ok", true}};
    }
    if (operation == "connect_peer") {
        auto const port = request.at("port").get<int>();
        if (port < 1 || port > 65535) throw std::invalid_argument("Invalid peer port");
        auto const address = lt::make_address(request.at("address").get<std::string>());
        find(bridge, request).handle.connect_peer(lt::tcp::endpoint(address, static_cast<unsigned short>(port)));
        return {{"ok", true}};
    }
    if (operation == "peers" || operation == "trackers") {
        auto const& entry = find(bridge, request);
        if (entry.temporary) throw std::invalid_argument("Cannot observe a metadata preview");
        json rows = json::array();
        if (operation == "peers") {
            std::vector<lt::peer_info> connections;
            entry.handle.get_peer_info(connections);
            rows = observations::peers(connections);
        } else {
            auto const state = entry.handle.status({});
            auto const entries = entry.handle.trackers();
            auto const now = lt::clock_type::now();
            for (auto const& tracker : entries) rows.push_back(observations::tracker(tracker, state, now));
        }
        return {{"ok", true}, {"id", request.at("id")}, {"items", std::move(rows)}};
    }
    if (operation == "status") return {{"ok", true}, {"status", status(request.at("id"), find(bridge, request))}};
    if (operation == "status_all") {
        json statuses = json::array();
        for (auto const& pair : bridge.torrents) if (!pair.second.temporary) statuses.push_back(status(pair.first, pair.second));
        return {{"ok", true}, {"statuses", statuses}};
    }
    if (operation == "settings") {
        lt::settings_pack settings;
        if (request.contains("listenInterfaces"))
            settings.set_str(lt::settings_pack::listen_interfaces, request.at("listenInterfaces").get<std::string>());
        for (auto const& pair : std::vector<std::pair<char const*, int>>{
            {"downloadRate", lt::settings_pack::download_rate_limit}, {"uploadRate", lt::settings_pack::upload_rate_limit},
            {"connections", lt::settings_pack::connections_limit}, {"openFiles", lt::settings_pack::file_pool_size}})
            if (request.contains(pair.first)) settings.set_int(pair.second, request.at(pair.first).get<int>());
        for (auto const& pair : std::vector<std::pair<char const*, int>>{
            {"dht", lt::settings_pack::enable_dht}, {"upnp", lt::settings_pack::enable_upnp}, {"lsd", lt::settings_pack::enable_lsd}})
            if (request.contains(pair.first)) settings.set_bool(pair.second, request.at(pair.first).get<bool>());
        if (request.contains("upnp"))
            settings.set_bool(lt::settings_pack::enable_natpmp, request.at("upnp").get<bool>());
        bridge.session.apply_settings(settings);
        return {{"ok", true}};
    }
    throw std::invalid_argument("Unknown bridge operation: " + operation);
}
char* copy_response(json const& response) {
    auto const text = response.dump(-1, ' ', false, json::error_handler_t::replace);
    auto* buffer = new char[text.size() + 1];
    std::memcpy(buffer, text.c_str(), text.size() + 1);
    ++live_responses;
    return buffer;
}
}
void* nt_session_create() noexcept {
    try {
        auto session = std::make_unique<bridge_session>();
        ++live_sessions;
        return session.release();
    } catch (...) { return nullptr; }
}
void nt_session_destroy(void* session) noexcept {
    if (!session) return;
    try { delete static_cast<bridge_session*>(session); --live_sessions; } catch (...) {}
}
char* nt_invoke(void* session, const char* operation, const char* request_json) noexcept {
    try {
        if (!session || !operation || !request_json) throw std::invalid_argument("Null bridge argument");
        return copy_response(invoke(*static_cast<bridge_session*>(session), operation, json::parse(request_json)));
    } catch (std::exception const& error) {
        try { return copy_response({{"ok", false}, {"error", error.what()}}); } catch (...) { return nullptr; }
    } catch (...) {
        try { return copy_response({{"ok", false}, {"error", "Unknown native exception"}}); } catch (...) { return nullptr; }
    }
}
void nt_string_free(char* value) noexcept {
    if (!value) return;
    delete[] value;
    --live_responses;
}
