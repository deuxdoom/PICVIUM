using System.Text;

namespace Picvium.Core.Commands;

/// <summary>One registered command as the search shows it (localized name and menu path, stable ID).</summary>
public sealed record CommandEntry(string Id, string Name, string Path, string Shortcut, bool Enabled);

/// <summary>
/// Command search (T2-03c): every space-separated term must match the name, the menu path or the ID, ignoring case,
/// access-key underscores and ellipses. A term of Hangul consonants matches the initial consonants of a Korean name
/// (ㅎㄷ → 확대). Enabled commands come first, then name-prefix, word-start, name, path and ID matches.
/// </summary>
public static class CommandSearch
{
    private const string Initials = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";
    public const int MaximumQueryLength = 128;

    public static IReadOnlyList<CommandEntry> Find(IEnumerable<CommandEntry> commands, string? query)
    {
        var terms = Normalize(query is { Length: > MaximumQueryLength } ? query[..MaximumQueryLength] : query ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var ranked = new List<(CommandEntry Entry, int Score)>();
        foreach (var entry in commands)
        {
            var name = Normalize(entry.Name);
            var path = Normalize(entry.Path);
            var id = entry.Id.ToLowerInvariant();
            var initials = InitialConsonants(name).Replace(" ", "", StringComparison.Ordinal);
            var score = 0;
            var matched = true;
            foreach (var term in terms)
            {
                var best = name.StartsWith(term, StringComparison.Ordinal) ? 0
                    : name.Contains(' ' + term, StringComparison.Ordinal) ? 1
                    : name.Contains(term, StringComparison.Ordinal) ? 2
                    : term.All(c => Initials.Contains(c)) && initials.StartsWith(term, StringComparison.Ordinal) ? 3
                    : term.All(c => Initials.Contains(c)) && initials.Contains(term, StringComparison.Ordinal) ? 4
                    : path.Contains(term, StringComparison.Ordinal) ? 5
                    : id.Contains(term, StringComparison.Ordinal) ? 6 : -1;
                if (best < 0) { matched = false; break; }
                score += best;
            }
            if (matched) ranked.Add((entry, score));
        }
        return ranked.OrderBy(r => r.Entry.Enabled ? 0 : 1).ThenBy(r => r.Score)
            .ThenBy(r => r.Entry.Name, StringComparer.CurrentCultureIgnoreCase).Select(r => r.Entry).ToArray();
    }

    /// <summary>Lower-case text without access-key markers or ellipses, with runs of spaces collapsed.</summary>
    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Replace("…", " ", StringComparison.Ordinal))
        {
            if (c == '_') continue;
            var lower = char.ToLowerInvariant(c);
            if (char.IsWhiteSpace(lower)) { if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' '); }
            else builder.Append(lower);
        }
        return builder.ToString().Trim();
    }

    /// <summary>The initial consonant of each Hangul syllable; other characters are kept as they are.</summary>
    public static string InitialConsonants(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
            builder.Append(c is >= '가' and <= '힣' ? Initials[(c - 0xAC00) / 588] : c);
        return builder.ToString();
    }
}
