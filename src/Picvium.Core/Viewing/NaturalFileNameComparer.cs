namespace Picvium.Core.Viewing;

/// <summary>
/// Orders file names the way file managers do: runs of digits compare by value ("img2" before "img10"), other
/// characters case-insensitively by code unit. Ties fall back to an ordinal comparison so the order is total.
/// </summary>
public sealed class NaturalFileNameComparer : IComparer<string?>
{
    public static NaturalFileNameComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
            return 0;
        if (x is null)
            return -1;
        if (y is null)
            return 1;
        return Compare(x.AsSpan(), y.AsSpan());
    }

    /// <summary>Compares names inside full paths without allocating file-name strings during sorting.</summary>
    public static int Compare(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var (xStart, xEnd) = DigitRun(x, i);
                var (yStart, yEnd) = DigitRun(y, j);
                // Without leading zeros, a longer run is a larger number; equal lengths compare digit by digit.
                var lengths = (xEnd - xStart).CompareTo(yEnd - yStart);
                if (lengths != 0)
                    return lengths;
                var digits = x[xStart..xEnd].SequenceCompareTo(y[yStart..yEnd]);
                if (digits != 0)
                    return digits;
                i = xEnd;
                j = yEnd;
                continue;
            }
            var letters = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
            if (letters != 0)
                return letters;
            i++;
            j++;
        }
        var rest = (x.Length - i).CompareTo(y.Length - j);
        return rest != 0 ? rest : x.SequenceCompareTo(y);
    }

    // The digit run starting at start, with its leading zeros skipped (a run of only zeros keeps one).
    private static (int Start, int End) DigitRun(ReadOnlySpan<char> text, int start)
    {
        var end = start;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
            end++;
        var first = start;
        while (first < end - 1 && text[first] == '0')
            first++;
        return (first, end);
    }
}
