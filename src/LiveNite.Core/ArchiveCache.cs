using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LiveNite.Core;

// A disposable index of previously verified local .pak files. It supplies
// neither paths nor expected hashes. Those always come from the catalog.
internal sealed class ArchiveCache
{
    private readonly string path;
    private readonly HashSet<string> previous = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> verified = new(StringComparer.Ordinal);

    private readonly bool reuse;

    public ArchiveCache(string folder, string root, bool allowReuse)
    {
        reuse = allowReuse;
        path = Path.Combine(folder, Fingerprint(root.ToUpperInvariant()) + ".txt");

        try
        {
            if (new FileInfo(path) is { Exists: true, Length: <= 262144 })
                previous = File.ReadAllLines(path).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Fingerprint(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // Query the very handle held without write/delete sharing throughout the
    // check. NTFS ChangeTime also changes when LastWriteTime is restored.
    public static string? Stamp(FileStream input, string relativePath)
    {
        if (!OperatingSystem.IsWindows() || !relativePath.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)
            || Path.GetPathRoot(input.Name) is not { Length: 3 } drive || GetDriveTypeW(drive) != 3)
            return null;

        var handle = input.SafeFileHandle;
        var fs = new StringBuilder(32);
        if (!GetVolumeInformationByHandleW(handle, 0, 0, 0, 0, 0, fs, fs.Capacity)
            || fs.ToString() != "NTFS"
            || !GetBasic(handle, 0, out var basic, Marshal.SizeOf<BasicInfo>())
            || !GetId(handle, 18, out var id, Marshal.SizeOf<FileId>())
            || basic.Change <= 0 || (id.Low == 0 && id.High == 0)) return null;

        return FormattableString.Invariant($"v1|{relativePath}|{input.Length}|{id.Volume}|{id.High}|{id.Low}|{basic.Created}|{basic.Written}|{basic.Change}|");
    }

    public bool Contains(string stamp, string expected) => reuse && previous.Contains(Fingerprint(stamp + expected));
    public void Remember(string stamp, string hash) => verified.TryAdd(Fingerprint(stamp + hash), 0);

    public void Save()
    {
        if (previous.SetEquals(verified.Keys)) return;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                File.WriteAllLines(temp, verified.Keys);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo
    {
        public long Created, Accessed, Written, Change;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        public ulong Volume, Low, High;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, nint label, int labelSize,
        nint serial, nint maxComponent, nint flags, StringBuilder fileSystem, int capacity);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool GetBasic(SafeFileHandle file, int type, out BasicInfo info, int size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool GetId(SafeFileHandle file, int type, out FileId info, int size);
}
