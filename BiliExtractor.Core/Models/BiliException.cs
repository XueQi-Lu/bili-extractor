namespace BiliExtractor.Core.Models;

public enum BiliErrorKind
{
    InvalidLink,
    UnsafeRedirect,
    ShortLinkFailed,
    Network,
    ApiError,
    NotFound,
    Forbidden,
    LoginRequired,
    RiskControl,
    RegionRestricted,
    PaidContent,
    ChargingExclusive,
    Parse,
    Credential,
    Storage,
    Mux,
    Unsupported,
}

public sealed class BiliException : Exception
{
    public BiliException(BiliErrorKind kind, string message, int? apiCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        ApiCode = apiCode;
    }

    public BiliErrorKind Kind { get; }

    public int? ApiCode { get; }
}