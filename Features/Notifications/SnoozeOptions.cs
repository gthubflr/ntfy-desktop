using System.Globalization;

namespace NtfyDesktop.Features.Notifications;

public enum SnoozeDuration { OneHour, EightHours, UntilTomorrow }

public static class SnoozeOptions
{
    private const int MorningHour = 8;
    private const int NightEndsHour = 5;

    public static readonly IReadOnlyList<(string Label, SnoozeDuration Duration)> All =
    [
        ("For 1 hour", SnoozeDuration.OneHour),
        ("For 8 hours", SnoozeDuration.EightHours),
        ("Until tomorrow", SnoozeDuration.UntilTomorrow),
    ];

    public static DateTimeOffset Resolve(SnoozeDuration duration, DateTimeOffset now) => duration switch
    {
        SnoozeDuration.OneHour    => now.AddHours(1),
        SnoozeDuration.EightHours => now.AddHours(8),
        _                         => NextMorning(now),
    };

    // 08:00 of the next day — except in the small hours, where "tomorrow" means the
    // morning that is about to start.
    private static DateTimeOffset NextMorning(DateTimeOffset now)
    {
        var local = now.ToLocalTime().DateTime;
        var day = local.Hour < NightEndsHour ? local.Date : local.Date.AddDays(1);
        var target = day.AddHours(MorningHour);
        return new DateTimeOffset(target, TimeZoneInfo.Local.GetUtcOffset(target));
    }

    /// <summary>"18:30" today, otherwise "Fri 08:00". No "tomorrow": the text is not rebuilt
    /// at midnight.</summary>
    public static string Describe(DateTimeOffset until, DateTimeOffset now)
    {
        var target = until.ToLocalTime().DateTime;
        return target.Date == now.ToLocalTime().Date
            ? target.ToString("HH:mm")
            : target.ToString("ddd HH:mm", CultureInfo.InvariantCulture);
    }
}
