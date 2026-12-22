using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;

namespace Picvium.App;

internal sealed class FileTextDialog : Window
{
    private FileTextDialog(string title, string label, string initial, IReadOnlyList<string>? suggestions)
    {
        Name = "FileTextDialog"; Title = title; Width = 500; MinWidth = 360; MaxHeight = 480;
        SizeToContent = SizeToContent.Height; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background")); Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var input = new TextBox { Name = "FileTextInput", Text = initial };
        var body = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }); body.Children.Add(input);
        if (suggestions is { Count: > 0 })
        {
            var recent = new ComboBox { Name = "FileTextSuggestions", ItemsSource = suggestions, HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((text, _) => new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 }),
                PlaceholderText = L.T("files.recentDestinations") };
            recent.SelectionChanged += (_, _) => { if (recent.SelectedItem is string path) input.Text = path; };
            body.Children.Add(recent);
        }
        var apply = new Button { Name = "FileTextApply", Content = L.T("common.apply"), IsDefault = true, MinWidth = 88 };
        var cancel = new Button { Content = L.T("common.cancel"), IsCancel = true, MinWidth = 88 };
        apply.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) Close(input.Text); };
        cancel.Click += (_, _) => Close(null);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { apply, cancel } });
        Content = body; Opened += (_, _) => { input.Focus(); input.SelectAll(); };
    }
    internal static Task<string?> ShowAsync(Window owner, string title, string label, string initial, IReadOnlyList<string>? suggestions = null)
    {
        var dialog = new FileTextDialog(title, label, initial, suggestions); EditorAppearance.Inherit(dialog, owner);
        return dialog.ShowDialog<string?>(owner);
    }
}
