using System.Collections.ObjectModel;

namespace Picvium.Core.Commands;

public enum ActionShortcutScope { Global, Viewer, Crop, FullScreen }

/// <summary>Implemented action metadata and live capabilities; no UI framework types or OS API calls.</summary>
public sealed record ActionDescriptor(
    string Id, Func<string> DisplayName, string? IconKey,
    IReadOnlyList<string> DefaultShortcuts, ActionShortcutScope ShortcutScope,
    Func<bool> IsAvailable, Func<bool> CanExecute, Func<object?, CancellationToken, Task> Execute,
    Func<bool?>? IsChecked = null);

/// <summary>Owned by one UI context. Different actions can overlap; a running action cannot re-enter itself.</summary>
public sealed class ActionRegistry
{
    private readonly Dictionary<string, ActionDescriptor> _actions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);
    private readonly ReadOnlyDictionary<string, ActionDescriptor> _view;
    public ActionRegistry() => _view = new(_actions);
    public IReadOnlyDictionary<string, ActionDescriptor> Actions => _view;
    public event EventHandler? StateChanged;

    public void Register(ActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var segments = action.Id?.Split('.');
        if (segments is null || segments.Length < 2 || action.Id!.Length > 128
            || segments.Any(s => s.Length == 0 || s[0] is < 'a' or > 'z'
                || s.Any(c => !char.IsAsciiLetterOrDigit(c))))
            throw new ArgumentException("Action IDs must be ASCII dot-separated names, such as file.open.", nameof(action));
        ArgumentNullException.ThrowIfNull(action.DisplayName);
        ArgumentNullException.ThrowIfNull(action.DefaultShortcuts);
        ArgumentNullException.ThrowIfNull(action.IsAvailable);
        ArgumentNullException.ThrowIfNull(action.CanExecute);
        ArgumentNullException.ThrowIfNull(action.Execute);
        if (!_actions.TryAdd(action.Id!, action with { DefaultShortcuts = Array.AsReadOnly(action.DefaultShortcuts.ToArray()) }))
            throw new ArgumentException($"Duplicate action ID: {action.Id}", nameof(action));
    }

    public bool CanExecute(string id) => _actions.TryGetValue(id, out var action)
        && !_running.Contains(id) && action.IsAvailable() && action.CanExecute();

    public async Task<bool> ExecuteAsync(string id, object? parameter = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanExecute(id)) return false;
        var action = _actions[id];
        _running.Add(id);
        try
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            await action.Execute(parameter, cancellationToken);
            return true;
        }
        finally
        {
            _running.Remove(id);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
