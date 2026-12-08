using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;

namespace BiliExtractor.Tests;

public class BiliErrorMapperTests
{
    [Theory]
    [InlineData(-101, BiliErrorKind.LoginRequired)]
    [InlineData(-400, BiliErrorKind.NotFound)]
    [InlineData(-404, BiliErrorKind.NotFound)]
    [InlineData(62002, BiliErrorKind.NotFound)]
    [InlineData(62004, BiliErrorKind.NotFound)]
    [InlineData(62012, BiliErrorKind.Forbidden)]
    [InlineData(-403, BiliErrorKind.Forbidden)]
    [InlineData(-352, BiliErrorKind.RiskControl)]
    [InlineData(-412, BiliErrorKind.RiskControl)]
    [InlineData(-509, BiliErrorKind.RiskControl)]
    [InlineData(-10403, BiliErrorKind.RegionRestricted)]
    [InlineData(10403, BiliErrorKind.RegionRestricted)]
    [InlineData(87007, BiliErrorKind.ChargingExclusive)]
    [InlineData(87008, BiliErrorKind.PaidContent)]
    [InlineData(87009, BiliErrorKind.PaidContent)]
    public void FromApi_MapsKnownCodes(int code, BiliErrorKind expectedKind)
    {
        var exception = BiliErrorMapper.FromApi(code, "原始信息");

        Assert.Equal(expectedKind, exception.Kind);
        Assert.Equal(code, exception.ApiCode);
    }

    [Fact]
    public void FromApi_UnknownCode_FallsBackToApiError()
    {
        var exception = BiliErrorMapper.FromApi(999999, "未知错误");

        Assert.Equal(BiliErrorKind.ApiError, exception.Kind);
        Assert.Contains("999999", exception.Message);
        Assert.Contains("未知错误", exception.Message);
    }

    [Theory]
    [InlineData(412, BiliErrorKind.RiskControl)]
    [InlineData(429, BiliErrorKind.RiskControl)]
    [InlineData(403, BiliErrorKind.Forbidden)]
    [InlineData(404, BiliErrorKind.NotFound)]
    [InlineData(500, BiliErrorKind.Network)]
    public void FromHttpStatus_MapsStatusCodes(int statusCode, BiliErrorKind expectedKind)
    {
        Assert.Equal(expectedKind, BiliErrorMapper.FromHttpStatus(statusCode).Kind);
    }
}