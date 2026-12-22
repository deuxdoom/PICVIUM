using System.Runtime.InteropServices;

namespace Picvium.App.Platform;

/// <summary>File-system instants. Creation stays unknown when the file system cannot report BirthTime.</summary>
internal readonly record struct FileTimestamps(DateTimeOffset? CreatedAt, DateTimeOffset? ModifiedAt)
{
    public static FileTimestamps Read(FileInfo file)
    {
        if (!file.Exists) return default;
        var modified = FromFileUtc(file.LastWriteTimeUtc);
        // .NET's Unix CreationTime may substitute ctime/mtime when BirthTime is missing. Those are not creation.
        var created = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? FromFileUtc(file.CreationTimeUtc) : OperatingSystem.IsLinux() ? LinuxBirthTime(file.FullName) : null;
        return new(created, modified);
    }

    private static DateTimeOffset? FromFileUtc(DateTime value)
        => value == DateTime.FromFileTimeUtc(0) ? null : new DateTimeOffset(value);

    private static DateTimeOffset? LinuxBirthTime(string path)
    {
        try
        {
            if (Statx(-100, path, 0, 0x800, out var stat) != 0 || (stat.Mask & 0x800) == 0
                || stat.BirthNanoseconds >= 1_000_000_000) return null;
            return DateTimeOffset.FromUnixTimeSeconds(stat.BirthSeconds).AddTicks(stat.BirthNanoseconds / 100);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // Linux statx ABI: 256-byte result, stx_mask at 0, stx_btime at 80. Only BirthTime is requested/read.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxResult
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(80)] public long BirthSeconds;
        [FieldOffset(88)] public uint BirthNanoseconds;
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out StatxResult result);
}
