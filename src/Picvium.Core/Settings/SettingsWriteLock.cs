using System.Security.Cryptography;
using System.Text;

namespace Picvium.Core.Settings;

/// <summary>Cross-process write exclusion without creating a file beside settings.</summary>
public sealed class SettingsWriteLock : IDisposable
{
    private readonly Mutex _mutex;

    private SettingsWriteLock(Mutex mutex) => _mutex = mutex;

    // Acquire and dispose on the same worker thread: mutex ownership is thread-affine.
    public static SettingsWriteLock Acquire(string settingsPath)
    {
        var path = Path.GetFullPath(settingsPath);
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        var mutex = new Mutex(false, (OperatingSystem.IsWindows() ? @"Global\" : "") + "PICVIUM.Settings." + key);
        try
        {
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Settings are in use by another process; retry after it finishes.");
            return new(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
