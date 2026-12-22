using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Commands;

namespace Picvium.App;

/// <summary>Edits a private copy. The viewer receives it only when the user applies the changes.</summary>
internal sealed partial class ShortcutsWindow
{
    private readonly ActionRegistry _registry;
    private readonly Menu _menu;
    private readonly ShortcutBindings _draft;
    private readonly Dictionary<string, string> _original;
    private readonly int _wheel;
    private readonly TextBox _search = new() { Name = "ShortcutSearch", MaxLength = CommandSearch.MaximumQueryLength };
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly ScrollViewer _list = new() { Name = "ShortcutsList", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock _message = new() { Name = "ShortcutMessage", FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _selectedLabel = new() { Name = "ShortcutSelected", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly Button _change = Command("ShortcutChange", "shortcuts.change");
    private readonly Button _clear = Command("ShortcutClear", "shortcuts.clear");
    private readonly Button _restore = Command("ShortcutRestore", "shortcuts.restore");
    private readonly Button _reset = Command("ShortcutRestoreAll", "shortcuts.restoreAll");
    private readonly Button _apply;
    private Button? _selection;
    private bool _recording;
    private string? SelectedId => _selection?.Tag as string;

    internal ShortcutsWindow(ActionRegistry registry, Menu menu, ShortcutBindings draft, int wheel, bool canSave, Action<ShortcutBindings> apply)
    {
        _registry = registry; _menu = menu; _draft = draft; _wheel = wheel;
        _original = new(draft.Overrides, StringComparer.Ordinal);
        Name = "ShortcutsWindow";
        Width = 740; Height = 680; MinWidth = 480; MinHeight = 460;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        Loc.SetName(_search, "palette.search");
        _apply = Command("ShortcutApply", canSave ? "common.applySave" : "common.applySession");
        _apply.Classes.Add("primary");
        var cancel = Command("ShortcutCancel", "common.cancel");
        _list.Content = _rows;
        var actions = new WrapPanel { Children = { _change, _clear, _restore, _reset } };
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { _apply, cancel } };
        var body = new Grid { RowDefinitions = new("Auto,*,Auto,Auto,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(18) };
        foreach (var control in new Control[] { _search, _list, _selectedLabel, actions, _message, footer })
        { Grid.SetRow(control, body.Children.Count); body.Children.Add(control); }
        Content = body;
        _search.TextChanged += (_, _) => { _list.Offset = default; Filter(); };
        _change.Click += (_, _) => Record(!_recording);
        _clear.Click += (_, _) => { if (SelectedId is { } id) { _draft.Clear(id); Filter(id); } };
        _restore.Click += (_, _) =>
        {
            if (SelectedId is not { } id) return;
            if (_draft.RestoreOne(id) is { } conflict) { ShowConflict(conflict.Key, conflict.Other); return; }
            Filter(id);
        };
        _reset.Click += (_, _) => { _draft.RestoreAll(); Filter(SelectedId); };
        _apply.Click += (_, _) => { apply(_draft); Close(); };
        cancel.Click += (_, _) => Close();
        Opened += (_, _) => _search.Focus();
        Deactivated += (_, _) => { if (_recording) Record(false); };
        AddHandler(KeyDownEvent, OnShortcutKey, RoutingStrategies.Tunnel);
        Refresh();
    }

    private static Button Command(string name, string key)
    {
        var button = new Button { Name = name, Margin = new Thickness(0, 0, 6, 4) };
        Loc.SetKey(button, key);
        return button;
    }

    internal void Refresh()
    {
        Title = L.T("shortcuts.title");
        _search.PlaceholderText = L.T("palette.search");
        Filter(SelectedId);
    }

    private static Grid Row(string command, string gesture)
    {
        var row = new Grid { ColumnDefinitions = new("3*,2*"), ColumnSpacing = 12 };
        var left = new TextBlock { Text = command, TextWrapping = TextWrapping.Wrap };
        var right = new TextBlock { Text = gesture, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(right, 1);
        row.Children.Add(left); row.Children.Add(right);
        return row;
    }

    private void Heading(string key) => _rows.Children.Add(new TextBlock
    {
        Text = L.T(key), FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 8, 4, 4), TextWrapping = TextWrapping.Wrap,
    });

    private void Filter(string? selected = null)
    {
        var paths = MenuPaths(_menu);
        var entries = _registry.Actions.Values.Where(a => ShortcutBindings.Editable(a)
            && (a.IsAvailable() || a.Id.StartsWith("animation.", StringComparison.Ordinal)
                || a.Id is "view.playPause" or "view.previousPage" or "view.nextPage" or "view.slideshowPause" or "view.slideshowStop"))
            .Select(a => new CommandEntry(a.Id, a.DisplayName(), paths.GetValueOrDefault(a.Id, ""), _draft.Display(a.Id), true))
            .ToArray();
        var searching = !string.IsNullOrWhiteSpace(_search.Text);
        var results = searching
            ? CommandSearch.Find(entries.Select(e => e with { Path = e.Path + " " + e.Shortcut }), _search.Text)
            : entries;
        _rows.Children.Clear();
        _selection = null;
        if (results.Count > 0) Heading("shortcuts.viewer");
        Button? first = null;
        foreach (var entry in results)
        {
            var title = paths.GetValueOrDefault(entry.Id, entry.Name);
            var button = new Button
            {
                Tag = entry.Id, Content = Row(title, entry.Shortcut.Length == 0 ? "—" : entry.Shortcut),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                BorderThickness = default, Padding = new Thickness(10, 5),
            };
            AutomationProperties.SetName(button, (title + " " + entry.Shortcut).TrimEnd());
            button.Click += (_, _) => SelectCommand(button);
            button.DoubleTapped += (_, e) => { SelectCommand(button); Record(true); e.Handled = true; };
            first ??= button;
            if (entry.Id == selected) _selection = button;
            _rows.Children.Add(button);
        }
        AddReference();
        if (_rows.Children.Count == 0) Heading("palette.empty");
        SelectCommand(_selection ?? first);
    }

    private void AddReference()
    {
        var query = CommandSearch.Normalize(_search.Text ?? "");
        var heading = "shortcuts.fixed";
        string? visibleHeading = null;
        void Add(string label, string gesture)
        {
            var name = MainWindow.CleanActionName(L.T(label));
            if (query.Length != 0 && !CommandSearch.Normalize($"{L.T(heading)} {name} {gesture}").Contains(query, StringComparison.Ordinal)) return;
            if (visibleHeading != heading) { Heading(heading); visibleHeading = heading; }
            var row = Row(name, gesture);
            row.Margin = new Thickness(10, 4); _rows.Children.Add(row);
        }
        Add("action.exitFullScreen", "Esc");
        Add("shortcuts.cancelDrag", "Esc");
        Add("slide.pause", "Space"); Add("slide.stop", "Esc");
        heading = "shortcuts.editorFixed";
        Add("menu.help.guide", "F1");
        var modifier = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        string Cmd(Key key, KeyModifiers extra = KeyModifiers.None) => ShortcutText.Of(new KeyGesture(key, modifier | extra));
        Add("menu.edit.undo", Cmd(Key.Z)); Add("menu.edit.redo", Cmd(Key.Y) + ", " + Cmd(Key.Z, KeyModifiers.Shift));
        Add("menu.file.saveAs", Cmd(Key.S)); Add("menu.edit.crop", "Enter");
        Add("menu.view.zoomIn", "+, " + Cmd(Key.OemPlus)); Add("menu.view.zoomOut", "−, " + Cmd(Key.OemMinus));
        Add("info.zoomFit", "0, " + Cmd(Key.D0)); Add("menu.view.actualSize", "1, " + Cmd(Key.D1));
        heading = "shortcuts.mouse";
        Add(_wheel is 1 or 2 ? "settings.wheel" + _wheel : "shortcuts.wheelAction", L.T("shortcuts.wheel"));
        Add("shortcuts.wheelAction", L.T("shortcuts.sideButtons"));
        foreach (var gesture in new[] { "ctrlWheel", "click", "drag", "rightClick", "drop" })
            Add($"shortcuts.{gesture}Action", L.T($"shortcuts.{gesture}"));
    }

    private void SelectCommand(Button? button)
    {
        _selection?.Classes.Remove("primary");
        _selection = button;
        _selection?.Classes.Add("primary");
        _selectedLabel.Text = button is null ? "" : AutomationProperties.GetName(button);
        Record(false);
    }

    private void Record(bool active)
    {
        var id = SelectedId;
        _recording = active && id is not null;
        _search.IsEnabled = _list.IsEnabled = !_recording;
        _change.IsEnabled = id is not null;
        _clear.IsEnabled = !_recording && id is not null && _draft[id].Length != 0;
        _restore.IsEnabled = !_recording && id is not null && _draft.Customized(id);
        _reset.IsEnabled = !_recording && _registry.Actions.Keys.Any(_draft.Customized);
        _apply.IsEnabled = !_recording && (_original.Count != _draft.Overrides.Count
            || _original.Any(kv => _draft.Overrides.GetValueOrDefault(kv.Key) != kv.Value));
        _message.Text = L.T(_recording ? "shortcuts.record" : "shortcuts.hint");
        Loc.SetKey(_change, _recording ? "common.cancel" : "shortcuts.change");
        if (_recording) _change.Focus();
    }

    private void ShowConflict(KeyGesture key, string other)
        => _message.Text = L.F("shortcuts.conflict", ShortcutText.Of(key), _registry.Actions[other].DisplayName());

    private void OnShortcutKey(object? sender, KeyEventArgs e)
    {
        if (_recording && SelectedId is { } id)
        {
            e.Handled = true;
            if (e.Key == Key.Escape) { Record(false); return; }
            if (e.Key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            var key = new KeyGesture(e.Key, e.KeyModifiers);
            if (!ShortcutBindings.Allowed(key)) { _message.Text = L.T("shortcuts.reserved"); return; }
            if (_draft.Assign(id, key) is { } other) { ShowConflict(key, other); return; }
            Filter(id);
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Escape or Key.F1) { e.Handled = true; Close(); }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Enter && _search.IsKeyboardFocusWithin)
        { e.Handled = true; Record(true); }
    }
}
