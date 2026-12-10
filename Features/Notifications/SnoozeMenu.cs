using System.Windows.Controls;

namespace NtfyDesktop.Features.Notifications;

/// <summary>Builds the "1 hour / 8 hours / until tomorrow" entries shared by the title
/// bar, the topic context menu and the tray menu.</summary>
public static class SnoozeMenu
{
    public static void AddItems(ItemCollection items, Action<DateTimeOffset> snooze)
    {
        foreach (var (label, duration) in SnoozeOptions.All)
        {
            var item = new MenuItem { Header = label };
            // Resolved on click, not when the menu is built — the tray menu lives for days.
            item.Click += (_, _) => snooze(SnoozeOptions.Resolve(duration, DateTimeOffset.Now));
            items.Add(item);
        }
    }
}
