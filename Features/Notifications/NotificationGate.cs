using System.Diagnostics;
using System.IO;
using NtfyDesktop.Core.Messaging;
using NtfyDesktop.Features.Notifications.Events;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Features.Notifications;

// Owns the notification-pause read/write surface. Writes through to
// AppSettings (global) and TopicSettings (per topic).
//
// Two kinds of mute share this gate: the manual pause (IsPaused, until resumed) and the
// timed snooze (SnoozedUntil, expires by itself). At most one of them is set per scope.
//
// Per-topic pause is keyed by TopicId (topic names are no longer unique across
// servers). The pause axis is independent of the socket: sockets stay open while
// paused, messages still arrive and are persisted, only the toast is suppressed
// (see ShowToastNotification).
//
// Pause changes are broadcast on the bus: NotificationsStatusChanged (global) and
// TopicNotificationsStatusChanged (per topic). Fire-and-forget — consumers are UI
// surfaces that re-read / update targeted state.
public sealed class NotificationGate(AppSettings settings, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public NotificationStatus GlobalStatus =>
        IsGloballyPaused ? NotificationStatus.Paused : NotificationStatus.Active;

    public bool IsGloballyPaused => settings.IsPaused || IsRunning(settings.SnoozedUntil);

    /// <summary>End of the running global snooze, or null when not snoozed.</summary>
    public DateTimeOffset? GlobalSnoozedUntil =>
        IsRunning(settings.SnoozedUntil) ? settings.SnoozedUntil : null;

    public bool IsTopicPaused(Guid topicId) =>
        IsGloballyPaused || IsTopicSpecificallyPaused(topicId);

    // True only when the topic itself is paused or snoozed (ignores global pause).
    // Used by UI surfaces that need to distinguish "topic-specific pause" from
    // "everything paused".
    public bool IsTopicSpecificallyPaused(Guid topicId) =>
        settings.GetTopicById(topicId) is { } t && (t.IsPaused || IsRunning(t.SnoozedUntil));

    public DateTimeOffset? TopicSnoozedUntil(Guid topicId) =>
        settings.GetTopicById(topicId) is { } t && IsRunning(t.SnoozedUntil) ? t.SnoozedUntil : null;

    public void PauseAll() => SetGlobal(paused: true, until: null);

    public void ResumeAll() => SetGlobal(paused: false, until: null);

    public void SnoozeAll(DateTimeOffset until) => SetGlobal(paused: false, until);

    public void PauseTopic(Guid topicId) => SetTopic(topicId, paused: true, until: null);

    public void ResumeTopic(Guid topicId) => SetTopic(topicId, paused: false, until: null);

    public void SnoozeTopic(Guid topicId, DateTimeOffset until) => SetTopic(topicId, paused: false, until);

    /// <summary>Clears snoozes whose time has passed (including ones that ran out while the
    /// app was closed) and announces the change.</summary>
    public void ExpireSnoozes()
    {
        var globalExpired = HasRunOut(settings.SnoozedUntil);
        if (globalExpired) settings.SnoozedUntil = null;

        var expiredTopics = new List<TopicSettings>();
        foreach (var topic in settings.Topics.ToList())
        {
            if (!HasRunOut(topic.SnoozedUntil)) continue;
            topic.SnoozedUntil = null;
            expiredTopics.Add(topic);
        }

        if (!globalExpired && expiredTopics.Count == 0) return;

        // A locked settings.json must not keep the UI showing a snooze that has ended;
        // the next save persists the cleared values.
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[Snooze] could not save: {ex.Message}");
        }

        foreach (var topic in expiredTopics)
            _ = new TopicNotificationsStatusChanged(topic.Id, topic.IsPaused).PublishAsync();
        if (globalExpired)
            _ = new NotificationsStatusChanged().PublishAsync();
    }

    private void SetGlobal(bool paused, DateTimeOffset? until)
    {
        if (settings.IsPaused == paused && settings.SnoozedUntil == until) return;
        settings.IsPaused = paused;
        settings.SnoozedUntil = until;
        settings.Save();
        _ = new NotificationsStatusChanged().PublishAsync();
    }

    private void SetTopic(Guid topicId, bool paused, DateTimeOffset? until)
    {
        var t = settings.GetTopicById(topicId);
        if (t is null || (t.IsPaused == paused && t.SnoozedUntil == until)) return;
        t.IsPaused = paused;
        t.SnoozedUntil = until;
        settings.Save();
        _ = new TopicNotificationsStatusChanged(topicId, paused || until is not null).PublishAsync();
    }

    private bool IsRunning(DateTimeOffset? until) => until > _clock.GetUtcNow();

    private bool HasRunOut(DateTimeOffset? until) => until <= _clock.GetUtcNow();
}
