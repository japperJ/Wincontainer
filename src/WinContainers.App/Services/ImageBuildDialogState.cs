using System.ComponentModel;
using System.Runtime.CompilerServices;
using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// UI-agnostic bindable state adapter for the Build from Dockerfile dialog. It holds form input
/// values, exposes presenter-derived display state, and maps presenter notifications to property
/// changes so the WinUI dialog is declared in XAML and its code-behind only wires events.
/// Build Arguments values are deliberately not stored here.
/// </summary>
public sealed class ImageBuildDialogState : INotifyPropertyChanged
{
    private readonly ImageBuildDialogPresenter _presenter;

    private string _contextPath = string.Empty;
    private string _dockerfile = string.Empty;
    private string _tag = string.Empty;
    private string _target = string.Empty;
    private string _labels = string.Empty;
    private bool _noCache;
    private bool _pull;

    private bool _isStatusOpen;
    private ImageBuildDialogStatusKind? _statusKind;
    private string _statusTitle = string.Empty;
    private string _statusMessage = string.Empty;

    public ImageBuildDialogState(ImageBuildDialogPresenter presenter)
    {
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        _presenter.StateChanged += OnPresenterStateChanged;
        SyncStatusFromPresenter();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ContextPath
    {
        get => _contextPath;
        set => SetField(ref _contextPath, value ?? string.Empty);
    }

    public string Dockerfile
    {
        get => _dockerfile;
        set => SetField(ref _dockerfile, value ?? string.Empty);
    }

    public string Tag
    {
        get => _tag;
        set => SetField(ref _tag, value ?? string.Empty);
    }

    public string Target
    {
        get => _target;
        set => SetField(ref _target, value ?? string.Empty);
    }

    public string Labels
    {
        get => _labels;
        set => SetField(ref _labels, value ?? string.Empty);
    }

    public bool NoCache
    {
        get => _noCache;
        set => SetField(ref _noCache, value);
    }

    public bool Pull
    {
        get => _pull;
        set => SetField(ref _pull, value);
    }

    public bool CanSubmit => _presenter.CanSubmit;
    public bool CanCancel => _presenter.CanCancel;
    public bool IsBuilding => _presenter.IsBuilding;
    public string ProgressText => _presenter.ProgressText;
    public string OutputText => _presenter.OutputText ?? string.Empty;
    public bool HasOutput => _presenter.OutputText is not null;

    public bool IsStatusOpen => _isStatusOpen;
    public ImageBuildDialogStatusKind? StatusKind => _statusKind;
    public string StatusTitle => _statusTitle;
    public string StatusMessage => _statusMessage;

    public ImageBuildFormInput ToFormInput(string buildArguments) => new(
        ContextPath: _contextPath,
        Dockerfile: _dockerfile,
        Tag: _tag,
        BuildArguments: buildArguments,
        Target: _target,
        Labels: _labels,
        NoCache: _noCache,
        Pull: _pull);

    public void ShowError(string title, string message)
    {
        _isStatusOpen = true;
        _statusKind = ImageBuildDialogStatusKind.Error;
        _statusTitle = title ?? string.Empty;
        _statusMessage = message ?? string.Empty;
        OnPropertyChanged(nameof(IsStatusOpen));
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusMessage));
    }

    public void DismissStatus()
    {
        if (!_isStatusOpen)
            return;

        _isStatusOpen = false;
        OnPropertyChanged(nameof(IsStatusOpen));
    }

    private void OnPresenterStateChanged()
    {
        SyncStatusFromPresenter();
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(IsBuilding));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(OutputText));
        OnPropertyChanged(nameof(HasOutput));
        OnPropertyChanged(nameof(IsStatusOpen));
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusMessage));
    }

    private void SyncStatusFromPresenter()
    {
        var status = _presenter.Status;
        if (status is null)
        {
            _isStatusOpen = false;
            _statusKind = null;
            _statusTitle = string.Empty;
            _statusMessage = string.Empty;
            return;
        }

        _isStatusOpen = true;
        _statusKind = status.Kind;
        _statusTitle = status.Title;
        _statusMessage = status.Message;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
