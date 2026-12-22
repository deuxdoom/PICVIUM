using Picvium.App.Platform;
using Picvium.Core.Updates;

namespace Picvium.App.Tests;

public sealed class InstalledUpdateTests
{
    [Fact]
    public async Task ReadinessWaitSurvivesAnInFlightMarkerAndRequiresTheCompleteNonce()
    {
        var folder = Directory.CreateTempSubdirectory("picvium-ready-").FullName;
        try
        {
            var file = Path.Combine(folder, "helper-ready.txt");
            var nonce = Guid.NewGuid().ToString("N"); var token = TestContext.Current.CancellationToken;
            Assert.False(await WindowsUpdateHost.IsReadyAsync(file, nonce, token));
            using (var writing = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Assert.False(await WindowsUpdateHost.IsReadyAsync(file, nonce, token));
            await File.WriteAllTextAsync(file, nonce[..8], token);
            Assert.False(await WindowsUpdateHost.IsReadyAsync(file, nonce, token));
            await File.WriteAllTextAsync(file, nonce, token);
            Assert.True(await WindowsUpdateHost.IsReadyAsync(file, nonce, token));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowsUpdateHost.IsReadyAsync(file, nonce, cancelled.Token));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task RecoveryReportsTheActualRetainedFolderInsteadOfInventingABackupLocation()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Picvium", "updates", Guid.NewGuid().ToString("N"));
        var message = MainWindow.UpdateRecoveryMessage(folder);
        Assert.Contains(folder, message);
        Assert.DoesNotContain("{0}", message);
        Assert.DoesNotContain(".picvium-update", message);
        // Only this corrected message is checked after the final UI sweep; no repeated window/language sweep.
        foreach (var language in Picvium.Core.Localization.Languages.Supported)
        {
            var catalog = await Picvium.Core.Localization.LanguageCatalog.LoadAsync(
                Picvium.App.Localization.LanguageService.LanguageDirectory, language.Code,
                Picvium.App.Localization.Strings.Localizer.Source.Strings, [], TestContext.Current.CancellationToken);
            var text = string.Format(System.Globalization.CultureInfo.InvariantCulture, catalog.Strings["update.recovery"], folder);
            Assert.Contains(folder, text);
            Assert.DoesNotContain("{0}", text);
            Assert.DoesNotContain(".picvium-update", text);
        }
    }
    [Fact]
    public Task UpdateCannotBypassAnOpenEditorOrItsUnsavedDraft() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show(); EditorWindow? editor = null;
        try
        {
            await ViewerUi.Open(owner, ViewerUi.Fixture("pillow.bmp"));
            editor = await EditorWindowTests.Open(owner);
            await EditorWindowTests.Select(editor, "Brightness");
            EditorWindowTests.Find<Avalonia.Controls.NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
            var show = (Task)typeof(MainWindow).GetMethod("ShowUpdatesAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(owner, null)!;
            await show;
            Assert.True(editor.IsVisible);
            Assert.DoesNotContain(owner.OwnedWindows, w => w is UpdateWindow);
        }
        finally { if (editor is not null) await EditorWindowTests.CloseDiscard(editor); owner.Close(); }
        return 0;
    });

    [Theory]
    [InlineData(0, "complete")]
    [InlineData(2, "cancelled")]
    [InlineData(5, "cancelled")]
    [InlineData(3010, "rebootRequired")]
    [InlineData(1, "failed")]
    [InlineData(4, "failed")]
    [InlineData(8, "failed")]
    public void InstallerExitStatesDoNotClaimRollback(int code, string state)
    {
        var result = InstalledUpdateHost.ClassifyExit(code);
        Assert.Equal(state, result.State); Assert.Equal(code, result.ExitCode);
    }

    [Fact]
    public void UpgradeUsesVisibleElevatingWizardAndNeverForcesShutdownOrRestart()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "installed app"));
        var workspace = Path.Combine(UpdatePlan.InstalledWorkspaceParent, Guid.NewGuid().ToString("N"));
        var asset = new UpdateAsset("PICVIUM_v103_Setup.exe", new("https://github.com/deuxdoom/PICVIUM/releases/download/1.0.3/PICVIUM_v103_Setup.exe"), 1, new string('A', 64));
        var release = new UpdateRelease(new(1, 0, 3), "1.0.3", "", asset, null) { PackageKind = UpdatePackageKind.Installed };
        var plan = new UpdatePlan(root, workspace, "1.0.2", release, 1, 1, Guid.NewGuid().ToString("N"));
        plan.Validate();
        var start = InstalledUpdateHost.InstallerStart(plan);
        Assert.True(start.UseShellExecute);
        Assert.Equal(plan.Package, start.FileName);
        Assert.Contains("/DIR=" + root, start.ArgumentList);
        Assert.Contains("/NORESTART", start.ArgumentList);
        Assert.Contains("/RESTARTEXITCODE=3010", start.ArgumentList);
        Assert.DoesNotContain(start.ArgumentList, a => a.Contains("SILENT", StringComparison.OrdinalIgnoreCase) || a.Contains("CLOSEAPPLICATIONS", StringComparison.OrdinalIgnoreCase));
        Assert.False(start.CreateNoWindow);
        Assert.NotEqual(System.Diagnostics.ProcessWindowStyle.Hidden, start.WindowStyle);
    }
}
