using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Commands;

namespace Picvium.App;

/// <summary>
/// app.commandPalette (T2-03c, Ctrl+Shift+P): finds any registered command by its name, menu path, ID or Korean
/// initial consonants and runs it through the same registry as the menus, toolbar and keys. Returns the chosen ID.
/// </summary>
internal sealed class CommandPaletteWindow : Window
{
    private readonly IReadOnlyList<CommandEntry> _commands;
    private readonly TextBox _search;
    private readonly ListBox _results;
    private readonly TextBlock _empty;

    private CommandPaletteWindow(IReadOnlyList<CommandEntry> commands)
    {
        _commands = commands;
        Name = "CommandPaletteWindow"; Title = L.T("palette.title");
        Icon = WindowIcons.Search;
        Width = 560; Height = 440; MinWidth = 420; MinHeight = 300;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        _search = new TextBox { Name = "PaletteSearch", PlaceholderText = L.T("palette.search"), MaxLength = CommandSearch.MaximumQueryLength };
        _results = new ListBox { Name = "PaletteResults", ItemTemplate = new FuncDataTemplate<CommandEntry>((entry, _) => Row(entry)) };
        _empty = new TextBlock { Name = "PaletteEmpty", Text = L.T("palette.empty"), IsVisible = false, Margin = new Thickness(4, 8), Opacity = 0.75 };
        var hint = new TextBlock { Text = L.T("palette.hint"), FontSize = 12, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto"), Margin = new Thickness(16) };
        layout.Children.Add(_search);
        var list = new Panel { Margin = new Thickness(0, 8, 0, 0), Children = { _results, _empty } };
        Grid.SetRow(list, 1); layout.Children.Add(list);
        Grid.SetRow(hint, 2); layout.Children.Add(hint);
        Content = layout;
        _search.TextChanged += (_, _) => Filter();
        _results.DoubleTapped += (_, _) => Run();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => _search.Focus();
        Filter();
    }

    public static Task<string?> ShowAsync(Window owner, IReadOnlyList<CommandEntry> commands)
        => new CommandPaletteWindow(commands).ShowDialog<string?>(owner);

    private static Control Row(CommandEntry? entry)
    {
        if (entry is null) return new Panel(); // templates are also built for recycled, empty containers
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(2, 2), Opacity = entry.Enabled ? 1 : 0.5 };
        var names = new StackPanel { Spacing = 1 };
        names.Children.Add(new TextBlock { Text = entry.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = entry.Enabled ? entry.Path : $"{entry.Path} · {L.T("palette.disabled")}";
        if (detail.Length > 0) names.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
        grid.Children.Add(names);
        var shortcut = new TextBlock { Text = entry.Shortcut, FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) };
        Grid.SetColumn(shortcut, 1); grid.Children.Add(shortcut);
        return grid;
    }

    private void Filter()
    {
        var found = CommandSearch.Find(_commands, _search.Text);
        _results.ItemsSource = found;
        _results.SelectedIndex = found.Count > 0 ? 0 : -1;
        _empty.IsVisible = found.Count == 0;
    }

    private void Run()
    {
        if (_results.SelectedItem is CommandEntry { Enabled: true } entry) Close(entry.Id);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var count = _results.ItemCount;
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; Close(null); break;
            case Key.Enter: e.Handled = true; Run(); break;
            case Key.Down when count > 0:
                e.Handled = true; _results.SelectedIndex = Math.Min(count - 1, _results.SelectedIndex + 1); _results.ScrollIntoView(_results.SelectedIndex); break;
            case Key.Up when count > 0:
                e.Handled = true; _results.SelectedIndex = Math.Max(0, _results.SelectedIndex - 1); _results.ScrollIntoView(_results.SelectedIndex); break;
        }
    }
}
