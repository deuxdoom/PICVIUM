using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Commands;

namespace Picvium.App;

/// <summary>Local, searchable reference. Reading a topic never executes its command.</summary>
internal sealed class FeatureGuideWindow : Window
{
    internal sealed record Topic(string Id, string Name, string Path, string Key, string Body, string? Note = null);
    private readonly MainWindow? _viewer;
    private readonly TextBox _search = new() { Name = "GuideSearch", MaxLength = CommandSearch.MaximumQueryLength };
    private readonly ListBox _results = new() { Name = "GuideResults", ItemTemplate = new FuncDataTemplate<Topic>((topic, _) =>
    {
        var row = new StackPanel { Spacing = 2, Margin = new Thickness(0, 3) };
        row.Children.Add(Label(topic?.Name, 14, FontWeight.SemiBold));
        var path = Label(topic?.Path, 12); path.Opacity = .75;
        row.Children.Add(path);
        return row;
    }) };
    private readonly ScrollViewer _scroll = new() { Name = "GuideScroll", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly StackPanel _body = new() { Name = "GuideBody", Margin = new Thickness(10, 4, 12, 12), Spacing = 14 };
    private readonly TextBlock _counter = Label(null, 12);
    private readonly Dictionary<string, Topic> _topics = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, Topic> Topics => _topics;
    internal string? CurrentId => (_results.SelectedItem as Topic)?.Id;

    internal static void Open(Window owner, string? id = null)
    {
        if (owner.OwnedWindows.OfType<FeatureGuideWindow>().FirstOrDefault() is { } existing)
        {
            if (id is not null) { existing._search.Text = ""; existing.Filter(id); }
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var guide = new FeatureGuideWindow(owner, id);
        EditorAppearance.Inherit(guide, owner);
        guide.Show(owner);
    }

    private FeatureGuideWindow(Window owner, string? id)
    {
        _viewer = owner as MainWindow ?? owner.Owner as MainWindow;
        Name = "FeatureGuideWindow";
        Width = 880; Height = 610; MinWidth = 480; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false; Icon = WindowIcons.Search;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        Loc.SetName(_search, "guide.search");
        Loc.SetName(_results, "menu.help.guide");
        _results.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        _scroll.Content = _body;
        var head = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        _counter.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Grid.SetColumn(_counter, 1);
        head.Children.Add(_search); head.Children.Add(_counter);
        var columns = new Grid { ColumnDefinitions = new("2*,3*"), ColumnSpacing = 12 };
        Grid.SetColumn(_scroll, 1); columns.Children.Add(_results); columns.Children.Add(_scroll);
        var grid = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 14, Margin = new Thickness(16) };
        Grid.SetRow(columns, 1); grid.Children.Add(head); grid.Children.Add(columns);
        Content = grid;
        _search.TextChanged += (_, _) => Filter(CurrentId);
        _results.SelectionChanged += (_, _) => ShowDetails();
        AddHandler(KeyDownEvent, OnGuideKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => { _search.Focus(); BringSelectionIntoView(); };
        Refresh(id);
        Strings.Localizer.Changed += OnChanged;
        if (_viewer is not null) _viewer.ShortcutsChanged += OnChanged;
        Closed += (_, _) =>
        {
            Strings.Localizer.Changed -= OnChanged;
            if (_viewer is not null) _viewer.ShortcutsChanged -= OnChanged;
        };
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        if (CheckAccess()) Refresh(CurrentId);
    }

    private void Refresh(string? id)
    {
        Title = MainWindow.CleanActionName(L.T("menu.help.guide"));
        _search.PlaceholderText = L.T("guide.search");
        _topics.Clear();
        if (_viewer is not null)
            foreach (var topic in _viewer.ViewerTopics()) _topics.Add(topic.Id, topic);
        foreach (var (group, tools) in EditorWindow.ToolGroups)
        foreach (var tool in tools)
        {
            var key = EditorWindow.ToolKey(tool);
            _topics.Add(key, new(key, L.T(key), L.T("editor.open") + " › " + L.T(group), "F1",
                EditorWindow.GuideDetails(tool), L.T("guide.editorF1")));
        }
        Filter(id);
    }

    private void Filter(string? id)
    {
        var found = string.IsNullOrWhiteSpace(_search.Text) ? _topics.Values.ToList()
            : CommandSearch.Find(_topics.Values.Select(t => new CommandEntry(t.Id, t.Name,
                $"{t.Path} {t.Key} {t.Body} {t.Note}", t.Key, true)), _search.Text).Select(e => _topics[e.Id]).ToList();
        _results.ItemsSource = found;
        _results.SelectedIndex = found.Count > 0 ? Math.Max(0, found.FindIndex(t => t.Id == id)) : -1;
        _counter.Text = $"{found.Count} / {_topics.Count}";
        ShowDetails(); BringSelectionIntoView();
    }

    private void BringSelectionIntoView()
    {
        if (_results.SelectedIndex >= 0) _results.ScrollIntoView(_results.SelectedIndex);
    }

    private void ShowDetails()
    {
        _body.Children.Clear(); _scroll.Offset = default;
        if (_results.SelectedItem is not Topic t)
        {
            _body.Children.Add(Label(L.T("palette.empty"), 15));
            return;
        }
        var path = Label(t.Path, 13); path.Opacity = .8;
        _body.Children.Add(path);
        _body.Children.Add(Label(t.Name, 22, FontWeight.SemiBold, "GuideTitle"));
        if (t.Key.Length > 0 && !t.Id.StartsWith("editor.", StringComparison.Ordinal))
            _body.Children.Add(Label(t.Key, 15, FontWeight.SemiBold, "GuideKeys"));
        _body.Children.Add(Label(t.Body, 15, name: "GuideText"));
        if (!string.IsNullOrEmpty(t.Note))
        {
            var note = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1), Child = Label(t.Note, 14, name: "GuideNote") };
            note.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Border"));
            _body.Children.Add(note);
        }
    }

    private static TextBlock Label(string? text, double size, FontWeight weight = FontWeight.Normal, string? name = null)
        => new() { Name = name, Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
            LineHeight = Math.Ceiling(size * 1.55) };

    private void OnGuideKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (string.IsNullOrEmpty(_search.Text)) Close();
            else { _search.Text = ""; _search.Focus(); }
        }
        else if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        { _search.Focus(); _search.SelectAll(); }
        else if (_search.IsFocused && _results.ItemCount > 0 && e.Key is Key.Down or Key.Up)
        {
            _results.SelectedIndex = Math.Clamp(_results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, _results.ItemCount - 1);
            BringSelectionIntoView();
        }
        else return;
        e.Handled = true;
    }
}
