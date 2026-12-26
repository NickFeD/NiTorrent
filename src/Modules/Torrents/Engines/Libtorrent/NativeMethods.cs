using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal static partial class NativeMethods
{
    private const string Library = "nitorrent_libtorrent";

    [LibraryImport(Library, EntryPoint = "nt_session_create")]
    internal static partial LibtorrentSessionHandle Create();

    [LibraryImport(Library, EntryPoint = "nt_session_destroy")]
    internal static partial void Destroy(nint session);

    // Invoke returns an owned UTF-8 string. Only nt_string_free may release it.
    [LibraryImport(Library, EntryPoint = "nt_invoke", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint Invoke(LibtorrentSessionHandle session, string operation, string request);

    [LibraryImport(Library, EntryPoint = "nt_string_free")]
    internal static partial void FreeString(nint value);
}

internal sealed class LibtorrentSessionHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public LibtorrentSessionHandle() : base(true) { }

    protected override bool ReleaseHandle()
    {
        NativeMethods.Destroy(handle);
        return true;
    }
}
