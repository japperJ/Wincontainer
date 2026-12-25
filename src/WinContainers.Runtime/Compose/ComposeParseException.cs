namespace WinContainers.Runtime.Compose;

/// <summary>
/// Raised when a Compose file fails validation. Messages are value-free and never echo
/// environment values, secret contents, or raw YAML snippets.
/// </summary>
public sealed class ComposeParseException : Exception
{
    public ComposeParseException(string message) : base(message)
    {
    }

    public ComposeParseException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
