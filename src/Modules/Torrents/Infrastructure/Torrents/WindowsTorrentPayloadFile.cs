using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NiTorrent.Infrastructure.Torrents;

internal readonly record struct WindowsTorrentPayloadFileIdentity(
    ulong VolumeSerialNumber, UInt128 FileId, long Length, long CreationTime, long ChangeTime);

internal sealed partial class WindowsTorrentPayloadFile : IDisposable
{
    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint FileTraverse = 0x20;
    private const uint FileReadAttributes = 0x80;
    private const uint Synchronize = 0x00100000;
    private const uint FileOpen = 1;
    private const uint FileSynchronousIoNonAlert = 0x20;
    private const uint FileOpenReparsePoint = 0x00200000;
    private const uint FileAttributeReparsePoint = 0x400;
    private const uint VolumeNameGuid = 1;

    private readonly List<SafeFileHandle> _handles;
    private readonly string[] _paths;
    private readonly bool _forCommit;

    private WindowsTorrentPayloadFile(List<SafeFileHandle> handles, string[] paths,
        WindowsTorrentPayloadFileIdentity identity, bool forCommit)
    {
        _handles = handles;
        _paths = paths;
        Identity = identity;
        _forCommit = forCommit;
    }

    // Borrowed until this object is disposed. Use RandomAccess for reads without taking ownership.
    internal SafeFileHandle Handle => _handles[^1];
    internal WindowsTorrentPayloadFileIdentity Identity { get; }

    internal static WindowsTorrentPayloadFile Open(string fullPath, bool forCommit)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        ArgumentNullException.ThrowIfNull(fullPath);
        if (fullPath.Length < 4 || !char.IsAsciiLetter(fullPath[0]) || fullPath[1..3] != @":\")
            throw new ArgumentException("Expected an absolute local drive path.", nameof(fullPath));

        var components = fullPath[3..].Split('\\');
        var invalidChars = Path.GetInvalidFileNameChars();
        if (components.Any(name => name.Length == 0 || name[^1] is '.' or ' ' || name.IndexOfAny(invalidChars) >= 0))
            throw new ArgumentException("Expected a normalized file path without streams or aliases.", nameof(fullPath));

        const uint directoryAccess = FileTraverse | FileReadAttributes | Synchronize;
        var handles = new List<SafeFileHandle>(components.Length + 1);
        var paths = new string[components.Length + 1];
        try
        {
            var root = OpenComponent(null, @"\??\" + fullPath[..3], directoryAccess, FileShare.Read);
            handles.Add(root);
            CheckObject(root, directory: true, out _);
            var volumePath = GetFinalPath(root);
            if (!volumePath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) ||
                volumePath.Length != 49 || !volumePath.EndsWith(@"}\", StringComparison.Ordinal) ||
                !Guid.TryParseExact(volumePath.AsSpan(11, 36), "D", out _))
                throw new IOException("The path is not rooted at a local volume.");
            RequireNtfs(root);

            var expectedPath = volumePath;
            paths[0] = volumePath;
            for (var i = 0; i < components.Length; i++)
            {
                var directory = i < components.Length - 1;
                var access = directory ? directoryAccess : GenericRead | Synchronize | (forCommit ? DeleteAccess : 0);
                var share = !directory && forCommit ? FileShare.None : FileShare.Read;
                // Resolve only the next name against the pinned directory. An attribute-only handle
                // can change reparse metadata despite share modes, so don't traverse an absolute path again.
                var handle = OpenComponent(handles[^1], components[i], access, share);
                handles.Add(handle);
                CheckObject(handle, directory, out _);
                expectedPath = Path.Join(expectedPath, components[i]);
                paths[i + 1] = expectedPath;
                if (!string.Equals(GetFinalPath(handle), expectedPath, StringComparison.Ordinal))
                    throw new IOException("The handle path differs from the requested path.");
            }

            var identity = ReadIdentity(handles[^1]);
            return new WindowsTorrentPayloadFile(handles, paths, identity, forCommit);
        }
        catch
        {
            CloseHandles(handles);
            throw;
        }
    }

    public void Dispose() => CloseHandles(_handles);

    internal void Recheck()
    {
        for (var i = 0; i < _handles.Count; i++)
        {
            CheckObject(_handles[i], i != _handles.Count - 1, out _);
            if (!string.Equals(GetFinalPath(_handles[i]), _paths[i], StringComparison.Ordinal))
                throw new IOException("Путь файла изменился после проверки.");
        }
        if (ReadIdentity(Handle) != Identity) throw new IOException("Файл изменился после проверки.");
    }

    internal void Remove()
    {
        if (!_forCommit) throw new InvalidOperationException("The file was opened for inspection.");
        Recheck();
        // DELETE | POSIX_SEMANTICS | FORCE_IMAGE_SECTION_CHECK. This unlinks the verified
        // handle when closed and neither overrides read-only access nor resolves the path again.
        uint flags = 0x1 | 0x2 | 0x4;
        if (SetFileDisposition(Handle, FileInfoClass.DispositionEx, in flags, sizeof(uint)) == 0)
            throw LastError("Не удалось удалить файл");
        Handle.Dispose();
    }

    private static void CloseHandles(List<SafeFileHandle> handles)
    {
        for (var i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
    }

    private static WindowsTorrentPayloadFileIdentity ReadIdentity(SafeFileHandle file)
    {
        var standard = CheckObject(file, directory: false, out var basic);
        if (GetFileId(file, FileInfoClass.Id, out var id, (uint)Marshal.SizeOf<FileIdInfo>()) == 0)
            throw LastError("Cannot read file identity");
        return new(id.VolumeSerialNumber, ((UInt128)id.IdHigh << 64) | id.IdLow, standard.EndOfFile,
            basic.CreationTime, basic.ChangeTime);
    }

    private static FileStandardInfo CheckObject(SafeFileHandle handle, bool directory, out FileBasicInfo basic)
    {
        if (GetFileBasicInfo(handle, FileInfoClass.Basic, out basic, (uint)Marshal.SizeOf<FileBasicInfo>()) == 0 ||
            GetFileStandardInfo(handle, FileInfoClass.Standard, out var standard, (uint)Marshal.SizeOf<FileStandardInfo>()) == 0)
            throw LastError("Cannot read file attributes");
        if ((basic.FileAttributes & FileAttributeReparsePoint) != 0 || (standard.Directory != 0) != directory ||
            standard.DeletePending != 0 || (!directory && standard.NumberOfLinks != 1))
            throw new IOException("The path contains a reparse point, unexpected object type or shared file link.");
        return standard;
    }

    private static unsafe SafeFileHandle OpenComponent(SafeFileHandle? parent, string name, uint access, FileShare share)
    {
        var bytes = checked((ushort)(name.Length * sizeof(char)));
        fixed (char* buffer = name)
        {
            var objectName = new UnicodeString { Length = bytes, MaximumLength = bytes, Buffer = buffer };
            var attributes = new ObjectAttributes
            {
                Length = (uint)sizeof(ObjectAttributes),
                RootDirectory = parent?.DangerousGetHandle() ?? 0,
                ObjectName = &objectName
            };
            var status = NtCreateFile(out var handle, access, &attributes, out _, 0, 0, (uint)share,
                FileOpen, FileSynchronousIoNonAlert | FileOpenReparsePoint, 0, 0);
            GC.KeepAlive(parent);
            if (status >= 0 && !handle.IsInvalid) return handle;
            handle.Dispose();
            throw new Win32Exception((int)RtlNtStatusToDosError(status), $"Cannot open path component '{name}'.");
        }
    }

    private static unsafe string GetFinalPath(SafeFileHandle handle)
    {
        Span<char> buffer = stackalloc char[512];
        while (true)
        {
            fixed (char* path = buffer)
            {
                var length = GetFinalPathNameByHandle(handle, path, (uint)buffer.Length, VolumeNameGuid);
                if (length == 0) throw LastError("Cannot resolve the volume path");
                if (length < buffer.Length) return buffer[..(int)length].ToString();
                buffer = new char[checked((int)length + 1)];
            }
        }
    }

    private static unsafe void RequireNtfs(SafeFileHandle handle)
    {
        Span<char> buffer = stackalloc char[32];
        fixed (char* name = buffer)
        {
            if (GetVolumeInformationByHandle(handle, 0, 0, 0, 0, 0, name, (uint)buffer.Length) == 0)
                throw LastError("Cannot read filesystem type");
            if (!buffer[..buffer.IndexOf('\0')].SequenceEqual("NTFS"))
                throw new IOException("Only local NTFS is supported.");
        }
    }

    private static Win32Exception LastError(string operation) => new(Marshal.GetLastPInvokeError(), operation);

    private enum FileInfoClass { Basic = 0, Standard = 1, Id = 18, DispositionEx = 21 }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct UnicodeString { public ushort Length, MaximumLength; public char* Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ObjectAttributes
    {
        public uint Length;
        public nint RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { public nint Status; public nuint Information; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending, Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo { public ulong VolumeSerialNumber, IdLow, IdHigh; }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtCreateFile(out SafeFileHandle fileHandle, uint desiredAccess,
        ObjectAttributes* objectAttributes, out IoStatusBlock ioStatus, nint allocationSize, uint fileAttributes,
        uint shareAccess, uint createDisposition, uint createOptions, nint eaBuffer, uint eaLength);

    [LibraryImport("ntdll.dll")]
    private static partial uint RtlNtStatusToDosError(int status);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static partial int GetFileBasicInfo(SafeFileHandle handle, FileInfoClass infoClass, out FileBasicInfo info, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static partial int GetFileStandardInfo(SafeFileHandle handle, FileInfoClass infoClass, out FileStandardInfo info, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static partial int GetFileId(SafeFileHandle handle, FileInfoClass infoClass, out FileIdInfo info, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static partial int SetFileDisposition(SafeFileHandle handle, FileInfoClass infoClass, in uint flags, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle handle, char* path, uint length, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    private static unsafe partial int GetVolumeInformationByHandle(SafeFileHandle handle, nint volumeName, uint volumeNameSize,
        nint volumeSerialNumber, nint maximumComponentLength, nint filesystemFlags, char* filesystemName, uint filesystemNameSize);
}
