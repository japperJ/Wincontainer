using System.Text.Json;

namespace WinContainers_App.Services;

/// <summary>One persisted chat turn.</summary>
public sealed record ChatRecord(string Role, string Text);

/// <summary>Metadata for one chat session in the session index.</summary>
public sealed record ChatSessionInfo(string Id, string Title, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);

/// <summary>
/// Persists AI chat sessions as JSON under
/// %LOCALAPPDATA%\WinContainers\chats. Each session has its own history file
/// and sessions.json indexes them plus the active session so a restart resumes
/// the same conversation.
/// </summary>
public sealed class ChatHistoryStore
{
    private const string IndexFileName = "sessions.json";
    private const string LegacyFileName = "default.json";
    private const string LegacySessionId = "default";
    private const string DefaultTitle = "New chat";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _directory;
    private readonly string _indexPath;
    private readonly object _lock = new();
    private ChatIndex _index;

    public ChatHistoryStore()
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _directory = Path.Combine(appDataPath, "WinContainers", "chats");
        Directory.CreateDirectory(_directory);
        _indexPath = Path.Combine(_directory, IndexFileName);
        _index = LoadIndex();
    }

    public string? ActiveSessionId
    {
        get
        {
            lock (_lock)
            {
                return _index.ActiveSessionId;
            }
        }
    }

    public IReadOnlyList<ChatSessionInfo> GetSessions()
    {
        lock (_lock)
        {
            return _index.Sessions.ToList();
        }
    }

    public string EnsureActiveSession()
    {
        lock (_lock)
        {
            return EnsureActiveSessionLocked();
        }
    }

    public void SetActiveSession(string sessionId)
    {
        lock (_lock)
        {
            if (_index.ActiveSessionId != sessionId && _index.Sessions.Any(s => s.Id == sessionId))
            {
                _index.ActiveSessionId = sessionId;
                WriteIndexLocked();
            }
        }
    }

    public ChatSessionInfo CreateSession(string? title = null)
    {
        lock (_lock)
        {
            return CreateSessionLocked(title);
        }
    }

    /// <summary>Deletes a session and returns the active session after the delete.</summary>
    public string DeleteSession(string sessionId)
    {
        lock (_lock)
        {
            if (_index.Sessions.RemoveAll(s => s.Id == sessionId) > 0)
            {
                TryDeleteFile(SessionPath(sessionId));
            }

            if (_index.ActiveSessionId == sessionId)
            {
                _index.ActiveSessionId = _index.Sessions.FirstOrDefault()?.Id;
                if (_index.ActiveSessionId is null)
                {
                    return CreateSessionLocked(null).Id;
                }
            }

            WriteIndexLocked();
            return _index.ActiveSessionId ?? string.Empty;
        }
    }

    public List<ChatRecord> Load()
    {
        lock (_lock)
        {
            var sessionId = _index.ActiveSessionId ?? _index.Sessions.FirstOrDefault()?.Id;
            return sessionId is null ? [] : ReadRecords(sessionId);
        }
    }

    public List<ChatRecord> Load(string sessionId)
    {
        lock (_lock)
        {
            return IsValidSessionId(sessionId) ? ReadRecords(sessionId) : [];
        }
    }

    public void Save(IEnumerable<ChatRecord> records)
    {
        lock (_lock)
        {
            SaveLocked(EnsureActiveSessionLocked(), records);
        }
    }

    public void Save(string sessionId, IEnumerable<ChatRecord> records)
    {
        lock (_lock)
        {
            if (IsValidSessionId(sessionId))
            {
                SaveLocked(sessionId, records);
            }
        }
    }

    private string EnsureActiveSessionLocked()
    {
        if (_index.ActiveSessionId is string active && _index.Sessions.Any(s => s.Id == active))
        {
            return active;
        }

        if (_index.Sessions.Count == 0)
        {
            return CreateSessionLocked(null).Id;
        }

        var activeId = _index.Sessions[0].Id;
        _index.ActiveSessionId = activeId;
        WriteIndexLocked();
        return activeId;
    }

    private ChatSessionInfo CreateSessionLocked(string? title)
    {
        var now = DateTimeOffset.UtcNow;
        var session = new ChatSessionInfo(
            Guid.NewGuid().ToString("N"),
            string.IsNullOrWhiteSpace(title) ? DefaultTitle : title.Trim(),
            now,
            now);
        _index.Sessions.Insert(0, session);
        _index.ActiveSessionId = session.Id;
        WriteIndexLocked();
        return session;
    }

    private void SaveLocked(string sessionId, IEnumerable<ChatRecord> records)
    {
        var list = records.ToList();
        try
        {
            File.WriteAllText(SessionPath(sessionId), JsonSerializer.Serialize(list, JsonOptions));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatHistoryStore] Save failed: {ex}");
            return;
        }

        var index = _index.Sessions.FindIndex(s => s.Id == sessionId);
        if (index < 0)
        {
            return;
        }

        var existing = _index.Sessions[index];
        var title = IsPlaceholderTitle(existing.Title) ? DeriveTitle(list) : existing.Title;
        _index.Sessions[index] = existing with { Title = title, UpdatedUtc = DateTimeOffset.UtcNow };
        WriteIndexLocked();
    }

    private List<ChatRecord> ReadRecords(string sessionId)
    {
        try
        {
            var path = SessionPath(sessionId);
            if (!File.Exists(path))
            {
                return [];
            }

            return JsonSerializer.Deserialize<List<ChatRecord>>(File.ReadAllText(path), JsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatHistoryStore] Load failed: {ex}");
            return [];
        }
    }

    private ChatIndex LoadIndex()
    {
        try
        {
            if (File.Exists(_indexPath))
            {
                var index = JsonSerializer.Deserialize<ChatIndex>(File.ReadAllText(_indexPath), JsonOptions);
                if (index is not null)
                {
                    index.Sessions ??= [];
                    return index;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatHistoryStore] Index load failed: {ex}");
        }

        return MigrateLegacyIndex();
    }

    /// <summary>
    /// The pre-session layout stored one conversation in default.json. Import it
    /// as the first session so existing conversations survive the upgrade.
    /// </summary>
    private ChatIndex MigrateLegacyIndex()
    {
        var index = new ChatIndex();
        if (!File.Exists(Path.Combine(_directory, LegacyFileName)))
        {
            return index;
        }

        var now = DateTimeOffset.UtcNow;
        index.Sessions.Add(new ChatSessionInfo(LegacySessionId, DeriveTitle(ReadRecords(LegacySessionId)), now, now));
        index.ActiveSessionId = LegacySessionId;
        WriteIndex(index);
        return index;
    }

    private void WriteIndexLocked() => WriteIndex(_index);

    private void WriteIndex(ChatIndex index)
    {
        try
        {
            File.WriteAllText(_indexPath, JsonSerializer.Serialize(index, JsonOptions));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatHistoryStore] Index save failed: {ex}");
        }
    }

    private string SessionPath(string sessionId) => Path.Combine(_directory, sessionId + ".json");

    private static bool IsValidSessionId(string? sessionId) =>
        !string.IsNullOrWhiteSpace(sessionId)
        && sessionId.Length <= 64
        && sessionId != "sessions"
        && sessionId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool IsPlaceholderTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) || title == DefaultTitle;

    private static string DeriveTitle(IReadOnlyList<ChatRecord> records)
    {
        var first = records.FirstOrDefault(r => r.Role == "user" && !string.IsNullOrWhiteSpace(r.Text));
        if (first is null)
        {
            return DefaultTitle;
        }

        var text = string.Join(' ', first.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= 48 ? text : text[..47].TrimEnd() + "…";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatHistoryStore] Delete failed: {ex}");
        }
    }

    private sealed class ChatIndex
    {
        public ChatIndex()
        {
        }

        public string? ActiveSessionId { get; set; }

        public List<ChatSessionInfo> Sessions { get; set; } = [];
    }
}
