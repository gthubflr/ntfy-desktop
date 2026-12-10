using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Features.Publish;

/// <summary>
/// Sends a message to an ntfy server using the JSON publish API (POST to the server root).
/// Credentials only travel over https, matching the subscribe socket. Redirects are not
/// followed: a redirected POST would silently turn into a GET and look like a success.
/// </summary>
public sealed class PublishService
{
    public const int MaxActions = 3;

    private static readonly HttpClient _http =
        new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>The first problem with the request, or null when it can be sent.</summary>
    public static string? Validate(PublishRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Topic)) return "Choose a topic.";

        if (!string.IsNullOrWhiteSpace(request.Click) && !Uri.TryCreate(request.Click.Trim(), UriKind.Absolute, out _))
            return "The click URL must be a full URL, e.g. https://example.com.";

        var actions = request.Actions ?? [];
        if (actions.Count > MaxActions) return $"ntfy allows at most {MaxActions} action buttons.";

        foreach (var action in actions)
        {
            if (string.IsNullOrWhiteSpace(action.Label)) return "Every action button needs a label.";
            if (action.Type == "copy")
            {
                if (string.IsNullOrEmpty(action.Value)) return $"Button “{action.Label}” has nothing to copy.";
            }
            else if (!SafeUrl.IsAllowed(action.Value?.Trim()))
                return $"Button “{action.Label}” needs an http(s) URL.";
        }

        return null;
    }

    public static string BuildJson(PublishRequest request)
    {
        var json = new JsonObject { ["topic"] = request.Topic };

        if (!string.IsNullOrWhiteSpace(request.Title)) json["title"] = request.Title.Trim();
        if (!string.IsNullOrEmpty(request.Message)) json["message"] = request.Message.Replace("\r\n", "\n");
        json["priority"] = (int)request.Priority;

        var tags = (request.Tags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tags.Length > 0) json["tags"] = new JsonArray([.. tags.Select(t => (JsonNode)JsonValue.Create(t))]);

        if (!string.IsNullOrWhiteSpace(request.Click)) json["click"] = request.Click.Trim();
        if (request.Markdown) json["markdown"] = true;

        if (request.Actions is { Count: > 0 } actions)
            json["actions"] = new JsonArray([.. actions.Select(a => (JsonNode)ActionJson(a))]);

        return json.ToJsonString();
    }

    private static JsonObject ActionJson(PublishAction action)
    {
        var json = new JsonObject { ["action"] = action.Type, ["label"] = action.Label.Trim() };

        if (action.Type == "copy")
        {
            json["value"] = action.Value;
            return json;
        }

        json["url"] = action.Value.Trim();
        if (action.Type == "http")
        {
            json["method"] = action.Method;
            if (!string.IsNullOrEmpty(action.Body)) json["body"] = action.Body;
        }

        return json;
    }

    public static string? AuthorizationFor(ServerConfig server, Uri target) =>
        target.Scheme == Uri.UriSchemeHttps ? server.GetAuthorizationHeader() : null;

    public async Task<PublishResult> PublishAsync(ServerConfig server, PublishRequest request,
        CancellationToken ct = default)
    {
        if (Validate(request) is { } problem) return PublishResult.Failed(problem);

        if (!Uri.TryCreate(server.Url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var target)
            || (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps))
            return PublishResult.Failed("The server URL is not a valid http(s) URL.");

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, target)
            {
                Content = new StringContent(BuildJson(request), Encoding.UTF8, "application/json"),
            };
            if (AuthorizationFor(server, target) is { } header)
                message.Headers.Authorization = AuthenticationHeaderValue.Parse(header);

            using var response = await _http.SendAsync(message, ct);
            if (response.IsSuccessStatusCode) return PublishResult.Ok;

            var detail = ErrorDetail(await response.Content.ReadAsStringAsync(ct));
            var status = $"Server answered {(int)response.StatusCode} {response.ReasonPhrase}";
            return PublishResult.Failed(detail is null ? status + "." : $"{status}: {detail}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return PublishResult.Failed("The server did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            return PublishResult.Failed($"Could not reach the server: {ex.Message}");
        }
    }

    // ntfy errors look like {"code":42901,"http":429,"error":"limit reached: …"}.
    private static string? ErrorDetail(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("error", out var error)
                ? error.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
