namespace BiliExtractor.Core.Models;

public sealed class LoginQrSession
{
    public string QrCodeKey { get; init; } = string.Empty;

    public string LoginUrl { get; init; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; init; }
}

public enum LoginPollStatus
{
    Waiting,
    Scanned,
    Expired,
    Succeeded,
}

public sealed class LoginPollResult
{
    public LoginPollStatus Status { get; init; }

    public BiliCredential? Credential { get; init; }

    public BiliUser? User { get; init; }

    public string? Message { get; init; }
}