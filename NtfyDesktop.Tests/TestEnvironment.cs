using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NtfyDesktop.Core.Messaging;

namespace NtfyDesktop.Tests;

/// <summary>Points App.DataPath at a throw-away folder (tests must never touch the real
/// profile) and provides the event bus that publishing code expects.</summary>
public sealed class TestEnvironment : IDisposable
{
    private readonly string _previous = App.DataPath;

    public string DataPath { get; } =
        Path.Combine(Path.GetTempPath(), "ntfy-desktop-tests", Guid.NewGuid().ToString("N"));

    public TestEnvironment()
    {
        Directory.CreateDirectory(DataPath);
        App.DataPath = DataPath;

        var provider = new ServiceCollection().BuildServiceProvider();
        EventBusHost.Initialize(new EventBus(new WeakReferenceMessenger(), new ImmediateDispatcher(),
            NullLogger<EventBus>.Instance, provider.GetRequiredService<IServiceScopeFactory>()));
    }

    public void Dispose()
    {
        App.DataPath = _previous;
        try { Directory.Delete(DataPath, recursive: true); }
        catch { /* best-effort */ }
    }
}

/// <summary>Tests sharing the static data path / bus must not run in parallel.</summary>
[CollectionDefinition("app-state", DisableParallelization = true)]
public sealed class AppStateCollection;

internal sealed class ImmediateDispatcher : IUIDispatcher
{
    public bool IsOnUIThread() => true;
    public Task InvokeAsync(Func<Task> callback, CancellationToken ct = default) => callback();
}
