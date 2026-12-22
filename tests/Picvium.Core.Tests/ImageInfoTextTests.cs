using System.Globalization;
using Picvium.Core.Imaging;
using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class ImageInfoTextTests
{
    [Fact]
    public void ReferenceImageUsesDecimalMegapixelsAndWindowsSizeUnits()
    {
        Assert.Equal("1254 × 1254 (1.57 MP)", ImageInfoText.Dimensions(new ImagePixelSize(1254, 1254)));
        Assert.Equal("1.16 MB", ImageInfoText.FileSize(1_217_938));
        Assert.Equal("1,217,938", ImageInfoText.ExactBytes(1_217_938));
    }

    [Theory]
    [InlineData(0, "0 KB")]
    [InlineData(512, "0.5 KB")]
    [InlineData(1023, "1 KB")]
    [InlineData(1024, "1 KB")]
    [InlineData(467_150, "456.2 KB")]
    [InlineData(1048575, "1024 KB")]
    [InlineData(1048576, "1.00 MB")]
    [InlineData(1073741824, "1.00 GB")]
    public void SizeUsesKbMbGbAtBinaryBoundaries(long bytes, string expected)
        => Assert.Equal(expected, ImageInfoText.FileSize(bytes));

    [Fact]
    public void NumericLabelsStayReadableWithCommaDecimalCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("3840 × 2160 (8.29 MP)", ImageInfoText.Dimensions(new ImagePixelSize(3840, 2160)));
            Assert.Equal("1.16 MB", ImageInfoText.FileSize(1_217_938));
        Assert.Equal("1,217,938", ImageInfoText.ExactBytes(1_217_938));
            Assert.Equal("33.3%", ImageInfoText.Zoom(1.0 / 3));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void DatesUseGregorianCalendarAndOnlyExplicitOffsets()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            var date = new DateTime(2024, 2, 29, 13, 45, 6, DateTimeKind.Unspecified);
            Assert.Equal("2024-02-29 13:45:06", ImageInfoText.Date(date));
            Assert.Equal("2024-02-29 13:45:06 -05:30", ImageInfoText.Date(new DateTimeOffset(date, TimeSpan.FromMinutes(-330)), true));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
}
