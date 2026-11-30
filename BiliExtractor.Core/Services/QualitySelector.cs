using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Services;

public static class QualitySelector
{
    private const int MergedQualityCeiling = 64;

    public static PlaybackInfo Build(PlayUrlSnapshot snapshot, bool isLoggedIn, string? notice = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var videos = new List<QualityOption>();

        foreach (var accepted in snapshot.AcceptedQualities)
        {
            if (accepted.Id <= 0)
            {
                continue;
            }

            if (!isLoggedIn && accepted.Id > MergedQualityCeiling)
            {
                continue;
            }

            if (videos.Any(q => q.Id == accepted.Id))
            {
                continue;
            }

            videos.Add(CreateVideoOption(accepted.Id, accepted.Label, StreamMode.Durl, snapshot.DefaultQualityId));
        }

        if (videos.Count == 0 && snapshot.DefaultQualityId > 0)
        {
            videos.Add(CreateVideoOption(snapshot.DefaultQualityId, null, StreamMode.Durl, snapshot.DefaultQualityId));
        }

        if (isLoggedIn)
        {
            foreach (var group in snapshot.DashVideos.Where(v => v.QualityId > MergedQualityCeiling).GroupBy(v => v.QualityId))
            {
                if (videos.Any(q => q.Id == group.Key))
                {
                    continue;
                }

                var label = group.Select(v => v.Label).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                videos.Add(CreateVideoOption(group.Key, label, StreamMode.Dash, snapshot.DefaultQualityId));
            }
        }

        videos.Sort((a, b) => b.Id.CompareTo(a.Id));
        if (videos.Count > 0 && videos.All(v => !v.IsDefault))
        {
            videos[0] = CloneWithDefault(videos[0]);
        }

        var audios = snapshot.DashAudios
            .Where(a => a.Id > 0)
            .Where(a => isLoggedIn || !BiliQualityLabels.IsVipOnlyAudio(a.Id))
            .GroupBy(a => a.Id)
            .Select(group => group.OrderByDescending(a => a.Bandwidth).First())
            .OrderByDescending(a => a.Bandwidth)
            .ThenByDescending(a => a.Id)
            .Select((audio, index) => new AudioQualityOption
            {
                Id = audio.Id,
                Label = string.IsNullOrWhiteSpace(audio.Label)
                    ? BiliQualityLabels.AudioLabel(audio.Id, audio.Bandwidth)
                    : audio.Label,
                Bandwidth = audio.Bandwidth,
                IsDefault = index == 0,
            })
            .ToList();

        var availableDash = isLoggedIn
            ? (IReadOnlyList<VideoStreamInfo>)snapshot.DashVideos
            : Array.Empty<VideoStreamInfo>();

        var availableAudio = isLoggedIn
            ? snapshot.DashAudios
            : snapshot.DashAudios.Where(a => !BiliQualityLabels.IsVipOnlyAudio(a.Id)).ToList();

        return new PlaybackInfo
        {
            VideoQualities = videos,
            AudioQualities = audios,
            DashVideoStreams = availableDash,
            DashAudioStreams = availableAudio,
            MergedVideoUrls = snapshot.MergedUrls,
            MergedVideoBackupUrls = snapshot.MergedBackupUrls,
            DefaultQualityId = videos.FirstOrDefault(v => v.IsDefault)?.Id ?? 0,
            IsLoggedIn = isLoggedIn,
            Notice = notice,
        };
    }

    private static QualityOption CreateVideoOption(int id, string? label, StreamMode mode, int defaultQualityId)
        => new()
        {
            Id = id,
            Label = string.IsNullOrWhiteSpace(label) ? BiliQualityLabels.VideoLabel(id) : label,
            IsAvailable = true,
            IsDefault = id == defaultQualityId,
            StreamMode = mode,
        };

    private static QualityOption CloneWithDefault(QualityOption option)
        => new()
        {
            Id = option.Id,
            Label = option.Label,
            IsAvailable = option.IsAvailable,
            IsDefault = true,
            StreamMode = option.StreamMode,
        };
}