using Avalonia;
using Avalonia.Input;
using Picvium.Core.Commands;

namespace Picvium.App;

/// <summary>Only overrides are stored. Missing means factory keys, empty means deliberately unassigned.</summary>
internal sealed class ShortcutBindings
{
    private readonly Dictionary<string, KeyGesture[]> _defaults;
    private readonly Dictionary<string, KeyGesture[]> _keys;
    private readonly Dictionary<string, string> _overrides;
    internal IReadOnlyDictionary<string, string> Overrides => _overrides;
    internal KeyGesture[] this[string id] => _keys[id];
    internal bool Recovered { get; }

    internal ShortcutBindings(ActionRegistry registry, IReadOnlyDictionary<string, string> saved)
    {
        _defaults = registry.Actions.Values.ToDictionary(a => a.Id, a => a.DefaultShortcuts.Select(KeyGesture.Parse).ToArray(), StringComparer.Ordinal);
        _keys = new(_defaults, StringComparer.Ordinal);
        _overrides = new(saved, StringComparer.Ordinal);
        foreach (var (id, value) in saved)
        {
            // Keep IDs from other versions, but never dispatch them.
            if (!registry.Actions.TryGetValue(id, out var action)) continue;
            if (Editable(action))
            {
                if (value == "") { _keys[id] = []; continue; }
                if (TryParse(value, out var gesture)) { _keys[id] = [gesture]; continue; }
            }
            _overrides.Remove(id);
            Recovered = true;
        }
        // Resolve after loading all rows so swaps work. Reinstating a default may reveal another collision.
        while (true)
        {
            var collisions = _overrides.Keys.Where(id => _keys.TryGetValue(id, out var keys)
                && keys.Any(key => Conflict(id, key) is not null)).ToArray();
            if (collisions.Length == 0) break;
            foreach (var id in collisions) Restore(id);
            Recovered = true;
        }
    }

    internal static bool Editable(ActionDescriptor action) => action.ShortcutScope != ActionShortcutScope.FullScreen;
    internal bool Customized(string id) => _overrides.ContainsKey(id);
    internal string Display(string id) => string.Join(", ", _keys[id].Select(ShortcutText.Of).Distinct());

    internal static bool Allowed(KeyGesture key)
    {
        var modifiers = key.KeyModifiers;
        // Protect system and menu access, focus traversal, and the universal cancellation path.
        if ((modifiers & KeyModifiers.Meta) != 0 &&
            Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers != KeyModifiers.Meta) return false;
        var code = (int)key.Key;
        if (modifiers == KeyModifiers.Alt && (code is >= (int)Key.A and <= (int)Key.Z || key.Key is Key.Space or Key.F4)) return false;
        if (key.Key == Key.F10 && modifiers is KeyModifiers.None or KeyModifiers.Shift) return false;
        if (key.Key == Key.Delete && modifiers.HasFlag(KeyModifiers.Control | KeyModifiers.Alt)) return false;
        if (key.Key == Key.Space && modifiers == KeyModifiers.None) return false; // slideshow pause
        if (modifiers == KeyModifiers.Meta && key.Key is Key.Q or Key.H or Key.M or Key.Space) return false;
        return code is >= (int)Key.A and <= (int)Key.Z or >= (int)Key.D0 and <= (int)Key.D9
            or >= (int)Key.NumPad0 and <= (int)Key.Divide or >= (int)Key.F1 and <= (int)Key.F24
            || key.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End
            or Key.PageUp or Key.PageDown or Key.Back or Key.Delete or Key.Insert or Key.Space
            or Key.OemPlus or Key.OemMinus or Key.OemComma or Key.OemPeriod or Key.OemQuestion or Key.OemTilde
            or Key.OemOpenBrackets or Key.OemCloseBrackets or Key.OemSemicolon or Key.OemQuotes or Key.OemPipe or Key.OemBackslash;
    }

    private static string Encode(KeyGesture key)
    {
        var modifiers = key.KeyModifiers;
        return (modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl+" : "")
            + (modifiers.HasFlag(KeyModifiers.Meta) ? "Meta+" : "")
            + (modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "")
            + (modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "") + key.Key;
    }

    private static bool TryParse(string value, out KeyGesture key)
    {
        key = null!;
        if (value is not { Length: > 0 and <= 64 }) return false;
        var parts = value.Split('+');
        if (parts.Length > 5 || !Enum.TryParse<Key>(parts[^1], out var code) || !Enum.IsDefined(code)
            || !char.IsAsciiLetter(parts[^1][0]) || parts[^1].Contains(',')) return false;
        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var flag = part switch
            {
                "Ctrl" => KeyModifiers.Control, "Meta" => KeyModifiers.Meta, "Alt" => KeyModifiers.Alt,
                "Shift" => KeyModifiers.Shift, _ => KeyModifiers.None,
            };
            if (flag == KeyModifiers.None || (modifiers & flag) != 0) return false;
            modifiers |= flag;
        }
        key = new KeyGesture(code, modifiers);
        return Allowed(key);
    }

    private string? Conflict(string id, KeyGesture candidate)
    {
        // Use the same alias handling as dispatch (e.g. the two plus keys).
        var input = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = candidate.Key, KeyModifiers = candidate.KeyModifiers };
        foreach (var (other, gestures) in _keys)
        {
            if (id == other || id == "app.exit" && other == "view.exitMode" && candidate.Key == Key.Escape) continue;
            if (gestures.Any(gesture => gesture.Matches(input))) return other;
        }
        return null;
    }

    internal string? Assign(string id, KeyGesture candidate)
    {
        if (!Allowed(candidate)) throw new ArgumentException(nameof(candidate));
        if (Conflict(id, candidate) is { } other) return other;
        _overrides[id] = Encode(candidate);
        _keys[id] = [candidate];
        return null;
    }

    internal void Clear(string id)
    {
        if (_defaults[id].Length == 0) { Restore(id); return; }
        _overrides[id] = "";
        _keys[id] = [];
    }

    internal (KeyGesture Key, string Other)? RestoreOne(string id)
    {
        foreach (var key in _defaults[id])
            if (Conflict(id, key) is { } other) return (key, other);
        Restore(id);
        return null;
    }

    internal void RestoreAll()
    {
        foreach (var id in _defaults.Keys) Restore(id);
    }

    private void Restore(string id)
    {
        _overrides.Remove(id);
        _keys[id] = _defaults[id];
    }
}
