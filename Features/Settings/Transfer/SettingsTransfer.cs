using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NtfyDesktop.Features.Notifications;

namespace NtfyDesktop.Features.Settings.Transfer;

/// <summary>A problem the user can act on; the message is shown as is.</summary>
public sealed class TransferException(string message) : Exception(message);

public sealed record ServerSecret(Guid ServerId, string AccessToken, string Password);
public sealed record PackFile(string Name, string Content);
public sealed record SoundFile(string Name, byte[] Data);

/// <summary>The decrypted content of an export file.</summary>
public sealed record TransferPayload(
    AppSettings Settings,
    List<ServerSecret> Secrets,
    string AiApiKey,
    List<PackFile> RulePacks,
    SoundFile? Sound = null);

/// <summary>A validated, ready-to-write import.</summary>
public sealed record ImportPlan(AppSettings Settings, IReadOnlyList<PackFile> RulePacks, SoundFile? Sound);

/// <summary>
/// Moves the configuration between machines. Credentials are DPAPI-bound to one Windows
/// account on disk, so the export decrypts them and then encrypts the whole file with a
/// key derived from the user's password (PBKDF2-SHA256 → AES-256-GCM). The history
/// database key and the window placement are machine-local and never exported.
/// </summary>
public static class SettingsTransfer
{
    public const int MinPasswordLength = 8;

    private const string Format = "ntfy-desktop-settings";
    private const int Version = 1;
    private const int Iterations = 600_000;
    private const int KeyBytes = 32, SaltBytes = 16, NonceBytes = 12, TagBytes = 16;

    private sealed record Envelope(string Format, int Version, int Iterations,
        byte[] Salt, byte[] Nonce, byte[] Tag, byte[] Data);

    private static readonly JsonSerializerOptions _envelopeJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string Export(string dataPath, string password)
    {
        if (password.Length < MinPasswordLength)
            throw new TransferException($"The password needs at least {MinPasswordLength} characters.");

        var settings = ReadSettings(dataPath)
                       ?? throw new TransferException($"No settings found in {dataPath}.");
        settings.Migrate();

        var secrets = settings.Servers
            .Select(s => new ServerSecret(s.Id,
                Reveal(s.EncryptedAccessToken, $"access token of server “{s.DisplayLabel}”"),
                Reveal(s.EncryptedPassword, $"password of server “{s.DisplayLabel}”")))
            .ToList();
        var aiKey = Reveal(settings.EncryptedAiApiKey, "AI API key");

        foreach (var server in settings.Servers)
        {
            server.EncryptedAccessToken = string.Empty;
            server.EncryptedPassword = string.Empty;
        }
        settings.EncryptedAccessToken = string.Empty;
        settings.EncryptedAiApiKey = string.Empty;
        settings.EncryptedHistoryKey = string.Empty;
        settings.Window = new WindowPlacement();

        var rules = Path.Combine(dataPath, "rules");
        var packs = Directory.Exists(rules)
            ? Directory.EnumerateFiles(rules, "*.json")
                .Select(f => new PackFile(Path.GetFileName(f), File.ReadAllText(f)))
                .ToList()
            : [];

        var plain = JsonSerializer.SerializeToUtf8Bytes(
            new TransferPayload(settings, secrets, aiKey, packs, ReadSound(dataPath, settings)),
            AppSettings.JsonOptions);
        return Encrypt(plain, password);
    }

    public static void ExportToFile(string dataPath, string file, string password)
    {
        var live = Path.GetFullPath(Path.Combine(dataPath, "settings.json"));
        if (string.Equals(Path.GetFullPath(file), live, StringComparison.OrdinalIgnoreCase))
            throw new TransferException("That is the app's own settings file. Export to a different file.");

        File.WriteAllText(file, Export(dataPath, password));
    }

    /// <summary>Decrypts and validates an export without touching anything on disk.</summary>
    public static ImportPlan Prepare(string dataPath, string fileContent, string password)
    {
        var payload = Decrypt(fileContent, password);
        var settings = payload.Settings;

        if (settings?.Servers is not { Count: > 0 } || settings.Topics is null
            || settings.Servers.Any(s => s is null) || settings.Topics.Any(t => t?.Name is null)
            || payload.Secrets is null || payload.RulePacks is null)
            throw new TransferException("The export file is incomplete.");

        foreach (var pack in payload.RulePacks)
            if (!IsPlainJsonFileName(pack?.Name) || pack!.Content is null)
                throw new TransferException($"The export contains an invalid rule pack name: {pack?.Name}");

        if (payload.Sound is { } sound
            && (!NotificationSound.IsCustomFileName(sound.Name) || sound.Data is null
                || sound.Data.Length > NotificationSound.MaxCustomBytes))
            throw new TransferException("The export contains an invalid sound file.");

        foreach (var server in settings.Servers)
        {
            var secret = payload.Secrets.FirstOrDefault(s => s.ServerId == server.Id);
            server.EncryptedAccessToken = TokenProtector.Encrypt(secret?.AccessToken ?? string.Empty);
            server.EncryptedPassword = TokenProtector.Encrypt(secret?.Password ?? string.Empty);
        }
        settings.EncryptedAccessToken = string.Empty;
        settings.SetAiApiKey(payload.AiApiKey);

        // Machine-local values stay: without the old key the history database is unreadable.
        var current = ReadSettings(dataPath);
        settings.EncryptedHistoryKey = current?.EncryptedHistoryKey ?? string.Empty;
        settings.Window = current?.Window ?? new WindowPlacement();
        settings.Migrate();

        return new ImportPlan(settings, payload.RulePacks, payload.Sound);
    }

    /// <summary>Writes a prepared import, keeping a ".before-import" copy of every file
    /// replaced. All or nothing: a failed write puts the earlier files back.</summary>
    public static void Apply(string dataPath, ImportPlan plan)
    {
        var rules = Path.Combine(dataPath, "rules");
        var sounds = Path.Combine(dataPath, "sounds");
        var files = plan.RulePacks
            .Select(p => (Path: Path.Combine(rules, p.Name), Content: Encoding.UTF8.GetBytes(p.Content)))
            .ToList();
        if (plan.Sound is { } sound)
        {
            Directory.CreateDirectory(sounds);
            files.Add((Path.Combine(sounds, sound.Name), sound.Data));
        }
        files.Add((Path.Combine(dataPath, "settings.json"),
            JsonSerializer.SerializeToUtf8Bytes(plan.Settings, AppSettings.JsonOptions)));

        Directory.CreateDirectory(dataPath);
        if (plan.RulePacks.Count > 0) Directory.CreateDirectory(rules);

        var written = new List<(string Path, bool Existed)>();
        try
        {
            foreach (var (path, content) in files)
            {
                var existed = File.Exists(path);
                WriteWithBackup(path, content);
                written.Add((path, existed));
            }
        }
        catch
        {
            foreach (var (path, existed) in written)
            {
                if (existed) File.Copy(path + ".before-import", path, overwrite: true);
                else File.Delete(path);
            }
            throw;
        }
    }

    private static void WriteWithBackup(string path, byte[] content)
    {
        if (File.Exists(path)) File.Copy(path, path + ".before-import", overwrite: true);
        var temp = path + ".importing";
        File.WriteAllBytes(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    private static SoundFile? ReadSound(string dataPath, AppSettings settings)
    {
        if (!NotificationSound.IsCustomFileName(settings.CustomSoundFile)) return null;
        var path = Path.Combine(dataPath, "sounds", settings.CustomSoundFile);
        return File.Exists(path)
            ? new SoundFile(settings.CustomSoundFile, File.ReadAllBytes(path))
            : null;
    }

    // Strict on purpose: AppSettings.Load falls back to defaults on a damaged file, which
    // here would export an empty configuration or discard the history key.
    private static AppSettings? ReadSettings(string dataPath)
    {
        var path = Path.Combine(dataPath, "settings.json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), AppSettings.JsonOptions);
        }
        catch (JsonException)
        {
            throw new TransferException($"{path} is damaged and was left unchanged.");
        }
    }

    private static string Reveal(string encrypted, string what)
    {
        var plain = TokenProtector.Decrypt(encrypted);
        if (!string.IsNullOrEmpty(encrypted) && plain.Length == 0)
            throw new TransferException($"Could not decrypt the {what}. Enter it again, then export.");
        return plain;
    }

    // Rejects anything that could land outside the rules folder.
    private static bool IsPlainJsonFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static string Encrypt(byte[] plain, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var data = new byte[plain.Length];
        var tag = new byte[TagBytes];

        using (var aes = new AesGcm(DeriveKey(password, salt, Iterations), TagBytes))
            aes.Encrypt(nonce, plain, data, tag);
        CryptographicOperations.ZeroMemory(plain);

        return JsonSerializer.Serialize(
            new Envelope(Format, Version, Iterations, salt, nonce, tag, data), _envelopeJson);
    }

    private static TransferPayload Decrypt(string content, string password)
    {
        Envelope? envelope;
        try
        {
            envelope = JsonNode.Parse(content) is JsonObject
                ? JsonSerializer.Deserialize<Envelope>(content, _envelopeJson)
                : null;
        }
        catch (JsonException)
        {
            envelope = null;
        }

        if (envelope is not { Format: Format, Salt.Length: SaltBytes, Nonce.Length: NonceBytes, Tag.Length: TagBytes, Data: not null })
            throw new TransferException("This is not an ntfy Desktop settings export.");
        if (envelope.Version != Version)
            throw new TransferException($"Unsupported export version {envelope.Version}.");
        // Bounded so a crafted file can't hang the app in key derivation.
        if (envelope.Iterations is < 100_000 or > 5_000_000)
            throw new TransferException("The export file has implausible encryption parameters.");

        var plain = new byte[envelope.Data.Length];
        try
        {
            using var aes = new AesGcm(DeriveKey(password, envelope.Salt, envelope.Iterations), TagBytes);
            aes.Decrypt(envelope.Nonce, envelope.Data, envelope.Tag, plain);
        }
        catch (CryptographicException)
        {
            throw new TransferException("Wrong password, or the file is damaged.");
        }

        try
        {
            return JsonSerializer.Deserialize<TransferPayload>(plain, AppSettings.JsonOptions)
                   ?? throw new TransferException("The export file is empty.");
        }
        catch (JsonException)
        {
            throw new TransferException("The export file is incomplete.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations,
            HashAlgorithmName.SHA256, KeyBytes);
}
