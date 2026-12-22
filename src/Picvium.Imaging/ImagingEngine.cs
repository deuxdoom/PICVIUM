using System.Security.Cryptography;
using System.Text;
using ImageMagick;
using ImageMagick.Configuration;

namespace Picvium.Imaging;

/// <summary>
/// Process-wide engine setup (D-029): security policy, resource limits and the app's temporary folder.
/// It must run before any other engine call; the decoding entry points call <see cref="EnsureInitialized"/>.
/// </summary>
public static class ImagingEngine
{
    private static readonly TimeSpan StaleCacheAge = TimeSpan.FromDays(1);
    private static readonly Lazy<(string Configuration, string Temporary)> Setup = new(Initialize);

    /// <summary>Loads the policy once. Throws if the engine ignored it (fails closed).</summary>
    public static void EnsureInitialized() => _ = Setup.Value;

    /// <summary>Folder for the engine's disk pixel cache: OS temp/Picvium/engine-cache until settings paths exist (T2-00).</summary>
    public static string TemporaryDirectory => Setup.Value.Temporary;

    /// <summary>Engine versions for the About window (loads the policy first, like every engine use).</summary>
    public static string Versions
    {
        get
        {
            EnsureInitialized();
            // "Magick.NET Q16 AnyCPU net10.0 15.0.0" and "ImageMagick 7.1.2-33 Q16 x64 <revision> https://imagemagick.org"
            return $"{MagickNET.Version}, {MagickNET.ImageMagickVersion.Split(" http")[0]}";
        }
    }

    internal static string ConfigurationDirectory => Setup.Value.Configuration;

    private static (string, string) Initialize()
    {
        var root = Path.Combine(Path.GetTempPath(), "Picvium");
        var temporary = Directory.CreateDirectory(Path.Combine(root, "engine-cache")).FullName;
        RemoveStaleCacheFiles(temporary);

        var files = ConfigurationFiles.Default;
        files.Policy.Data = EngineSecurityPolicy.CreateXml(temporary);
        // No external command templates at all, in addition to the delegate deny rule.
        files.Delegates.Data = "<delegatemap/>";
        var configuration = WriteConfiguration(root, files);
        // Release layout keeps the replaceable native engine in lib/ beside Picvium.exe (single-file app).
        var library = Path.Combine(AppContext.BaseDirectory, "lib");
        if (Directory.Exists(library) && Directory.EnumerateFiles(library, "Magick.Native-*").Any())
            MagickNET.SetNativeLibraryDirectory(library);
        MagickNET.Initialize(configuration);
        EngineSecurityPolicy.Verify();
        return (configuration, temporary);
    }

    // The engine reads its XML files lazily for the whole process lifetime, so they stay on disk. The folder name is
    // the content hash: instances started together share one copy, and a copy is only used if its content matches.
    private static string WriteConfiguration(string root, IConfigurationFiles files)
    {
        IConfigurationFile[] all = [files.Colors, files.Configure, files.Delegates, files.English, files.Locale,
            files.Log, files.Mime, files.Policy, files.Thresholds, files.Type, files.TypeGhostscript];
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(all.Select(f => f.FileName + "\0" + f.Data + "\0"))));
        var target = Path.Combine(root, "engine-config-" + Convert.ToHexStringLower(hash)[..16]);
        if (Matches(target, all))
            return target;

        var staging = Directory.CreateDirectory($"{target}.{Guid.NewGuid():N}.tmp").FullName;
        foreach (var file in all)
            File.WriteAllText(Path.Combine(staging, file.FileName), file.Data);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (attempt > 0 && Directory.Exists(target))
                    Directory.Delete(target, recursive: true); // damaged or modified copy
                Directory.Move(staging, target);
            }
            catch (IOException)
            {
                // Another instance won the race, or the old copy is in use.
            }
            catch (UnauthorizedAccessException)
            {
            }
            if (Matches(target, all))
            {
                TryDelete(staging);
                return target;
            }
        }
        return staging; // keep a private copy for this process
    }

    private static bool Matches(string directory, IConfigurationFile[] files)
    {
        try
        {
            return files.All(f => File.ReadAllText(Path.Combine(directory, f.FileName)) == f.Data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Cache files are deleted when their image is disposed; a crash can leave them behind.
    private static void RemoveStaleCacheFiles(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "magick-*"))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > StaleCacheAge)
                    File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use by another instance.
            }
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
