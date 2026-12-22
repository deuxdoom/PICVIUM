using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Picvium.App.Localization;
using Picvium.Core.Batch;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Imaging;
using Picvium.Imaging.Upscale;

namespace Picvium.App;

internal sealed record BatchJobOptions
{
    internal BatchRunOptions Run { get; init; } = new();
    internal BatchNaming Naming { get; init; } = new();
    internal bool Recursive { get; init; }
    internal bool KeepFolders { get; init; }
}

internal sealed class BatchOptionsWindow : Window
{
    private readonly CancellationTokenSource _lifetime=new();
    internal BatchOptionsWindow(BatchJobOptions options)
    {
        Name = "BatchOptionsWindow"; Title = L.T("batch.advanced"); Width = 520; Height = 640; MinWidth = 440; MinHeight = 400;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background")); Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var body = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        void Label(string key) => body.Children.Add(new TextBlock { Text = key=="batch.nameHelp" ? L.F(key) : L.T(key), TextWrapping = TextWrapping.Wrap });
        CheckBox Flag(string key, bool value)
        { var box = new CheckBox { Content = new TextBlock { Text = L.T(key), TextWrapping = TextWrapping.Wrap }, IsChecked = value }; body.Children.Add(box); return box; }
        Label("batch.namePattern"); var naming = new TextBox { Name = "BatchNamePattern", Text = options.Naming.Template, MaxLength = 240 }; body.Children.Add(naming);
        Label("batch.nameHelp"); var captured = Flag("batch.captureDate", options.Naming.UseCaptureDate);
        var recursive = Flag("batch.recursive", options.Recursive); var folders = Flag("batch.keepFolders", options.KeepFolders);
        folders.Name = "BatchKeepFolders";
        Label("batch.maximumSide"); var side = new NumericUpDown { Name = "BatchMaximumSide", Minimum = 0, Maximum = 65535, Value = options.Run.MaximumSide, FormatString = "0" }; body.Children.Add(side);
        var enlarge = Flag("settings.enlargeSmall", options.Run.Enlarge);
        Label("batch.rotate"); var rotation = new ComboBox { Name = "BatchRotation", ItemsSource = new[] { "0°", "90° ↻", "180°", "90° ↺" }, SelectedIndex = options.Run.QuarterTurns }; body.Children.Add(rotation);
        Label("batch.filter"); var filter = new ComboBox { Name = "BatchResizeFilter", ItemsSource = Enum.GetNames<ResizeFilter>(), SelectedIndex = (int)options.Run.Resampling }; body.Children.Add(filter);
        var metadata = Flag("batch.keepMetadata", options.Run.PreserveMetadata);
        metadata.Name = "BatchKeepMetadata";
        Label("batch.workers"); var workers = new NumericUpDown { Name = "BatchWorkers", Minimum = 1, Maximum = 2, Value = options.Run.Workers, FormatString = "0" }; body.Children.Add(workers);
        var steps = options.Run.Recipe;
        var recipeState = new TextBlock { Text = L.F("recipe.steps", steps.Count), TextWrapping = TextWrapping.Wrap }; body.Children.Add(recipeState);
        var load = new Button { Name = "BatchLoadRecipe", Content = L.T("recipe.load") }; body.Children.Add(load);
        var clear = new Button { Content = L.T("recipe.clear") }; body.Children.Add(clear);
        clear.Click += (_, _) => { steps = []; recipeState.Text = L.F("recipe.steps", 0); };
        load.Click += async (_, _) =>
        {
            load.IsEnabled = false;
            try
            {
                var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L.T("recipe.load"), AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("PICVIUM recipe") { Patterns = ["*.pvrecipe", "*.json"] }] });
                if (selected.FirstOrDefault()?.TryGetLocalPath() is { } path)
                { var recipe=await EditRecipeStorage.LoadAsync(path, _lifetime.Token); if(!_lifetime.IsCancellationRequested) { steps=recipe.Steps; recipeState.Text=L.F("recipe.steps",steps.Count); } }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception ex) { recipeState.Text = L.F("save.failed", "recipe", ex.Message); }
            finally { load.IsEnabled = true; }
        };
        Label("recipe.note");
        var ai = new ComboBox { Name = "BatchAiScale", ItemsSource = new[] { L.T("batch.aiOff"), "AI 2×", "AI 4×", "AI 8×" },
            SelectedIndex = options.Run.AiScale switch { 2 => 1, 4 => 2, 8 => 3, _ => 0 } };
        var model = new ComboBox { Name = "BatchAiModel", ItemsSource = new[] { L.T("upscale.model.photo"), L.T("upscale.model.illustration") }, SelectedIndex = (int)options.Run.AiModel };
        if (AiUpscaler.IsPlatformSupported && AiUpscaler.Support == AiUpscaleSupport.Available)
        { Label("batch.ai"); body.Children.Add(ai); body.Children.Add(model); Label("batch.aiNote"); }
        else ai.SelectedIndex = 0;
        workers.IsEnabled = ai.SelectedIndex == 0;
        ai.SelectionChanged += (_, _) => workers.IsEnabled = ai.SelectedIndex == 0;
        var apply = new Button { Name = "BatchOptionsApply", Content = L.T("common.apply"), IsDefault = true };
        var cancel = new Button { Content = L.T("common.cancel"), IsCancel = true }; cancel.Click += (_, _) => Close(null);
        apply.Click += (_, _) =>
        {
            try
            {
                var result = new BatchJobOptions { Recursive = recursive.IsChecked == true, KeepFolders = folders.IsChecked == true,
                    Naming = new(naming.Text ?? "{name}", captured.IsChecked == true), Run = options.Run with { Recipe = steps.ToArray(),
                        MaximumSide = (int)(side.Value ?? 0), Enlarge = enlarge.IsChecked == true, QuarterTurns = rotation.SelectedIndex,
                        Resampling = (ResizeFilter)filter.SelectedIndex, PreserveMetadata = metadata.IsChecked == true, Workers = (int)(workers.Value ?? 1),
                        AiScale = ai.SelectedIndex switch { 1 => 2, 2 => 4, 3 => 8, _ => 0 }, AiModel = (UpscaleModel)model.SelectedIndex } };
                result.Run.Validate(); _ = result.Naming.Expand("photo.jpg", 1, new()); Close(result);
            }
            catch (ArgumentException ex) { recipeState.Text = ex.Message; }
        };
        var layout = new Grid { RowDefinitions = new("*,Auto") }; layout.Children.Add(new ScrollViewer { Content = body });
        Closed+=(_,_)=>_lifetime.Cancel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
            Margin = new Thickness(20), Children = { apply, cancel } }; Grid.SetRow(buttons, 1); layout.Children.Add(buttons); Content = layout;
    }
}
