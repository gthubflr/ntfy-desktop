using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NtfyDesktop.Features.Settings;
using Wpf.Ui.Controls;

namespace NtfyDesktop.Features.Publish;

public partial class PublishDialog : FluentWindow
{
    public PublishDialog(PublishViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>Opens the compose window with <paramref name="topicId"/> preselected.</summary>
    public static void Open(Guid? topicId, Window? owner)
    {
        var services = App.Services;
        var settings = services.GetRequiredService<AppSettings>();
        if (settings.Topics.Count == 0)
        {
            System.Windows.MessageBox.Show("Add a topic first, then you can publish to it.", App.NAME);
            return;
        }

        var viewModel = new PublishViewModel(settings, services.GetRequiredService<PublishService>(), topicId);
        new PublishDialog(viewModel) { Owner = owner }.ShowDialog();
    }
}
