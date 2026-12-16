using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace WinContainers.Core.Models;

public static class BearerTokenValidator
{
    public static bool IsAuthorized(string? authorizationHeader, string expectedToken)
    {
        if (string.IsNullOrWhiteSpace(expectedToken))
        {
            return false;
        }

        var providedToken = ExtractToken(authorizationHeader);
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expectedToken));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedToken));
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }

    public static bool RequiresAuthorization(bool isRemote, string expectedToken)
    {
        if (!isRemote && string.IsNullOrWhiteSpace(expectedToken))
        {
            return false;
        }

        return true;
    }

    public static bool RequiresAuthorization(string? listenHost, string expectedToken)
    {
        var isRemote = !IsLoopbackListenHost(listenHost);
        return RequiresAuthorization(isRemote, expectedToken);
    }

    public static bool IsLoopbackListenHost(string? listenHost)
    {
        if (string.IsNullOrWhiteSpace(listenHost))
        {
            return true;
        }

        if (string.Equals(listenHost, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(listenHost, "loopback", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(listenHost, out var address))
        {
            return IPAddress.IsLoopback(address);
        }

        return false;
    }

    private static string ExtractToken(string? authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(authorizationHeader))
        {
            return string.Empty;
        }

        var header = authorizationHeader.Trim();
        if (header.StartsWith("Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return header["Bearer".Length..].TrimStart();
        }

        return header;
    }
}
