using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Picvium.App;

/// <summary>Text copies started by a button or command. Another program can hold the clipboard, which must not end the app.</summary>
internal static class ClipboardText
{
    internal static async Task<bool> TryCopyAsync(TopLevel owner, string text)
    {
        try
        {
            if (owner.Clipboard is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Clipboard text copy failed: {ex}");
            return false;
        }
    }
}
