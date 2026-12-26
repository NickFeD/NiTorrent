#pragma once

#include <libtorrent/add_torrent_params.hpp>
#include <libtorrent/hasher.hpp>
#include <libtorrent/hex.hpp>
#include <libtorrent/read_resume_data.hpp>
#include <libtorrent/torrent_handle.hpp>
#include <libtorrent/torrent_info.hpp>
#include <libtorrent/torrent_status.hpp>
#include <libtorrent/write_resume_data.hpp>
#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <stdexcept>
#include <string>
#include <vector>
#ifdef _WIN32
#include <windows.h>
#endif

namespace fast_resume {
namespace lt = libtorrent;
namespace fs = std::filesystem;

constexpr std::uintmax_t max_payload = 64 * 1024 * 1024;

// Compatibility with shutdown snapshots from the first bridge release.
// Paths always come from the current catalog and torrent, never from the cache.
inline std::string legacy_fingerprint(lt::torrent_info const& info, std::string const& save_path,
    std::vector<char> const& payload) {
    lt::hasher256 digest;
    auto const append = [&](std::string const& s) {
        digest.update(s.c_str(), static_cast<int>(s.size() + 1));
    };
    append("NiTorrent-resume-v1");
    append(save_path);
    auto const root = fs::u8path(save_path);
    auto const stamp = [&](std::string const& name) {
        append(name);
        auto const path = root / fs::u8path(name);
        if (!fs::exists(path)) {
            append("absent");
            return;
        }
        append(std::to_string(fs::file_size(path)));
        append(std::to_string(fs::last_write_time(path).time_since_epoch().count()));
    };
    auto const& files = info.layout();
    for (auto const index : files.file_range())
        if (!files.pad_file_at(index)) stamp(files.file_path(index));
    // Pieces spanning deselected files can be stored in libtorrent's partfile.
    stamp("." + lt::aux::to_hex(info.info_hashes().get_best()) + ".parts");
    digest.update(payload.data(), static_cast<int>(payload.size()));
    return lt::aux::to_hex(digest.final());
}

// NTR2: checksum covers the save root, the stamp table and libtorrent bytes.
// Each stamp stores size, write time and Windows change time. The torrent layout
// fixes their order and count, so the cache can never supply filesystem paths.
inline std::string checksum(std::string const& root, std::vector<char> const& bytes) {
    lt::hasher256 digest;
    digest.update(root.c_str(), static_cast<int>(root.size() + 1));
    digest.update(bytes.data(), static_cast<int>(bytes.size()));
    return lt::aux::to_hex(digest.final());
}

constexpr std::size_t stamp_bytes = 3 * sizeof(std::uint64_t);
constexpr std::size_t first_file = 4 + stamp_bytes;

inline std::vector<char> stamps(lt::torrent_info const& info, std::string const& root) {
    std::vector<char> bytes{'N','T','R','2'};
    auto const append = [&](std::uint64_t v) {
        for (int i = 0; i < 8; ++i, v >>= 8) bytes.push_back(static_cast<char>(v & 255));
    };
    auto const stamp = [&](std::string const& name) {
        auto const path = fs::u8path(root) / fs::u8path(name);
        if (!fs::exists(path)) { append(UINT64_MAX); append(0); append(0); return; }
#ifdef _WIN32
        // NTFS change time also changes on writes followed by restoring LastWriteTime.
        auto const file = CreateFileW(path.c_str(), FILE_READ_ATTRIBUTES,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
        if (file == INVALID_HANDLE_VALUE) throw std::runtime_error("Cannot inspect resume file");
        FILE_BASIC_INFO basic{};
        LARGE_INTEGER size{};
        bool const ok = GetFileInformationByHandleEx(file, FileBasicInfo, &basic, sizeof(basic))
            && GetFileSizeEx(file, &size);
        CloseHandle(file);
        if (!ok) throw std::runtime_error("Cannot read resume attributes");
        append(size.QuadPart);
        append(basic.LastWriteTime.QuadPart);
        append(basic.ChangeTime.QuadPart);
#else
        append(fs::file_size(path));
        append(static_cast<std::uint64_t>(fs::last_write_time(path).time_since_epoch().count()));
        append(0);
#endif
    };
    stamp("." + lt::aux::to_hex(info.info_hashes().get_best()) + ".parts");
    auto const& files = info.layout();
    for (auto const index : files.file_range())
        if (!files.pad_file_at(index)) stamp(files.file_path(index));
    return bytes;
}

inline bool eligible(lt::torrent_handle const& handle) {
    auto const state = handle.status({});
    return state.has_metadata && !state.errc && state.state != lt::torrent_status::checking_files
        && state.state != lt::torrent_status::checking_resume_data;
}

// Capture BEFORE requesting the disk flush. A live download may complete
// more blocks while the alert is in flight. Never claim those in this snapshot.
inline std::vector<char> capture(lt::torrent_handle const& handle, std::string const& save_path) {
    auto const info = handle.torrent_file();
    if (!info) return {};
    // Never attach later file attributes to earlier piece flags. Any writes in
    // flight can only invalidate the affected suffix when this snapshot is read.
    auto payload = stamps(*info, save_path);
    auto data = handle.get_resume_data();
    if (data.have_pieces.size() != info->num_pieces()) return {};
    lt::add_torrent_params progress;
    progress.info_hashes = info->info_hashes();
    progress.have_pieces = std::move(data.have_pieces);
    progress.unfinished_pieces = std::move(data.unfinished_pieces);
    auto const buf = lt::write_resume_data_buf(progress);
    if (buf.empty() || payload.size() + buf.size() > max_payload) return {};
    payload.insert(payload.end(), buf.begin(), buf.end());
    return payload;
}

inline bool save(lt::torrent_handle const& handle, std::string const& save_path, fs::path const& path,
    std::vector<char> const& payload) {
    if (!eligible(handle) || payload.empty()) return false;
    auto const check = checksum(save_path, payload);
    std::ofstream out;
    out.exceptions(std::ios::badbit | std::ios::failbit);
    out.open(path, std::ios::binary | std::ios::trunc);
    out.write(check.data(), static_cast<std::streamsize>(check.size()));
    out.write(payload.data(), static_cast<std::streamsize>(payload.size()));
    out.close();
    return true;
}

inline bool load(lt::add_torrent_params& params, std::string const& filename) {
    if (!params.ti || filename.empty()) return false;
    try {
        auto const path = fs::u8path(filename);
        constexpr std::size_t check_size = 64;
        auto const size = fs::file_size(path);
        if (size <= check_size || size > max_payload + check_size) return false;
        std::ifstream in(path, std::ios::binary);
        std::string check(check_size, '\0');
        std::vector<char> payload(static_cast<std::size_t>(size - check_size));
        if (!in.read(check.data(), check_size) || !in.read(payload.data(), static_cast<std::streamsize>(payload.size())))
            return false;
        auto const& info = *params.ti;
        int trusted = info.num_pieces();
        std::size_t offset = 0;
        if (payload.size() >= 4 && std::equal(payload.begin(), payload.begin() + 4, "NTR2")) {
            if (checksum(params.save_path, payload) != check) return false;
            auto const current = stamps(info, params.save_path);
            offset = current.size();
            if (payload.size() <= offset || !std::equal(current.begin(), current.begin() + first_file, payload.begin()))
                return false; // A changed partfile may affect any piece.
            auto const& files = info.layout();
            std::size_t pos = first_file;
            for (auto const index : files.file_range()) {
                if (files.pad_file_at(index)) continue;
                if (!std::equal(current.begin() + pos, current.begin() + pos + stamp_bytes, payload.begin() + pos)) {
                    // libtorrent resumes checking at the end of a shortened bitfield.
                    // Round down to include a piece shared with the previous file.
                    trusted = static_cast<int>(files.file_offset(index) / info.piece_length());
                    if (trusted <= 0) return false;
                    break;
                }
                pos += stamp_bytes;
            }
        } else if (legacy_fingerprint(info, params.save_path, payload) != check) return false;

        auto data = lt::read_resume_data(lt::span<char const>(payload).subspan(offset));
        if (data.info_hashes != info.info_hashes()) return false;
        // libtorrent's resume format v2 stores whole bytes, even for a one-piece torrent.
        auto const count = info.num_pieces();
        if (data.have_pieces.size() != ((count + 7) / 8) * 8) return false;
        for (int i = count; i < data.have_pieces.size(); ++i)
            if (data.have_pieces[lt::piece_index_t(i)]) return false;
        data.have_pieces.resize(trusted);
        for (auto const& piece : data.unfinished_pieces)
            if (static_cast<int>(piece.first) < 0 || piece.first >= info.end_piece()) return false;
        if (trusted < count) {
            auto& partial = data.unfinished_pieces;
            partial.erase(partial.lower_bound(lt::piece_index_t(trusted)), partial.end());
        }
        // Keep the trusted source's metadata, piece layers, flags, trackers and storage configuration.
        params.have_pieces = std::move(data.have_pieces);
        params.unfinished_pieces = std::move(data.unfinished_pieces);
        return true;
    } catch (std::exception const&) {
        // A cache miss must not prevent normal file checking.
        return false;
    }
}
} // namespace fast_resume
