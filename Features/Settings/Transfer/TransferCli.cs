using System.IO;
using System.Runtime.InteropServices;

namespace NtfyDesktop.Features.Settings.Transfer;

/// <summary>
/// Headless export/import: <c>NtfyDesktop.exe --export-settings file</c> /
/// <c>--import-settings file</c>. The password comes from <c>--password-file</c> or the
/// NTFY_DESKTOP_PASSWORD variable — never from an argument, which other processes and the
/// shell history can see.
/// </summary>
public static class TransferCli
{
    public const string PasswordVariable = "NTFY_DESKTOP_PASSWORD";

    public const int Ok = 0, Failed = 1, Usage = 2, AppRunning = 3;

    private const string ExportOption = "--export-settings";
    private const string ImportOption = "--import-settings";
    private const string PasswordFileOption = "--password-file";

    public static bool IsRequested(string[] args) =>
        args.Any(a => IsOption(a, ExportOption) || IsOption(a, ImportOption));

    /// <summary>Runs the requested command against <see cref="App.DataPath"/>.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var export = ValueOf(args, ExportOption);
        var import = ValueOf(args, ImportOption);
        if (export is null == import is null)
        {
            error.WriteLine($"Usage: NtfyDesktop.exe ({ExportOption} | {ImportOption}) <file> "
                            + $"[{PasswordFileOption} <file>] [--data-path <dir>]");
            return Usage;
        }

        try
        {
            var passwordFile = ValueOf(args, PasswordFileOption);
            var password = passwordFile is not null
                ? File.ReadLines(passwordFile).FirstOrDefault()
                : Environment.GetEnvironmentVariable(PasswordVariable);
            if (string.IsNullOrEmpty(password))
            {
                error.WriteLine($"No password. Use {PasswordFileOption} <file> or set {PasswordVariable}.");
                return Usage;
            }

            if (export is not null)
            {
                File.WriteAllText(export, SettingsTransfer.Export(App.DataPath, password));
                output.WriteLine($"Settings exported to {Path.GetFullPath(export)}");
                return Ok;
            }

            // Holding the single-instance mutex keeps the app from starting mid-import. A
            // running app would overwrite the imported file with its in-memory settings.
            using var mutex = new Mutex(true, App.SingleInstanceMutexName(), out var isFree);
            if (!isFree)
            {
                error.WriteLine("ntfy Desktop is running. Quit it from the tray, then import.");
                return AppRunning;
            }

            var plan = SettingsTransfer.Prepare(App.DataPath, File.ReadAllText(import!), password);
            SettingsTransfer.Apply(App.DataPath, plan);
            output.WriteLine($"Imported {plan.Settings.Servers.Count} server(s), {plan.Settings.Topics.Count} topic(s) "
                             + $"and {plan.RulePacks.Count} rule pack(s).");
            return Ok;
        }
        catch (Exception ex) when (ex is TransferException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine(ex.Message);
            return Failed;
        }
    }

    // A WinExe has no console of its own; borrow the caller's so messages are visible.
    public static void AttachToParentConsole() => AttachConsole(-1);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    private static bool IsOption(string arg, string option) =>
        arg == option || arg.StartsWith(option + "=", StringComparison.Ordinal);

    private static string? ValueOf(string[] args, string option)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == option)
                return i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
            if (args[i].StartsWith(option + "=", StringComparison.Ordinal))
                return args[i][(option.Length + 1)..] is { Length: > 0 } value ? value : null;
        }
        return null;
    }
}
