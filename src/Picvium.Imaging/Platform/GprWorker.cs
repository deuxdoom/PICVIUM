using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Platform;

/// <summary>
/// Runs lib/Picvium.Gpr.exe (GoPro GPR SDK, protocol PVGR1) for one GPR → uncompressed DNG conversion. The worker is a
/// separate process inside a Windows job: per-process memory limit, no child processes, no UI access, killed on
/// cancellation, timeout or any exit path. Only the verified Windows x64 build is enabled (T1-FMT-C3c, D-064).
/// </summary>
internal static class GprWorker
{
    internal const int HeaderLength = 24;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static readonly string? ProgramPath = Locate();
    internal static bool IsAvailable => ProgramPath is not null;

    private static string? Locate()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        var path = Path.Combine(AppContext.BaseDirectory, "lib", "Picvium.Gpr.exe");
        return File.Exists(path) ? path : null;
    }

    internal sealed record Result(byte[] Dng, int Width, int Height);

    /// <param name="gpr">The source bytes (a copy; the file itself is never passed to the worker).</param>
    /// <param name="maxOutput">Largest DNG accepted; a bigger answer is treated as damaged.</param>
    /// <param name="memoryLimit">Per-process commit limit of the worker in bytes.</param>
    /// <returns>The DNG in a pinned array (LibRaw reads it in place).</returns>
    internal static Result Convert(byte[] gpr, long maxOutput, long memoryLimit, CancellationToken token)
        => Convert(ProgramPath ?? throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat,
            "The GPR converter is unavailable on this platform."), gpr, maxOutput, memoryLimit, Timeout, token);

    internal static Result Convert(string program, byte[] gpr, long maxOutput, long memoryLimit, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        WindowsJob job;
        try { job = WindowsJob.Create(memoryLimit); }
        catch (Win32Exception ex) { throw Unisolated(ex); }
        using var _ = job;
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(program)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(program)!,
            },
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            try { process.Start(); }
            catch (Win32Exception ex) { throw Unisolated(ex); }
            // The worker blocks on its first read until the request arrives, so it runs no SDK code outside the job.
            try { job.Assign(process); }
            catch (Win32Exception ex) { throw Unisolated(ex); }
            limit.CancelAfter(timeout);
            using var stop = limit.Token.Register(() => Kill(process));
            try { return Exchange(process, job, gpr, maxOutput, memoryLimit, limit.Token); }
            catch (Exception ex) when (limit.IsCancellationRequested
                                       && ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The GPR conversion exceeded its time limit.", ex);
            }
        }
        finally { Kill(process); }
    }

    private static ImageDecodeException Unisolated(Exception inner)
        => new(ImageDecodeFailure.Blocked, "The GPR converter could not be started in its isolated job.", inner);

    private static Result Exchange(Process process, WindowsJob job, byte[] gpr, long maxOutput, long memoryLimit, CancellationToken token)
    {
        Span<byte> request = stackalloc byte[16];
        "PVGR"u8.CopyTo(request);
        BinaryPrimitives.WriteUInt32LittleEndian(request[4..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(request[8..], (ulong)gpr.LongLength);
        var input = process.StandardInput.BaseStream;
        try
        {
            input.Write(request);
            for (var position = 0; position < gpr.Length; position += 1 << 20)
            {
                token.ThrowIfCancellationRequested();
                input.Write(gpr, position, Math.Min(1 << 20, gpr.Length - position));
            }
            input.Close();
        }
        catch (IOException) when (!token.IsCancellationRequested) { } // the worker answered early; read its status
        var output = process.StandardOutput.BaseStream;
        Span<byte> header = stackalloc byte[HeaderLength];
        try { output.ReadExactly(header); }
        catch (EndOfStreamException) when (!token.IsCancellationRequested) { throw Failed(process, job, memoryLimit); }
        if (!header[..4].SequenceEqual("PVGR"u8)) throw Corrupt();
        var status = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        var width = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        var height = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        var size = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        if (status == 4) throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The GPR conversion exceeded its memory limit.");
        if (status != 0) throw Corrupt();
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue || size < 8) throw Corrupt();
        if (size > (ulong)Math.Min(maxOutput, Array.MaxLength))
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The converted GPR is larger than its declared image.");
        var dng = GC.AllocateUninitializedArray<byte>((int)size, pinned: true);
        try
        {
            for (var position = 0; position < dng.Length;)
            {
                token.ThrowIfCancellationRequested();
                position += output.ReadAtLeast(dng.AsSpan(position, Math.Min(1 << 20, dng.Length - position)), 1);
            }
        }
        catch (EndOfStreamException) when (!token.IsCancellationRequested) { throw Failed(process, job, memoryLimit); }
        return new Result(dng, (int)width, (int)height);
    }

    // No answer: a crash, a kill by the job memory limit, or an allocation failure inside the SDK.
    private static ImageDecodeException Failed(Process process, WindowsJob job, long memoryLimit)
    {
        process.WaitForExit(1000);
        return job.ReachedMemoryLimit(memoryLimit) ? new ImageDecodeException(ImageDecodeFailure.TooLarge, "The GPR conversion exceeded its memory limit.") : Corrupt();
    }

    private static ImageDecodeException Corrupt() => new(ImageDecodeFailure.Corrupt, "The GPR data could not be converted.");

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }
}
