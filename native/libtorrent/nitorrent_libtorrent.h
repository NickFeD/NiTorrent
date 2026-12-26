#pragma once

#ifdef _WIN32
#ifdef NITORRENT_BRIDGE_BUILD
#define NT_EXPORT __declspec(dllexport)
#else
#define NT_EXPORT __declspec(dllimport)
#endif
#else
#define NT_EXPORT __attribute__((visibility("default")))
#endif

// All strings are UTF-8. nt_invoke returns an owned NUL-terminated JSON string;
// release it exactly once with nt_string_free. Requests are copied during calls.
// A session owns its torrents and worker threads. Destroy joins those threads.
// Calls on one session must be serialized by the caller, including destruction.
extern "C" {
NT_EXPORT void* nt_session_create() noexcept;
NT_EXPORT void nt_session_destroy(void* session) noexcept;
NT_EXPORT char* nt_invoke(void* session, const char* operation, const char* request_json) noexcept;
NT_EXPORT void nt_string_free(char* value) noexcept;
}
