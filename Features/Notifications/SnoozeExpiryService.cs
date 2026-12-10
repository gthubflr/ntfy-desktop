using Microsoft.Extensions.Hosting;

namespace NtfyDesktop.Features.Notifications;

/// <summary>Lifts expired snoozes so the UI follows. Polls instead of arming one timer so
/// that sleep/hibernate and clock changes can't make a snooze overrun. Toast delivery
/// doesn't depend on this: <see cref="NotificationGate"/> compares against the clock.</summary>
public sealed class SnoozeExpiryService(NotificationGate gate) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Yield first: the event bus is initialised before the host starts, but the
            // UI subscribers are only wired up afterwards.
            using var timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                gate.ExpireSnoozes();
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
