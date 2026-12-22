using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Win32;
using Picvium.App.Platform;
using Picvium.App.Tests.Platform;

namespace Picvium.App.Tests;

/// <summary>
/// T-WIN-02 against a private application hive file in the dev temp folder (RegLoadAppKey): the user's registry,
/// default apps and Settings are never touched. Each test also returns early off Windows.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class FileAssociationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-assoc-").FullName;
    private readonly Func<string?> _executable = FileAssociations.ExecutablePath;
    private readonly Func<string, string?> _query = FileAssociations.QueryDefaultExecutable;
    private readonly Action<string> _settings = FileAssociations.OpenSettings;
    private readonly Action _notify = FileAssociations.NotifyChanged;
    private readonly Func<RegistryKey>? _root = OperatingSystem.IsWindows() ? FileAssociations.Root : null;

    public FileAssociationTests()
    {
        FileAssociations.QueryDefaultExecutable = _ => throw new InvalidOperationException("Default query not replaced in this test.");
        FileAssociations.OpenSettings = _ => throw new InvalidOperationException("Settings not replaced in this test.");
        FileAssociations.NotifyChanged = () => { };
        if (OperatingSystem.IsWindows()) FileAssociations.Root = () => throw new InvalidOperationException("Registry not replaced in this test.");
    }

    public void Dispose()
    {
        FileAssociations.ExecutablePath = _executable;
        FileAssociations.QueryDefaultExecutable = _query;
        FileAssociations.OpenSettings = _settings;
        FileAssociations.NotifyChanged = _notify;
        if (OperatingSystem.IsWindows()) FileAssociations.Root = _root!;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try { Directory.Delete(_folder, true); return; }
            catch (IOException) { Thread.Sleep(50); } // the hive unloads shortly after its last handle closes
        }
    }

    private string FakeExecutable(string folder, string name)
    {
        var path = Path.Combine(_folder, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        return path;
    }

    [SupportedOSPlatform("windows")]
    private static string? Value(RegistryKey root, string path, string name = "")
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name)?.ToString();
    }

    [SupportedOSPlatform("windows")]
    private static bool HasValue(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValueNames().Contains(name) == true;
    }

    private static string[] ParseCommandLine(string commandLine)
    {
        var pointer = CommandLineToArgvW(commandLine, out var count);
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size))!).ToArray(); }
        finally { LocalFree(pointer); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [Fact]
    public void RegisterMoveAndUnregisterTouchOnlyPicviumEntries()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var hive = new PrivateRegistryHive(Path.Combine(_folder, "user.dat"));
        var root = hive.Root;
        using (var jpg = root.CreateSubKey(@"Software\Classes\.jpg"))
        {
            jpg.SetValue("", "jpegfile");
            using var openWith = jpg.CreateSubKey("OpenWithProgids");
            openWith.SetValue("Other.Viewer", Array.Empty<byte>(), RegistryValueKind.None);
        }
        using (var other = root.CreateSubKey(@"Software\RegisteredApplications")) other.SetValue("Other", @"Software\Other\Capabilities");

        var types = FileAssociationsWindow.SupportedTypes();
        Assert.Contains(types, t => t.Extension == "jpg");
        foreach (var extension in new[] { "arw", "cr2", "cr3", "crw", "dcr", "dng", "erf", "fff", "mos", "mrw", "nef", "nrw",
            "orf", "pef", "raf", "raw", "rw2", "rwl", "sr2", "srf", "srw" })
            Assert.Contains(types, t => t.Extension == extension); // C2b: camera corpus verified through the app decoder
        Assert.Contains(types, t => t.Extension == "x3f"); // C3b, verified Windows x64 library
        // C3c: GPR only where the isolated worker and the RAW library are both present (Windows x64).
        Assert.Equal(Picvium.Imaging.ImageFormats.Get(Picvium.Imaging.ImageFileFormat.GoProGpr).IsAvailable, types.Any(t => t.Extension == "gpr"));
        Assert.DoesNotContain(types, t => t.Extension is "cs1" or "hdr");
        var first = FakeExecutable("테스트 폴더 A", "Picvium.App.exe");
        var registrar = new FileAssociationRegistrar(root);
        registrar.Register(first, types, "이미지 뷰어");

        foreach (var type in types)
        {
            var progId = FileAssociationRegistrar.ProgId(type.Extension);
            Assert.Equal(FileAssociationRegistrar.Command(first), Value(root, $@"Software\Classes\{progId}\shell\open\command"));
            Assert.True(HasValue(root, $@"Software\Classes\.{type.Extension}\OpenWithProgids", progId), type.Extension);
            Assert.Equal(progId, Value(root, @"Software\Picvium\Capabilities\FileAssociations", "." + type.Extension));
            Assert.True(HasValue(root, @"Software\Classes\Applications\Picvium.App.exe\SupportedTypes", "." + type.Extension));
        }
        Assert.Equal("jpegfile", Value(root, @"Software\Classes\.jpg"));
        Assert.True(HasValue(root, @"Software\Classes\.jpg\OpenWithProgids", "Other.Viewer"));
        Assert.Equal("%1", Value(root, @"Software\Classes\Picvium.Image.ico\DefaultIcon"));
        Assert.Equal($"\"{first}\",0", Value(root, @"Software\Classes\Picvium.Image.png\DefaultIcon"));
        Assert.Equal(@"Software\Picvium\Capabilities", Value(root, @"Software\RegisteredApplications", "Picvium"));
        Assert.Null(root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts")); // no UserChoice writes
        Assert.Equal((first, types.Count), (registrar.Registration().Executable, registrar.Registration().Extensions.Count));

        // Explorer substitutes the file for %1; spaces and Korean survive Windows' own command-line parsing.
        var image = Path.Combine(_folder, "사진 폴더", "여름 휴가 01.jpg");
        Assert.Equal([first, image], ParseCommandLine(FileAssociationRegistrar.Command(first).Replace("%1", image)));

        // Portable move and a renamed executable: commands follow, stale entries and the old application key go.
        var moved = FakeExecutable("B 폴더", "Picvium.exe");
        var fewer = types.Where(t => t.Extension != "jpg").ToArray();
        registrar.Register(moved, fewer, "이미지 뷰어");
        Assert.Equal(FileAssociationRegistrar.Command(moved), Value(root, @"Software\Classes\Picvium.Image.png\shell\open\command"));
        Assert.Null(root.OpenSubKey(@"Software\Classes\Picvium.Image.jpg"));
        Assert.False(HasValue(root, @"Software\Classes\.jpg\OpenWithProgids", "Picvium.Image.jpg"));
        Assert.True(HasValue(root, @"Software\Classes\.jpg\OpenWithProgids", "Other.Viewer"));
        Assert.Null(root.OpenSubKey(@"Software\Classes\Applications\Picvium.App.exe"));
        Assert.Equal(FileAssociationRegistrar.Command(moved), Value(root, @"Software\Classes\Applications\Picvium.exe\shell\open\command"));

        registrar.Unregister(types.Select(t => t.Extension), moved);
        Assert.Null(root.OpenSubKey(@"Software\Picvium"));
        Assert.Null(root.OpenSubKey(@"Software\Classes\.png"));
        Assert.Null(root.OpenSubKey(@"Software\Classes\Applications"));
        Assert.Equal("jpegfile", Value(root, @"Software\Classes\.jpg"));
        Assert.True(HasValue(root, @"Software\Classes\.jpg\OpenWithProgids", "Other.Viewer"));
        Assert.False(HasValue(root, @"Software\RegisteredApplications", "Picvium"));
        Assert.True(HasValue(root, @"Software\RegisteredApplications", "Other"));
        using var classes = root.OpenSubKey(@"Software\Classes")!;
        Assert.DoesNotContain(classes.GetSubKeyNames(), n => n.StartsWith("Picvium.", StringComparison.Ordinal));
    }

    [Fact]
    public void RejectedRegistrationKeepsThePreviousOne()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var hive = new PrivateRegistryHive(Path.Combine(_folder, "user.dat"));
        var registrar = new FileAssociationRegistrar(hive.Root);
        var exe = FakeExecutable("A", "Picvium.exe");
        var types = FileAssociationsWindow.SupportedTypes();
        registrar.Register(exe, types, "이미지 뷰어");
        Assert.Throws<FileNotFoundException>(() => registrar.Register(Path.Combine(_folder, "missing", "Picvium.exe"), types, "x"));
        Assert.Throws<ArgumentException>(() => registrar.Register(exe, [new("JPG", "x")], "x"));
        Assert.Throws<ArgumentException>(() => registrar.Register(exe, [new("png", "x"), new("png", "y")], "x"));
        Assert.Equal((exe, types.Count), (registrar.Registration().Executable, registrar.Registration().Extensions.Count));
        Assert.Equal(FileAssociationRegistrar.Command(exe), Value(hive.Root, @"Software\Classes\Picvium.Image.webp\shell\open\command"));
    }

    [Fact]
    public Task ToolsMenuRegistersOpensSettingsAndReportsActualDefaults()
        => ViewerUi.Run(async () =>
        {
            if (!OperatingSystem.IsWindows()) return 0;
            using var hive = new PrivateRegistryHive(Path.Combine(_folder, "user.dat"));
            var exe = FakeExecutable("공백 폴더", "Picvium.exe");
            var opened = new List<string>();
            var defaults = new HashSet<string>();
            FileAssociations.Root = () => hive.Root;
            FileAssociations.ExecutablePath = () => exe;
            FileAssociations.OpenSettings = opened.Add;
            FileAssociations.QueryDefaultExecutable = e => defaults.Contains(e) ? exe : @"C:\Windows\System32\mspaint.exe";
            var window = ViewerUi.Show();
            try
            {
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ToolsMenu"));
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "FileAssociationsMenu"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                var dialog = window.OwnedWindows[0];
                T Find<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
                await ViewerUi.Until(() => Find<TextBlock>("AssociationStatus").Text == "등록되지 않음");
                Assert.False(Find<Button>("AssociationUnregister").IsEnabled);
                var total = FileAssociationsWindow.SupportedTypes().Count;
                Assert.Equal($"Windows가 Picvium으로 여는 형식: 0 / {total}", Find<TextBlock>("AssociationDefaults").Text);
                ViewerUi.SaveFrame(dialog, "file-associations-initial");

                ViewerUi.Click(Find<Button>("AssociationRegister"));
                await ViewerUi.Until(() => opened.Count == 1);
                Assert.Equal(FileAssociations.SettingsUri, opened[0]);
                Assert.StartsWith("등록됨", Find<TextBlock>("AssociationStatus").Text);
                Assert.Contains("Windows 설정에서 Picvium을 기본값으로 선택", Find<TextBlock>("AssociationResult").Text);
                // Registering alone changes no default; only what Windows reports counts.
                Assert.Equal($"Windows가 Picvium으로 여는 형식: 0 / {total}", Find<TextBlock>("AssociationDefaults").Text);
                defaults.UnionWith(["png", "webp"]);
                ViewerUi.Click(Find<Button>("AssociationRefresh"));
                await ViewerUi.Until(() => Find<TextBlock>("AssociationDefaults").Text == $"Windows가 Picvium으로 여는 형식: 2 / {total} (.png, .webp)");
                ViewerUi.SaveFrame(dialog, "file-associations-registered");

                ViewerUi.Click(Find<Button>("AssociationUnregister"));
                await ViewerUi.Until(() => Find<TextBlock>("AssociationStatus").Text == "등록되지 않음");
                Assert.Null(hive.Root.OpenSubKey(@"Software\Picvium"));
                Assert.False(Find<Button>("AssociationUnregister").IsEnabled);
                ViewerUi.Click(Find<Button>("AssociationClose"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
            }
            return 0;
        });
}
