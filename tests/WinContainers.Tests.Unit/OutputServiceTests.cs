using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class OutputServiceTests
{
    private static string ReadOutputServiceSource()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/OutputService.cs"));
        return File.ReadAllText(path);
    }

    [Fact]
    public void History_ShouldReturnASnapshotCopyUnderLock()
    {
        var source = ReadOutputServiceSource();

        source.Should().NotContain("History => _history;");
        var historyStart = source.IndexOf("public IReadOnlyList<(LogLevel Level, string Message)> History", StringComparison.Ordinal);
        historyStart.Should().BeGreaterThanOrEqualTo(0);
        var historyEnd = source.IndexOf("public bool ApiLoggingEnabled", historyStart, StringComparison.Ordinal);
        historyEnd.Should().BeGreaterThan(historyStart);
        var historySource = source.Substring(historyStart, historyEnd - historyStart);

        historySource.Should().Contain("lock (_sync)");
        historySource.Should().Contain("_history.ToArray()");
    }

    [Fact]
    public void Clear_ShouldClearHistoryAndLastOutputAndInvokeHandlerOutsideLock()
    {
        var source = ReadOutputServiceSource();
        var clearStart = source.IndexOf("public void Clear()", StringComparison.Ordinal);
        clearStart.Should().BeGreaterThanOrEqualTo(0);
        var clearEnd = source.IndexOf("public void LogRequest", clearStart, StringComparison.Ordinal);
        clearEnd.Should().BeGreaterThan(clearStart);
        var clearSource = source.Substring(clearStart, clearEnd - clearStart);

        clearSource.Should().Contain("lock (_sync)");
        clearSource.Should().Contain("_lastOutput = string.Empty;");
        clearSource.Should().Contain("_history.Clear();");
        clearSource.Should().Contain("handler = OutputCleared;");
        clearSource.Should().Contain("handler?.Invoke(this, EventArgs.Empty);");

        var lockBlockEnd = FindMatchingBrace(clearSource, clearSource.IndexOf("lock (_sync)", StringComparison.Ordinal));
        var invokeIndex = clearSource.IndexOf("handler?.Invoke", StringComparison.Ordinal);
        invokeIndex.Should().BeGreaterThan(lockBlockEnd);
        clearSource.IndexOf("OutputCleared?.Invoke", StringComparison.Ordinal).Should().Be(-1);
    }

    [Fact]
    public void Write_ShouldGuardHistoryWithLockAndPreserveBoundedHistory()
    {
        var source = ReadOutputServiceSource();
        var writeStart = source.IndexOf("public void Write(string text, LogLevel level)", StringComparison.Ordinal);
        writeStart.Should().BeGreaterThanOrEqualTo(0);
        var writeEnd = source.IndexOf("public void Clear()", writeStart, StringComparison.Ordinal);
        writeEnd.Should().BeGreaterThan(writeStart);
        var writeSource = source.Substring(writeStart, writeEnd - writeStart);

        source.Should().Contain("MaxHistoryEntries = 1000");
        source.Should().Contain("in-memory diagnostic buffer");
        source.Should().Contain("_history.RemoveAt(0)");
        source.Should().Contain("_history.Count >= MaxHistoryEntries");

        var lockStart = writeSource.IndexOf("lock (_sync)", StringComparison.Ordinal);
        lockStart.Should().BeGreaterThanOrEqualTo(0);
        var lockBlockEnd = FindMatchingBrace(writeSource, lockStart);
        var lockSource = writeSource.Substring(lockStart, lockBlockEnd - lockStart);

        lockSource.Should().Contain("_lastOutput = text;");
        lockSource.Should().Contain("_history.RemoveAt(0)");
        lockSource.Should().Contain("_history.Add((level, text));");
        lockSource.Should().Contain("handler = OutputWritten;");

        writeSource.IndexOf("handler?.Invoke", StringComparison.Ordinal).Should().BeGreaterThan(lockBlockEnd);
        writeSource.IndexOf("OutputWritten?.Invoke", StringComparison.Ordinal).Should().Be(-1);
    }

    [Fact]
    public void LastOutput_ShouldBeReadUnderLock()
    {
        var source = ReadOutputServiceSource();
        var lastOutputStart = source.IndexOf("public string LastOutput", StringComparison.Ordinal);
        lastOutputStart.Should().BeGreaterThanOrEqualTo(0);
        var lastOutputEnd = source.IndexOf("public IReadOnlyList<(LogLevel Level, string Message)> History", lastOutputStart, StringComparison.Ordinal);
        lastOutputEnd.Should().BeGreaterThan(lastOutputStart);
        var lastOutputSource = source.Substring(lastOutputStart, lastOutputEnd - lastOutputStart);

        lastOutputSource.Should().NotContain("LastOutput { get; private set; }");
        lastOutputSource.Should().Contain("lock (_sync)");
        lastOutputSource.Should().Contain("return _lastOutput;");
    }

    private static int FindMatchingBrace(string source, int lockIndex)
    {
        var openBrace = source.IndexOf('{', lockIndex);
        openBrace.Should().BeGreaterThanOrEqualTo(0);
        var depth = 0;
        for (var i = openBrace; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        throw new InvalidOperationException("Unbalanced braces in source.");
    }
}
