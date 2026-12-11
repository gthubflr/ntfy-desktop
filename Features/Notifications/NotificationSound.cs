using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;
using NtfyDesktop.Features.Settings;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace NtfyDesktop.Features.Notifications;

public enum NotificationSoundMode
{
    /// <summary>The sound built into this copy of the app (Windows sound if none was built in).</summary>
    Default = 0,
    Windows = 1,
    Custom = 2,
    Silent = 3,
}

/// <summary>What to do for a notification: mute the toast's own sound and/or
/// play <see cref="File"/> ourselves.</summary>
public sealed record SoundChoice(bool MuteToast, string? File)
{
    public static readonly SoundChoice Windows = new(false, null);
}

/// <summary>
/// The app-wide notification sound. Windows ignores custom audio files in toasts from
/// unpackaged desktop apps, so for our own sounds the toast is muted and the file is played
/// here. The choice applies to every priority; only the Windows mode keeps the distinct High
/// and Urgent sounds.
/// Playback is plain PlaySound on a WAV (other formats are converted once): the WPF and MCI
/// players depend on Windows Media Player components that fail on some machines.
/// </summary>
public sealed class NotificationSound(AppSettings settings)
{
    public const long MaxCustomBytes = 5 * 1024 * 1024;
    public static readonly IReadOnlyList<string> Extensions = [".wav", ".mp3", ".m4a", ".wma", ".aac"];

    private const string BuiltInResource = "default-sound.m4a";
    private const string CustomName = "custom";

    public static string Folder => Path.Combine(App.DataPath, "sounds");

    public SoundChoice Resolve() => settings.SoundMode switch
    {
        NotificationSoundMode.Silent  => new(true, null),
        NotificationSoundMode.Windows => SoundChoice.Windows,
        NotificationSoundMode.Custom  => FromFile(CustomPath(settings.CustomSoundFile)),
        _                             => FromFile(ExtractBuiltIn()),
    };

    /// <summary>True for the names <see cref="UseCustomFile"/> produces (also guards imports).</summary>
    public static bool IsCustomFileName(string? name) =>
        name is not null && Extensions.Any(e => name == CustomName + e);

    /// <summary>Copies the file into the data folder, so it keeps working if the original moves.</summary>
    public async Task UseCustomFileAsync(string source)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(extension))
            throw new InvalidOperationException($"Use one of these file types: {string.Join(", ", Extensions)}");
        if (new FileInfo(source).Length > MaxCustomBytes)
            throw new InvalidOperationException("The sound file may be at most 5 MB.");

        await ToWavAsync(source); // throws for a file Windows can't decode

        Directory.CreateDirectory(Folder);
        var name = CustomName + extension;
        System.IO.File.Copy(source, Path.Combine(Folder, name), overwrite: true);

        settings.CustomSoundFile = name;
        settings.SoundMode = NotificationSoundMode.Custom;
        settings.Save();
    }

    /// <summary>Plays the file unless Windows is currently holding back notifications.
    /// Safe to call from any thread.</summary>
    public void PlayForNotification(string file)
    {
        if (WindowsAllowsSound()) Play(file);
    }

    public void Play(string file) => _ = PlayAsync(file);

    private static async Task PlayAsync(string file)
    {
        try
        {
            const uint async = 0x1, noDefault = 0x2, fileName = 0x20000;
            var wav = await ToWavAsync(file);
            PlaySound(wav, 0, async | noDefault | fileName);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Sound] could not play {file}: {ex.Message}");
        }
    }

    /// <summary>The file itself if it is a WAV, otherwise a cached WAV conversion of it. The
    /// cache is named by content, so a replaced sound can never play its predecessor.</summary>
    internal static async Task<string> ToWavAsync(string file)
    {
        if (Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase)) return file;

        var hash = Convert.ToHexString(SHA256.HashData(await System.IO.File.ReadAllBytesAsync(file)))[..16];
        var wav = Path.Combine(Folder, $"converted-{hash}.wav");
        if (System.IO.File.Exists(wav)) return wav;

        Directory.CreateDirectory(Folder);
        var partial = wav + ".part";
        await System.IO.File.WriteAllBytesAsync(partial, []);

        var source = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
        var target = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(partial));
        var job = await new MediaTranscoder().PrepareFileTranscodeAsync(
            source, target, MediaEncodingProfile.CreateWav(AudioEncodingQuality.High));
        if (!job.CanTranscode)
            throw new InvalidOperationException($"Windows can't decode this file ({job.FailureReason}).");
        await job.TranscodeAsync();

        System.IO.File.Move(partial, wav, overwrite: true);
        return wav;
    }

    private static SoundChoice FromFile(string? path) =>
        path is not null ? new(true, path) : SoundChoice.Windows;

    private static string? CustomPath(string name)
    {
        if (!IsCustomFileName(name)) return null;
        var path = Path.Combine(Folder, name);
        return System.IO.File.Exists(path) ? path : null;
    }

    private static string? ExtractBuiltIn()
    {
        try
        {
            using var resource = typeof(NotificationSound).Assembly.GetManifestResourceStream(BuiltInResource);
            if (resource is null) return null;

            var path = Path.Combine(Folder, BuiltInResource);
            if (!System.IO.File.Exists(path) || new FileInfo(path).Length != resource.Length)
            {
                Directory.CreateDirectory(Folder);
                using var file = System.IO.File.Create(path);
                resource.CopyTo(file);
            }
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[Sound] built-in sound unavailable: {ex.Message}");
            return null;
        }
    }

    // A sound we play ourselves would bypass the user's Windows settings, so honour the ones
    // that can be read: full screen / presentation / quiet time, and the per-app sound switch.
    private static bool WindowsAllowsSound()
    {
        const int acceptsNotifications = 5, runningStoreApp = 7;
        if (SHQueryUserNotificationState(out var state) == 0
            && state is not (acceptsNotifications or runningStoreApp))
            return false;

        // Windows stores the per-app "play a sound" switch being off as an empty SoundFile.
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\NtfyDesktop");
        return key?.GetValue("SoundFile") is not "";
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(string name, nint module, uint flags);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
