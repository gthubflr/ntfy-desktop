using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Features.Publish;

public sealed record PublishTarget(TopicSettings Topic, string Label);

public sealed partial class ActionRowViewModel : ObservableObject
{
    public static IReadOnlyList<string> Types { get; } = ["view", "http", "copy"];
    public static IReadOnlyList<string> Methods { get; } = ["POST", "PUT", "GET", "DELETE"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHttp))]
    [NotifyPropertyChangedFor(nameof(ValueHint))]
    private string _type = "view";

    [ObservableProperty] private string _label = string.Empty;
    [ObservableProperty] private string _value = string.Empty;
    [ObservableProperty] private string _method = "POST";
    [ObservableProperty] private string _body = string.Empty;

    public bool IsHttp => Type == "http";
    public string ValueHint => Type == "copy" ? "Text to copy" : "https://…";

    public PublishAction ToAction() => new(Type, Label, Value, Method, Body);
}

public sealed partial class PublishViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly PublishService _service;

    public PublishViewModel(AppSettings settings, PublishService service, Guid? topicId)
    {
        _settings = settings;
        _service = service;

        Targets = settings.Topics.Select(t => new PublishTarget(t, LabelFor(t))).ToList();
        _target = Targets.FirstOrDefault(t => t.Topic.Id == topicId) ?? Targets.FirstOrDefault();
    }

    public IReadOnlyList<PublishTarget> Targets { get; }
    public static IReadOnlyList<Priority> Priorities { get; } = Enum.GetValues<Priority>();
    public ObservableCollection<ActionRowViewModel> Actions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInsecureCredentials))]
    private PublishTarget? _target;

    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private Priority _priority = Priority.Default;
    [ObservableProperty] private string _tags = string.Empty;
    [ObservableProperty] private string _click = string.Empty;
    [ObservableProperty] private bool _markdown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    [ObservableProperty] private bool _isError;

    public bool HasStatus => Status.Length > 0;
    public bool CanAddAction => Actions.Count < PublishService.MaxActions;

    public bool HasInsecureCredentials =>
        Server is { } s
        && s.Url.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        && (!string.IsNullOrEmpty(s.EncryptedAccessToken) || !string.IsNullOrEmpty(s.EncryptedPassword));

    private ServerConfig? Server => Target is { } t ? _settings.GetServer(t.Topic.ServerId) : null;

    [RelayCommand]
    private void AddAction()
    {
        if (!CanAddAction) return;
        Actions.Add(new ActionRowViewModel());
        OnPropertyChanged(nameof(CanAddAction));
    }

    [RelayCommand]
    private void RemoveAction(ActionRowViewModel? row)
    {
        if (row is not null) Actions.Remove(row);
        OnPropertyChanged(nameof(CanAddAction));
    }

    // Set after a successful send until something is edited, so a second click can't
    // publish an empty copy.
    private bool _alreadySent;

    private bool CanSend() => !_alreadySent;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(Status) or nameof(IsError) or nameof(HasStatus)))
            SetSent(false);
    }

    private void SetSent(bool sent)
    {
        if (_alreadySent == sent) return;
        _alreadySent = sent;
        SendCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        if (Target is null || Server is not { } server)
        {
            Report("Choose a topic.", isError: true);
            return;
        }

        Report("Sending…", isError: false);
        var request = new PublishRequest(Target.Topic.Name, Title, Message, Priority, Tags, Click, Markdown,
            Actions.Select(a => a.ToAction()).ToList());

        var result = await _service.PublishAsync(server, request);
        if (!result.Success)
        {
            Report(result.Error ?? "Sending failed.", isError: true);
            return;
        }

        Title = string.Empty;
        Message = string.Empty;
        SetSent(true);
        Report($"Sent to {Target.Topic.EffectiveDisplayName}.", isError: false);
    }

    private void Report(string text, bool isError)
    {
        IsError = isError;
        Status = text;
    }

    private string LabelFor(TopicSettings topic)
    {
        var label = string.IsNullOrWhiteSpace(topic.GroupName)
            ? topic.EffectiveDisplayName
            : $"{topic.GroupName.Trim()} / {topic.EffectiveDisplayName}";
        return _settings.Servers.Count > 1 && _settings.GetServer(topic.ServerId) is { } server
            ? $"{label} ({server.DisplayLabel})"
            : label;
    }
}
