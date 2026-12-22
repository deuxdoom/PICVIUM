using System.Diagnostics;
using Avalonia.Controls;
using Picvium.App.Localization;

namespace Picvium.App.Diagnostics;

internal static class CrashNotice
{
    internal static async Task ShowPreviousCrashAsync(Window owner, CrashDiagnostics diagnostics)
    {
        try
        {
            var notice = await diagnostics.ReadPreviousCrashAsync();
            if (notice is null || !owner.IsVisible) return;
            await ChoiceDialog.ShowAsync(owner, L.T("diagnostics.crashTitle"),
                L.F("diagnostics.crashMessage", diagnostics.LogsDirectory), [L.T("common.ok")], 0, 0);
            await diagnostics.AcknowledgeAsync(notice);
        }
        catch (Exception ex) { Trace.TraceWarning($"Previous crash notice: {ex}"); }
    }
}
