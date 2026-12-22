using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Picvium.App;

namespace Picvium.App.Tests;

public sealed class ViewerLifetimeTests
{
    [Fact]
    public Task SourceOverwriteAsksOnceAndAConfirmedPickerResultDoesNotAskAgain()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-overwrite-confirm-").FullName;
            var source = Path.Combine(folder, "source.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
            var before = SHA256.HashData(File.ReadAllBytes(source));
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, source);
                var unconfirmed = window.SaveToAsync(source);
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await ViewerUi.Settle();
                var dialog = window.OwnedWindows.Single();
                ViewerUi.Click(dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ChoiceButton1"));
                Assert.False(await unconfirmed);
                Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(source)));
                Assert.True(await window.SaveToAsync(source, sourceOverwriteConfirmed: true));
                Assert.Empty(window.OwnedWindows);
                Assert.Equal("source.bmp", ViewerUi.Control<TextBlock>(window, "FileNameText").Text);
            }
            finally { window.Close(); Directory.Delete(folder, recursive: true); }
            return 0;
        });

    [Fact]
    public Task ClosingCancelsPendingImageDecode()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            var slot = (SemaphoreSlim)typeof(MainWindow).GetField("ViewerDecodeSlot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            await slot.WaitAsync(TestContext.Current.CancellationToken);
            var held = true;
            try
            {
                var opening = ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                var request = ViewerUi.Field<CancellationTokenSource>(window, "_openRequest");
                var token = request.Token;
                window.Close();
                Assert.True(token.IsCancellationRequested);
                slot.Release(); held = false;
                await opening;
                Assert.Null(ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest"));
                Assert.Null(ViewerUi.Control<Image>(window, "Viewer").Source);
            }
            finally { if (held) slot.Release(); window.Close(); }
            return 0;
        });

    [Fact]
    public Task ClosedViewerDoesNotStartAnotherDecode()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            window.Close();
            await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
            Assert.Null(ViewerUi.Control<Image>(window, "Viewer").Source);
            return 0;
        });

    [Fact]
    public Task ClosingDuringSaveDoesNotReopenTheSavedImage()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-save-lifetime-").FullName;
            var source = Path.Combine(folder, "source.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
            var before = SHA256.HashData(File.ReadAllBytes(source));
            var window = ViewerUi.Show(1000, 700);
            try
            {
                await ViewerUi.Open(window, source);
                var saving = window.SaveToAsync(Path.Combine(folder, "output.png"));
                window.Close();
                await saving;
                Assert.Null(ViewerUi.Control<Image>(window, "Viewer").Source);
                Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(source)));
                Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            }
            finally { window.Close(); Directory.Delete(folder, true); }
            return 0;
        });

    [Fact]
    public Task ClosingCancelsFolderEnumeration()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            var opening = window.OpenFolderAsync(Path.GetDirectoryName(ViewerUi.Fixture("pillow.bmp"))!);
            var request = (CancellationTokenSource)typeof(MainWindow).GetField("_folderRequest", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var token = request.Token;
            window.Close();
            Assert.True(token.IsCancellationRequested);
            await opening;
            Assert.Null(ViewerUi.Control<Image>(window, "Viewer").Source);
            return 0;
        });

    [Fact]
    public Task SavePreventsConcurrentEditsAndANewOpenSupersedesItsDisplayResult()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-save-supersede-").FullName;
            var source = Path.Combine(folder, "source.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
            var before = SHA256.HashData(File.ReadAllBytes(source));
            var window = ViewerUi.Show(1000, 700);
            try
            {
                await ViewerUi.Open(window, source);
                var saving = window.SaveToAsync(Path.Combine(folder, "output.png"));
                Assert.False(window.Actions.CanExecute("edit.rotateCw"));
                Assert.False(window.Actions.CanExecute("file.saveAs"));
                await ViewerUi.Open(window, ViewerUi.Fixture("hand.pict"));
                await saving;
                Assert.Equal("hand.pict", ViewerUi.Control<TextBlock>(window, "FileNameText").Text);
                Assert.True(window.Actions.CanExecute("edit.rotateCw"));
                Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(source)));
                Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            }
            finally { window.Close(); Directory.Delete(folder, true); }
            return 0;
        });
}
