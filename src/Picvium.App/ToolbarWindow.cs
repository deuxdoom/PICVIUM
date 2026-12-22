using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.Core.Commands;
using Picvium.Core.Settings;
using Picvium.App.Localization;

namespace Picvium.App;

/// <summary>
/// Toolbar customization: commands on the left, the toolbar on the right, each row shown with its toolbar icon and name.
/// List items stay stable action IDs; they are never shown. Double-click adds or removes.
/// </summary>
internal sealed class ToolbarWindow : Window
{
    private ToolbarWindow(ToolbarSettings current, IReadOnlyList<ActionDescriptor> actions, Func<string, Control?> icon, bool canSave)
    {
        Name = "ToolbarWindow"; Title = L.T("toolbarDialog.title"); Width = 720; Height = 560; MinWidth = 600; MinHeight = 420;
        Icon = WindowIcons.Toolbar;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background")); Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var registry = actions.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var ids = new ObservableCollection<string>(current.CommandIds);
        var template = new FuncDataTemplate<string>((id, _) => id is null ? new Panel() : Row(id, registry, icon));
        var available = new ListBox { Name = "ToolbarAvailable", ItemTemplate = template };
        var chosen = new ListBox { Name = "ToolbarChosen", ItemsSource = ids, ItemTemplate = template };
        var search = new TextBox { Name = "ToolbarSearch", PlaceholderText = L.T("toolbarDialog.search"), Margin = new Thickness(0, 0, 0, 8) };
        // Commands already on the toolbar are not offered again; removing one brings it back.
        void Filter() => available.ItemsSource = actions.Where(a => !ids.Contains(a.Id)
            && a.DisplayName().Contains(search.Text ?? "", StringComparison.CurrentCultureIgnoreCase)).Select(a => a.Id).ToArray();
        search.TextChanged += (_, _) => Filter();
        var labels = new CheckBox { Name = "ToolbarLabels", Content = L.T("toolbarDialog.labels"), IsChecked = current.ShowLabels, Margin = new Thickness(0, 8, 0, 0) };
        var count = new TextBlock { Name = "ToolbarCount", FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom };
        count.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
        var add = Command("ToolbarAdd", "toolbarDialog.add"); var remove = Command("ToolbarRemove", "toolbarDialog.remove");
        var up = Command("ToolbarUp", "toolbarDialog.up"); var down = Command("ToolbarDown", "toolbarDialog.down");
        var separator = Command("ToolbarSeparator", "toolbarDialog.addSeparator");
        void State()
        {
            add.IsEnabled = ids.Count < ToolbarLayout.MaximumItems && available.SelectedItem is string;
            remove.IsEnabled = chosen.SelectedIndex >= 0; up.IsEnabled = chosen.SelectedIndex > 0;
            down.IsEnabled = chosen.SelectedIndex >= 0 && chosen.SelectedIndex < ids.Count - 1; separator.IsEnabled = ids.Count < ToolbarLayout.MaximumItems;
            count.Text = $"{ids.Count}/{ToolbarLayout.MaximumItems}";
        }
        available.SelectionChanged += (_, _) => State(); chosen.SelectionChanged += (_, _) => State();
        ids.CollectionChanged += (_, _) => { Filter(); State(); };
        void Add()
        {
            if (available.SelectedItem is not string id || ids.Contains(id) || ids.Count >= ToolbarLayout.MaximumItems) return;
            var index = available.SelectedIndex;
            ids.Add(id); chosen.SelectedIndex = ids.Count - 1; chosen.ScrollIntoView(id);
            available.SelectedIndex = Math.Min(index, available.ItemCount - 1);
        }
        void Remove() { var index = chosen.SelectedIndex; if (index >= 0) { ids.RemoveAt(index); chosen.SelectedIndex = Math.Min(index, ids.Count - 1); } }
        add.Click += (_, _) => Add(); remove.Click += (_, _) => Remove();
        available.DoubleTapped += (_, _) => Add(); chosen.DoubleTapped += (_, _) => Remove();
        void Move(int delta) { var index = chosen.SelectedIndex; if (index < 0 || index + delta < 0 || index + delta >= ids.Count) return; ids.Move(index, index + delta); chosen.SelectedIndex = index + delta; }
        up.Click += (_, _) => Move(-1); down.Click += (_, _) => Move(1);
        separator.Click += (_, _) => { if (ids.Count < ToolbarLayout.MaximumItems) { var index = chosen.SelectedIndex < 0 ? ids.Count : chosen.SelectedIndex + 1; ids.Insert(index, ToolbarLayout.Separator); chosen.SelectedIndex = index; } };
        var reset = new Button { Name = "ToolbarReset", Content = L.T("toolbarDialog.reset"), HorizontalAlignment = HorizontalAlignment.Left };
        reset.Click += (_, _) => { ids.Clear(); foreach (var id in ToolbarLayout.DefaultIds) ids.Add(id); labels.IsChecked = false; };
        var apply = new Button { Name = "ToolbarApply", Content = L.T(canSave ? "common.applySave" : "common.applySession"), IsDefault = true };
        var cancel = new Button { Name = "ToolbarCancel", Content = L.T("common.cancel"), IsCancel = true };
        apply.Classes.Add("primary");
        apply.Click += (_, _) => Close(current with { CommandIds = Array.AsReadOnly(ids.ToArray()), ShowLabels = labels.IsChecked == true }); cancel.Click += (_, _) => Close(null);

        // Both lists start at the search box and end together; the buttons sit between them.
        var body = new Grid { ColumnDefinitions = new("*,Auto,*"), RowDefinitions = new("Auto,Auto,*,Auto") };
        Place(body, Heading(L.T("toolbarDialog.available")), 0, 0);
        Place(body, search, 1, 0); Place(body, available, 2, 0);
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(count, Dock.Right); heading.Children.Add(count); heading.Children.Add(Heading(L.T("toolbarDialog.order"), margin: false));
        Place(body, heading, 0, 2);
        Place(body, chosen, 1, 2); Grid.SetRowSpan(chosen, 2);
        Place(body, labels, 3, 2);
        var middle = new StackPanel { Spacing = 8, Margin = new Thickness(12, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { add, remove, new Border { Height = 8 }, up, down, new Border { Height = 8 }, separator } };
        Place(body, middle, 1, 1); Grid.SetRowSpan(middle, 2);
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(0, 16, 0, 0) }; footer.Children.Add(reset);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { apply, cancel } };
        Grid.SetColumn(buttons, 1); footer.Children.Add(buttons);
        var root = new Grid { RowDefinitions = new("*,Auto"), Margin = new Thickness(20) };
        root.Children.Add(body); Grid.SetRow(footer, 1); root.Children.Add(footer); Content = root;
        Filter(); State(); KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(null); } };
    }

    internal static Task<ToolbarSettings?> ShowAsync(Window owner, ToolbarSettings current, IReadOnlyList<ActionDescriptor> actions,
        Func<string, Control?> icon, bool canSave)
        => new ToolbarWindow(current, actions, icon, canSave).ShowDialog<ToolbarSettings?>(owner);

    private static Button Command(string name, string text)
        => new() { Name = name, Content = L.T(text), MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };

    private static TextBlock Heading(string text, bool margin = true)
        => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = margin ? new Thickness(0, 0, 0, 6) : default, TextTrimming = TextTrimming.CharacterEllipsis };

    private static void Place(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row); Grid.SetColumn(control, column); grid.Children.Add(control);
    }

    // One line per row: the toolbar icon (or an empty slot) and the command name; a separator is drawn as a rule.
    private static Control Row(string id, Dictionary<string, ActionDescriptor> registry, Func<string, Control?> icon)
    {
        if (id == ToolbarLayout.Separator)
        {
            var caption = new TextBlock { Text = L.T("toolbarDialog.separator"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            caption.Bind(TextBlock.ForegroundProperty, caption.GetResourceObservable("TextSecondary"));
            var rule = new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Center };
            rule.Bind(Shape.FillProperty, rule.GetResourceObservable("Border"));
            var line = new DockPanel { Height = 24, Margin = new Thickness(28, 0, 4, 0) };
            DockPanel.SetDock(caption, Dock.Left); line.Children.Add(caption); line.Children.Add(rule);
            return line;
        }
        var name = registry.TryGetValue(id, out var action) ? action.DisplayName().TrimEnd('.', '…', ' ') : L.T("toolbarDialog.unknown");
        var slot = new Panel { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        if (icon(id) is { } glyph) slot.Children.Add(glyph);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = 24, Children =
        {
            slot, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
        }};
    }
}
