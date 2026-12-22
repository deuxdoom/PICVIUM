using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Picvium.App.Platform;
using Picvium.Core.Viewing;
using Picvium.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow
{
    private sealed record FileInformation(ImageFileFormat Format, ImageSourceInfo Source, long Bytes,
        FileTimestamps Dates, string Path, PdfPageSize? PdfPageSize = null);
    private FileInformation? _fileInformation;
    private double _displayZoom;

    private void UpdateFileTitle()
    {
        if (_shownPath is null) return;
        var name = Path.GetFileName(_shownPath);
        var prefix = QuickHasChanges ? "* " : "";
        FileNameText.Text = prefix + name;
        Title = $"{prefix}{name} - Picvium";
    }

    private void UpdateImageInformation()
    {
        if (_windowClosed) return;
        var info = _fileInformation;
        PreviewBanner.IsVisible = info?.Source.IsPreview == true;
        UpdateMetadata();
        UpdateInformationTools();
        MediaSeparator.IsVisible = PlayPauseButton.IsVisible || _pageCount > 1;
        RefreshActionControls();
        ToolTip.SetTip(PositionInfo, PositionDetail());
        if (info is null)
        {
            ModifiedDateInfo.Text = "";
            ToolTip.SetTip(ModifiedDateInfo, null);
            UpdateInformationLayout();
            return;
        }
        DimensionsInfo.Text = ImageInfoText.Dimensions(_imageSize);
        var vector = ImageFormats.Get(info.Format).IsVector;
        DepthInfo.Text = DepthText(info);
        ToolTip.SetTip(DimensionsInfo, info.Source.IsPreview ? L.T(info.Source.IsRaw ? "info.rawPreviewTip" : "info.previewTip") : vector ? L.T("info.vectorTip") : null);
        FormatInfo.Text = FormatName(info);
        ToolTip.SetTip(FormatInfo, HdrDescription(info.Source.HdrHandling));
        SizeInfo.Text = ImageInfoText.FileSize(info.Bytes);
        var exactSize = L.F("info.bytes", ImageInfoText.ExactBytes(info.Bytes));
        ToolTip.SetTip(SizeInfo, exactSize);
        ModifiedDateInfo.Text = FileDate(info.Dates.ModifiedAt);
        var captureDetail = info.Source.CapturedAt is { } cameraDate
            ? info.Source.CapturedOffset is { } offset ? ImageInfoText.Date(new DateTimeOffset(cameraDate, offset), true)
                : L.F("info.noZone", ImageInfoText.Date(cameraDate)) : L.T("info.none");
        var dates = L.F("info.dateModified", FileDate(info.Dates.ModifiedAt, true)) + "\n"
            + L.F("info.dateCaptured", captureDetail) + "\n" + L.F("info.dateCreated", FileDate(info.Dates.CreatedAt, true));
        ToolTip.SetTip(ModifiedDateInfo, dates);
        InformationFileName.Text = System.IO.Path.GetFileName(info.Path);
        ToolTip.SetTip(InformationFileName, info.Path);
        ZoomInfo.Text = ImageInfoText.Zoom(_displayZoom);
        PositionInfo.Text = PositionText();
        ToolTip.SetTip(ImageInformationBar, $"{PositionDetail()}\n{info.Path}\n"
            + $"{DimensionsInfo.Text} · {DepthInfo.Text} · {FormatInfo.Text} · {SizeInfo.Text} ({exactSize})\n"
            + $"{dates}\n{ZoomInfo.Text}\n{L.T(info.Source.ColorHandling == SourceColorHandling.InvalidProfile ? "info.iccInvalid" : "info.iccSrgb")}"
            + (_preferences.Viewer.MonitorColor && _monitorProfile is null ? "\n" + L.T("info.monitorUnavailable") : ""));
        UpdateInformationLayout();
    }

    private static string FileDate(DateTimeOffset? date, bool includeOffset = false)
        => date is { } value ? ImageInfoText.Date(value.ToLocalTime(), includeOffset) : L.T("info.unavailable");

    // RAW names the camera format too (NEF, CR3...); the format itself is decided by content (C2b).
    private static string FormatName(FileInformation info)
    {
        var name = info.Source.IsRaw ? "RAW · " + System.IO.Path.GetExtension(info.Path).TrimStart('.').ToUpperInvariant()
            : ImageFormats.Get(info.Format).Name;
        return info.Source.HdrHandling switch
        {
            SourceHdrHandling.PqToSdr => name + " · PQ → SDR",
            SourceHdrHandling.HlgToSdr => name + " · HLG → SDR",
            SourceHdrHandling.UltraHdrSdrBase => name + " · Ultra HDR · " + L.T("info.sdrBase"),
            SourceHdrHandling.Unverified => name + " · " + L.T("info.hdrUnknown"),
            _ => name,
        };
    }

    private static string? HdrDescription(SourceHdrHandling handling) => handling switch
    {
        SourceHdrHandling.PqToSdr or SourceHdrHandling.HlgToSdr => L.T("guide.hdr"),
        SourceHdrHandling.UltraHdrSdrBase => L.T("guide.hdr"),
        SourceHdrHandling.Unverified => L.T("info.hdrUnknown"),
        _ => null,
    };

    private static string DepthText(FileInformation info)
        => info.Source.IsPreview ? L.T("info.preview")
            : info.Source.IsRaw ? info.Source.RawSampleBits is { } raw ? L.F("info.rawBits", raw) : L.T("info.rawUnknownBits")
            : ImageFormats.Get(info.Format).IsVector ? L.T("info.vector")
            : info.Source.BitsPerPixel is { } bits ? $"{bits} bit" : L.F("info.bitsPerChannel", info.Source.ChannelDepth);

    private static double InformationWidth(Control field)
    {
        if (field is Border separator) return separator.Width + separator.Margin.Left + separator.Margin.Right;
        var text = (TextBlock)field;
        return string.IsNullOrEmpty(text.Text) ? 0 : new FormattedText(text.Text, CultureInfo.InvariantCulture,
            text.FlowDirection, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize, text.Foreground).WidthIncludingTrailingWhitespace + text.Margin.Left + text.Margin.Right;
    }

    // The order is fixed (T-UI-06): [i/n] | name | resolution bits format | size | modified | zoom. The position,
    // a usable file-name column, the resolution and the zoom always stay; lower-priority fields appear only if their
    // measured text fits, so long counts, translated names and window/font changes never push anything outside the
    // bar. The file name then takes the remaining width and trims with an ellipsis (full path in its tooltip).
    private void UpdateInformationLayout()
    {
        var width = ImageInformationBar.Bounds.Width - ImageInformationBar.Padding.Left - ImageInformationBar.Padding.Right;
        TextBlock[][] groups = [[PositionInfo], [InformationFileName], [DimensionsInfo, DepthInfo, FormatInfo], [SizeInfo], [ModifiedDateInfo], [ZoomInfo]];
        Border[] separators = [InformationSeparator1, InformationSeparator2, InformationSeparator3, InformationSeparator4, InformationSeparator5];
        var separator = InformationWidth(InformationSeparator1);
        var hasName = !string.IsNullOrEmpty(InformationFileName.Text);
        foreach (var field in new[] { PositionInfo, InformationFileName, DimensionsInfo, ZoomInfo })
            field.IsVisible = !string.IsNullOrEmpty(field.Text);
        var visibleGroups = groups.Count(g => g[0].IsVisible);
        var available = width - InformationWidth(PositionInfo) - InformationWidth(DimensionsInfo) - InformationWidth(ZoomInfo)
            - (hasName ? InformationFileName.MinWidth : 0) - separator * Math.Max(0, visibleGroups - 1);
        foreach (var field in new[] { SizeInfo, FormatInfo, ModifiedDateInfo, DepthInfo })
        {
            var opensGroup = field == SizeInfo || field == ModifiedDateInfo;
            var required = InformationWidth(field) + (opensGroup && visibleGroups > 0 ? separator : 0);
            field.IsVisible = InformationWidth(field) > 0 && required <= available;
            if (!field.IsVisible) continue;
            available -= required;
            if (opensGroup) visibleGroups++;
        }
        var seen = groups[0].Any(f => f.IsVisible);
        for (var i = 1; i < groups.Length; i++)
        {
            var shown = groups[i].Any(f => f.IsVisible);
            separators[i - 1].IsVisible = shown && seen;
            seen |= shown;
        }
        InformationFileName.MaxWidth = hasName ? InformationFileName.MinWidth + Math.Max(0, available) : double.PositiveInfinity;
    }
}
