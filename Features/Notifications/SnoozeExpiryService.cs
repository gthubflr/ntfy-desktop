using System.Diagnostics;
using System.Windows;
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
            using var timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    // On the UI thread, where every other settings change and save happens.
                    await Application.Current.Dispatcher.InvokeAsync(gate.ExpireSnoozes);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Debug.WriteLine($"[Snooze] expiry failed, retrying: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
