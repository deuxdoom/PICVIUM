using Avalonia.Platform.Storage;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow
{
    private async Task CompareAsync()
    {
        if (_pickerOpen) return; string[] paths;
        if (_selectionPaths is { Length: >= 2 and <= 4 } selection) paths=selection;
        else
        {
            _pickerOpen=true;
            try
            {
                var selected=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title=L.T("compare.pick"),AllowMultiple=true,FileTypeFilter=[await OpenableImagesAsync(), AnyFile] });
                paths=selected.Select(s=>s.TryGetLocalPath()).OfType<string>().Distinct(PathComparer).ToArray();
            }
            finally { _pickerOpen=false; }
        }
        if (_windowClosed || paths.Length==0) return;
        if (paths.Length is < 2 or > 4) { ShowStatus(L.T("compare.pick"),autoDismiss:true); return; }
        var leases=paths.Select(LeaseSource).ToArray();
        try { var window=new CompareWindow(paths); EditorAppearance.Inherit(window,this); await window.ShowDialog(this); }
        finally { foreach (var lease in leases) lease?.Dispose(); }
    }
}
