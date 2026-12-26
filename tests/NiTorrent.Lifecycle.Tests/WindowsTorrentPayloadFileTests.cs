using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NiTorrent.Infrastructure.Torrents;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class WindowsTorrentPayloadFileTests
{
    [Fact]
    public void OpensSameFileForPreviewAndCommitAndLeavesItsNeighborAlone()
    {
        using var storage = new PayloadTestDirectory();
        Directory.CreateDirectory(storage.Root);
        var path = Path.Combine(storage.Root, "данные.bin");
        var neighbor = Path.Combine(storage.Root, "neighbor.bin");
        File.WriteAllBytes(path, [1, 2]);
        File.WriteAllBytes(neighbor, [3]);

        WindowsTorrentPayloadFileIdentity preview;
        using (var file = WindowsTorrentPayloadFile.Open(path, forCommit: false)) preview = file.Identity;
        using (var file = WindowsTorrentPayloadFile.Open(path, forCommit: true))
        {
            Assert.Equal(preview, file.Identity);
            Assert.Equal(2, file.Identity.Length);
            Span<byte> contents = stackalloc byte[2];
            Assert.Equal(2, RandomAccess.Read(file.Handle, contents, 0));
            Assert.Equal(new byte[] { 1, 2 }, contents.ToArray());
            Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(neighbor));
        }
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void CommitPinsAncestorsAndDistinguishesAReplacementAfterRelease()
    {
        using var storage = new PayloadTestDirectory();
        var directory = Path.Combine(storage.Root, "download");
        var moved = Path.Combine(storage.Root, "moved");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "payload.bin");
        File.WriteAllBytes(path, [1]);

        WindowsTorrentPayloadFileIdentity original;
        using (var file = WindowsTorrentPayloadFile.Open(path, forCommit: true))
        {
            original = file.Identity;
            var renameError = Record.Exception(() => Directory.Move(directory, moved));
            Assert.True(renameError is IOException or UnauthorizedAccessException, "The pinned directory was renamed.");
            Assert.Equal(32, Assert.Throws<Win32Exception>(() => WindowsTorrentPayloadFile.Open(path, forCommit: true)).NativeErrorCode);
        }

        Directory.Move(directory, moved);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, [2]);
        using var replacement = WindowsTorrentPayloadFile.Open(path, forCommit: true);
        Assert.NotEqual(original.FileId, replacement.Identity.FileId);
        Assert.Equal(original.Length, replacement.Identity.Length);
    }

    [Fact]
    public void ExistingShareLockRejectsCommitAndFailedOpenReleasesAncestors()
    {
        using var storage = new PayloadTestDirectory();
        var directory = Path.Combine(storage.Root, "download");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "payload.bin");
        File.WriteAllBytes(path, [1]);

        using (var share = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(32, Assert.Throws<Win32Exception>(() => WindowsTorrentPayloadFile.Open(path, forCommit: true)).NativeErrorCode);

        Directory.Move(directory, Path.Combine(storage.Root, "renamed"));
    }

    [Fact]
    public void RejectsHardLinkedFileWithoutTouchingEitherName()
    {
        using var storage = new PayloadTestDirectory();
        Directory.CreateDirectory(storage.Root);
        var original = Path.Combine(storage.Root, "payload.bin");
        var link = Path.Combine(storage.Root, "other.bin");
        File.WriteAllBytes(original, [1]);
        Assert.True(CreateHardLink(link, original, 0), $"CreateHardLink failed ({Marshal.GetLastPInvokeError()}).");

        Assert.Throws<IOException>(() => WindowsTorrentPayloadFile.Open(original, forCommit: true));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(original));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(link));
    }

    [Fact]
    public void RejectsJunctionBeforeOpeningPayloadInItsTarget()
    {
        using var storage = new PayloadTestDirectory();
        var directory = Path.Combine(storage.Root, "target");
        var junction = Path.Combine(storage.Root, "junction");
        Directory.CreateDirectory(directory);
        var original = Path.Combine(directory, "payload.bin");
        File.WriteAllBytes(original, [1]);

        var script = $"New-Item -ItemType Junction -Path '{junction.Replace("'", "''")}' " +
            $"-Target '{directory.Replace("'", "''")}' -ErrorAction Stop | Out-Null";
        var args = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using var process = Process.Start(new ProcessStartInfo(powershell, $"-NoProfile -NonInteractive -EncodedCommand {args}")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        Assert.True(process.WaitForExit(5000), "Junction creation did not finish.");
        Assert.Equal(0, process.ExitCode);
        try
        {
            Assert.Throws<IOException>(() => WindowsTorrentPayloadFile.Open(Path.Combine(junction, "payload.bin"), forCommit: true));
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(original));
        }
        finally { Directory.Delete(junction); }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, nint reserved);

    private sealed class PayloadTestDirectory : IDisposable
    {
        // Opening every ancestor requires more permissions than traversing directly to the temp folder.
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, $"payload-test-{Guid.NewGuid():N}");

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
