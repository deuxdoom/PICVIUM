using Avalonia.Input;
using Avalonia.Input.Platform;

namespace Picvium.App;

/// <summary>
/// Readable shortcut text for menus, tooltips and lists: "Ctrl+-", "←", "Esc" instead of key names such as OemMinus,
/// which Avalonia's invariant format prints when the platform registers no format. Registered on the app builder so
/// menu shortcut columns use it too.
/// </summary>
internal static class ShortcutText
{
    internal static KeyGestureFormatInfo Format { get; } = new(new Dictionary<Key, string>
    {
        [Key.Left] = "←", [Key.Right] = "→", [Key.Up] = "↑", [Key.Down] = "↓", [Key.Escape] = "Esc", [Key.Enter] = "Enter",
        [Key.PageUp] = "PgUp", [Key.PageDown] = "PgDn", [Key.Delete] = "Del", [Key.Insert] = "Ins", [Key.Space] = "Space",
    }, "Win", "Ctrl", "Alt", "Shift");

    internal static string Of(KeyGesture gesture) => gesture.ToString("p", Format);

    internal static string Of(string shortcut) => Of(KeyGesture.Parse(shortcut));
}
