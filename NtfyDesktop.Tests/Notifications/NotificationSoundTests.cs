using NtfyDesktop.Domain;
using NtfyDesktop.Features.Notifications;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Settings.Transfer;

namespace NtfyDesktop.Tests.Notifications;

[Collection("app-state")]
public sealed class NotificationSoundTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly AppSettings _settings = new();
    private readonly NotificationSound _sound;

    public NotificationSoundTests()
    {
        _settings.Migrate();
        _sound = new NotificationSound(_settings);
    }

    public void Dispose() => _env.Dispose();

    // A real (very short, silent) WAV, so conversion has something decodable to work with.
    private static readonly byte[] Tone = SilentWav();

    private string MakeFile(string name)
    {
        var path = Path.Combine(_env.DataPath, name);
        File.WriteAllBytes(path, Tone);
        return path;
    }

    private static byte[] SilentWav()
    {
        using var memory = new MemoryStream();
        using var w = new BinaryWriter(memory);
        const int rate = 8000, bytes = 1600;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes); w.Write(new byte[bytes]);
        w.Flush();
        return memory.ToArray();
    }

    [Fact]
    public void Default_plays_the_built_in_sound_when_the_build_has_one()
    {
        var builtIn = typeof(NotificationSound).Assembly.GetManifestResourceNames().Contains("default-sound.m4a");

        var choice = _sound.Resolve();

        Assert.Equal(builtIn, choice.MuteToast);
        Assert.Equal(builtIn, File.Exists(choice.File));
    }

    [Fact]
    public void Windows_and_silent_need_no_file()
    {
        _settings.SoundMode = NotificationSoundMode.Windows;
        Assert.Equal(new SoundChoice(false, null), _sound.Resolve());

        _settings.SoundMode = NotificationSoundMode.Silent;
        Assert.Equal(new SoundChoice(true, null), _sound.Resolve());
    }

    [Fact]
    public async Task Built_in_sound_converts_to_a_playable_wav()
    {
        if (_sound.Resolve().File is not { } builtIn) return; // build without the local sound

        var wav = await NotificationSound.ToWavAsync(builtIn);

        Assert.EndsWith(".wav", wav);
        Assert.Equal("RIFF"u8.ToArray(), File.ReadAllBytes(wav)[..4]);
        Assert.True(new FileInfo(wav).Length > 1000);
    }

    [Fact]
    public async Task Own_file_is_copied_and_falls_back_to_windows_when_it_disappears()
    {
        await _sound.UseCustomFileAsync(MakeFile("My Tone.WAV"));
        var copy = _sound.Resolve().File!;
        Assert.Equal(Path.Combine(_env.DataPath, "sounds", "custom.wav"), copy);

        File.Delete(copy);
        Assert.Equal(SoundChoice.Windows, _sound.Resolve());
    }

    [Fact]
    public Task Other_file_types_are_refused() =>
        Assert.ThrowsAsync<InvalidOperationException>(() => _sound.UseCustomFileAsync(MakeFile("tool.exe")));

    [Fact]
    public async Task Undecodable_files_are_refused_and_change_nothing()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => _sound.UseCustomFileAsync(MakeBroken("broken.mp3")));
        Assert.Equal(NotificationSoundMode.Default, _settings.SoundMode);
    }

    private string MakeBroken(string name)
    {
        var path = Path.Combine(_env.DataPath, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    [Fact]
    public async Task Own_file_travels_with_the_export()
    {
        await _sound.UseCustomFileAsync(MakeFile("tone.wav"));
        var export = SettingsTransfer.Export(_env.DataPath, "password-123");
        var target = Path.Combine(_env.DataPath, "target");

        SettingsTransfer.Apply(target, SettingsTransfer.Prepare(target, export, "password-123"));

        Assert.Equal(Tone, File.ReadAllBytes(Path.Combine(target, "sounds", "custom.wav")));
    }

    [Theory]
    [InlineData(Priority.Min)]
    [InlineData(Priority.Default)]
    [InlineData(Priority.High)]
    [InlineData(Priority.Urgent)]
    public void Own_sound_replaces_the_windows_sound_at_every_priority(Priority priority) =>
        Assert.Equal("<audio silent=\"true\" />", ToastNotifier.AudioElement(priority, mute: true));

    [Theory]
    [InlineData(Priority.High, "Looping.Call")]
    [InlineData(Priority.Urgent, "Looping.Alarm")]
    public void Windows_mode_keeps_the_warning_sounds(Priority priority, string expected) =>
        Assert.Contains(expected, ToastNotifier.AudioElement(priority, mute: false));
}
