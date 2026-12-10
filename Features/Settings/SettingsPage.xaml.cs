using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using NtfyDesktop.Features.Notifications;
using NtfyDesktop.Features.Rules.Ai;
using NtfyDesktop.Features.Settings.Dialogs;
using NtfyDesktop.Features.Settings.Transfer;
using NtfyDesktop.Features.Updates;
using Button = Wpf.Ui.Controls.Button;
using MessageBox = System.Windows.MessageBox;

namespace NtfyDesktop.Features.Settings;

public partial class SettingsPage : Page
{
    private readonly SettingsViewModel _vm;
    private bool _suspendKeySync;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _vm = viewModel;

        // Re-read settings every time the page is shown (page is transient, VM is a
        // singleton). Snapshot reset happens inside Load(), so IsDirty starts false.
        Loaded += (_, _) =>
        {
            _vm.Load();
            // PasswordBox.Password isn't bindable — push the loaded key in manually.
            _suspendKeySync = true;
            AiKeyBox.Password = _vm.AiApiKey;
            _suspendKeySync = false;
            ShowSoundMode();
        };
    }

    private void OnAiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_suspendKeySync) return;
        _vm.AiApiKey = AiKeyBox.Password;
    }

    private void OnManagePacksClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var vm = App.Services.GetRequiredService<Features.Rules.Editor.RulePackManagerViewModel>();
            var window = new Features.Rules.Editor.RulePackManagerWindow(vm) { Owner = Window.GetWindow(this) };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unexpected error: " + ex.Message);
        }
    }

    private async void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.SaveCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unexpected error: " + ex.Message);
        }
    }

    private void OnDiscardClicked(object sender, RoutedEventArgs e) => _vm.Load();

    // ===== Notification sound (immediate-persist, like the server list) =====

    private static AppSettings Settings => App.Services.GetRequiredService<AppSettings>();
    private static NotificationSound Sound => App.Services.GetRequiredService<NotificationSound>();

    private void ShowSoundMode() => SoundBox.SelectedIndex = (int)Settings.SoundMode;

    private void OnSoundModeChanged(object sender, SelectionChangedEventArgs e)
    {
        var mode = (NotificationSoundMode)SoundBox.SelectedIndex;
        if (SoundBox.SelectedIndex < 0 || mode == Settings.SoundMode) return;

        // "Own file" without a file yet: ask for one.
        if (mode == NotificationSoundMode.Custom && Settings.CustomSoundFile.Length == 0)
        {
            _ = ChooseSoundFileAsync();
            return;
        }

        Settings.SoundMode = mode;
        Settings.Save();
    }

    private async void OnChooseSoundClicked(object sender, RoutedEventArgs e) => await ChooseSoundFileAsync();

    private async Task ChooseSoundFileAsync()
    {
        var pattern = string.Join(";", NotificationSound.Extensions.Select(x => "*" + x));
        var file = new Microsoft.Win32.OpenFileDialog { Filter = $"Sound files|{pattern}" };
        if (file.ShowDialog() == true)
        {
            try { await Sound.UseCustomFileAsync(file.FileName); }
            catch (Exception ex) { MessageBox.Show("This sound can't be used: " + ex.Message, App.NAME); }
        }
        ShowSoundMode(); // reflects the stored choice, also after a cancel
    }

    private void OnPlaySoundClicked(object sender, RoutedEventArgs e)
    {
        var choice = Sound.Resolve();
        if (choice.File is { } file) Sound.Play(file);
        else if (!choice.MuteToast) System.Media.SystemSounds.Asterisk.Play();
    }

    // ===== Settings export / import =====

    private const string ExportFilter = "ntfy Desktop settings (*.json)|*.json|All files (*.*)|*.*";

    private void OnExportClicked(object sender, RoutedEventArgs e)
    {
        if (!RequireSavedForm()) return;

        var file = new Microsoft.Win32.SaveFileDialog { FileName = "ntfy-desktop-settings.json", Filter = ExportFilter };
        if (file.ShowDialog() != true) return;
        var password = new PasswordDialog(confirm: true) { Owner = Window.GetWindow(this) };
        if (password.ShowDialog() != true) return;

        try
        {
            App.Services.GetRequiredService<AppSettings>().Save();
            SettingsTransfer.ExportToFile(App.DataPath, file.FileName, password.Password);
            MessageBox.Show($"Settings exported to {file.FileName}", App.NAME);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Export failed: " + ex.Message, App.NAME, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnImportClicked(object sender, RoutedEventArgs e)
    {
        if (!RequireSavedForm()) return;

        var file = new Microsoft.Win32.OpenFileDialog { Filter = ExportFilter };
        if (file.ShowDialog() != true) return;
        var password = new PasswordDialog(confirm: false) { Owner = Window.GetWindow(this) };
        if (password.ShowDialog() != true) return;

        try
        {
            var plan = SettingsTransfer.Prepare(App.DataPath, System.IO.File.ReadAllText(file.FileName), password.Password);

            var answer = MessageBox.Show(
                $"Replace the current settings with {plan.Settings.Servers.Count} server(s), " +
                $"{plan.Settings.Topics.Count} topic(s) and {plan.RulePacks.Count} rule pack(s)?\n\n" +
                "The app restarts afterwards.",
                App.NAME, MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;

            SettingsTransfer.Apply(App.DataPath, plan);
            App.Services.GetRequiredService<AppSettings>().ReplaceWith(plan.Settings);
            ((App)Application.Current).Restart();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Import failed: " + ex.Message, App.NAME, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool RequireSavedForm()
    {
        // The AI key isn't part of the dirty tracking, so compare it separately.
        var keyUnsaved = _vm.AiApiKey != App.Services.GetRequiredService<AppSettings>().GetAiApiKey();
        if (!_vm.IsDirty && !keyUnsaved) return true;
        MessageBox.Show("Save or discard your changes on this page first.", App.NAME);
        return false;
    }

    // ===== Update channel (immediate action via confirm dialog) =====

    private async void OnSwitchChannelClicked(object sender, RoutedEventArgs e)
    {
        var target = _vm.TargetChannel;

        // Opting into dev warns about stability; going to stable warns it may move you
        // to an earlier (downgrade) build, since the latest stable can trail the dev build.
        var content = target == UpdateChannels.Dev
            ? "Dev builds get new features early but can be less stable. You'll get the latest " +
              "dev build the next time you update.\n\nSwitch to the dev channel?"
            : "The stable channel may be an earlier version than your current dev build, so the " +
              "next update can move you to an older but more stable release.\n\nSwitch to the stable channel?";

        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Switch to {target} channel",
            Content = content,
            PrimaryButtonText = $"Switch to {target}",
            CloseButtonText = "Cancel",
        };

        if (await dialog.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        try
        {
            await _vm.SetChannelAsync(target);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unexpected error: " + ex.Message);
        }
    }

    // Cancel a pending switch — repoint back to the channel actually installed. No
    // confirm needed: it just stops the staged switch.
    private async void OnRevertChannelClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.SetChannelAsync(_vm.InstalledChannel);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unexpected error: " + ex.Message);
        }
    }

    // ===== Server management (immediate-persist via dialog) =====

    private async void OnAddServerClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new ServerEditorDialog(existing: null) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            await _vm.AddOrUpdateServerAsync(dialog.Result, original: null);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unexpected error: " + ex.Message);
        }
    }

    private async void OnEditServerClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ServerConfig server }) return;
        try
        {
            var dialog = new ServerEditorDialog(server) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            await _vm.AddOrUpdateServerAsync(dialog.Result, original: server);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unexpected error: " + ex.Message);
        }
    }

    private async void OnRemoveServerClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ServerConfig server }) return;

        // There must always be at least one server (topics need somewhere to live,
        // new topics need a default).
        if (_vm.Servers.Count <= 1)
        {
            var info = new Wpf.Ui.Controls.MessageBox
            {
                Title = "Remove server",
                Content = "You must keep at least one server.",
                CloseButtonText = "OK",
            };
            await info.ShowDialogAsync();
            return;
        }

        var topicCount = _vm.TopicCountForServer(server.Id);

        bool deleteHistory;

        if (topicCount > 0)
        {
            // Three-way: keep history, delete history, or cancel.
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = "Remove server",
                Content = $"Remove “{server.DisplayLabel}” and its {topicCount} topic(s)?\n\n" +
                          "Keep their message history (still browsable under “All topics”), or delete it too?",
                PrimaryButtonText = "Keep history",
                SecondaryButtonText = "Delete history",
                CloseButtonText = "Cancel",
            };

            var result = await dialog.ShowDialogAsync();
            switch (result)
            {
                case Wpf.Ui.Controls.MessageBoxResult.Primary:   deleteHistory = false; break;
                case Wpf.Ui.Controls.MessageBoxResult.Secondary: deleteHistory = true;  break;
                default: return; // Cancel
            }
        }
        else
        {
            // No topics → no history to worry about.
            var confirm = new Wpf.Ui.Controls.MessageBox
            {
                Title = "Remove server",
                Content = $"Remove “{server.DisplayLabel}”?",
                PrimaryButtonText = "Remove",
                CloseButtonText = "Cancel",
            };
            if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
            deleteHistory = false;
        }

        try
        {
            await _vm.RemoveServerAsync(server, deleteHistory);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unexpected error: " + ex.Message);
        }
    }
}
