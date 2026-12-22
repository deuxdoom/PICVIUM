using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Picvium.App.Localization;
using Picvium.Core.Batch;
using Picvium.Imaging.Batch;

namespace Picvium.App;

internal sealed partial class BatchConvertWindow
{
    private BatchJobOptions _job = new();
    private CancellationTokenSource? _planRequest;
    private Button? _advanced, _addFolder;
    private readonly Dictionary<string, string> _folderRoots = new(BatchPlan.PathComparer);
    private CancellationTokenSource? _scanRequest;
    private Control BuildBatchAdvancedButtons()
    {
        _advanced = Button("BatchAdvanced", "batch.advanced"); _addFolder = Button("BatchAddFolder", "batch.addFolder");
        _advanced.Click += async (_, _) =>
        {
            if (_running is not null || _picker) return;
            var dialog = new BatchOptionsWindow(_job); EditorAppearance.Inherit(dialog, this);
            if (await dialog.ShowDialog<BatchJobOptions?>(this) is { } options) { _job = options; Changed(); }
        };
        _addFolder.Click += async (_, _) =>
        {
            if (_running is not null || _picker) return;
            _picker = true; UpdateControls();
            try
            {
                var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("batch.addFolder"), AllowMultiple = false });
                if (selected.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                var recursive = _job.Recursive; var output = _output.Text;
                using var scan = new CancellationTokenSource(); _scanRequest = scan; UpdateControls();
                var files = await Task.Run(() => BatchSources.Enumerate([path], recursive, output, scan.Token), scan.Token);
                scan.Token.ThrowIfCancellationRequested();
                if (!_closed && files.Count > 0) AddSources(files, path);
            }
            catch (OperationCanceledException) { if (!_closed) ReportInputError(L.T("batch.cancelled")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { ReportInputError(ex.Message); }
            finally { _scanRequest = null; _picker = false; if (!_closed) UpdateControls(); }
        };
        var panel = new WrapPanel();
        foreach (var button in new[] { _add, _remove, _addFolder, _advanced }) { button.Margin = new Thickness(0, 0, 8, 4); panel.Children.Add(button); }
        return panel;
    }
    private void UpdateBatchWarnings()
    {
        var format = Format;
        _policy.Text = L.T(_job.Run.PreserveMetadata ? "batch.warningKeep" : "batch.warning");
        _warning.Text = format.Extension == "jpg" ? L.T("batch.jpegWarning") : format.HasQuality ? L.T("batch.lossyWarning") : "";
    }
    private async void RefreshAdvancedPlan()
    {
        _planRequest?.Cancel(); var request = new CancellationTokenSource(); _planRequest = request;
        var sources = _sources.ToArray(); var output = _output.Text ?? ""; var format = Format; var job = _job;
        _plan = null; _preview.Text = L.T(sources.Length == 0 ? "batch.empty" : "batch.planning");
        ToolTip.SetTip(_preview, null); UpdateBatchWarnings();
        try
        {
            if (sources.Length == 0) return;
            await Task.Delay(100, request.Token);
            var folders = job.KeepFolders
                ? sources.Select(path => _folderRoots.GetValueOrDefault(path) ?? Path.GetDirectoryName(path)!)
                    .Distinct(BatchPlan.PathComparer).ToArray() : null;
            var plan = await Task.Run(() => BatchSources.Plan(sources, output, format.Extension, job.Naming,
                folders is null ? null : CommonFolder(folders), request.Token), request.Token);
            if (_closed || request.IsCancellationRequested || _planRequest != request) return;
            _plan = plan; _preview.Text = L.F("batch.preview", plan.Items.Count); ToolTip.SetTip(_preview, plan.Items[0].Target);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { if (!_closed && _planRequest == request) { _preview.Text = L.T("batch.invalid"); ToolTip.SetTip(_preview, ex.Message); } }
        finally
        {
            if (_planRequest == request) { _planRequest = null; if (!_closed) { RefreshRows(); UpdateControls(); } }
            request.Dispose();
        }
    }
    // A drive root already ends in a separator. Path.GetRelativePath handles that and distinct roots.
    // Only preserving subfolders needs a common root. Flattened jobs may freely mix drives.
    private static string CommonFolder(string[] folders)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folders[0]));
        foreach (var folder in folders)
        {
            while (true)
            {
                var relative = Path.GetRelativePath(root, folder);
                if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) break;
                root = Path.GetDirectoryName(root) ?? throw new ArgumentException("Selected files have no common source folder.");
            }
        }
        return root;
    }
}
