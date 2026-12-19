using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Pinmeld.Api.Features.Media;

/// <summary>
/// Upload tokens: they let a terminal upload one thing to one doc or site as the person who asked for it, without their
/// sign-in. An AI assistant gets one through MCP (whose server can't read the person's files) and sends the file with curl,
/// so it never passes through the assistant. Each token is for one doc and one person, lasts 15 minutes, and the person's
/// access is checked again when it's used. It goes in a header, never the address, so it isn't written to logs.
/// <paramref name="purpose"/> keeps one kind of upload's tokens from working for another.
/// </summary>
internal abstract class UploadTokens(IDataProtectionProvider protection, TimeProvider clock, string purpose)
{
    public const string Header = "X-Pinmeld-Upload-Token";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private ITimeLimitedDataProtector Protector => protection.CreateProtector(purpose).ToTimeLimitedDataProtector();

    public (string Token, DateTime ExpiresAt) Issue(Guid docId, Guid userId)
    {
        var expires = clock.GetUtcNow() + Lifetime;
        return (Protector.Protect($"{docId:N}:{userId:N}", expires), expires.UtcDateTime);
    }

    /// <summary>The doc (or site) and person a token is for, or null when it's not one of ours or has expired.</summary>
    public (Guid DocId, Guid UserId)? Read(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        try
        {
            var parts = Protector.Unprotect(token, out var expires).Split(':');
            return expires > clock.GetUtcNow() && parts.Length == 2 && Guid.TryParse(parts[0], out var docId) && Guid.TryParse(parts[1], out var userId)
                ? (docId, userId) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
