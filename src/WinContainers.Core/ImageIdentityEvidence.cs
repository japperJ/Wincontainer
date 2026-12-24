namespace WinContainers.Core;

/// <summary>
/// Typed image identity evidence resolved from the runtime for an image reference.
/// The stable identity is the content digest when available, otherwise the image ID.
/// </summary>
public sealed record ImageIdentityEvidence(
    string Reference,
    string? ImageId = null,
    string? Digest = null,
    string? Error = null)
{
    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public string? StableIdentity =>
        !string.IsNullOrWhiteSpace(Digest)
            ? Digest
            : !string.IsNullOrWhiteSpace(ImageId)
                ? ImageId
                : null;
}
