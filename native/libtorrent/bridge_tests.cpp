#include "nitorrent_libtorrent.h"
#include "observations.hpp"
#include <libtorrent/session.hpp>
#include <libtorrent/settings_pack.hpp>
#include <libtorrent/create_torrent.hpp>
#include <libtorrent/add_torrent_params.hpp>
#include <libtorrent/torrent_status.hpp>
#include <libtorrent/torrent_info.hpp>
#include <libtorrent/bencode.hpp>
#include <libtorrent/hex.hpp>
#include <libtorrent/load_torrent.hpp>
#include <nlohmann/json.hpp>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <iterator>
#include <memory>
#include <stdexcept>
#include <thread>
#include <vector>

namespace lt = libtorrent;
namespace fs = std::filesystem;
using json = nlohmann::json;
using namespace std::chrono_literals;

static void require(bool condition, char const* message) {
    if (!condition) throw std::runtime_error(message);
}

class bridge {
    std::unique_ptr<void, decltype(&nt_session_destroy)> session{nt_session_create(), &nt_session_destroy};
public:
    bridge() {
        require(bool(session), "Session creation failed");
        call("settings", {{"listenInterfaces", "127.0.0.1:0"}, {"dht", false}, {"upnp", false}, {"lsd", false}});
    }
    json call(char const* operation, json const& request = json::object()) {
        auto const text = request.dump();
        std::unique_ptr<char, decltype(&nt_string_free)> response(nt_invoke(session.get(), operation, text.c_str()), &nt_string_free);
        require(bool(response), "No bridge response");
        auto result = json::parse(response.get());
        if (!result.at("ok").get<bool>()) throw std::runtime_error(result.at("error").get<std::string>());
        return result;
    }
};

template<class Predicate> static void until(Predicate predicate) {
    auto const deadline = std::chrono::steady_clock::now() + 30s;
    while (!predicate()) {
        require(std::chrono::steady_clock::now() < deadline, "Loopback operation timed out");
        std::this_thread::sleep_for(50ms);
    }
}

struct test_directory {
    fs::path root = fs::temp_directory_path() / fs::u8path("NiTorrent-мост-" + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
    test_directory() { fs::create_directories(root); }
    ~test_directory() { std::error_code ignored; fs::remove_all(root, ignored); }
};

static void write(fs::path const& path, std::string const& data) {
    fs::create_directories(path.parent_path());
    std::ofstream stream(path, std::ios::binary);
    stream.exceptions(std::ios::badbit | std::ios::failbit);
    stream.write(data.data(), static_cast<std::streamsize>(data.size()));
}

static void check_observation_mapping() {
    lt::peer_info peer{};
    peer.connection_type = lt::peer_info::standard_bittorrent;
    peer.set_endpoints({}, {lt::make_address("2001:db8::1"), 6881});
    peer.flags = lt::peer_info::remote_interested | lt::peer_info::choked;
    peer.payload_down_speed = 103;
    peer.payload_up_speed = 47;
    auto row = observations::peers({peer}).at(0);
    require(row.at("endpoint") == "[2001:db8::1]:6881" && row.at("client").is_null()
        && row.at("progressPercent").is_null(), "IPv6 or unknown peer information lost");
    require(row.at("isInterested") == true && row.at("isChoking") == false && row.at("isSeeder") == false
        && row.at("downloadSpeed") == 103 && row.at("uploadSpeed") == 47, "Peer flags or rates reversed");
    require(row.at("protocol") == "TCP" && row.at("isIncoming") == true, "Incoming TCP peer misidentified");
    peer.flags = lt::peer_info::remote_choked | lt::peer_info::interesting
        | lt::peer_info::utp_socket | lt::peer_info::outgoing_connection;
    peer.pieces.resize(4, false);
    peer.progress_ppm = 250000;
    row = observations::peers({peer}).at(0);
    require(row.at("isChoking") == true && row.at("isInterested") == false
        && row.at("progressPercent") == 25.0, "Remote peer flags or progress incorrect");
    require(row.at("protocol") == "\u00b5TP" && row.at("isIncoming") == false, "Outgoing uTP peer misidentified");
    for (auto const flag : {lt::peer_info::connecting, lt::peer_info::handshake, lt::peer_info::i2p_socket}) {
        peer.flags = flag;
        require(observations::peers({peer}).empty(), "Unexpected non-IP or pending connection");
    }
    peer.flags = {};
    peer.connection_type = lt::peer_info::web_seed;
    require(observations::peers({peer}).empty(), "Web seed exposed as a connected BitTorrent peer");

    lt::torrent_status state{};
    state.flags = {};
    state.announcing_to_trackers = true;
    state.info_hashes.v1[0] = 1;
    lt::announce_entry entry("http://127.0.0.1:1/announce");
    entry.endpoints.resize(2);
    auto& v1 = entry.endpoints[0].info_hashes[lt::protocol_version::V1];
    auto& v2 = entry.endpoints[1].info_hashes[lt::protocol_version::V2];
    auto const now = lt::time_point32(lt::seconds32(100));
    auto read = [&] { return observations::tracker(entry, state, now); };
    v2.updating = true;
    require(read().at("status") == "unknown", "Unused v2 route counted on v1 torrent");
    v1.updating = true;
    require(read().at("status") == "connecting" && read().at("nextAnnounceInSeconds").is_null(), "Announce in flight");
    v1.updating = false;
    v1.fails = 1;
    v1.message = "explicit failure";
    v1.next_announce = now + lt::seconds32(15);
    v1.min_announce = now + lt::seconds32(24);
    require(read().at("status") == "offline" && read().at("failure") == "explicit failure"
        && read().at("nextAnnounceInSeconds") == 24, "Failed tracker retry is incorrect");
    v1.last_error = lt::errors::make_error_code(lt::errors::invalid_tracker_response);
    require(read().at("status") == "invalidResponse", "Malformed tracker response not distinguished");
    state.info_hashes.v2[0] = 2;
    v2.updating = false;
    v2.start_sent = true;
    v2.message = "warning";
    v2.next_announce = now - lt::seconds32(1);
    row = read();
    require(row.at("status") == "working" && row.at("warning") == "warning" && row.at("failure").is_null()
        && row.at("nextAnnounceInSeconds") == 0, "A failed route masked a healthy one");
    state.flags |= lt::torrent_flags::paused;
    require(read().at("nextAnnounceInSeconds").is_null(), "Paused torrent has an announce timer");
    entry.endpoints[1].enabled = false;
    require(read().at("status") == "invalidResponse", "Disabled tracker route still counted");
}

static void reject_observations(bridge& session, char const* id) {
    for (auto const operation : {"peers", "trackers"}) {
        bool rejected = false;
        try { session.call(operation, {{"id", id}}); }
        catch (std::runtime_error const&) { rejected = true; }
        require(rejected, "Metadata-only or absent torrent was observable");
    }
}

static void save_resume(bridge& session, char const* id, fs::path const& file) {
    auto const pending = session.call("resume_begin").at("ids");
    require(pending == json::array({id}), "Expected only the prepared download to be flushed");
    until([&] {
        // An unrelated command may be the one that receives the cache-flushed alert.
        session.call("diagnostics");
        auto const result = session.call("resume_poll", {{"id", id}, {"path", file.u8string()}});
        if (!result.at("ready").get<bool>()) return false;
        require(result.at("saved") == true && fs::file_size(file) > 64, "No resume snapshot written");
        return true;
    });
}

static void checkpoint(bridge& session, char const* id, fs::path const& file) {
    require(session.call("resume_capture", {{"id", id}}).at("started") == true, "Live checkpoint failed to start");
    until([&] {
        auto const result = session.call("resume_poll", {{"id", id}, {"path", file.u8string()}});
        if (!result.at("ready").get<bool>()) return false;
        require(result.at("saved") == true && fs::file_size(file) > 64, "Live checkpoint was not written");
        session.call("resume_committed", {{"id", id}, {"bytes", result.at("bytes")}, {"pieces", result.at("pieces")}});
        return true;
    });
    require(session.call("status", {{"id", id}}).at("status").at("state") != "paused", "Autosave paused a running torrent");
}

static void check_resume(fs::path const& source, fs::path const& save, fs::path const& file, bool expected) {
    bridge restored;
    auto const result = restored.call("add", {{"id", "resumed"}, {"source", source.u8string()},
        {"savePath", save.u8string()}, {"resumePath", file.u8string()}});
    require(result.at("resumeLoaded") == expected, expected ? "Valid resume data was rejected" : "Stale resume data was used");
    require(restored.call("status", {{"id", "resumed"}})["status"]["state"] == "paused", "Resume started a paused torrent");
    if (!expected) return;
    // With both files initially wanted, only one half of the torrent is available.
    until([&] {
        auto const state = restored.call("status", {{"id", "resumed"}}).at("status");
        return state.at("state") == "paused" && state.at("progress").get<double>() == 50.0;
    });
    bool rejected = false;
    try { restored.call("start", {{"id", "resumed"}}); } catch (std::runtime_error const&) { rejected = true; }
    require(rejected, "Fast resume bypassed the application's file selection");
    auto const files = json::array({{{"path", "bundle/selected.bin"}, {"priority", 4}},
        {{"path", "bundle/excluded.bin"}, {"priority", 0}}});
    restored.call("selection", {{"id", "resumed"}, {"files", files}});
    until([&] { return restored.call("selection_ready", {{"id", "resumed"}}).at("ready").get<bool>(); });
    // A paused torrent cannot perform a full file check. Require progress before starting.
    until([&] {
        auto const state = restored.call("status", {{"id", "resumed"}}).at("status");
        return state.at("state") == "paused" && state.at("progress").get<double>() >= 100.0;
    });
}

int main() {
    try {
        check_observation_mapping();
        std::cout << "PASS peer flags, IPv6, tracker routes and timing\n";
        test_directory directory;
        auto const seed_path = directory.root / "seed";
        auto const download_path = directory.root / "download";
        auto const preview_path = directory.root / "preview";
        std::string payload(65536, '\0');
        for (std::size_t i = 0; i < payload.size(); ++i) payload[i] = static_cast<char>((i * 37 + i / 251) % 256);
        write(seed_path / "bundle/selected.bin", payload);
        write(seed_path / "bundle/excluded.bin", std::string(65536, 'x'));
        std::vector<lt::create_file_entry> files{{"bundle/selected.bin", 65536}, {"bundle/excluded.bin", 65536}};
        lt::create_torrent creator(std::move(files), 16384, lt::create_torrent::v1_only);
        lt::set_piece_hashes(creator, seed_path.u8string());
        std::vector<char> torrent;
        lt::bencode(std::back_inserter(torrent), creator.generate());
        auto const source = directory.root / fs::u8path("источник.torrent");
        write(source, std::string(torrent.begin(), torrent.end()));

        lt::settings_pack settings;
        settings.set_str(lt::settings_pack::listen_interfaces, "127.0.0.1:0");
        settings.set_bool(lt::settings_pack::enable_dht, false);
        settings.set_bool(lt::settings_pack::enable_upnp, false);
        settings.set_bool(lt::settings_pack::enable_natpmp, false);
        settings.set_bool(lt::settings_pack::enable_lsd, false);
        lt::session seeder(settings);
        auto params = lt::load_torrent_file(source.u8string());
        params.save_path = seed_path.u8string();
        params.flags &= ~(lt::torrent_flags::paused | lt::torrent_flags::auto_managed);
        auto seed = seeder.add_torrent(params);
        until([&] { return seed.status().is_seeding && seeder.listen_port() != 0; });

        for (auto const flags : {lt::create_torrent::v1_only, lt::create_torrent::v2_only, lt::create_flags_t{}}) {
            std::vector<lt::create_file_entry> entries{{"bundle/selected.bin", 65536}, {"bundle/excluded.bin", 65536}};
            lt::create_torrent variant(std::move(entries), 16384, flags);
            lt::set_piece_hashes(variant, seed_path.u8string());
            auto const encoded = variant.generate_buf();
            auto const original_path = directory.root / "variant.torrent";
            auto const portable_path = directory.root / "portable.torrent";
            write(original_path, std::string(encoded.begin(), encoded.end()));
            bridge preview;
            preview.call("metadata_begin", {{"id", "local"}, {"source", original_path.u8string()},
                {"savePath", preview_path.u8string()}, {"metadataPath", portable_path.u8string()}});
            reject_observations(preview, "local");
            require(preview.call("resume_begin").at("ids").empty(), "Metadata preview entered resume cache");
            auto const result = preview.call("metadata_poll", {{"id", "local"}});
            require(result.at("ready").get<bool>(), "Local metadata is not ready");
            auto const original = lt::load_torrent_file(original_path.u8string());
            auto const portable = lt::load_torrent_file(portable_path.u8string());
            require(original.ti->info_hashes() == portable.ti->info_hashes(), "Portable metadata changed info hashes");
            require(original.merkle_trees == portable.merkle_trees, "Portable metadata lost v2 piece layers");
            preview.call("metadata_end", {{"id", "local"}});

            auto const partial = directory.root / "partial";
            auto const snapshot = directory.root / "partial.fastresume";
            write(partial / "bundle/selected.bin", payload);
            {
                bridge checking;
                checking.call("add", {{"id", "partial"}, {"source", original_path.u8string()}, {"savePath", partial.u8string()}});
                auto const both = json::array({{{"path", "bundle/selected.bin"}, {"priority", 4}},
                    {{"path", "bundle/excluded.bin"}, {"priority", 4}}});
                checking.call("selection", {{"id", "partial"}, {"files", both}});
                until([&] { return checking.call("selection_ready", {{"id", "partial"}}).at("ready").get<bool>(); });
                checking.call("start", {{"id", "partial"}});
                until([&] {
                    auto const state = checking.call("status", {{"id", "partial"}}).at("status");
                    return state.at("state") == "downloading" && state.at("progress").get<double>() == 50.0;
                });
                until([&] { return checking.call("resume_candidates", {{"periodic", false}}).at("ids") == json::array({"partial"}); });
                checkpoint(checking, "partial", snapshot);
                require(checking.call("resume_candidates", {{"periodic", true}}).at("ids").empty(), "Idle torrent scheduled again");
            }
            check_resume(portable_path, partial, snapshot, true);
            variant.set_priv(true);
            auto const other = variant.generate_buf();
            write(original_path, std::string(other.begin(), other.end()));
            check_resume(original_path, partial, snapshot, false);
        }
        std::cout << "PASS v1, v2 and hybrid metadata, partial resume, selection and foreign hash rejection\n";

        {
            auto const tracked = directory.root / "tracked.torrent";
            creator.add_tracker("http://127.0.0.1:1/announce", 0);
            creator.add_tracker("udp://127.0.0.1:2/announce", 1);
            auto const encoded = creator.generate_buf();
            write(tracked, std::string(encoded.begin(), encoded.end()));
            bridge paused;
            paused.call("add", {{"id", "tracked"}, {"source", tracked.u8string()}, {"savePath", download_path.u8string()}});
            for (int i = 0; i < 2; ++i) {
                auto const result = paused.call("trackers", {{"id", "tracked"}});
                auto const& entries = result.at("items");
                require(result.at("id") == "tracked" && entries.size() == 2, "Tracker list identity or size");
                require(entries[0].at("tier") == 1 && entries[0].at("uri") == "http://127.0.0.1:1/announce"
                    && entries[1].at("tier") == 2 && entries[1].at("uri") == "udp://127.0.0.1:2/announce", "Tracker tier or URL");
                for (auto const& tracker : entries)
                    require(tracker.at("status") == "unknown" && tracker.at("nextAnnounceInSeconds").is_null(),
                        "Paused torrent unexpectedly contacted a tracker");
                require(paused.call("peers", {{"id", "tracked"}}).at("items").empty(), "Unexpected peer on paused torrent");
            }
            require(paused.call("status", {{"id", "tracked"}})["status"]["state"] == "paused", "Observation resumed torrent");
            reject_observations(paused, "missing");
        }
        std::cout << "PASS read-only tracker tiers and empty peers on paused torrent\n";

        // Interrupt a real transfer after a checkpoint and additional writes.
        // The first file is stable. Only the second file needs verification.
        auto const interrupted = directory.root / "interrupted";
        auto const live = directory.root / "live.fastresume";
        auto const all = json::array({{{"path", "bundle/selected.bin"}, {"priority", 4}},
            {{"path", "bundle/excluded.bin"}, {"priority", 4}}});
        write(interrupted / "bundle/selected.bin", payload);
        {
            bridge running;
            running.call("add", {{"id", "live"}, {"source", source.u8string()}, {"savePath", interrupted.u8string()}});
            running.call("selection", {{"id", "live"}, {"files", all}});
            until([&] { return running.call("selection_ready", {{"id", "live"}}).at("ready").get<bool>(); });
            running.call("start", {{"id", "live"}});
            until([&] {
                auto const s = running.call("status", {{"id", "live"}}).at("status");
                return s.at("state") == "downloading" && s.at("progress") == 50.0;
            });
            checkpoint(running, "live", live);
            seed.set_upload_limit(8192);
            until([&] {
                auto const state = running.call("status", {{"id", "live"}}).at("status");
                if (state.at("progress").get<double>() > 50.0)
                    return !running.call("resume_candidates", {{"periodic", true}}).at("ids").empty();
                running.call("connect_peer", {{"id", "live"}, {"address", "127.0.0.1"}, {"port", seeder.listen_port()}});
                return false;
            });
            // End the session without resume_begin. Finish one more flush for a deterministic disk fixture.
            checkpoint(running, "live", directory.root / "unused.fastresume");
        }
        seed.set_upload_limit(0);
        auto const changed = interrupted / "bundle/excluded.bin";
        require(fs::exists(changed), "Expected post-checkpoint writes");
        // Provide a known mixture of valid and corrupt data after interruption.
        write(changed, std::string(32768, 'x') + std::string(32768, 'z'));
        {
            bridge recovery;
            auto const result = recovery.call("add", {{"id", "restart"}, {"source", source.u8string()},
                {"savePath", interrupted.u8string()}, {"resumePath", live.u8string()}});
            require(result.at("resumeLoaded") == true, "Unchanged prefix was discarded");
            until([&] {
                auto const state = recovery.call("status", {{"id", "restart"}}).at("status");
                return state.at("state") == "paused" && state.at("progress") == 50.0;
            });
            recovery.call("selection", {{"id", "restart"}, {"files", all}});
            until([&] { return recovery.call("selection_ready", {{"id", "restart"}}).at("ready").get<bool>(); });
            recovery.call("start", {{"id", "restart"}});
            until([&] {
                auto const state = recovery.call("status", {{"id", "restart"}}).at("status");
                return state.at("state") == "downloading" && state.at("progress") == 75.0;
            });
        }
        std::cout << "PASS live checkpoint followed by writes and restart with a partially corrupt suffix\n";

        // Mutate a previously verified file after capture but before polling.
        // The new attributes must never become associated with the old bitfield.
        auto const race = directory.root / "capture-race.fastresume";
        {
            bridge running;
            running.call("add", {{"id", "race"}, {"source", source.u8string()}, {"savePath", interrupted.u8string()}});
            running.call("selection", {{"id", "race"}, {"files", all}});
            until([&] { return running.call("selection_ready", {{"id", "race"}}).at("ready").get<bool>(); });
            running.call("start", {{"id", "race"}});
            until([&] { return running.call("status", {{"id", "race"}})["status"]["progress"] == 75.0; });
            require(running.call("resume_capture", {{"id", "race"}})["started"] == true, "Race capture failed");
            auto const first = interrupted / "bundle/selected.bin";
            auto const old_time = fs::last_write_time(first);
            write(first, std::string(65536, 'q'));
#ifdef _WIN32
            fs::last_write_time(first, old_time);
#endif
            until([&] {
                auto const result = running.call("resume_poll", {{"id", "race"}, {"path", race.u8string()}});
                if (!result.at("ready").get<bool>()) return false;
                require(result.at("saved") == true, "Race snapshot failed");
                return true;
            });
        }
        check_resume(source, interrupted, race, false);
        std::cout << "PASS post-capture mutation rejected even with restored last-write time\n";

        auto const resume_path = directory.root / fs::u8path("прогресс.fastresume");
        auto const selection = json::array({{{"path", "bundle/selected.bin"}, {"priority", 4}},
            {{"path", "bundle/excluded.bin"}, {"priority", 0}}});
        {
            bridge downloader;
            downloader.call("add", {{"id", "download"}, {"source", source.u8string()}, {"savePath", download_path.u8string()}});
            require(downloader.call("status", {{"id", "download"}})["status"]["state"] == "paused", "Add must be paused");
            bool rejected = false;
            try { downloader.call("start", {{"id", "download"}}); } catch (std::exception const&) { rejected = true; }
            require(rejected, "Starting without selection must fail");
            downloader.call("selection", {{"id", "download"}, {"files", selection}});
            until([&] { return downloader.call("selection_ready", {{"id", "download"}}).at("ready").get<bool>(); });
            // Keep this small transfer open long enough to see the peer even on a fast loopback.
            seed.set_upload_limit(2048);
            downloader.call("start", {{"id", "download"}});
            bool observed_seed = false;
            until([&] {
                auto const state = downloader.call("status", {{"id", "download"}})["status"];
                if (state["state"] == "checking" || state["state"] == "preparing") return false;
                auto const result = downloader.call("peers", {{"id", "download"}});
                require(result.at("id") == "download", "Wrong peer response id");
                for (auto const& peer : result.at("items")) {
                    if (peer.at("isSeeder") != true) continue;
                    require(peer.at("endpoint") == "127.0.0.1:" + std::to_string(seeder.listen_port())
                        && peer.at("progressPercent") == 100.0, "Wrong loopback peer");
                    if (!observed_seed) seed.set_upload_limit(0);
                    observed_seed = true;
                }
                if (state["state"] == "seeding" && state["progress"].get<double>() >= 100.0) return true;
                downloader.call("connect_peer", {{"id", "download"}, {"address", "127.0.0.1"}, {"port", seeder.listen_port()}});
                return false;
            });
            require(observed_seed, "Connected loopback seed was never observed");
            downloader.call("pause", {{"id", "download"}});
            until([&] {
                std::ifstream received(download_path / "bundle/selected.bin", std::ios::binary);
                std::string const data((std::istreambuf_iterator<char>(received)), {});
                return data == payload;
            });
            require(!fs::exists(download_path / "bundle/excluded.bin"), "Excluded file was created");
            auto const workspace = downloader.call("workspace", {{"id", "download"}});
            require(workspace.at("hasMetadata") == true && workspace.at("pieceSize") == 16384,
                "Workspace did not return verified piece data");
            auto const pieces = workspace.at("pieces").get<std::string>();
            require(pieces.size() == 8 && std::count(pieces.begin(), pieces.end(), '1') == 4,
                "Workspace piece map disagrees with the selected transfer");
            require(workspace.at("downloadingPieces") == "00000000", "Paused completed transfer shows in-progress pieces");
            require(workspace.at("files").size() == 2, "Workspace omitted an excluded file");
            for (auto const& file : workspace.at("files")) {
                auto const selected = file.at("path") == "selected.bin";
                require(file.at("completed") == (selected ? 65536 : 0),
                    "Workspace file progress disagrees with the selected transfer");
            }
            save_resume(downloader, "download", resume_path);
            downloader.call("detach_payload", {{"id", "download"}});
            reject_observations(downloader, "download");
            require(downloader.call("diagnostics")["registrations"] == 0, "Removal retained registration");
            std::ifstream received(download_path / "bundle/selected.bin", std::ios::binary);
            require(std::string((std::istreambuf_iterator<char>(received)), {}) == payload,
                "Detaching changed the selected payload");
        }
        std::cout << "PASS selected transfer, byte equality, pause, remove without deletion\n";

        check_resume(source, download_path, resume_path, true);
        check_resume(source, directory.root / "different", resume_path, false);
        auto const invalid = directory.root / "broken.fastresume";
        check_resume(source, download_path, invalid, false);
        std::ifstream input(resume_path, std::ios::binary);
        std::string corrupt((std::istreambuf_iterator<char>(input)), {});
        corrupt.back() ^= 1;
        write(invalid, corrupt);
        check_resume(source, download_path, invalid, false);
        auto const selected = download_path / "bundle/selected.bin";
        auto const modified = fs::last_write_time(selected);
        fs::last_write_time(selected, modified - 10s);
        check_resume(source, download_path, resume_path, false);
        fs::last_write_time(selected, modified);
        require(!fs::exists(download_path / "bundle/excluded.bin"), "Resume created an excluded file");
        std::cout << "PASS Fast Resume while paused, stale path, missing cache, corruption and file change\n";

        {
            bridge restored;
            restored.call("add", {{"id", "restored"}, {"source", source.u8string()}, {"savePath", download_path.u8string()}});
            auto const legacy_selection = json::array({{{"path", "selected.bin"}, {"priority", 4}},
                {{"path", "excluded.bin"}, {"priority", 0}}});
            restored.call("selection", {{"id", "restored"}, {"files", legacy_selection}});
            until([&] { return restored.call("selection_ready", {{"id", "restored"}}).at("ready").get<bool>(); });
            restored.call("start", {{"id", "restored"}});
            until([&] {
                auto const state = restored.call("status", {{"id", "restored"}})["status"];
                return state["state"] == "seeding" && state["progress"].get<double>() >= 100.0;
            });
            restored.call("remove", {{"id", "restored"}, {"deleteFiles", true}});
            until([&] { return !fs::exists(download_path / "bundle/selected.bin"); });
        }
        std::cout << "PASS restore and recheck without peer, remove with deletion\n";

        {
            bridge preview;
            auto const hash = lt::aux::to_hex(params.ti->info_hashes().v1);
            auto const magnet = "magnet:?xt=urn:btih:" + hash + "&x.pe=127.0.0.1:" + std::to_string(seeder.listen_port());
            auto const metadata_path = preview_path / "resolved.torrent";
            preview.call("metadata_begin", {{"id", "preview"}, {"source", magnet}, {"savePath", preview_path.u8string()}, {"metadataPath", metadata_path.u8string()}});
            until([&] { return preview.call("metadata_poll", {{"id", "preview"}}).at("ready").get<bool>(); });
            require(fs::exists(metadata_path), "Magnet metadata was not persisted");
            require(!fs::exists(preview_path / "bundle/selected.bin"), "Preview downloaded payload");
            preview.call("metadata_end", {{"id", "preview"}});
            require(preview.call("diagnostics")["registrations"] == 0, "Metadata cleanup retained registration");
        }
        std::cout << "PASS magnet metadata without payload and cleanup\n";
        return 0;
    } catch (std::exception const& error) {
        std::cerr << "FAIL: " << error.what() << '\n';
        return 1;
    }
}
