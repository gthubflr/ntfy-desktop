using NtfyDesktop.Features.Publish;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Tests.Publish;

public class PublishViewModelTests
{
    [Fact]
    public async Task Send_is_disabled_after_success_until_something_is_edited()
    {
        var port = FreePort();
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();

        var settings = new AppSettings();
        settings.Migrate();
        settings.Servers[0].Url = $"http://localhost:{port}";
        settings.Topics.Add(new TopicSettings { Name = "alerts", ServerId = settings.Servers[0].Id });
        var vm = new PublishViewModel(settings, new PublishService(), null) { Message = "x" };

        var sending = vm.SendCommand.ExecuteAsync(null);
        var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
        context.Response.Close();
        await sending;

        Assert.False(vm.SendCommand.CanExecute(null));
        vm.Message = "next";
        Assert.True(vm.SendCommand.CanExecute(null));
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
