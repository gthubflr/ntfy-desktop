using System.Text.Json;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Settings.Transfer;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Tests.Settings;

[Collection("app-state")]
public sealed class SettingsTransferTests : IDisposable
{
    private const string Password = "correct horse battery";

    private readonly TestEnvironment _env = new();
    private readonly string _source;
    private readonly string _target;

    public SettingsTransferTests()
    {
        _source = Path.Combine(_env.DataPath, "source");
        _target = Path.Combine(_env.DataPath, "target");

        App.DataPath = _source;
        var settings = new AppSettings { HistoryRetentionDays = 12 };
        settings.Migrate();
        settings.Servers[0].SetAccessToken("tk_very_secret");
        var second = new ServerConfig { Name = "Home", AuthMethod = ServerAuthMethod.Password, Username = "me" };
        second.SetPassword("hunter2-secret");
        settings.Servers.Add(second);
        settings.Topics.Add(new TopicSettings { Name = "alerts", ServerId = second.Id });
        settings.SetAiApiKey("sk-ai-secret");
        settings.GetOrCreateHistoryKey();
        settings.Save();
        Directory.CreateDirectory(Path.Combine(_source, "rules"));
        File.WriteAllText(Path.Combine(_source, "rules", "noise.json"), "{\"name\":\"noise\",\"rules\":[]}");
    }

    public void Dispose() => _env.Dispose();

    private static AppSettings Read(string dir) => JsonSerializer.Deserialize<AppSettings>(
        File.ReadAllText(Path.Combine(dir, "settings.json")), AppSettings.JsonOptions)!;

    [Fact]
    public void Export_never_contains_readable_secrets()
    {
        var file = SettingsTransfer.Export(_source, Password);

        foreach (var secret in new[] { "tk_very_secret", "hunter2-secret", "sk-ai-secret", "alerts", "noise" })
            Assert.DoesNotContain(secret, file);
    }

    [Fact]
    public void Roundtrip_restores_servers_topics_secrets_and_rule_packs()
    {
        var file = SettingsTransfer.Export(_source, Password);

        SettingsTransfer.Apply(_target, SettingsTransfer.Prepare(_target, file, Password));

        var imported = Read(_target);
        Assert.Equal(12, imported.HistoryRetentionDays);
        Assert.Equal("tk_very_secret", imported.Servers[0].GetAccessToken());
        Assert.Equal("hunter2-secret", imported.Servers[1].GetPassword());
        Assert.Equal("sk-ai-secret", imported.GetAiApiKey());
        Assert.Equal("alerts", imported.Topics.Single().Name);
        Assert.True(File.Exists(Path.Combine(_target, "rules", "noise.json")));
    }

    [Fact]
    public void Import_keeps_the_local_history_key_and_backs_up_the_old_file()
    {
        var file = SettingsTransfer.Export(_source, Password);
        App.DataPath = _target;
        var local = new AppSettings();
        local.Migrate();
        var key = local.GetOrCreateHistoryKey();

        SettingsTransfer.Apply(_target, SettingsTransfer.Prepare(_target, file, Password));

        Assert.Equal(key, Read(_target).GetOrCreateHistoryKey());
        Assert.True(File.Exists(Path.Combine(_target, "settings.json.before-import")));
    }

    [Theory]
    [InlineData("wrong password!")]
    [InlineData("")]
    public void Wrong_password_changes_nothing(string password)
    {
        var file = SettingsTransfer.Export(_source, Password);

        Assert.Throws<TransferException>(() => SettingsTransfer.Prepare(_target, file, password));
        Assert.False(Directory.Exists(_target));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[1,2]")]
    [InlineData("{\"Servers\":[]}")]
    public void Foreign_files_are_rejected(string content) =>
        Assert.Throws<TransferException>(() => SettingsTransfer.Prepare(_target, content, Password));

    [Fact]
    public void Short_password_is_refused() =>
        Assert.Throws<TransferException>(() => SettingsTransfer.Export(_source, "short"));

    [Fact]
    public void Damaged_local_settings_are_not_overwritten()
    {
        var file = SettingsTransfer.Export(_source, Password);
        Directory.CreateDirectory(_target);
        File.WriteAllText(Path.Combine(_target, "settings.json"), "{broken");

        Assert.Throws<TransferException>(() => SettingsTransfer.Prepare(_target, file, Password));
        Assert.Equal("{broken", File.ReadAllText(Path.Combine(_target, "settings.json")));
    }

    [Theory]
    [InlineData("..\\evil.json")]
    [InlineData("../evil.json")]
    [InlineData("C:\\evil.json")]
    [InlineData("evil.exe")]
    public void Rule_pack_names_cannot_escape_the_rules_folder(string name)
    {
        var file = Forge(new TransferPayload(Read(_source), [], "", [new PackFile(name, "{}")]));

        Assert.Throws<TransferException>(() => SettingsTransfer.Prepare(_target, file, Password));
    }

    [Fact]
    public void Command_line_exports_and_imports()
    {
        var export = Path.Combine(_env.DataPath, "export.json");
        var passwordFile = Path.Combine(_env.DataPath, "pw.txt");
        File.WriteAllText(passwordFile, Password + "\r\n");
        var output = new StringWriter();

        App.DataPath = _source;
        Assert.Equal(TransferCli.Ok,
            TransferCli.Run(["--export-settings", export, "--password-file", passwordFile], output, output));
        App.DataPath = _target;
        Assert.Equal(TransferCli.Ok,
            TransferCli.Run([$"--import-settings={export}", "--password-file", passwordFile], output, output));

        Assert.Equal("alerts", Read(_target).Topics.Single().Name);
    }

    [Fact]
    public void Command_line_refuses_to_import_while_the_app_runs()
    {
        App.DataPath = _source;
        var export = Path.Combine(_env.DataPath, "export.json");
        File.WriteAllText(export, SettingsTransfer.Export(_source, Password));
        var passwordFile = Path.Combine(_env.DataPath, "pw.txt");
        File.WriteAllText(passwordFile, Password);

        using var running = new Mutex(true, App.SingleInstanceMutexName());
        var code = Task.Run(() => TransferCli.Run(
            ["--import-settings", export, "--password-file", passwordFile], TextWriter.Null, TextWriter.Null)).Result;

        Assert.Equal(TransferCli.AppRunning, code);
    }

    [Fact]
    public void Command_line_without_a_file_prints_usage() =>
        Assert.Equal(TransferCli.Usage,
            TransferCli.Run(["--export-settings"], TextWriter.Null, TextWriter.Null));

    [Fact]
    public void Export_refuses_to_overwrite_the_live_settings_file()
    {
        var live = Path.Combine(_source, "settings.json");
        var before = File.ReadAllText(live);

        Assert.Throws<TransferException>(() => SettingsTransfer.ExportToFile(_source, live.ToUpperInvariant(), Password));
        Assert.Equal(before, File.ReadAllText(live));
    }

    [Fact]
    public void A_failed_import_puts_everything_back()
    {
        var file = SettingsTransfer.Export(_source, Password);
        Directory.CreateDirectory(Path.Combine(_target, "rules"));
        var pack = Path.Combine(_target, "rules", "noise.json");
        File.WriteAllText(pack, "old pack");
        var plan = SettingsTransfer.Prepare(_target, file, Password);
        Directory.CreateDirectory(Path.Combine(_target, "settings.json")); // makes the last write fail

        Assert.ThrowsAny<Exception>(() => SettingsTransfer.Apply(_target, plan));
        Assert.Equal("old pack", File.ReadAllText(pack));
    }

    // Builds a correctly encrypted file with arbitrary content, as a hostile author could.
    private static string Forge(TransferPayload payload)
    {
        var method = typeof(SettingsTransfer).GetMethod("Encrypt",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        return (string)method.Invoke(null,
            [JsonSerializer.SerializeToUtf8Bytes(payload, AppSettings.JsonOptions), Password])!;
    }
}
