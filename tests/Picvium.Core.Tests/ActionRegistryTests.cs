using Picvium.Core.Commands;

namespace Picvium.Core.Tests;

public sealed class ActionRegistryTests
{
    private static ActionDescriptor Action(string id = "test.run", Func<object?, CancellationToken, Task>? execute = null,
        Func<bool>? enabled = null, Func<bool>? available = null, IReadOnlyList<string>? shortcuts = null)
        => new(id, () => "Test", null, shortcuts ?? [], ActionShortcutScope.Viewer,
            available ?? (() => true), enabled ?? (() => true), execute ?? ((_, _) => Task.CompletedTask));

    [Theory]
    [InlineData("")]
    [InlineData("open")]
    [InlineData("File.open")]
    [InlineData("file..open")]
    [InlineData("file.open folder")]
    [InlineData("파일.open")]
    public void InvalidIdsAndDuplicateIdsCannotReplaceExistingActions(string id)
    {
        var registry = new ActionRegistry();
        registry.Register(Action("file.open"));
        Assert.Throws<ArgumentException>(() => registry.Register(Action(id)));
        Assert.Throws<ArgumentException>(() => registry.Register(Action("file.open")));
        Assert.Single(registry.Actions);
    }

    [Fact]
    public async Task UnknownDisabledAndUnavailableActionsDoNotExecute()
    {
        var enabled = false; var available = true; var calls = 0;
        var registry = new ActionRegistry();
        registry.Register(Action(execute: (p, _) => { Assert.Equal(42, p); calls++; return Task.CompletedTask; },
            enabled: () => enabled, available: () => available));
        Assert.False(await registry.ExecuteAsync("future.command", cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(await registry.ExecuteAsync("test.run", 42, TestContext.Current.CancellationToken));
        enabled = true; available = false;
        Assert.False(await registry.ExecuteAsync("test.run", 42, TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
        available = true;
        Assert.True(await registry.ExecuteAsync("test.run", 42, TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RunningActionCannotReenterAndFailureOrCancellationDoesNotLeaveItBusy()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = new ActionRegistry();
        var calls = 0;
        registry.Register(Action(execute: async (_, _) => { calls++; await gate.Task; }));
        registry.Register(Action("test.other"));
        var first = registry.ExecuteAsync("test.run", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(registry.CanExecute("test.run"));
        Assert.False(await registry.ExecuteAsync("test.run", cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(await registry.ExecuteAsync("test.other", cancellationToken: TestContext.Current.CancellationToken));
        gate.SetException(new IOException("Failure"));
        await Assert.ThrowsAsync<IOException>(() => first);
        Assert.True(registry.CanExecute("test.run"));
        Assert.Equal(1, calls);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registry.ExecuteAsync("test.run", cancellationToken: cancel.Token));
        Assert.Equal(1, calls);
        Assert.True(registry.CanExecute("test.run"));
    }

    [Fact]
    public void ShortcutDefaultsAreCopiedAndNotChangedThroughTheCallerList()
    {
        var shortcuts = new List<string> { "Ctrl+O" };
        var registry = new ActionRegistry();
        registry.Register(Action(shortcuts: shortcuts));
        shortcuts[0] = "Ctrl+S";
        Assert.Equal("Ctrl+O", Assert.Single(registry.Actions["test.run"].DefaultShortcuts));
    }
}
