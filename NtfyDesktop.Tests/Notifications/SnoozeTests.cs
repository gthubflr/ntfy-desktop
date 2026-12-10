using NtfyDesktop.Features.Notifications;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Tests.Notifications;

[Collection("app-state")]
public sealed class SnoozeTests : IDisposable
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly TestEnvironment _env = new();
    private readonly FakeClock _clock = new();
    private readonly AppSettings _settings = new();
    private readonly TopicSettings _topic = new() { Name = "alerts" };
    private readonly NotificationGate _gate;

    public SnoozeTests()
    {
        _settings.Migrate();            // the real app always has a server
        _settings.Topics.Add(_topic);
        _gate = new NotificationGate(_settings, _clock);
    }

    public void Dispose() => _env.Dispose();

    [Fact]
    public void Global_snooze_mutes_every_topic_until_it_runs_out()
    {
        _gate.SnoozeAll(_clock.Now.AddHours(1));
        Assert.True(_gate.IsGloballyPaused);
        Assert.True(_gate.IsTopicPaused(_topic.Id));

        _clock.Now = _clock.Now.AddHours(1);
        Assert.False(_gate.IsGloballyPaused);
        Assert.False(_gate.IsTopicPaused(_topic.Id));
    }

    [Fact]
    public void Topic_snooze_leaves_the_global_state_alone()
    {
        _gate.SnoozeTopic(_topic.Id, _clock.Now.AddHours(8));

        Assert.True(_gate.IsTopicPaused(_topic.Id));
        Assert.True(_gate.IsTopicSpecificallyPaused(_topic.Id));
        Assert.False(_gate.IsGloballyPaused);
    }

    [Fact]
    public void Expiry_clears_snoozes_that_ran_out_while_the_app_was_closed()
    {
        _settings.SnoozedUntil = _clock.Now.AddHours(-3);
        _topic.SnoozedUntil = _clock.Now.AddHours(-1);

        _gate.ExpireSnoozes();

        Assert.Null(_settings.SnoozedUntil);
        Assert.Null(_topic.SnoozedUntil);
        Assert.True(File.Exists(Path.Combine(_env.DataPath, "settings.json")));
    }

    [Fact]
    public void Expiry_still_clears_the_snooze_when_saving_fails()
    {
        Directory.CreateDirectory(Path.Combine(_env.DataPath, "settings.json")); // blocks the save
        _settings.SnoozedUntil = _clock.Now.AddHours(-1);

        _gate.ExpireSnoozes();

        Assert.Null(_settings.SnoozedUntil);
    }

    [Fact]
    public void Expiry_keeps_a_manual_pause()
    {
        _gate.PauseAll();
        _gate.ExpireSnoozes();
        Assert.True(_gate.IsGloballyPaused);
    }

    [Fact]
    public void Resume_ends_a_snooze_and_pause_replaces_it()
    {
        _gate.SnoozeAll(_clock.Now.AddHours(1));
        _gate.ResumeAll();
        Assert.False(_gate.IsGloballyPaused);

        _gate.SnoozeAll(_clock.Now.AddHours(1));
        _gate.PauseAll();
        _clock.Now = _clock.Now.AddDays(1);
        Assert.True(_gate.IsGloballyPaused);
    }

    [Fact]
    public void Snooze_survives_a_restart_and_a_topic_edit()
    {
        var until = _clock.Now.AddHours(8);
        _gate.SnoozeTopic(_topic.Id, until);

        var reloaded = AppSettings.Load();
        Assert.Equal(until, reloaded.Topics.Single().SnoozedUntil);

        var edited = TopicEditorViewModel.FromTopic(_topic, [], Guid.Empty, []).ToTopic();
        Assert.Equal(until, edited.SnoozedUntil);
    }

    [Theory]
    [InlineData(14, 10, 11)]  // afternoon → next day
    [InlineData(2, 10, 10)]   // small hours → the coming morning
    public void Until_tomorrow_means_eight_in_the_morning(int hour, int day, int expectedDay)
    {
        var local = new DateTime(2026, 12, day, hour, 0, 0);
        var now = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));

        var until = SnoozeOptions.Resolve(SnoozeDuration.UntilTomorrow, now);

        Assert.Equal(new DateTime(2026, 12, expectedDay, 8, 0, 0), until.DateTime);
    }
}
