using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;

namespace Picvium.App.Controls;

/// <summary>Retains standard menu interaction, but cancels delayed hover work when a popup session ends.</summary>
public sealed class PositionedContextMenu : ContextMenu
{
    protected override Type StyleKeyOverride => typeof(ContextMenu);
    public PositionedContextMenu() : this(new HoverScope()) { }
    private PositionedContextMenu(HoverScope scope)
        : base(new Interaction(scope))
    {
        Opened += (_, _) => scope.Clear();
        Closed += (_, _) => scope.Clear();
        DetachedFromVisualTree += (_, _) => scope.Clear();
    }

    private sealed class Interaction(HoverScope scope) : DefaultMenuInteractionHandler(true)
    {
        protected override void PointerExited(object? sender, RoutedEventArgs e)
        {
            if (e.Source is not MenuItem { HasSubMenu: true } item) { base.PointerExited(sender, e); return; }
            // v12's delayed exit closes a submenu even after the parent is hovered again or a new popup opens.
            // Keep the normal handler for every other input; cancel this exit work with the owning popup.
            scope.Schedule(() =>
            {
                if (!item.IsPointerOver && !item.GetLogicalDescendants().OfType<Control>().Any(c => c.IsPointerOver))
                    item.IsSubMenuOpen = false;
            }, MenuShowDelay);
        }
    }

    private sealed class HoverScope
    {
        private int _generation;
        private readonly HashSet<IDisposable> _pending = [];
        internal void Schedule(Action action, TimeSpan delay)
        {
            var generation = _generation;
            IDisposable? timer = null;
            timer = DispatcherTimer.RunOnce(() =>
            {
                if (timer is not null) _pending.Remove(timer);
                if (generation == _generation) action();
            }, delay);
            _pending.Add(timer);
        }
        internal void Clear()
        {
            _generation++;
            foreach (var timer in _pending) timer.Dispose();
            _pending.Clear();
        }
    }
}
