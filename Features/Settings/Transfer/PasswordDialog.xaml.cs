using System.Windows;
using Wpf.Ui.Controls;

namespace NtfyDesktop.Features.Settings.Transfer;

public partial class PasswordDialog : FluentWindow
{
    private readonly bool _confirm;

    /// <param name="confirm">True when choosing a new password (asks twice, enforces length).</param>
    public PasswordDialog(bool confirm)
    {
        InitializeComponent();
        _confirm = confirm;
        Title = confirm ? "Protect the export" : "Unlock the export";
        Intro.Text = confirm
            ? "The file contains your tokens and passwords, so it is encrypted. Without this password it can't be imported."
            : "Enter the password that was chosen when exporting.";
        ConfirmPanel.Visibility = confirm ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => PasswordInput.Focus();
    }

    public string Password => PasswordInput.Password;

    private void OnOkClicked(object sender, RoutedEventArgs e)
    {
        if (_confirm && Password.Length < SettingsTransfer.MinPasswordLength)
            Problem.Text = $"Use at least {SettingsTransfer.MinPasswordLength} characters.";
        else if (_confirm && Password != ConfirmInput.Password)
            Problem.Text = "The two passwords differ.";
        else
            DialogResult = true;
    }
}
