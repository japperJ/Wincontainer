using System.Net;

namespace WinContainers_App.Services;

/// <summary>
/// Raised when the REST image build endpoint rejects a request before returning a build result
/// (for example HTTP 400 validation or HTTP 403 registry policy).
/// </summary>
public sealed class ImageBuildApiException : Exception
{
    public ImageBuildApiException(string message, HttpStatusCode statusCode, string? failureKind)
        : base(message)
    {
        StatusCode = statusCode;
        FailureKind = failureKind;
    }

    public HttpStatusCode StatusCode { get; }

    public string? FailureKind { get; }

    public bool IsPolicyBlocked =>
        string.Equals(FailureKind, WinContainers.Core.ImageBuildFailureKinds.PolicyBlocked, StringComparison.Ordinal);
}
