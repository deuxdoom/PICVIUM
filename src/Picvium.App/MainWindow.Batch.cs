namespace Picvium.App;

public partial class MainWindow
{
    private async Task BatchConvertAsync()
    {
        if (!await ConfirmQuickTransitionAsync() || _windowClosed) return;
        using var lease = _shownPath is { } source ? LeaseSource(source) : null;
        await new BatchConvertWindow(_shownPath is { } path ? [path] : [], PreferredQuality, PreferredEncoding).ShowDialog(this);
    }
}
