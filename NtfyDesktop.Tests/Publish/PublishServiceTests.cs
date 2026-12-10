using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Publish;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Tests.Publish;

public class PublishServiceTests
{
    [Fact]
    public void Json_carries_all_fields()
    {
        var json = PublishService.BuildJson(new PublishRequest("alerts", "Hi", "a\r\nb", Priority.Urgent,
            " warning , skull,", "https://example.com", true,
            [
                new("view", "Open", "https://example.com/x"),
                new("http", "Restart", "https://example.com/r", "PUT", "now"),
                new("copy", "Code", "1234"),
            ]));

        var root = JsonDocument.Parse(json).RootElement;
        Assert.Equal("alerts", root.GetProperty("topic").GetString());
        Assert.Equal("a\nb", root.GetProperty("message").GetString());
        Assert.Equal(5, root.GetProperty("priority").GetInt32());
        Assert.Equal(["warning", "skull"], root.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!));
        Assert.True(root.GetProperty("markdown").GetBoolean());
        var actions = root.GetProperty("actions").EnumerateArray().ToList();
        Assert.Equal("PUT", actions[1].GetProperty("method").GetString());
        Assert.Equal("now", actions[1].GetProperty("body").GetString());
        Assert.Equal("1234", actions[2].GetProperty("value").GetString());
        Assert.False(actions[2].TryGetProperty("url", out _));
    }

    [Theory]
    [InlineData("view", "Open", "file:///c:/x")]
    [InlineData("view", "", "https://example.com")]
    [InlineData("copy", "Copy", "")]
    public void Bad_action_buttons_are_rejected(string type, string label, string value) =>
        Assert.NotNull(PublishService.Validate(new PublishRequest("t", Actions: [new(type, label, value)])));

    [Fact]
    public void Bad_click_url_and_too_many_buttons_are_rejected()
    {
        Assert.NotNull(PublishService.Validate(new PublishRequest("t", Click: "not a url")));
        var button = new PublishAction("view", "a", "https://example.com");
        Assert.NotNull(PublishService.Validate(new PublishRequest("t", Actions: [button, button, button, button])));
    }

    [Fact]
    public void Credentials_only_go_over_https()
    {
        var server = new ServerConfig();
        server.SetAccessToken("secret-token");

        Assert.Equal("Bearer secret-token", PublishService.AuthorizationFor(server, new Uri("https://x/")));
        Assert.Null(PublishService.AuthorizationFor(server, new Uri("http://x/")));
    }

    [Fact]
    public async Task Posts_to_the_server_root_without_credentials_over_http()
    {
        var (result, method, path, auth, body) = await Roundtrip(200, "{}");

        Assert.True(result.Success, result.Error);
        Assert.Equal("POST", method);
        Assert.Equal("/", path);
        Assert.Null(auth);
        Assert.Contains("\"topic\":\"alerts\"", body);
    }

    [Theory]
    [InlineData(429, "{\"error\":\"limit reached\"}", "limit reached")]
    [InlineData(403, "nope", "403")]
    [InlineData(301, "", "301")]
    public async Task Server_errors_are_reported(int status, string reply, string expected)
    {
        var (result, _, _, _, _) = await Roundtrip(status, reply);

        Assert.False(result.Success);
        Assert.Contains(expected, result.Error);
    }

    private static async Task<(PublishResult, string, string, string?, string)> Roundtrip(int status, string reply)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();

        var server = new ServerConfig { Url = $"http://localhost:{port}" };
        server.SetAccessToken("secret-token");
        var sending = new PublishService().PublishAsync(server, new PublishRequest("alerts", Message: "x"));

        var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var body = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
        context.Response.StatusCode = status;
        if (status == 301) context.Response.RedirectLocation = $"http://localhost:{port}/elsewhere";
        await context.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(reply));
        context.Response.Close();

        return (await sending, context.Request.HttpMethod, context.Request.Url!.AbsolutePath,
            context.Request.Headers["Authorization"], body);
    }
}
