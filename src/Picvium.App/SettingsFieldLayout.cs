using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace Picvium.App;

internal static class SettingsFieldLayout
{
    internal static void SizeChoice(ComboBox box, IReadOnlyList<string> labels)
    {
        box.HorizontalAlignment = HorizontalAlignment.Left;
        void MeasureOptions()
        {
            var typeface = new Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch);
            var longest = labels.Select(label => new FormattedText(label, CultureInfo.CurrentUICulture,
                box.FlowDirection, typeface, box.FontSize, box.Foreground).WidthIncludingTrailingWhitespace).DefaultIfEmpty(0).Max();
            box.Width = Math.Clamp(Math.Ceiling(longest) + 56, 124, 320);
        }
        MeasureOptions();
        box.AttachedToVisualTree += (_, _) => MeasureOptions();
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == ComboBox.FontFamilyProperty || e.Property == ComboBox.FontSizeProperty)
                MeasureOptions();
        };
        box.ItemTemplate = new FuncDataTemplate<string>((text, _) => new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = Math.Max(68, box.Width - 56),
        });
    }
}
