using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Services;

public static class BiliErrorMapper
{
    public static BiliException FromApi(int code, string? message)
    {
        var (kind, text) = code switch
        {
            -101 => (BiliErrorKind.LoginRequired, "需要登录 B 站账号后才能访问该内容。"),
            -400 or -404 => (BiliErrorKind.NotFound, "视频不存在、已被删除，或 BV 号 / av 号有误。"),
            62002 => (BiliErrorKind.NotFound, "稿件不可见，可能已被删除或设为私密。"),
            62004 => (BiliErrorKind.NotFound, "稿件正在审核中，暂时无法访问。"),
            62012 => (BiliErrorKind.Forbidden, "该稿件仅 UP 主自己可见。"),
            -403 => (BiliErrorKind.Forbidden, "访问被拒绝，请登录后重试。"),
            -352 or -412 or -509 => (BiliErrorKind.RiskControl, "触发 B 站风控校验或请求限流，请稍后重试。"),
            -10403 or 10403 => (BiliErrorKind.RegionRestricted, "该内容受地区限制，当前地区无法播放。"),
            87007 => (BiliErrorKind.ChargingExclusive, "该视频为充电专属内容，需要充电后才能观看。"),
            87008 or 87009 => (BiliErrorKind.PaidContent, "该内容为付费内容，需要购买后才能观看。"),
            _ => (BiliErrorKind.ApiError, $"B 站接口错误 {code}：{message ?? "未知错误"}"),
        };

        return new BiliException(kind, text, code);
    }

    public static BiliException FromHttpStatus(int statusCode)
    {
        var (kind, message) = statusCode switch
        {
            412 => (BiliErrorKind.RiskControl, "请求被 B 站风控拦截（HTTP 412），请稍后重试。"),
            429 => (BiliErrorKind.RiskControl, "请求过于频繁（HTTP 429），请稍后重试。"),
            403 => (BiliErrorKind.Forbidden, "B 站拒绝了本次请求（HTTP 403）。"),
            404 => (BiliErrorKind.NotFound, "B 站接口不存在（HTTP 404）。"),
            _ => (BiliErrorKind.Network, $"B 站接口请求失败（HTTP {statusCode}）。"),
        };

        return new BiliException(kind, message, httpStatusCode: statusCode);
    }
}