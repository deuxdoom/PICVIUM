using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;

namespace Picvium.App;

internal partial class EditorWindow
{
    private bool DecorationPointerActive => _tool is EditorTool.Annotation or EditorTool.Eyedropper;
    private AnnotationSettings _annotation=new();
    private bool _annotationInitialized, _annotationDragging, _syncingDecoration;
    private readonly Dictionary<string,NumericUpDown> _annotationCoordinates=[];
    private TextBlock? _eyedropperValue;
    private Button? _copyPickedColor;
    private string? _pickedColor;
    private void InitializeEditorDecorations()
    {
        EditorViewport.PointerPressed+=(_,e)=>
        {
            if(!DecorationPointerActive || !Ready || _comparing || !e.GetCurrentPoint(EditorViewport).Properties.IsLeftButtonPressed || !TryLocalPoint(e.GetPosition(EditorViewport),out var point)) return;
            e.Handled=true;
            if(_tool==EditorTool.Eyedropper) { SampleEditorColor(point.X,point.Y); return; }
            var initial = _annotation; var draft = _effectDraft;
            _annotationDragging = true;
            CaptureEditorGesture(e, () =>
            {
                _annotationDragging = false; _annotation = initial; _effectDraft = draft;
                SyncAnnotationInputs(); UpdateEditorState(); _ = PreviewEditorDraftAsync();
            });
            _annotation=_annotation with { X=point.X,Y=point.Y,EndX=point.X,EndY=point.Y }; SyncAnnotationInputs(); UpdateAnnotationDraft();
        };
        void MoveAnnotation(PointerEventArgs e)
        {
            if(!_annotationDragging || _tool!=EditorTool.Annotation || !Ready || !TryLocalPoint(e.GetPosition(EditorViewport),out var point)) return;
            if (_annotation.EndX == point.X && _annotation.EndY == point.Y) return;
            _annotation=_annotation with { EndX=point.X,EndY=point.Y }; SyncAnnotationInputs(); UpdateAnnotationDraft();
        }
        EditorViewport.PointerMoved += (_, e) => MoveAnnotation(e);
        EditorViewport.PointerReleased += (_, e) =>
        {
            if (!_annotationDragging) return;
            MoveAnnotation(e); _annotationDragging = false; ReleaseEditorGesture(); e.Handled = true;
        };
    }
    private void SyncAnnotationInputs()
    {
        _syncingDecoration=true;
        try { foreach(var (key,input) in _annotationCoordinates) input.Value=key switch { "X"=>_annotation.X,"Y"=>_annotation.Y,"EndX"=>_annotation.EndX,_=>_annotation.EndY }; }
        finally { _syncingDecoration=false; }
    }
    private void UpdateAnnotationDraft()
    {
        try { _effectDraft=ImageEdit.Annotate(_annotation); UpdateEditorState(); _=PreviewEditorDraftAsync(); }
        catch(ArgumentException) { EditorStatus.Text=L.T("editor.annotationLimit"); }
    }
    // In the order of AnnotationFont; the family is the one this computer really draws with.
    private static string[] DecorationFontNames()=>new[] { "Latin","한국어","日本語","简体中文","繁體中文" }
        .Select((language,index)=>ImageEditing.DecorationFontName((AnnotationFont)index) is { } family ? $"{family} · {language}" : language).ToArray();
    private ComboBox DecorationFonts(AnnotationFont selected,Action<AnnotationFont> set)
    {
        var fonts=new ComboBox { Name="EditorDecorationFont",ItemsSource=DecorationFontNames(),SelectedIndex=(int)selected,HorizontalAlignment=HorizontalAlignment.Stretch };
        fonts.SelectionChanged+=(_,_)=> { if(!_buildingTool && fonts.SelectedIndex>=0) set((AnnotationFont)fonts.SelectedIndex); }; AddEditorField("editor.annotationFont",fonts); return fonts;
    }
    private void DecorationText(string initial,Action<string> set)
    {
        var text=new TextBox { Name="EditorDecorationText",Text=initial,MaxLength=200 };
        var previous=initial;
        text.TextChanged += (_, _) =>
        {
            var value = text.Text ?? "";
            if (_buildingTool || value == previous) return;
            try
            {
                DecorationValidation.Text(value, 200);
                set(value); previous = value;
            }
            catch (ArgumentException)
            {
                text.Text = previous;
                EditorStatus.Text = L.T("editor.annotationLimit");
            }
        };
        AddEditorField("editor.annotationText",text);
    }
    private void DecorationColor(string initial,Action<string> set)
    {
        var color=new TextBox { Name="EditorDecorationColor",Text=initial,MaxLength=9 };
        var previous=initial;
        color.TextChanged+=(_,_)=>
        {
            if(_buildingTool || color.Text==previous) return; previous=color.Text ?? "";
            try { DecorationValidation.Color(color.Text!); set(color.Text!); }
            catch(ArgumentException) { EditorStatus.Text=L.T("editor.colorHex"); }
        }; AddEditorField("editor.colorHex",color);
    }
    private ComboBox DecorationPosition(string name,int selected,Action<int> set)
    {
        var position=new ComboBox { Name=name,ItemsSource=Enumerable.Range(0,9).ToArray(),SelectedIndex=selected,HorizontalAlignment=HorizontalAlignment.Stretch,
            ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<int>((i,_)=>Loc.Bind(new TextBlock { TextWrapping=TextWrapping.Wrap },TextBlock.TextProperty,"editor.anchor"+i)) };
        position.SelectionChanged+=(_,_)=> { if(!_buildingTool && position.SelectedIndex>=0) set(position.SelectedIndex); }; AddEditorField("editor.anchor",position); return position;
    }
    private void BuildEditorAnnotationTool()
    {
        if(!_annotationInitialized)
        { var size=_basis!.ImageSize; _annotation=_annotation with { X=size.Width/10,Y=size.Height/10,EndX=size.Width*8/10,EndY=size.Height*8/10,FontSize=Math.Clamp(size.Height/12d,8,96),Color=_pickedColor ?? "#FF4040" }; _annotationInitialized=true; }
        _annotation=_effectDraft?.Drawing ?? _annotation; _annotationCoordinates.Clear();
        var kind=new ComboBox { Name="EditorAnnotationKind",ItemsSource=Enum.GetValues<AnnotationKind>(),SelectedIndex=(int)_annotation.Kind,HorizontalAlignment=HorizontalAlignment.Stretch,
            ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<AnnotationKind>((k,_)=>Loc.Bind(new TextBlock { TextWrapping=TextWrapping.Wrap },TextBlock.TextProperty,"editor.annotation"+k)) };
        kind.SelectionChanged+=(_,_)=> { if(!_buildingTool && kind.SelectedIndex>=0 && kind.SelectedIndex!=(int)_annotation.Kind) { _annotation=_annotation with { Kind=(AnnotationKind)kind.SelectedIndex }; UpdateAnnotationDraft(); } }; AddEditorField("editor.annotationKind",kind);
        var hint=new TextBlock { TextWrapping=TextWrapping.Wrap }; Loc.SetKey(hint,"editor.annotationHint"); EditorToolPanel.Children.Add(hint);
        DecorationText(_annotation.Text,v=> { _annotation=_annotation with { Text=v }; UpdateAnnotationDraft(); });
        DecorationFonts(_annotation.Font,v=> { _annotation=_annotation with { Font=v }; UpdateAnnotationDraft(); });
        DecorationColor(_annotation.Color,v=> { _annotation=_annotation with { Color=v }; UpdateAnnotationDraft(); });
        void Coordinate(string key,int initial,int maximum,Action<int> set)
        {
            var input=new NumericUpDown { Name="EditorAnnotation"+key,Minimum=0,Maximum=maximum,Value=initial,Increment=1,FormatString="0" };
            input.ValueChanged+=(_,_)=> { if(!_buildingTool && !_syncingDecoration && input.Value is { } v) { set((int)v); UpdateAnnotationDraft(); } }; _annotationCoordinates[key]=input; AddEditorField("editor.annotation"+key,input);
        }
        Coordinate("X",_annotation.X,_basis!.ImageSize.Width-1,v=>_annotation=_annotation with { X=v }); Coordinate("Y",_annotation.Y,_basis.ImageSize.Height-1,v=>_annotation=_annotation with { Y=v });
        Coordinate("EndX",_annotation.EndX,_basis.ImageSize.Width-1,v=>_annotation=_annotation with { EndX=v }); Coordinate("EndY",_annotation.EndY,_basis.ImageSize.Height-1,v=>_annotation=_annotation with { EndY=v });
        AddAdjustment("AnnotationFontSize","editor.annotationFontSize",1,2048,48,1,()=>_annotation.FontSize,v=> { _annotation=_annotation with { FontSize=v }; UpdateAnnotationDraft(); });
        AddAdjustment("AnnotationStroke","editor.annotationStroke",.1,512,3,.1,()=>_annotation.StrokeWidth,v=> { _annotation=_annotation with { StrokeWidth=v }; UpdateAnnotationDraft(); });
        AddAdjustment("AnnotationOpacity","editor.annotationOpacity",0,100,100,1,()=>_annotation.Opacity,v=> { _annotation=_annotation with { Opacity=v }; UpdateAnnotationDraft(); });
        var filled=new CheckBox { Name="EditorAnnotationFilled",IsChecked=_annotation.Filled }; Loc.SetKey(filled,"editor.annotationFilled");
        filled.IsCheckedChanged+=(_,_)=> { if(!_buildingTool) { _annotation=_annotation with { Filled=filled.IsChecked==true }; UpdateAnnotationDraft(); } }; EditorToolPanel.Children.Add(filled);
    }
    private void BuildEditorWatermarkTool()
    {
        var settings=_effectDraft?.WatermarkText ?? new WatermarkSettings { Color=_pickedColor ?? "#FFFFFF" };
        void Change(WatermarkSettings value) { value.Validate(); settings=value; _effectDraft=ImageEdit.Watermark(value); UpdateEditorState(); _=PreviewEditorDraftAsync(); }
        DecorationText(settings.Text,v=>Change(settings with { Text=v })); DecorationFonts(settings.Font,v=>Change(settings with { Font=v })); DecorationColor(settings.Color,v=>Change(settings with { Color=v }));
        DecorationPosition("EditorWatermarkPosition",settings.Position,v=>Change(settings with { Position=v }));
        AddAdjustment("WatermarkSize","editor.watermarkSize",.1,20,5,.1,()=>settings.SizePercent,v=>Change(settings with { SizePercent=v }));
        AddAdjustment("WatermarkMargin","editor.watermarkMargin",0,25,3,.1,()=>settings.MarginPercent,v=>Change(settings with { MarginPercent=v }));
        AddAdjustment("WatermarkOpacity","editor.annotationOpacity",0,100,50,1,()=>settings.Opacity,v=>Change(settings with { Opacity=v }));
    }
    private void BuildEditorCanvasTool(bool border)
    {
        if(border)
        {
            var settings=_effectDraft?.BorderFrame ?? new BorderSettings(10,_pickedColor ?? "#FFFFFF");
            void Change(BorderSettings value) { settings=value; _effectDraft=ImageEdit.Border(value); UpdateEditorState(); _=PreviewEditorDraftAsync(); }
            DecorationColor(settings.Color,v=>Change(settings with { Color=v })); AddAdjustment("BorderWidth","editor.borderWidth",1,8192,10,1,()=>settings.Thickness,v=>Change(settings with { Thickness=(int)v })); return;
        }
        var canvas=_effectDraft?.CanvasSize ?? new CanvasSettings(_basis!.ImageSize); var output=new TextBlock { TextWrapping=TextWrapping.Wrap };
        void Update(CanvasSettings value)
        {
            try { value.Validate(); canvas=value; _effectDraft=ImageEdit.Canvas(value); output.Text=$"{value.Target.Width} × {value.Target.Height}"; UpdateEditorState(); _=PreviewEditorDraftAsync(); }
            catch(ArgumentException) { EditorStatus.Text=L.T("editor.annotationLimit"); }
        }
        AddAdjustment("CanvasWidth","resize.width",1,65535,_basis!.ImageSize.Width,1,()=>canvas.Target.Width,v=>Update(canvas with { Target=canvas.Target with { Width=(int)v } }));
        AddAdjustment("CanvasHeight","resize.height",1,65535,_basis.ImageSize.Height,1,()=>canvas.Target.Height,v=>Update(canvas with { Target=canvas.Target with { Height=(int)v } }));
        DecorationPosition("EditorCanvasAnchor",canvas.Anchor,v=>Update(canvas with { Anchor=v })); DecorationColor(canvas.Color,v=>Update(canvas with { Color=v })); AddEditorField("editor.outputSize",output);
    }
    private void BuildEditorEyedropperTool()
    {
        var hint=new TextBlock { TextWrapping=TextWrapping.Wrap }; Loc.SetKey(hint,"editor.eyedropperHint"); EditorToolPanel.Children.Add(hint);
        _eyedropperValue=new TextBlock { Name="EditorPickedColor",Text=_pickedColor ?? "-",TextWrapping=TextWrapping.Wrap }; EditorToolPanel.Children.Add(_eyedropperValue);
        _copyPickedColor = EditorButton("EditorCopyColor", "editor.copyColor", () => _ = CopyPickedColorAsync());
        _copyPickedColor.IsEnabled = _pickedColor is not null;
        EditorToolPanel.Children.Add(_copyPickedColor);
    }
    private async Task CopyPickedColorAsync()
    {
        if (_pickedColor is not { } text) return;
        var copied = await ClipboardText.TryCopyAsync(this, text);
        if (!_closed) EditorStatus.Text = L.T(copied ? "clipboard.copied" : "clipboard.failed");
    }
    private void SampleEditorColor(int x,int y)
    {
        var frame=_draftPreview ?? _basis!; var px=Math.Clamp((int)((long)x*frame.PixelSize.Width/frame.ImageSize.Width),0,frame.PixelSize.Width-1); var py=Math.Clamp((int)((long)y*frame.PixelSize.Height/frame.ImageSize.Height),0,frame.PixelSize.Height-1);
        var index=(py*frame.PixelSize.Width+px)*4; var p=frame.Bgra; _pickedColor=$"#{p[index+2]:X2}{p[index+1]:X2}{p[index]:X2}{p[index+3]:X2}";
        if(_eyedropperValue is not null) _eyedropperValue.Text=$"{x}, {y} · {_pickedColor}";
        if (_copyPickedColor is not null) _copyPickedColor.IsEnabled = true;
    }
    private void BuildEditorPresetsTool()
    {
        string[] keys=["warm","cool","vivid","soft","mono"];
        var presets=new ComboBox { Name="EditorAdjustmentPreset",ItemsSource=keys,SelectedIndex=-1,HorizontalAlignment=HorizontalAlignment.Stretch,
            ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<string>((k,_)=>k is null ? new TextBlock() : Loc.Bind(new TextBlock { TextWrapping=TextWrapping.Wrap },TextBlock.TextProperty,"editor.preset."+k)) };
        presets.SelectionChanged+=(_,_)=>
        {
            if(_buildingTool || presets.SelectedIndex<0) return;
            _effectDraft=presets.SelectedIndex switch
            { 0=>ImageEdit.AdjustColor(new() { Temperature=20,Saturation=5 }),1=>ImageEdit.AdjustColor(new() { Temperature=-20,Saturation=5 }),2=>ImageEdit.AdjustColor(new() { Saturation=20,Contrast=10 }),3=>ImageEdit.AdjustColor(new() { Contrast=-10,Lightness=5 }),_=>ImageEdit.BlackWhite(new()) };
            UpdateEditorState(); _=PreviewEditorDraftAsync();
        }; AddEditorField("editor.presets",presets);
        var note=new TextBlock { TextWrapping=TextWrapping.Wrap }; Loc.SetKey(note,"editor.presetNote"); EditorToolPanel.Children.Add(note);
    }
}
