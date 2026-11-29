using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class ParsedEpisodeViewModel : ObservableObject
{
    private readonly Action _onSelectionChanged;

    public ParsedEpisodeViewModel(EpisodeItem episode, Action onSelectionChanged)
    {
        Episode = episode;
        _onSelectionChanged = onSelectionChanged;
        DisplayText = $"P{episode.Index}  {episode.Title}  ·  {TimeText.Format(episode.Duration)}";
    }

    public EpisodeItem Episode { get; }

    public string DisplayText { get; }

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();
}