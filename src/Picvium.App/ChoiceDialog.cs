using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Picvium.App;

/// <summary>
/// A small modal question with buttons (Avalonia has no message box). The result is the clicked button's index,
/// or <c>cancelIndex</c> when the dialog is closed with Esc or the window's close button.
/// </summary>
internal sealed class ChoiceDialog : Window
{
    private readonly int _cancelIndex;

    private ChoiceDialog(string title, string message, IReadOnlyList<string> buttons, int defaultIndex, int cancelIndex)
    {
        _cancelIndex = cancelIndex;
        Name = "ChoiceDialog";
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = 360;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var button = new Button { Name = $"ChoiceButton{i}", Content = buttons[i], MinWidth = 88, IsDefault = i == defaultIndex };
            button.Click += (_, _) => Close(index);
            row.Children.Add(button);
        }
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 20,
            Children =
            {
                new TextBlock { Name = "ChoiceMessage", Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
                row,
            },
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(_cancelIndex);
            }
        };
    }

    public static async Task<int> ShowAsync(Window owner, string title, string message, IReadOnlyList<string> buttons,
        int defaultIndex, int cancelIndex)
    {
        var dialog = new ChoiceDialog(title, message, buttons, defaultIndex, cancelIndex);
        EditorAppearance.Inherit(dialog, owner);
        var result = await dialog.ShowDialog<int?>(owner);
        return result ?? cancelIndex;
    }
}
