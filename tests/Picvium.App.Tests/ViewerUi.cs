using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Picvium.App;
using Picvium.App.Tests.Platform;

namespace Picvium.App.Tests;

public static class TestAppBuilder
{
    // Actual Skia pixels: the default headless drawing backend only supplies placeholders.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false, ShouldRenderOnUIThread = true,
        }).With(ShortcutText.Format);
}

internal static class ViewerUi
{
    // Explicit test injection; production always resolves the user's shared AppData settings.
    internal static Picvium.App.Platform.RuntimePaths UserPaths(string folder) => new(true, Path.GetFullPath(folder),
        Path.Combine(folder, "cache"), Path.Combine(folder, "logs")) { TemporaryDirectory = Path.Combine(folder, "tmp") };
    internal static bool NativeDesktop => Environment.GetEnvironmentVariable("PICVIUM_UI_DESKTOP") == "1";
    private static MouseDevice? _verificationMouse;
    private static MouseDevice VerificationMouse => _verificationMouse ??= (MouseDevice)Activator.CreateInstance(typeof(MouseDevice),
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [null], null)!;
    internal static async Task Run(Func<Task<int>> action)
    {
        async Task<int> WithPointerLifetime()
        {
            // Deterministic language and the product fonts, whatever the OS language of the test machine.
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("ko-KR");
            if (Picvium.App.Localization.LanguageService.Current != "ko" || !Picvium.App.Localization.UiFonts.IsReady("ko"))
                await Picvium.App.Localization.LanguageService.ApplyAsync("ko");
            try { return await action(); }
            finally { (_verificationMouse as IDisposable)?.Dispose(); _verificationMouse = null; }
        }
        if (NativeDesktop) { await DesktopTestSession.Instance.Run(WithPointerLifetime); return; }
        await using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await session.Dispatch(WithPointerLifetime, deadline.Token);
    }
    public static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
    public static T Control<T>(MainWindow window, string name) where T : Control
        => window.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing control: {name}");
    public static Task Open(MainWindow window, string path, int? page = null)
        => (Task)typeof(MainWindow).GetMethod("OpenAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [path, page])!;
    /// <summary>
    /// "[i/n]" for a file among the openable, non-hidden files of its folder in natural file-name order,
    /// computed independently of the window's own listing.
    /// </summary>
    public static string FilePosition(string path)
    {
        var extensions = Picvium.Imaging.ImageFormats.All.SelectMany(f => f.Extensions).Select(e => "." + e)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!).EnumerateFiles()
            .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && extensions.Contains(f.Extension))
            .Select(f => f.Name).Order(Picvium.Core.Viewing.NaturalFileNameComparer.Instance).ToList();
        return $"[{names.IndexOf(Path.GetFileName(path)) + 1}/{names.Count}]";
    }

    public static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Picvium.slnx"))) return folder.FullName;
        throw new InvalidOperationException("Run sample checks from the development workspace.");
    }

    public static void Click(Control control)
    {
        // Route real mouse move/down/up through Avalonia's hit testing, capture and control input handlers.
        // This works in the visible desktop window too; it does not move the user's OS cursor.
        var root = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Control is detached");
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        RenderUntilHit(root, center, control);
        var inputRoot = typeof(TopLevel).GetProperty("InputRoot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(root)!;
        // Avalonia hides its private input API from reference assemblies; version-pinned tests inspect the
        // runtime API rather than exposing test hooks in product code.
        var mouse = VerificationMouse;
        var constructor = typeof(RawPointerEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters() is var p && p.Length == 6 && p[4].ParameterType == typeof(Point));
        var process = inputRoot.GetType().GetMethod("HandleInput", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        var time = (ulong)Environment.TickCount64;
        foreach (var kind in new[] { RawPointerEventType.Move, RawPointerEventType.LeftButtonDown, RawPointerEventType.LeftButtonUp })
            process.Invoke(inputRoot, [constructor.Invoke([mouse, time++, inputRoot, kind, center,
                kind == RawPointerEventType.LeftButtonDown ? RawInputModifiers.LeftMouseButton : RawInputModifiers.None])]);
        Dispatcher.UIThread.RunJobs();
    }
    // Pointer input hits the last rendered scene. Headless frames are rendered on demand here, so a slow first frame
    // (e.g. a large font being rasterized) never turns a click on a visible control into a click on what was behind it.
    private static void RenderUntilHit(TopLevel root, Point point, Control target)
    {
        if (NativeDesktop) return;
        for (var frame = 0; frame < 20; frame++)
        {
            if (InputExtensions.InputHitTest(root, point) is Visual hit && (hit == target || hit.GetVisualAncestors().Contains(target))) return;
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    public static void Key(Window window, Key key, KeyModifiers modifiers = KeyModifiers.None)
        => window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    public static void PointerInput(Control control, RawPointerEventType kind, RawInputModifiers modifiers = RawInputModifiers.None, Point? position = null)
    {
        var (process, inputRoot, mouse, at) = Pointer(control);
        if (position is { } local) at = control.TranslatePoint(local, TopLevel.GetTopLevel(control)!)!.Value;
        var constructor = typeof(RawPointerEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters() is var p && p.Length == 6 && p[4].ParameterType == typeof(Point));
        process.Invoke(inputRoot, [constructor.Invoke([mouse, (ulong)Environment.TickCount64, inputRoot, kind, at, modifiers])]);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Real pointer move/down/move.../up through Avalonia's input pipeline, from the control's centre.</summary>
    public static void Drag(Control control, Vector delta, Point? startPosition = null)
    {
        var (process, inputRoot, mouse, start) = Pointer(control);
        if (startPosition is { } local) start = control.TranslatePoint(local, TopLevel.GetTopLevel(control)!)!.Value;
        var constructor = typeof(RawPointerEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters() is var p && p.Length == 6 && p[4].ParameterType == typeof(Point));
        var time = (ulong)Environment.TickCount64;
        void Send(RawPointerEventType kind, Point at, RawInputModifiers modifiers)
            => process.Invoke(inputRoot, [constructor.Invoke([mouse, time++, inputRoot, kind, at, modifiers])]);
        Send(RawPointerEventType.Move, start, RawInputModifiers.None);
        Send(RawPointerEventType.LeftButtonDown, start, RawInputModifiers.LeftMouseButton);
        for (var i = 1; i <= 4; i++)
            Send(RawPointerEventType.Move, start + delta * (i / 4.0), RawInputModifiers.LeftMouseButton);
        Send(RawPointerEventType.LeftButtonUp, start + delta, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A right-button click at the control's centre (opens its context menu).</summary>
    public static void RightClick(Control control, Point? position = null)
    {
        var (process, inputRoot, mouse, at) = Pointer(control);
        if (position is { } local) at = control.TranslatePoint(local, TopLevel.GetTopLevel(control)!)!.Value;
        var constructor = typeof(RawPointerEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters() is var p && p.Length == 6 && p[4].ParameterType == typeof(Point));
        var time = (ulong)Environment.TickCount64;
        foreach (var (kind, modifiers) in new[] { (RawPointerEventType.Move, RawInputModifiers.None),
            (RawPointerEventType.RightButtonDown, RawInputModifiers.RightMouseButton), (RawPointerEventType.RightButtonUp, RawInputModifiers.None) })
            process.Invoke(inputRoot, [constructor.Invoke([mouse, time++, inputRoot, kind, at, modifiers])]);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A mouse wheel notch at the control's centre (positive = away from the user).</summary>
    public static void Wheel(Control control, double notches, RawInputModifiers modifiers = RawInputModifiers.None, Point? position = null)
    {
        var (process, inputRoot, mouse, at) = Pointer(control);
        if (position is { } local) at = control.TranslatePoint(local, TopLevel.GetTopLevel(control)!)!.Value;
        var pointer = typeof(RawPointerEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters() is var p && p.Length == 6 && p[4].ParameterType == typeof(Point));
        process.Invoke(inputRoot, [pointer.Invoke([mouse, (ulong)Environment.TickCount64, inputRoot, RawPointerEventType.Move, at, modifiers])]);
        var constructor = typeof(RawMouseWheelEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Length == 6);
        process.Invoke(inputRoot, [constructor.Invoke([mouse, (ulong)Environment.TickCount64, inputRoot, at,
            new Vector(0, notches), modifiers])]);
        Dispatcher.UIThread.RunJobs();
    }

    private static (MethodInfo Process, object InputRoot, MouseDevice Mouse, Point Center) Pointer(Control control)
    {
        var root = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Control is detached");
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        RenderUntilHit(root, center, control);
        var inputRoot = typeof(TopLevel).GetProperty("InputRoot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(root)!;
        var mouse = VerificationMouse;
        var process = inputRoot.GetType().GetMethod("HandleInput", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        return (process, inputRoot, mouse, center);
    }

    /// <summary>
    /// Lets the compositor publish the hit-test scene of the latest layout before a pointer event: a click right after
    /// a layout change can otherwise hit the old scene. The real desktop compositor needs longer than headless.
    /// </summary>
    public static Task Settle() => Task.Delay(NativeDesktop ? 250 : 60);

    public static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(8);
        Assert.True(condition(), "UI did not reach the expected state within three seconds.");
        Dispatcher.UIThread.RunJobs();
    }

    public static T Field<T>(MainWindow window, string name)
        => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    public static MainWindow Show(double width = 1200, double height = 800, IReadOnlyList<string>? toolbar = null)
    {
        var window = new MainWindow { Width = width, Height = height };
        if (toolbar is not null)
        {
            var preferences = Field<Picvium.Core.Settings.PicviumSettings>(window, "_preferences");
            typeof(MainWindow).GetField("_preferences", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, preferences with { Toolbar = preferences.Toolbar with { CommandIds = toolbar } });
            typeof(MainWindow).GetMethod("ApplyToolbar", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        }
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    public static byte[] Pixel(Bitmap frame, int x, int y)
    {
        var data = new byte[frame.PixelSize.Width * frame.PixelSize.Height * 4];
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try { frame.CopyPixels(new PixelRect(frame.PixelSize), pinned.AddrOfPinnedObject(), data.Length, frame.PixelSize.Width * 4); }
        finally { pinned.Free(); }
        var offset = (y * frame.PixelSize.Width + x) * 4;
        // The capture framebuffer defaults to RGBA; source viewer bitmaps are separately BGRA.
        return frame.Format == PixelFormat.Rgba8888
            ? [data[offset], data[offset + 1], data[offset + 2], data[offset + 3]]
            : [data[offset + 2], data[offset + 1], data[offset], data[offset + 3]];
    }

    public static void SaveFrame(Window window, string name)
    {
        var folder = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        using var frame = Capture(window);
        frame.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
        if (NativeDesktop && OperatingSystem.IsWindows()) DesktopWindowScreenshot.Save(window, Path.Combine(folder, name + "-window.png"));
    }

    /// <summary>Saves the open submenu of <paramref name="item"/> (a separate popup window on desktop platforms).</summary>
    public static void SavePopup(MenuItem item, string name)
    {
        var folder = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(folder)) return;
        var popup = item.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().FirstOrDefault();
        if (popup?.Child is not { } child || TopLevel.GetTopLevel(child) is not { } top) return;
        var pixels = new PixelSize((int)Math.Ceiling(top.Bounds.Width * top.RenderScaling), (int)Math.Ceiling(top.Bounds.Height * top.RenderScaling));
        using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * top.RenderScaling, 96 * top.RenderScaling));
        bitmap.Render(top);
        Directory.CreateDirectory(folder);
        bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    /// <summary>Saves the popup window containing a context menu or tooltip's content.</summary>
    public static void SavePopupOf(Control menu, string name)
    {
        var folder = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(folder) || TopLevel.GetTopLevel(menu) is not { } top) return;
        var pixels = new PixelSize((int)Math.Ceiling(top.Bounds.Width * top.RenderScaling), (int)Math.Ceiling(top.Bounds.Height * top.RenderScaling));
        using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * top.RenderScaling, 96 * top.RenderScaling));
        bitmap.Render(top);
        Directory.CreateDirectory(folder);
        bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    internal static void SaveComboPopup(ComboBox combo, string name)
    {
        var folder = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(folder)) return;
        var popup = combo.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single();
        var top = TopLevel.GetTopLevel(popup.Child!)!;
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, name + ".visuals.txt"), top.GetVisualDescendants()
            .Select(visual => $"{visual.GetType().Name}#{(visual as StyledElement)?.Name}"));
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(top.Bounds.Width * top.RenderScaling),
            (int)Math.Ceiling(top.Bounds.Height * top.RenderScaling)), new Vector(96 * top.RenderScaling, 96 * top.RenderScaling));
        bitmap.Render(top); Directory.CreateDirectory(folder);
        bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
        if (NativeDesktop && OperatingSystem.IsWindows()) DesktopWindowScreenshot.Save(top, Path.Combine(folder, name + "-window.png"));
    }

    internal static void SaveDpiFrames(Window window, string name)
    {
        var folder = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(folder)) return;
        foreach (var scale in new[] { 1.25, 1.5, 2.0 })
        {
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(window.ClientSize.Width * scale),
                (int)Math.Ceiling(window.ClientSize.Height * scale)), new Vector(96 * scale, 96 * scale));
            bitmap.Render(window); Directory.CreateDirectory(folder);
            bitmap.Save(Path.Combine(folder, $"{name}-render-{scale * 100:0}.png"), PngBitmapEncoderOptions.Default);
        }
    }

    internal static Bitmap Capture(Window window)
    {
        if (!NativeDesktop) return window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame");
        // Capture the actual desktop window's client visual at its real monitor scaling, without touching the OS desktop.
        var pixels = new PixelSize((int)Math.Ceiling(window.ClientSize.Width * window.RenderScaling),
            (int)Math.Ceiling(window.ClientSize.Height * window.RenderScaling));
        var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * window.RenderScaling, 96 * window.RenderScaling));
        bitmap.Render(window);
        return bitmap;
    }
}
