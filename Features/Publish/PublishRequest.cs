using NtfyDesktop.Domain;

namespace NtfyDesktop.Features.Publish;

/// <summary>One action button on an outgoing message. <see cref="Value"/> is the URL for
/// view/http and the clipboard text for copy.</summary>
public sealed record PublishAction(string Type, string Label, string Value, string Method = "POST", string? Body = null);

public sealed record PublishRequest(
    string Topic,
    string? Title = null,
    string? Message = null,
    Priority Priority = Priority.Default,
    string? Tags = null,
    string? Click = null,
    bool Markdown = false,
    IReadOnlyList<PublishAction>? Actions = null);

public sealed record PublishResult(bool Success, string? Error = null)
{
    public static readonly PublishResult Ok = new(true);
    public static PublishResult Failed(string error) => new(false, error);
}
