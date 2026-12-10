using System.Windows;
using System.Windows.Controls;
using NtfyDesktop.Features.Publish;

namespace NtfyDesktop.Features.Feed;

public partial class FeedPage : Page
{
    public FeedPage(FeedViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnPublishClicked(object sender, RoutedEventArgs e) =>
        PublishDialog.Open(((FeedViewModel)DataContext).CurrentTopicId, Window.GetWindow(this));
}
