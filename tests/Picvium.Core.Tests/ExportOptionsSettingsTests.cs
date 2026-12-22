using Picvium.Core.Imaging;
using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class ExportOptionsSettingsTests
{
    private sealed record Paths(string SettingsDirectory):IRuntimePaths
    { public bool IsPortable=>true; public string CacheDirectory=>Path.Combine(SettingsDirectory,"cache"); public string LogsDirectory=>Path.Combine(SettingsDirectory,"logs"); }
    [Fact]
    public async Task Schema11MigrationAndEncodingOptionsPreserveUnknownDataWithoutSidecars()
    {
        var directory=Directory.CreateTempSubdirectory("picvium-export-settings-").FullName; var token=TestContext.Current.CancellationToken;
        try
        {
            var path=Path.Combine(directory,"settings.ini"); await File.WriteAllTextAsync(path,"""{"schemaVersion":11,"export":{"jpegQuality":72,"options":{"future":42}}}""",token);
            using var store=new SettingsStore(new Paths(directory)); var loaded=await store.LoadAsync(token);
            Assert.Equal(PicviumSettings.CurrentVersion,loaded.Settings.SchemaVersion); Assert.Equal(72,loaded.Settings.Export.JpegQuality);
            var options=loaded.Settings.Export.Options with { PreserveMetadata=false,PreserveAnimation=true,JpegSubsampling=2,JpegProgressive=true,PngCompression=9 };
            await store.SaveAsync(loaded.Settings with { Export=loaded.Settings.Export with { JpegXlQuality=88,Options=options } },token);
            var reloaded=await store.LoadAsync(token); Assert.Equal(88,reloaded.Settings.Export.JpegXlQuality);
            Assert.False(reloaded.Settings.Export.Options.PreserveMetadata); Assert.True(reloaded.Settings.Export.Options.PreserveAnimation); Assert.True(reloaded.Settings.Export.Options.JpegProgressive);
            Assert.Equal(2,reloaded.Settings.Export.Options.JpegSubsampling); Assert.Equal(9,reloaded.Settings.Export.Options.PngCompression); Assert.Equal(42,reloaded.Settings.Export.Options.Extra!["future"].GetInt32());
            Assert.Equal(new[]{path},Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory,true); }
    }
}
