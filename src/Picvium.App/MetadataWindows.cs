using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Imaging;

namespace Picvium.App;

internal sealed class MetadataTagsWindow : Window
{
    internal MetadataTagsWindow(IReadOnlyList<MetadataTag> tags)
    {
        Name = "MetadataTagsWindow"; Title = L.T("meta.allTags"); Width = 720; Height = 560; MinWidth = 400; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Bind(BackgroundProperty, this.GetResourceObservable("Background")); Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var search = new TextBox { Name = "TagsSearch", PlaceholderText = L.T("meta.search") };
        var text = new TextBox { Name = "TagsText", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        string Current() => string.Join(Environment.NewLine, tags.Where(t => $"{t.Group} {t.Name} {t.Value}".Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase)).Select(t => $"[{t.Group}] {t.Name}: {t.Value}"));
        text.Text = Current(); search.TextChanged += (_, _) => text.Text = Current();
        var copy = new Button { Name = "TagsCopy", Content = L.T("meta.copyTags") };
        var result = new TextBlock { Name = "TagsStatus", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetLiveSetting(result, Avalonia.Automation.AutomationLiveSetting.Polite);
        copy.Click += async (_, _) => result.Text = L.T(await ClipboardText.TryCopyAsync(this, text.Text ?? "") ? "clipboard.copied" : "clipboard.failed");
        var close = new Button { Content = L.T("common.close"), IsCancel = true }; close.Click += (_, _) => Close();
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 12 };
        layout.Children.Add(search); Grid.SetRow(text, 1); layout.Children.Add(text);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { copy, close } };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Children = { result, buttons } };
        Grid.SetColumn(buttons, 1); Grid.SetRow(footer, 2); layout.Children.Add(footer); Content = layout;
    }
}

internal sealed record MetadataChanges(int Rating, IReadOnlyList<string> Keywords);
internal sealed class MetadataEditWindow : Window
{
    internal MetadataEditWindow(DescriptiveMetadata? metadata)
    {
        Name = "MetadataEditWindow"; Title = L.T("meta.edit"); Width = 500; MinWidth = 380; Height = 400; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Bind(BackgroundProperty, this.GetResourceObservable("Background")); Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var body = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = L.T("meta.ratingHelp"), TextWrapping = TextWrapping.Wrap });
        var rating = new NumericUpDown { Name = "MetadataRating", Minimum = -1, Maximum = 5, Increment = 1, FormatString = "0", Value = metadata?.Rating ?? 0 }; body.Children.Add(rating);
        body.Children.Add(new TextBlock { Text = L.T("meta.keywordsHelp"), TextWrapping = TextWrapping.Wrap });
        var keywords = new TextBox { Name = "MetadataKeywords", AcceptsReturn = true, MinHeight = 100, MaxHeight = 140, Text = string.Join(Environment.NewLine, metadata?.Keywords ?? []), MaxLength = 51200 }; body.Children.Add(keywords);
        var invalid = new TextBlock { Name = "MetadataKeywordsError", TextWrapping = TextWrapping.Wrap, IsVisible = false };
        invalid.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("DangerText")); body.Children.Add(invalid);
        keywords.TextChanged += (_, _) => invalid.IsVisible = false;
        body.Children.Add(new TextBlock { Text = L.T("meta.writeFormats"), TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        var apply = new Button { Name = "MetadataEditApply", Content = L.T("common.apply"), IsDefault = true };
        var cancel = new Button { Content = L.T("common.cancel"), IsCancel = true }; cancel.Click += (_, _) => Close(null);
        apply.Click += (_, _) =>
        {
            var values = (keywords.Text ?? "").Split(['\r','\n','\t'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
            if (values.Length > 100 || values.Any(k => k.Length > 512 || k.Any(char.IsControl)))
            { invalid.Text = L.T("meta.keywordsInvalid"); invalid.IsVisible = true; keywords.Focus(); return; }
            Close(new MetadataChanges((int)(rating.Value ?? 0), values));
        };
        body.Children.Add(new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { apply, cancel } });
        Content = new ScrollViewer { Content = body };
    }
}
