using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dograc.Core.Errors;
using Dograc.Core.Models;
using Dograc.Core.Parsing;
using Dograc.Core.Services;

namespace Dograc.App.ViewModels;

/// <summary>
/// Display model for a single chat message with parsed citations, Sources summary, copy/regenerate actions, and Evidence panel linking.
/// </summary>
public sealed class ChatMessageItemViewModel
{
    public ChatMessageItemViewModel(
        MessageDto dto,
        string modelName,
        bool canRegenerate,
        Action<EvidenceSelectionRequest> onEvidenceRequested,
        Action<string> onCopyRequested,
        Action? onRegenerateRequested = null)
    {
        Id = dto.Id;
        Role = dto.Role;
        Content = dto.Content;
        CreatedAt = dto.CreatedAt;
        TraceId = dto.TraceId;
        ModelName = modelName;
        CanRegenerate = canRegenerate;
        IsUser = string.Equals(dto.Role, "user", StringComparison.OrdinalIgnoreCase);
        IsAssistant = !IsUser;
        SenderLabel = IsUser ? "사용자" : "dograc";
        TimestampLabel = dto.CreatedAt.LocalDateTime.ToString("HH:mm");
        Citations = IsAssistant ? CitationParser.ExtractUniqueCitations(dto.Content) : [];

        var distinctDocs = Citations
            .Select(c => c.FileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        SourcesSummaryLabel = Citations.Count > 0
            ? $"참고 문서 {distinctDocs}개 · 인용 {Citations.Count}개"
            : "답변 근거 확인";

        OpenCitationCommand = new RelayCommand<CitationReference>(citation =>
        {
            if (TraceId is not null && citation is not null)
            {
                onEvidenceRequested(new EvidenceSelectionRequest(TraceId.Value, citation.FileName, citation.PageNumber));
            }
        });

        OpenTraceCommand = new RelayCommand(() =>
        {
            if (TraceId is not null)
            {
                onEvidenceRequested(new EvidenceSelectionRequest(TraceId.Value));
            }
        });

        CopyCommand = new RelayCommand(() => onCopyRequested(Content));

        RegenerateCommand = new RelayCommand(() => onRegenerateRequested?.Invoke(), () => CanRegenerate);
    }

    public Guid Id { get; }
    public string Role { get; }
    public bool IsUser { get; }
    public bool IsAssistant { get; }
    public string SenderLabel { get; }
    public string ModelName { get; }
    public string TimestampLabel { get; }
    public string Content { get; }
    public DateTimeOffset CreatedAt { get; }
    public Guid? TraceId { get; }
    public bool HasTrace => TraceId is not null;
    public IReadOnlyList<CitationReference> Citations { get; }
    public bool HasCitations => Citations.Count > 0;
    public bool ShowAssistantFooter => IsAssistant && (HasCitations || HasTrace);
    public string SourcesSummaryLabel { get; }
    public bool CanRegenerate { get; }

    public ICommand OpenCitationCommand { get; }
    public ICommand OpenTraceCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand RegenerateCommand { get; }
}

/// <summary>
/// ViewModel for the central AI Chat Workspace with conversation loading, model selection,
/// optimistic messaging, cancellation (stop), retry/restore, regenerate, copy, and citation-to-evidence linking.
/// </summary>
public sealed partial class ChatViewModel : PageViewModelBase
{
    private readonly IDogracApiClient _apiClient;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly ISettingsStore _settingsStore;
    private readonly IErrorHandlingService? _errorHandling;
    private readonly IRecoveryActionService? _recoveryService;
    private readonly IServiceManager? _serviceManager;

    private Guid? _loadedConversationId;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _generationCts;
    private bool _isSyncingSettings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoIndexedDocsHint))]
    [NotifyPropertyChangedFor(nameof(SendButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(CanSendChat))]
    [NotifyPropertyChangedFor(nameof(CanAttachDocuments))]
    [NotifyPropertyChangedFor(nameof(AttachButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(ComposerDisabledNotice))]
    [NotifyPropertyChangedFor(nameof(EmptyStateKind))]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateDescription))]
    [NotifyPropertyChangedFor(nameof(EmptyStatePrimaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStatePrimaryAction))]
    [NotifyPropertyChangedFor(nameof(EmptyStateSecondaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStateSecondaryAction))]
    private bool _hasWorkspace;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SendButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(CanSendChat))]
    [NotifyPropertyChangedFor(nameof(CanAttachDocuments))]
    [NotifyPropertyChangedFor(nameof(AttachButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(ComposerDisabledNotice))]
    [NotifyPropertyChangedFor(nameof(EmptyStateKind))]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateDescription))]
    [NotifyPropertyChangedFor(nameof(EmptyStatePrimaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStatePrimaryAction))]
    [NotifyPropertyChangedFor(nameof(EmptyStateSecondaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStateSecondaryAction))]
    private bool _isServiceReady = true;

    [ObservableProperty]
    private string _activeWorkspaceName = "워크스페이스 미선택";

    [ObservableProperty]
    private string _activeConversationTitle = "새 대화";

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private string _selectedModelName = "qwen2.5:7b";

    [ObservableProperty]
    private string _ollamaEndpointUrl = "http://localhost:11434/v1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyStateKind))]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateDescription))]
    [NotifyPropertyChangedFor(nameof(EmptyStatePrimaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStatePrimaryAction))]
    [NotifyPropertyChangedFor(nameof(EmptyStateSecondaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStateSecondaryAction))]
    private int _totalDocumentCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoIndexedDocsHint))]
    [NotifyPropertyChangedFor(nameof(EmptyStateKind))]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateDescription))]
    [NotifyPropertyChangedFor(nameof(EmptyStatePrimaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStatePrimaryAction))]
    [NotifyPropertyChangedFor(nameof(EmptyStateSecondaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(HasEmptyStateSecondaryAction))]
    private int _indexedDocumentCount;

    [ObservableProperty]
    private string _indexedDocumentsLabel = "색인된 문서 없음";

    [ObservableProperty]
    private bool _isLoadingHistory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotGenerating))]
    [NotifyPropertyChangedFor(nameof(ShowNoIndexedDocsHint))]
    [NotifyPropertyChangedFor(nameof(SendButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(CanSendChat))]
    private bool _isGenerating;

    [ObservableProperty]
    private string? _optimisticUserMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private ApplicationError? _activeError;

    [ObservableProperty]
    private string? _failedQuestion;

    [ObservableProperty]
    private string? _statusNotice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoIndexedDocsHint))]
    private bool _isEmptyThread = true;

    public ChatViewModel(
        IDogracApiClient apiClient,
        IWorkspaceContext workspaceContext,
        ISettingsStore settingsStore,
        IErrorHandlingService? errorHandling = null,
        IRecoveryActionService? recoveryService = null,
        IServiceManager? serviceManager = null)
    {
        _apiClient = apiClient;
        _workspaceContext = workspaceContext;
        _settingsStore = settingsStore;
        _errorHandling = errorHandling;
        _recoveryService = recoveryService;
        _serviceManager = serviceManager;

        AvailableModels =
        [
            "qwen2.5:7b",
            "llama3.1:8b",
            "gemma2:9b",
            "deepseek-r1:8b"
        ];

        ApplySettings(_settingsStore.Current);
        _settingsStore.SettingsChanged += (_, updated) => RunOnUiThread(() => ApplySettings(updated));

        SyncFromWorkspaceContext();
        _workspaceContext.StateChanged += (_, _) => RunOnUiThread(SyncFromWorkspaceContext);

        if (_serviceManager is not null)
        {
            IsServiceReady = _serviceManager.IsApiReady;
            _serviceManager.StatusesChanged += (_, _) => RunOnUiThread(() =>
            {
                IsServiceReady = _serviceManager.IsApiReady;
            });
        }
    }

    partial void OnSelectedModelNameChanged(string value)
    {
        if (_isSyncingSettings || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var trimmed = value.Trim();
        if (!string.Equals(_settingsStore.Current.SelectedModelName, trimmed, StringComparison.Ordinal))
        {
            _settingsStore.Save(_settingsStore.Current with { SelectedModelName = trimmed });
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        _isSyncingSettings = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(settings.SelectedModelName) &&
                !AvailableModels.Contains(settings.SelectedModelName))
            {
                AvailableModels.Insert(0, settings.SelectedModelName);
            }

            SelectedModelName = settings.SelectedModelName;
            OllamaEndpointUrl = settings.NormalizedOllamaV1Endpoint;
        }
        finally
        {
            _isSyncingSettings = false;
        }
    }

    public override string PageTitle => "AI Chat Workspace";
    public override string PageDescription => "선택한 워크스페이스의 문서를 근거로 질의응답을 수행합니다.";

    public bool IsNotGenerating => !IsGenerating;

    public bool CanSendChat => IsServiceReady && HasWorkspace && !IsGenerating;

    public bool CanAttachDocuments => IsServiceReady && HasWorkspace;

    public bool ShowNoIndexedDocsHint => HasWorkspace && IndexedDocumentCount == 0 && !IsGenerating && !IsEmptyThread;

    public ChatEmptyStateKind EmptyStateKind =>
        ChatEmptyStateResolver.Resolve(IsServiceReady, HasWorkspace, TotalDocumentCount, IndexedDocumentCount);

    public string EmptyStateTitle => EmptyStateKind switch
    {
        ChatEmptyStateKind.ServiceUnavailable => "로컬 서비스 연결을 확인하세요",
        ChatEmptyStateKind.NoWorkspace => "워크스페이스를 만들거나 선택하세요",
        ChatEmptyStateKind.NoDocuments => "분석할 문서를 추가하세요",
        ChatEmptyStateKind.DocumentsNotIndexed => "문서 색인이 완료되면 질문할 수 있습니다",
        _ => "무엇을 도와드릴까요?"
    };

    public string EmptyStateDescription => EmptyStateKind switch
    {
        ChatEmptyStateKind.ServiceUnavailable => "로컬 백엔드 서버가 아직 준비되지 않았습니다. 환경 진단에서 서비스 상태를 확인하고 시작해 주세요.",
        ChatEmptyStateKind.NoWorkspace => "문서와 대화를 프로젝트 단위로 격리해 관리합니다. 좌측에서 워크스페이스를 선택하거나 새로 만드세요.",
        ChatEmptyStateKind.NoDocuments => $"'{ActiveWorkspaceName}' 워크스페이스에 아직 문서가 없습니다. PDF 또는 UTF-8 TXT 파일을 추가해 색인을 시작하세요.",
        ChatEmptyStateKind.DocumentsNotIndexed => $"등록된 문서 {TotalDocumentCount}건 중 색인 완료된 문서가 없습니다. Documents 페이지에서 색인 상태를 확인하거나 다시 시작해 주세요.",
        _ => "업로드된 문서를 기반으로 출처와 함께 정확하게 답변합니다."
    };

    public string EmptyStatePrimaryActionLabel => EmptyStateKind switch
    {
        ChatEmptyStateKind.ServiceUnavailable => "로컬 실행 환경 진단",
        ChatEmptyStateKind.NoWorkspace => "+ 새 워크스페이스 만들기",
        ChatEmptyStateKind.NoDocuments => "+ 분석할 문서 추가",
        ChatEmptyStateKind.DocumentsNotIndexed => "문서 색인 상태 확인",
        _ => string.Empty
    };

    public bool HasEmptyStatePrimaryAction => !string.IsNullOrEmpty(EmptyStatePrimaryActionLabel);

    public string EmptyStateSecondaryActionLabel => EmptyStateKind switch
    {
        ChatEmptyStateKind.NoWorkspace => "로컬 실행 환경 진단",
        ChatEmptyStateKind.DocumentsNotIndexed => "+ 다른 문서 추가",
        _ => string.Empty
    };

    public bool HasEmptyStateSecondaryAction => !string.IsNullOrEmpty(EmptyStateSecondaryActionLabel);

    public string? ComposerDisabledNotice => !IsServiceReady
        ? "로컬 서비스가 준비되면 질문을 전송할 수 있습니다."
        : !HasWorkspace
            ? "워크스페이스를 먼저 만들거나 선택해야 질문 및 문서 추가가 가능합니다."
            : null;

    public string AttachButtonTooltip => !IsServiceReady
        ? "로컬 백엔드 연결 후 문서를 추가할 수 있습니다"
        : !HasWorkspace
            ? "워크스페이스를 먼저 선택해야 문서를 추가할 수 있습니다"
            : "문서 파일 추가 (PDF / TXT)";

    public string SendButtonTooltip => !IsServiceReady
        ? "로컬 서비스가 아직 연결되지 않았습니다"
        : !HasWorkspace
            ? "워크스페이스를 먼저 선택해 주세요"
            : IsGenerating
                ? "답변을 생성하고 있습니다"
                : "전송 (Enter)";

    [RelayCommand]
    private async Task ExecuteErrorActionAsync(RecoveryActionDescriptor? action)
    {
        if (action is null)
        {
            return;
        }

        if (action.Kind == RecoveryActionKind.RestoreInput)
        {
            RestoreFailedInput();
            return;
        }

        if (action.Kind == RecoveryActionKind.Retry)
        {
            await RetryFailedAsync();
            return;
        }

        if (_recoveryService is not null)
        {
            await _recoveryService.ExecuteAsync(action, ActiveError, RetryFailedAsync);
        }
    }

    [RelayCommand]
    private void DismissError()
    {
        ActiveError = null;
        ErrorMessage = null;
    }

    public ObservableCollection<string> AvailableModels { get; }

    public ObservableCollection<ChatMessageItemViewModel> Messages { get; } = [];

    public event EventHandler<EvidenceSelectionRequest>? EvidenceRequested;

    public event EventHandler? MessagesUpdated;

    public event EventHandler? AttachDocumentRequested;

    public event EventHandler? OpenDocumentsTabRequested;

    public event EventHandler? CreateWorkspaceRequested;

    public event EventHandler? OpenSetupWizardRequested;

    public event EventHandler? OpenDocumentsPageRequested;

    [RelayCommand]
    private void ExecuteEmptyStatePrimaryAction()
    {
        switch (EmptyStateKind)
        {
            case ChatEmptyStateKind.ServiceUnavailable:
                OpenSetupWizardRequested?.Invoke(this, EventArgs.Empty);
                break;
            case ChatEmptyStateKind.NoWorkspace:
                CreateWorkspaceRequested?.Invoke(this, EventArgs.Empty);
                break;
            case ChatEmptyStateKind.NoDocuments:
                AttachDocumentRequested?.Invoke(this, EventArgs.Empty);
                break;
            case ChatEmptyStateKind.DocumentsNotIndexed:
                OpenDocumentsPageRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    [RelayCommand]
    private void ExecuteEmptyStateSecondaryAction()
    {
        switch (EmptyStateKind)
        {
            case ChatEmptyStateKind.NoWorkspace:
                OpenSetupWizardRequested?.Invoke(this, EventArgs.Empty);
                break;
            case ChatEmptyStateKind.DocumentsNotIndexed:
                AttachDocumentRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        var question = InputText.Trim();
        if (string.IsNullOrWhiteSpace(question) || IsGenerating || !HasWorkspace)
        {
            return;
        }

        InputText = string.Empty;
        await ExecuteSendAsync(question);
    }

    [RelayCommand]
    private void StopGeneration()
    {
        _generationCts?.Cancel();
    }

    [RelayCommand]
    private async Task RetryFailedAsync()
    {
        if (string.IsNullOrWhiteSpace(FailedQuestion) || IsGenerating)
        {
            return;
        }

        var retryText = FailedQuestion;
        await ExecuteSendAsync(retryText);
    }

    [RelayCommand]
    private void RestoreFailedInput()
    {
        if (!string.IsNullOrWhiteSpace(FailedQuestion))
        {
            InputText = FailedQuestion;
            ErrorMessage = null;
            FailedQuestion = null;
        }
    }

    [RelayCommand]
    private void RequestAttachDocument()
    {
        AttachDocumentRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RequestOpenDocumentsTab()
    {
        OpenDocumentsTabRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void InsertMarkdownSnippet(string? snippet)
    {
        if (string.IsNullOrEmpty(snippet))
        {
            return;
        }

        InputText = string.IsNullOrEmpty(InputText) ? snippet : $"{InputText}{snippet}";
    }

    private void CopyMessageText(string content)
    {
        try
        {
            Clipboard.SetText(content);
            StatusNotice = "답변을 클립보드에 복사했습니다.";
        }
        catch
        {
            StatusNotice = "클립보드 복사에 실패했습니다.";
        }
    }

    private async Task RegenerateLastQuestionAsync()
    {
        if (IsGenerating)
        {
            return;
        }

        var lastUser = Messages.LastOrDefault(m => m.IsUser);
        if (lastUser is null || string.IsNullOrWhiteSpace(lastUser.Content))
        {
            return;
        }

        await ExecuteSendAsync(lastUser.Content);
    }

    private async Task ExecuteSendAsync(string question)
    {
        _generationCts?.Cancel();
        _generationCts?.Dispose();
        _generationCts = new CancellationTokenSource();
        var ct = _generationCts.Token;

        IsGenerating = true;
        OptimisticUserMessage = question;
        ErrorMessage = null;
        ActiveError = null;
        FailedQuestion = null;
        StatusNotice = null;
        UpdateEmptyState();
        MessagesUpdated?.Invoke(this, EventArgs.Empty);

        try
        {
            var conversation = _workspaceContext.SelectedConversation;
            if (conversation is null)
            {
                conversation = await _workspaceContext.CreateConversationAsync(null, ct);
                _loadedConversationId = conversation.Id;
            }

            var options = new SendMessageOptions(
                ModelName: string.IsNullOrWhiteSpace(SelectedModelName) ? null : SelectedModelName.Trim(),
                EndpointUrl: string.IsNullOrWhiteSpace(OllamaEndpointUrl) ? null : OllamaEndpointUrl.Trim());

            var assistantReply = await _apiClient.SendMessageAsync(conversation.Id, question, options, ct);
            await LoadConversationMessagesAsync(conversation.Id, ct);

            OptimisticUserMessage = null;
            if (assistantReply.TraceId is not null)
            {
                EvidenceRequested?.Invoke(this, new EvidenceSelectionRequest(assistantReply.TraceId.Value));
            }
        }
        catch (OperationCanceledException oce)
        {
            OptimisticUserMessage = null;
            FailedQuestion = question;
            var ctx = new ErrorContext("Chat", "Ollama", "답변 생성", Metadata: new Dictionary<string, string> { ["timeout_seconds"] = "120" });
            ActiveError = _errorHandling?.Handle(oce, ctx, RetryFailedAsync, notifyToast: false)
                ?? new ApplicationError(
                    "CHAT-002", ErrorSeverity.Information, ErrorCategory.RagChat,
                    "답변 생성이 중지되었습니다", "사용자의 요청으로 응답 생성을 중단했습니다.",
                    "사용자가 중지 버튼을 눌렀습니다.", true,
                    "입력하신 질문은 안전하게 보존되었습니다.",
                    "[다시 시도] 또는 [입력창 복원]으로 이어서 질문할 수 있습니다.",
                    [new(RecoveryActionKind.Retry, "다시 시도", true), new(RecoveryActionKind.RestoreInput, "입력창 복원")],
                    oce.Message, DateTimeOffset.Now, ctx.ResolvedCorrelationId, ctx, IsRetryable: true);
            ErrorMessage = ActiveError.Description;
        }
        catch (Exception ex)
        {
            OptimisticUserMessage = null;
            FailedQuestion = question;
            if (ex is HttpRequestException && _serviceManager is not null)
            {
                _ = _serviceManager.RefreshStatusesAsync();
            }

            var ctx = new ErrorContext("Chat", "API", "답변 생성");
            // Inline ErrorCard is shown directly inside ChatView -> suppress duplicate Toast!
            ActiveError = _errorHandling?.Handle(ex, ctx, RetryFailedAsync, notifyToast: false);
            ErrorMessage = ActiveError?.Description ?? ex.Message;
        }
        finally
        {
            IsGenerating = false;
            UpdateEmptyState();
            MessagesUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SyncFromWorkspaceContext()
    {
        var ws = _workspaceContext.SelectedWorkspace;
        var conv = _workspaceContext.SelectedConversation;

        HasWorkspace = ws is not null;
        ActiveWorkspaceName = ws?.Name ?? "워크스페이스 미선택";
        ActiveConversationTitle = conv?.Title ?? (ws is null ? "워크스페이스를 먼저 선택해 주세요" : "새 대화");

        TotalDocumentCount = _workspaceContext.Documents.Count;
        var readyDocs = _workspaceContext.Documents.Count(d => d.IsReady);
        IndexedDocumentCount = readyDocs;
        IndexedDocumentsLabel = readyDocs > 0
            ? $"문서 {readyDocs}개 색인 완료"
            : TotalDocumentCount > 0
                ? $"문서 {TotalDocumentCount}개 등록됨"
                : "색인된 문서 없음";

        if (conv is null)
        {
            _loadedConversationId = null;
            Messages.Clear();
            ErrorMessage = null;
            FailedQuestion = null;
            UpdateEmptyState();
            return;
        }

        if (_loadedConversationId != conv.Id)
        {
            _loadedConversationId = conv.Id;
            _ = LoadConversationMessagesAsync(conv.Id);
        }
    }

    private async Task LoadConversationMessagesAsync(Guid conversationId, CancellationToken externalCt = default)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        var ct = _loadCts.Token;

        IsLoadingHistory = true;
        try
        {
            var detail = await _apiClient.GetConversationDetailAsync(conversationId, ct);
            RunOnUiThread(() =>
            {
                if (_workspaceContext.SelectedConversation?.Id != conversationId)
                {
                    return;
                }

                ActiveConversationTitle = detail.Title;
                Messages.Clear();
                var list = detail.Messages.ToList();
                var lastAssistantIndex = list.FindLastIndex(m => !string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase));
                for (var idx = 0; idx < list.Count; idx++)
                {
                    var msg = list[idx];
                    var canRegen = idx == lastAssistantIndex;
                    Messages.Add(new ChatMessageItemViewModel(
                        msg,
                        SelectedModelName,
                        canRegen,
                        req => EvidenceRequested?.Invoke(this, req),
                        CopyMessageText,
                        () => _ = RegenerateLastQuestionAsync()));
                }

                UpdateEmptyState();
                MessagesUpdated?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded load.
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => ErrorMessage = $"대화 내역을 불러오지 못했습니다: {ex.Message}");
        }
        finally
        {
            RunOnUiThread(() => IsLoadingHistory = false);
        }
    }

    private void UpdateEmptyState()
    {
        IsEmptyThread = Messages.Count == 0 && string.IsNullOrWhiteSpace(OptimisticUserMessage);
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.InvokeAsync(action);
        }
    }
}
