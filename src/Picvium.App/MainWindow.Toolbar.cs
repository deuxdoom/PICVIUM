using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Picvium.Core.Commands;
using Path = Avalonia.Controls.Shapes.Path;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow
{
    private readonly Dictionary<string, Control> _toolbarControls = [];
    private readonly Dictionary<Button, Control> _toolbarIcons = [];
    private readonly Dictionary<Button, TextBlock> _toolbarLabels = [];
    private readonly List<(string Id, Border Host)> _toolbarEntries = [];
    private IReadOnlyList<string> _overflowIds = [];
    private bool _toolbarReady, _toolbarUpdating;
    private bool AnyCommandMenuOpen => MainMenu.IsOpen || ViewerContextMenu.IsOpen
        || ToolbarOverflowButton.ContextMenu?.IsOpen == true || ToolBarHost.ContextMenu?.IsOpen == true;

    private void InitializeToolbar()
    {
        foreach (var (control, id) in _actionControls.Where(pair => pair.Key.GetLogicalAncestors().Contains(ToolBarHost)))
            if (control != ToolbarCustomizeButton) _toolbarControls.Add(id, control);
        foreach (var child in PageControls.Children.ToArray()) if (child != PagePosition) PageControls.Children.Remove(child);
        ToolbarItems.Children.Clear();
        Grid.SetColumn(PageControls, 1); ToolbarLayoutHost.Children.Add(PageControls);
        PageControls.Margin = new Thickness(6, 0, 0, 0);
        AddToolbarButton("file.openFolder", "FolderOpenButton", "FolderOpenOutlineGeometry", "FolderOpenFillGeometry", "FolderIconFill");
        AddToolbarButton("app.settings", "PreferencesButton", "SettingsOutlineGeometry", "SettingsFillGeometry", "SettingsIconFill");
        AddToolbarButton("ai.upscale", "AiUpscaleButton", "AiUpscaleOutlineGeometry", "AiUpscaleFillGeometry", "AiUpscaleIconFill");
        AddToolbarButton("batch.convert", "BatchConvertButton", "BatchConvertOutlineGeometry", "BatchConvertFillGeometry", "BatchConvertIconFill");
        AddToolbarButton("view.thumbnails", "ThumbnailsButton", "ThumbnailsOutlineGeometry", "ThumbnailsFillGeometry", "ThumbnailsIconFill");
        AddToolbarButton("edit.mosaic", "MosaicButton", "MosaicOutlineGeometry", "MosaicFillGeometry", "MosaicIconFill");
        foreach (var button in _toolbarControls.Values.OfType<Button>())
            if (button.Content is Control icon) _toolbarIcons.Add(button, icon);
        var overflow = new ContextMenu { Placement = PlacementMode.Bottom };
        overflow.Opening += (_, _) => PopulateToolbarMenu(overflow, _overflowIds);
        ToolbarOverflowButton.ContextMenu = overflow;
        var context = new ContextMenu();
        context.Opening += (_, _) => PopulateToolbarMenu(context, []);
        ToolBarHost.ContextMenu = context;
        ToolbarLayoutHost.SizeChanged += (_, _) => UpdateToolbarLayout();
        _toolbarReady = true;
        ApplyToolbar();
    }

    private void AddToolbarButton(string id, string name, string outline, string? fill = null, string? color = null)
    {
        var icon = new Panel { Width = 20, Height = 20 };
        if (fill is not null)
        {
            var layer = new Path { Data = (Geometry?)this.FindResource(fill) };
            layer.Bind(Shape.FillProperty, this.GetResourceObservable(color!)); icon.Children.Add(layer);
        }
        var stroke = new Path { Data = (Geometry?)this.FindResource(outline), StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
        stroke.Bind(Shape.StrokeProperty, this.GetResourceObservable("TextPrimary")); icon.Children.Add(stroke);
        var button = new Button { Name = name, Content = icon, Tag = id };
        button.Classes.Add("tool"); button.Click += OnActionClick;
        Avalonia.Automation.AutomationProperties.SetName(button, Actions.Actions[id].DisplayName());
        _actionControls.Add(button, id); _toolbarControls.Add(id, button);
    }

    private void ApplyToolbar()
    {
        if (!_toolbarReady) return;
        foreach (var (_, host) in _toolbarEntries) host.Child = null;
        ToolbarItems.Children.Clear(); _toolbarEntries.Clear(); _toolbarLabels.Clear();
        foreach (var (button, icon) in _toolbarIcons)
        {
            // Detach the icon from a previous label wrapper; an icon panel itself (built-in or themed) is never emptied.
            if (button.Content is Panel previous && previous != icon && !_builtinIcons.ContainsValue(previous)) previous.Children.Clear();
            if (_preferences.Toolbar.ShowLabels)
            {
                button.Content = null;
                var label = new TextBlock { Text = Actions.Actions[(string)button.Tag!].DisplayName(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { icon, label } };
                _toolbarLabels.Add(button, label); button.Width = double.NaN; button.MinWidth = 32; button.Padding = new Thickness(6, 0);
            }
            else { button.Content = icon; button.Width = 32; button.MinWidth = 0; button.Padding = new Thickness(0); }
        }
        foreach (var id in _preferences.Toolbar.CommandIds.Where(id => id != ToolbarLayout.Separator && !_toolbarControls.ContainsKey(id)).Distinct())
            Trace.TraceWarning($"Unknown or unsupported toolbar action ignored: {id}");
        foreach (var id in ToolbarLayout.Resolve(_preferences.Toolbar.CommandIds, _toolbarControls.Keys))
        {
            Control control;
            if (id == ToolbarLayout.Separator)
            {
                var separator = new Rectangle { Width = 1, Height = 20, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center };
                separator.Bind(Shape.FillProperty, this.GetResourceObservable("Border")); control = separator;
            }
            else control = _toolbarControls[id];
            var host = new Border { Child = control, VerticalAlignment = VerticalAlignment.Center };
            _toolbarEntries.Add((id, host)); ToolbarItems.Children.Add(host);
        }
        RefreshActionControls();
    }

    private void UpdateToolbarLayout()
    {
        if (!_toolbarReady || _toolbarUpdating) return;
        _toolbarUpdating = true;
        try
        {
            foreach (var (button, label) in _toolbarLabels) label.Text = Actions.Actions[(string)button.Tag!].DisplayName();
            foreach (var (id, control) in _toolbarControls)
            {
                var action = Actions.Actions[id];
                var name = action.DisplayName();
                ToolTip.SetTip(control, ToolbarTip(action, name));
                Avalonia.Automation.AutomationProperties.SetName(control, name);
            }
            var active = new List<(string Id, Border Host)>();
            foreach (var entry in _toolbarEntries)
            {
                entry.Host.IsVisible = false;
                if (entry.Id == ToolbarLayout.Separator)
                { if (active.Count > 0 && active[^1].Id != ToolbarLayout.Separator) active.Add(entry); }
                else if (Actions.Actions[entry.Id].IsAvailable()) active.Add(entry);
            }
            if (active.Count > 0 && active[^1].Id == ToolbarLayout.Separator) active.RemoveAt(active.Count - 1);
            foreach (var (_, host) in active) { host.IsVisible = true; host.Measure(new Size(double.PositiveInfinity, 32)); }
            PageControls.Measure(new Size(double.PositiveInfinity, 32));
            var available = Math.Max(0, ToolbarLayoutHost.Bounds.Width - 36 - (PageControls.IsVisible ? PageControls.DesiredSize.Width : 0));
            var total = active.Sum(e => e.Host.DesiredSize.Width) + Math.Max(0, active.Count - 1) * ToolbarItems.Spacing;
            var overflow = total > available;
            if (overflow) available = Math.Max(0, available - 36);
            var used = 0d; var cut = active.Count;
            for (var i = 0; i < active.Count; i++)
            {
                var width = active[i].Host.DesiredSize.Width + (i > 0 ? ToolbarItems.Spacing : 0);
                if (used + width > available + 0.1) { cut = i; break; }
                used += width;
            }
            if (cut > 0 && active[cut - 1].Id == ToolbarLayout.Separator) cut--;
            for (var i = cut; i < active.Count; i++) active[i].Host.IsVisible = false;
            _overflowIds = ToolbarLayout.Resolve(active.Skip(cut).Select(e => e.Id), _toolbarControls.Keys);
            ToolbarOverflowButton.IsVisible = _overflowIds.Count > 0;
            foreach (var menu in new[] { ToolbarOverflowButton.ContextMenu, ToolBarHost.ContextMenu })
                if (menu is { IsOpen: true }) foreach (var item in menu.Items.OfType<MenuItem>()) UpdateToolbarMenuItem(item);
        }
        finally { _toolbarUpdating = false; }
    }

    private void PopulateToolbarMenu(ContextMenu menu, IReadOnlyList<string> ids)
    {
        menu.Items.Clear();
        foreach (var id in ids)
        {
            if (id == ToolbarLayout.Separator) { menu.Items.Add(new Separator()); continue; }
            var action = Actions.Actions[id];
            var item = new MenuItem { Header = action.DisplayName(), Tag = id, InputGesture = _actionGestures[id].FirstOrDefault() };
            if (action.IsChecked is not null) item.ToggleType = MenuItemToggleType.CheckBox;
            item.Click += OnActionClick; UpdateToolbarMenuItem(item); menu.Items.Add(item);
        }
        if (ids.Count > 0) menu.Items.Add(new Separator());
        var customize = Loc.Bind(new MenuItem { Tag = "app.customizeToolbar" }, MenuItem.HeaderProperty, "toolbar.customizeMenu");
        customize.Click += OnActionClick; UpdateToolbarMenuItem(customize); menu.Items.Add(customize);
    }

    private void UpdateToolbarMenuItem(MenuItem item)
    {
        if (item.Tag is not string id) return;
        item.InputGesture = _actionGestures[id].FirstOrDefault();
        item.IsEnabled = !_preferencesClosing && Actions.CanExecute(id);
        if (Actions.Actions[id].IsChecked is { } check) item.IsChecked = check() == true;
    }

    private void OnToolbarOverflow(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ToolbarOverflowButton.ContextMenu is not { } menu) return;
        PopulateToolbarMenu(menu, _overflowIds);
        menu.Open(ToolbarOverflowButton);
    }

    // Function name and its first shortcut as a key cap ("Zoom Out  [-]"); rebuilt only when the text changes.
    private readonly Dictionary<string, (string Text, Control Tip)> _toolbarTips = new(StringComparer.Ordinal);

    private Control ToolbarTip(ActionDescriptor action, string name)
    {
        name = name.TrimEnd('.', '…', ' ');
        var shortcut = _actionGestures[action.Id].FirstOrDefault() is { } first ? ShortcutText.Of(first) : null;
        var text = shortcut is null ? name : $"{name} ({shortcut})";
        if (_toolbarTips.TryGetValue(action.Id, out var cached) && cached.Text == text) return cached.Tip;
        var tip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tip.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        if (shortcut is not null)
        {
            var key = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(6, 1),
                Child = new TextBlock { Text = shortcut, FontSize = 11, VerticalAlignment = VerticalAlignment.Center } };
            key.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Border"));
            key.Bind(Border.BackgroundProperty, this.GetResourceObservable("Background"));
            tip.Children.Add(key);
        }
        Avalonia.Automation.AutomationProperties.SetName(tip, text);
        _toolbarTips[action.Id] = (text, tip);
        return tip;
    }

    // A separate copy of a toolbar button's icon (same geometry and current brushes) for the customization list.
    private Control? ToolbarIconCopy(string id)
    {
        if (!_toolbarControls.TryGetValue(id, out var control) || control is not Button button
            || !_toolbarIcons.TryGetValue(button, out var icon)) return null;
        if (icon is Image themed) return ThemeIcon((Avalonia.Media.Imaging.Bitmap)themed.Source!); // icon theme bitmap (shared)
        if (icon is Path single)
            return new Path { Data = single.Data, Width = single.Width, Height = single.Height, Stroke = single.Stroke,
                StrokeThickness = single.StrokeThickness, StrokeLineCap = single.StrokeLineCap, StrokeJoin = single.StrokeJoin };
        if (icon is not Panel source) return null;
        var copy = new Panel { Width = source.Width, Height = source.Height };
        foreach (var path in source.Children.OfType<Path>())
            copy.Children.Add(new Path { Data = path.Data, Fill = path.Fill, Stroke = path.Stroke, StrokeThickness = path.StrokeThickness,
                StrokeLineCap = path.StrokeLineCap, StrokeJoin = path.StrokeJoin });
        return copy;
    }

    private async Task ShowToolbarCustomizationAsync()
    {
        var supported = _toolbarControls.Keys.Select(id => Actions.Actions[id]).ToArray();
        var result = await ToolbarWindow.ShowAsync(this, _preferences.Toolbar, supported, ToolbarIconCopy, _preferencesCanSave);
        if (result is null) return;
        _preferences = _preferences with { Toolbar = result }; _preferencesDirty = true;
        ApplyToolbar();
        if (_preferencesStore is not null && _preferencesCanSave) await PersistPreferencesAsync();
    }
}
