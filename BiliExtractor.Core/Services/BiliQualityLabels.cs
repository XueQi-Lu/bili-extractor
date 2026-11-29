namespace BiliExtractor.Core.Services;

public static class BiliQualityLabels
{
    private static readonly IReadOnlyDictionary<int, string> VideoLabels = new Dictionary<int, string>
    {
        [127] = "8K",
        [126] = "杜比视界",
        [125] = "HDR",
        [120] = "4K",
        [116] = "1080P60",
        [112] = "1080P+",
        [80] = "1080P",
        [74] = "720P60",
        [64] = "720P",
        [32] = "480P",
        [16] = "360P",
    };

    private static readonly IReadOnlyDictionary<int, string> AudioLabels = new Dictionary<int, string>
    {
        [30216] = "64K 流畅",
        [30232] = "132K 标准",
        [30280] = "192K 高品质",
        [30250] = "杜比全景声",
        [30251] = "Hi-Res 无损",
    };

    public static string VideoLabel(int qualityId)
        => VideoLabels.TryGetValue(qualityId, out var label) ? label : $"清晰度 {qualityId}";

    public static string AudioLabel(int audioId, int bandwidth)
        => AudioLabels.TryGetValue(audioId, out var label)
            ? label
            : $"{Math.Round(bandwidth / 1000d)}K";

    public static bool IsVipOnlyAudio(int audioId) => audioId is 30250 or 30251;
}