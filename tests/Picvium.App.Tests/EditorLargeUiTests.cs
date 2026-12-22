using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorLargeUiTests
{
    [Fact(Explicit=true)]
    public Task FortyEightMegapixelPreviewCancellationStaysResponsiveAndRepeatedEditorsReleaseMemory()=>ViewerUi.Run(async()=>
    {
        Assert.True(ViewerUi.NativeDesktop,"This workload requires the actual desktop backend.");
        var report=Environment.GetEnvironmentVariable("PICVIUM_EDITOR_REPORT_DIRECTORY")!;var source=Path.Combine(report,"48mp-source.png");Assert.True(File.Exists(source));
        var hash=SHA256.HashData(File.ReadAllBytes(source));var owner=ViewerUi.Show();var cycles=new List<object>();var memory=new List<long>();
        static T Field<T>(EditorWindow editor,string name)=>(T)typeof(EditorWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(editor)!;
        static async Task Until(Func<bool> predicate)
        {var deadline=DateTime.UtcNow.AddSeconds(20);while(!predicate()){Assert.True(DateTime.UtcNow<deadline);await Task.Delay(20);}}
        try
        {
            await ViewerUi.Open(owner,source);
            for(var cycle=0;cycle<3;cycle++)
            {
                EditorWindow? editor=null;var elapsed=Stopwatch.StartNew();
                try
                {
                    await Click(ViewerUi.Control<Button>(owner,"EditorModeButton"));await Until(()=>owner.OwnedWindows.OfType<EditorWindow>().Any());editor=owner.OwnedWindows.OfType<EditorWindow>().Single();
                    await Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
                    var snapshotFolder=Path.GetDirectoryName(Field<ImageEditorSession>(editor,"_session").SourcePath)!;
                    await Select(editor,"NoiseReduction");Find<NumericUpDown>(editor,"EditorValueNoiseReduction").Value=70;
                    var latencies=new List<double>();
                    for(var i=0;i<20;i++){var tick=Stopwatch.StartNew();await Task.Delay(20);latencies.Add(tick.Elapsed.TotalMilliseconds-20);}
                    Assert.InRange(latencies.Max(),0,250);
                    if(cycle==0)ViewerUi.SaveFrame(editor,"editor-48mp-processing");
                    await Click(Find<Button>(editor,"EditorCancelToolButton"));await Until(()=>Field<object?>(editor,"_previewRequest") is null);
                    Assert.False(editor.Title!.StartsWith('*'));editor.Close();await Until(()=>!Directory.Exists(snapshotFolder));
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();await Task.Delay(250);
                    using var process=Process.GetCurrentProcess();process.Refresh();memory.Add(process.PrivateMemorySize64);
                    cycles.Add(new{cycle,milliseconds=elapsed.Elapsed.TotalMilliseconds,maxDispatcherDelayMs=latencies.Max(),privateBytes=process.PrivateMemorySize64,workingSetBytes=process.WorkingSet64,peakWorkingSetBytes=process.PeakWorkingSet64,snapshotDeleted=true});
                    File.WriteAllText(Path.Combine(report,"ui-large-cycles.json"),JsonSerializer.Serialize(cycles,new JsonSerializerOptions{WriteIndented=true}));
                    TestContext.Current.TestOutputHelper!.WriteLine($"Cycle {cycle}: {elapsed.Elapsed.TotalSeconds:F3}s, UI delay {latencies.Max():F1}ms, private {process.PrivateMemorySize64/1048576.0:F1}MiB");
                }
                finally{if(editor is not null)await CloseDiscard(editor);}
            }
            Assert.True(memory[2]<memory[0]+200L*1024*1024,"Repeated closed editors retained more than 200MiB beyond the warm baseline.");
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
        }
        finally{owner.Close();}return 0;
    });
}
