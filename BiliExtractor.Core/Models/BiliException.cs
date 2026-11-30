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
    public BiliException(
        BiliErrorKind kind,
        string message,
        int? apiCode = null,
        Exception? innerException = null,
        int? httpStatusCode = null)
        : base(message, innerException)
    {
        Kind = kind;
        ApiCode = apiCode;
        HttpStatusCode = httpStatusCode;
    }

    public BiliErrorKind Kind { get; }

    public int? ApiCode { get; }

    public int? HttpStatusCode { get; }
}