using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Picvium.Core.Localization;

namespace Picvium.App.Localization;

/// <summary>
/// The UI strings as a binding source (T-I18N-02). Every bound text updates in place when <see cref="Localizer"/>
/// switches language: no restart, no window rebuild. Indexer bindings use weak change subscriptions, so closed dialogs
/// are not kept alive by this singleton.
/// </summary>
public sealed class Strings : INotifyPropertyChanged
{
    private static readonly ConditionalWeakTable<Application, Strings> PerApplication = new();
    private static readonly Strings Detached = new();

    private Strings() { }

    /// <summary>
    /// The binding source of the running application. Each Avalonia application (one per process in the product, one
    /// per headless session in tests) has its own, so a change is only raised to controls of the current UI thread.
    /// </summary>
    public static Strings Instance => Application.Current is { } app ? PerApplication.GetValue(app, _ => new Strings()) : Detached;

    /// <summary>Embedded source (Korean) and English catalogs: complete fallbacks even if lang/ is missing or damaged.</summary>
    internal static Localizer Localizer { get; } = CreateLocalizer();

    // Avalonia's indexer bindings listen for "Item" (WPF uses "Item[]").
    private const string IndexerName = "Item";

    public string this[string key] => Localizer[key];

    public event PropertyChangedEventHandler? PropertyChanged;

    private static Localizer CreateLocalizer()
    {
        var source = Embedded(Languages.Source, null);
        var localizer = new Localizer(source, Embedded(Languages.Fallback, source.Strings));
        localizer.Changed += (_, _) => Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs(IndexerName));
        return localizer;
    }

    internal static LanguageCatalog Embedded(string code, IReadOnlyDictionary<string, string>? reference)
    {
        using var stream = typeof(Strings).Assembly.GetManifestResourceStream($"Picvium.lang.{Languages.Get(code).FileName}")
            ?? throw new InvalidOperationException($"Embedded language {code} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var issues = new List<CatalogIssue>();
        var catalog = LanguageCatalog.Parse(buffer.ToArray(), code, reference, issues);
        foreach (var issue in issues) Trace.TraceWarning($"Embedded language {code} {issue.Key}: {issue.Reason}");
        return catalog;
    }
}

/// <summary>Short accessors for code-built text.</summary>
internal static class L
{
    public static string T(string key) => Strings.Localizer[key];
    public static string F(string key, params object?[] args) => Strings.Localizer.Format(key, args);
}

/// <summary>
/// XAML/code attachment of string keys: <c>Key</c> binds the main text (MenuItem.Header, content, TextBlock.Text,
/// TextBox placeholder, Window.Title), <c>Tip</c> the tooltip and <c>Name</c> the accessible name.
/// </summary>
public sealed class Loc : AvaloniaObject
{
    public static readonly AttachedProperty<string?> KeyProperty = AvaloniaProperty.RegisterAttached<Loc, Control, string?>("Key");
    public static readonly AttachedProperty<string?> TipProperty = AvaloniaProperty.RegisterAttached<Loc, Control, string?>("Tip");
    public static readonly AttachedProperty<string?> NameProperty = AvaloniaProperty.RegisterAttached<Loc, Control, string?>("Name");

    static Loc()
    {
        KeyProperty.Changed.AddClassHandler<Control>((control, e) => BindKey(control, MainProperty(control), e.NewValue as string));
        TipProperty.Changed.AddClassHandler<Control>((control, e) => BindKey(control, ToolTip.TipProperty, e.NewValue as string));
        NameProperty.Changed.AddClassHandler<Control>((control, e) => BindKey(control, AutomationProperties.NameProperty, e.NewValue as string));
    }

    public static string? GetKey(Control control) => control.GetValue(KeyProperty);
    public static void SetKey(Control control, string? key) => control.SetValue(KeyProperty, key);
    public static string? GetTip(Control control) => control.GetValue(TipProperty);
    public static void SetTip(Control control, string? key) => control.SetValue(TipProperty, key);
    public static string? GetName(Control control) => control.GetValue(NameProperty);
    public static void SetName(Control control, string? key) => control.SetValue(NameProperty, key);

    /// <summary>Binds <paramref name="property"/> of a code-built control to a string key.</summary>
    public static T Bind<T>(T control, AvaloniaProperty property, string key) where T : Control
    {
        BindKey(control, property, key);
        return control;
    }

    private static AvaloniaProperty MainProperty(Control control) => control switch
    {
        Window => Window.TitleProperty,
        MenuItem => HeaderedSelectingItemsControl.HeaderProperty,
        HeaderedContentControl => HeaderedContentControl.HeaderProperty,
        ContentControl => ContentControl.ContentProperty,
        TextBox => TextBox.PlaceholderTextProperty,
        TextBlock => TextBlock.TextProperty,
        _ => throw new NotSupportedException($"No localized main text for {control.GetType().Name}."),
    };

    private static void BindKey(Control control, AvaloniaProperty property, string? key)
    {
        if (key is null) { control.ClearValue(property); return; }
        control.Bind(property, new ReflectionBinding($"[{key}]") { Source = Strings.Instance, Mode = BindingMode.OneWay });
    }
}
