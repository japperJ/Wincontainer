using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.AI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using WinContainers.AI;
using WinContainers_App.Models;
using WinContainers_App.Services;
using LogLevel = WinContainers_App.Services.LogLevel;

namespace WinContainers_App.ViewModels;

/// <summary>
/// Drives the AI chat page: builds the agent, streams assistant text into the
/// message list, renders tool calls as step cards, confirms destructive
/// actions, and persists the conversation.
/// </summary>
public sealed class AiViewModel : ViewModelBase
{
    private readonly AiChatService _ai;
    private readonly IDialogService _dialogs;
    private readonly IOutputService _output;
    private readonly ChatHistoryStore _history;
    private readonly AppSettingsService _settings;
    private readonly DispatcherQueue _dispatcher;

    public ObservableCollection<object> Messages { get; } = [];

    public ObservableCollection<ChatSessionItem> Sessions { get; } = [];

    private CancellationTokenSource? _cts;
    private TaskCompletionSource? _turnCompleted;
    private AssistantChatMessage? _assistantBubble;
    private readonly Dictionary<string, StepCardMessage> _stepCards = new();
    private ThinkingChatMessage? _thinkingItem;

    private bool _isBusy;
    private string? _input;
    private string _providerStatus = "Not configured";
    private bool _hasConfiguredProvider;
    private bool _providerSetupRequired;
    private bool _aiEnabled;

    public AiViewModel(
        AiChatService ai,
        IDialogService dialogs,
        IOutputService output,
        ChatHistoryStore history,
        AppSettingsService settings)
    {
        _ai = ai;
        _dialogs = dialogs;
        _output = output;
        _history = history;
        _settings = settings;
        _aiEnabled = settings.Load().AiEnabled ?? false;
        _settings.SettingsSaved += OnSettingsSaved;
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? App.DispatcherQueue;
    }

    /// <summary>
    /// Turning the In-App Assistant off stops whichever turn is streaming or
    /// waiting for a destructive-action confirmation, through the same
    /// cancellation path as the Cancel button. An in-progress Ollama install
    /// uses its own token and is deliberately left running. Only an explicit
    /// true-to-false transition cancels; a save that merely clears the panel
    /// flag, or any save while the assistant is already off, is ignored.
    /// </summary>
    private void OnSettingsSaved(object? sender, SettingsSavedEventArgs e)
    {
        if (e.Settings.AiEnabled is not bool enabled)
        {
            return;
        }

        var wasEnabled = _aiEnabled;
        _aiEnabled = enabled;

        if (wasEnabled && !enabled)
        {
            CancelTurn();
        }
    }

    public bool IsInitialized { get; private set; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSend));
                OnPropertyChanged(nameof(IsCancellable));
                OnPropertyChanged(nameof(CanClear));
                UpdateThinkingIndicator();
            }
        }
    }

    public string? Input
    {
        get => _input;
        set
        {
            if (SetProperty(ref _input, value))
            {
                OnPropertyChanged(nameof(CanSend));
            }
        }
    }

    public bool CanSend => !IsBusy && !string.IsNullOrWhiteSpace(Input);
    public bool IsCancellable => IsBusy;
    public bool CanClear => Messages.Count > 0 && !IsBusy;

    public string ProviderStatus
    {
        get => _providerStatus;
        private set => SetProperty(ref _providerStatus, value);
    }

    public bool HasConfiguredProvider
    {
        get => _hasConfiguredProvider;
        private set => SetProperty(ref _hasConfiguredProvider, value);
    }

    /// <summary>True when the assistant is enabled but the provider is not usable yet.</summary>
    public bool ProviderSetupRequired
    {
        get => _providerSetupRequired;
        private set => SetProperty(ref _providerSetupRequired, value);
    }

    public void Initialize()
    {
        if (IsInitialized)
        {
            return;
        }

        IsInitialized = true;
        RefreshStatus();
        _history.EnsureActiveSession();
        LoadActiveSession();
    }

    /// <summary>Reloads the active session's messages and refreshes the sidebar.</summary>
    private void LoadActiveSession()
    {
        Messages.Clear();
        _stepCards.Clear();
        _assistantBubble = null;
        _thinkingItem = null;

        foreach (var record in _history.Load())
        {
            if (record.Role == "user")
            {
                Messages.Add(new UserChatMessage(record.Text));
            }
            else
            {
                Messages.Add(new AssistantChatMessage { Text = record.Text, IsComplete = true });
            }
        }

        RefreshSessionList();
        OnPropertyChanged(nameof(CanClear));
    }

    /// <summary>
    /// Opens another session. An in-flight turn is cancelled first and its
    /// completion awaited, so streamed text and the history save stay in the
    /// session that started the turn.
    /// </summary>
    public async Task SwitchSessionAsync(string sessionId)
    {
        if (sessionId == _history.ActiveSessionId)
        {
            return;
        }

        await CancelCurrentTurnAsync();
        _history.SetActiveSession(sessionId);
        LoadActiveSession();
    }

    public async Task NewSessionAsync()
    {
        await CancelCurrentTurnAsync();
        _history.CreateSession();
        LoadActiveSession();
    }

    public async Task DeleteSessionAsync(string sessionId)
    {
        var isActive = sessionId == _history.ActiveSessionId;
        if (isActive)
        {
            await CancelCurrentTurnAsync();
        }

        _history.DeleteSession(sessionId);

        if (isActive)
        {
            LoadActiveSession();
        }
        else
        {
            RefreshSessionList();
        }
    }

    private async Task CancelCurrentTurnAsync()
    {
        if (!IsBusy)
        {
            return;
        }

        CancelTurn();
        var completion = _turnCompleted;
        if (completion is not null)
        {
            await completion.Task;
        }
    }

    private void RefreshSessionList()
    {
        var activeSessionId = _history.ActiveSessionId;
        var sessions = _history.GetSessions();

        for (var i = Sessions.Count - 1; i >= 0; i--)
        {
            if (!sessions.Any(s => s.Id == Sessions[i].Id))
            {
                Sessions.RemoveAt(i);
            }
        }

        for (var i = 0; i < sessions.Count; i++)
        {
            var info = sessions[i];
            var item = Sessions.FirstOrDefault(s => s.Id == info.Id);
            if (item is null)
            {
                item = new ChatSessionItem(info.Id, info.Title, info.UpdatedUtc);
                Sessions.Insert(Math.Min(i, Sessions.Count), item);
            }
            else
            {
                item.Title = info.Title;
                item.UpdatedUtc = info.UpdatedUtc;
            }

            item.IsActive = info.Id == activeSessionId;
        }
    }

    public void RefreshStatus()
    {
        var settings = _settings.Load();
        var config = AiChatService.ToProviderConfig(settings);
        var evidence = AiChatService.ToEvidence(settings, _history);
        HasConfiguredProvider = AiAssistantPolicy.IsProviderConfigured(config);
        ProviderSetupRequired =
            AiAssistantPolicy.Decide(settings.AiEnabled, evidence).ProviderSetupRequired;
        ProviderStatus = BuildStatusText(config);
    }

    public void ApplyConfig(AiProviderConfig config)
    {
        _ai.SaveConfig(config);
        RefreshStatus();
    }

    public async Task SendAsync()
    {
        if (!CanSend)
        {
            return;
        }

        var text = Input!.Trim();
        Input = null;

        var history = BuildHistory();
        Messages.Add(new UserChatMessage(text));

        _cts = new CancellationTokenSource();
        _turnCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsBusy = true;

        ContainerAgent agent;
        try
        {
            agent = _ai.CreateAgent(new AgentUiObserver(this, _dispatcher));
        }
        catch (Exception ex)
        {
            _output.Write($"AI setup failed: {ex.Message}", LogLevel.Error);
            AddSystemMessage($"The AI assistant could not start: {ex.Message}");
            _cts.Dispose();
            _cts = null;
            _turnCompleted?.TrySetResult();
            _turnCompleted = null;
            IsBusy = false;
            return;
        }

        try
        {
            var result = await Task.Run(() => agent.RunTurnAsync(history, text, _cts.Token));
            FinishTurn(result);
            SaveHistory(BuildHistory());
        }
        catch (OperationCanceledException)
        {
            FinishTurn(new AgentTurnResult { Cancelled = true });

            // The agent's history never receives streamed text from an unfinished
            // reply, so persist the partial transcript from the UI messages. This
            // keeps what was already generated when the turn is cancelled.
            SaveHistory(BuildHistory());
        }
        catch (Exception ex)
        {
            _output.Write($"AI turn failed: {ex.Message}", LogLevel.Error);
            AddSystemMessage($"The AI assistant ran into a problem: {ex.Message}");
            FinishTurn(new AgentTurnResult());
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _turnCompleted?.TrySetResult();
            _turnCompleted = null;
            IsBusy = false;
        }
    }

    public void CancelTurn() => _cts?.Cancel();

    public void ClearConversation()
    {
        if (IsBusy)
        {
            return;
        }

        Messages.Clear();
        _stepCards.Clear();
        _assistantBubble = null;
        _thinkingItem = null;
        _history.Save([]);
        RefreshSessionList();
        OnPropertyChanged(nameof(CanClear));
    }

    public void CopyAsMarkdown()
    {
        var sb = new StringBuilder();
        foreach (var message in Messages)
        {
            switch (message)
            {
                case UserChatMessage user:
                    sb.AppendLine($"**You:** {user.Text}");
                    sb.AppendLine();
                    break;
                case AssistantChatMessage assistant:
                    sb.AppendLine($"**AI:** {assistant.Text}");
                    sb.AppendLine();
                    break;
                case StepCardMessage step:
                    sb.AppendLine($"- {step.Preview}");
                    break;
            }
        }

        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(sb.ToString().TrimEnd());
        Clipboard.SetContent(package);
    }

    public Task<bool> DetectOllamaAsync() => _ai.IsOllamaRunningAsync();

    public Task<string> InstallOllamaAsync(CancellationToken ct) => _ai.InstallOllamaAsync(ct);

    internal void AppendStreamingDelta(string delta)
    {
        _assistantBubble ??= new AssistantChatMessage();
        if (_assistantBubble.Text.Length == 0)
        {
            Messages.Add(_assistantBubble);
            EnsureThinkingLast();
            OnPropertyChanged(nameof(CanClear));
        }

        // Sanitize the accumulated text so complete DSML blocks disappear as
        // soon as their closing tag arrives, even if they spanned deltas.
        _assistantBubble.Text = AgentTextCleaner.SanitizeStreaming(_assistantBubble.Text + delta);
    }

    internal void StepStarting(AgentStep step)
    {
        FinalizeStreamingBubble();
        var card = new StepCardMessage(step) { IsRunning = true };
        _stepCards[step.Id] = card;
        Messages.Add(card);
        EnsureThinkingLast();
        OnPropertyChanged(nameof(CanClear));
    }

    internal void StepFinished(AgentStep step)
    {
        if (!_stepCards.TryGetValue(step.Id, out var card))
        {
            return;
        }

        card.IsRunning = false;
        card.IsSuccess = step.Success;
        card.IsDeclined = step.Declined;
        card.Output = step.Output;
    }

    /// <summary>
    /// Closes the current streaming bubble so any later text (for example the
    /// final answer after tool steps) starts a new bubble below the step cards.
    /// </summary>
    private void FinalizeStreamingBubble()
    {
        if (_assistantBubble is null)
        {
            return;
        }

        _assistantBubble.Text = AgentTextCleaner.StripSpecialTokens(_assistantBubble.Text);
        _assistantBubble.IsComplete = true;
        _assistantBubble = null;
    }

    /// <summary>
    /// Adds or removes the thinking indicator so it is present exactly while a
    /// turn runs. It is always the last item in the message list.
    /// </summary>
    private void UpdateThinkingIndicator()
    {
        if (IsBusy)
        {
            if (_thinkingItem is null)
            {
                _thinkingItem = new ThinkingChatMessage();
                Messages.Add(_thinkingItem);
            }

            return;
        }

        if (_thinkingItem is not null)
        {
            Messages.Remove(_thinkingItem);
            _thinkingItem = null;
        }
    }

    /// <summary>Moves the thinking indicator below any new streaming or step content.</summary>
    private void EnsureThinkingLast()
    {
        if (_thinkingItem is not null && !ReferenceEquals(Messages[^1], _thinkingItem))
        {
            Messages.Remove(_thinkingItem);
            Messages.Add(_thinkingItem);
        }
    }

    internal async Task<bool> ConfirmDestructiveAsync(AgentStep step, CancellationToken ct)
    {
        var result = await _dialogs.ShowConfirmAsync(
            "Confirm destructive action",
            $"The AI assistant wants to run this action. It cannot be undone.\n\n{step.Preview}",
            primaryButtonText: "Allow",
            closeButtonText: "Deny",
            secondaryButtonText: "Disable AI assistant",
            cancellationToken: ct);

        if (result == ContentDialogResult.Secondary)
        {
            DisableAssistant();
            return false;
        }

        return result == ContentDialogResult.Primary;
    }

    private void DisableAssistant()
    {
        var settings = _settings.Load();
        settings.AiEnabled = false;
        settings.ShowAiPanel = false;
        _settings.Save(settings);
    }

    private void FinishTurn(AgentTurnResult result)
    {
        var rawText = result.Text ?? _assistantBubble?.Text ?? string.Empty;
        var cleaned = AgentTextCleaner.StripSpecialTokens(rawText);

        if (!string.IsNullOrEmpty(cleaned))
        {
            if (_assistantBubble is not null)
            {
                _assistantBubble.Text = cleaned;
                _assistantBubble.IsComplete = true;
                _assistantBubble = null;
            }
            else
            {
                Messages.Add(new AssistantChatMessage { Text = cleaned, IsComplete = true });
            }

            OnPropertyChanged(nameof(CanClear));
        }
        else if (_assistantBubble is not null)
        {
            Messages.Remove(_assistantBubble);
            _assistantBubble = null;
            OnPropertyChanged(nameof(CanClear));
        }

        if (result.Cancelled)
        {
            AddSystemMessage("Turn cancelled.");
        }
        else if (string.IsNullOrEmpty(cleaned) && !string.IsNullOrEmpty(rawText))
        {
            AddSystemMessage("The model reply contained only unsupported special tokens. Check the model or provider configuration.");
        }
    }

    private void AddSystemMessage(string text) => Messages.Add(new SystemChatMessage(text));

    /// <summary>
    /// Removes the streaming bubble and step cards of a failed turn attempt so
    /// a retry starts with a clean message list.
    /// </summary>
    private void RemoveTransientTurnArtifacts()
    {
        if (_assistantBubble is not null)
        {
            Messages.Remove(_assistantBubble);
            _assistantBubble = null;
        }

        foreach (var card in _stepCards.Values.ToList())
        {
            Messages.Remove(card);
        }

        _stepCards.Clear();
    }

    /// <summary>
    /// Shows a live countdown in the chat while the agent waits before retrying
    /// a turn after a transient provider error. The status line stays in the
    /// chat as a record of the retry.
    /// </summary>
    internal async Task ShowRetryWaitAsync(int seconds, int attempt, int maxAttempts, CancellationToken ct)
    {
        RemoveTransientTurnArtifacts();

        var wait = new RetryWaitChatMessage();
        Messages.Add(wait);
        EnsureThinkingLast();
        OnPropertyChanged(nameof(CanClear));

        try
        {
            for (var i = seconds; i > 0; i--)
            {
                wait.Text = i == 1
                    ? $"The provider is busy. Waiting 1 second before retry (attempt {attempt} of {maxAttempts})..."
                    : $"The provider is busy. Waiting {i} seconds before retry (attempt {attempt} of {maxAttempts})...";
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }

            wait.Text = $"Retrying now (attempt {attempt} of {maxAttempts})...";
        }
        catch
        {
            Messages.Remove(wait);
            throw;
        }
    }

    private List<ChatMessage> BuildHistory()
    {
        var history = new List<ChatMessage>();
        foreach (var message in Messages)
        {
            switch (message)
            {
                case UserChatMessage user:
                    history.Add(new ChatMessage(ChatRole.User, user.Text));
                    break;
                case AssistantChatMessage assistant when assistant.IsComplete:
                    history.Add(new ChatMessage(ChatRole.Assistant, assistant.Text));
                    break;
            }
        }

        return history;
    }

    private void SaveHistory(IList<ChatMessage> history)
    {
        var records = history
            .Where(m => m.Role == ChatRole.User || m.Role == ChatRole.Assistant)
            .Where(m => !string.IsNullOrEmpty(m.Text))
            .Select(m => new ChatRecord(m.Role == ChatRole.User ? "user" : "assistant", m.Text!))
            .ToList();
        _history.Save(records);
        RefreshSessionList();
    }

    private static string BuildStatusText(AiProviderConfig config)
    {
        if (!AiAssistantPolicy.IsProviderConfigured(config))
        {
            return "Not configured";
        }

        return config.Kind == AiProviderKind.Ollama
            ? $"Ollama (local) · {config.Model}"
            : $"{config.Model} · {config.Endpoint}";
    }

    /// <summary>
    /// Marshals agent callbacks to the UI thread and shows the destructive
    /// confirmation dialog there before the agent continues.
    /// </summary>
    private sealed class AgentUiObserver : IAgentObserver
    {
        private readonly AiViewModel _vm;
        private readonly DispatcherQueue _dispatcher;

        public AgentUiObserver(AiViewModel vm, DispatcherQueue dispatcher)
        {
            _vm = vm;
            _dispatcher = dispatcher;
        }

        public Task OnTextDeltaAsync(string delta, CancellationToken ct)
            => RunOnUiAsync(() => _vm.AppendStreamingDelta(delta), ct);

        public Task OnStepStartingAsync(AgentStep step, CancellationToken ct)
            => RunOnUiAsync(() => _vm.StepStarting(step), ct);

        public Task OnStepFinishedAsync(AgentStep step, CancellationToken ct)
            => RunOnUiAsync(() => _vm.StepFinished(step), ct);

        public Task<bool> OnConfirmDestructiveAsync(AgentStep step, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(() => tcs.TrySetResult(false));

            if (!_dispatcher.TryEnqueue(() => _ = ConfirmAsync(step, tcs, ct)))
            {
                tcs.TrySetResult(false);
            }

            return tcs.Task;
        }

        public Task OnRetryWaitAsync(int seconds, int attempt, int maxAttempts, CancellationToken ct)
        {
            if (_dispatcher.HasThreadAccess)
            {
                _ = RunRetryWaitAsync(seconds, attempt, maxAttempts, ct);
                return Task.CompletedTask;
            }

            _dispatcher.TryEnqueue(() => _ = RunRetryWaitAsync(seconds, attempt, maxAttempts, ct));
            return Task.CompletedTask;
        }

        private async Task RunRetryWaitAsync(int seconds, int attempt, int maxAttempts, CancellationToken ct)
        {
            try
            {
                await _vm.ShowRetryWaitAsync(seconds, attempt, maxAttempts, ct);
            }
            catch
            {
            }
        }

        private async Task ConfirmAsync(AgentStep step, TaskCompletionSource<bool> tcs, CancellationToken ct)
        {
            try
            {
                tcs.TrySetResult(await _vm.ConfirmDestructiveAsync(step, ct));
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        }

        private async Task RunOnUiAsync(Action action, CancellationToken ct)
        {
            if (_dispatcher.HasThreadAccess)
            {
                action();
                return;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(() => tcs.TrySetCanceled(ct));

            if (!_dispatcher.TryEnqueue(() =>
                {
                    try
                    {
                        action();
                        tcs.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                }))
            {
                tcs.TrySetCanceled();
            }

            await tcs.Task;
        }
    }
}
