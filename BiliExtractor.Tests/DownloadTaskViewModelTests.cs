using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class DownloadTaskViewModelTests
{
    [Fact]
    public void FailedTask_MapsFriendlySummaryButKeepsTechnicalDetail()
    {
        var directory = NewTempDirectory();
        try
        {
            using var engine = NewEngine(directory);
            var item = new DownloadTaskItem
            {
                Title = "测试视频",
                Status = DownloadStatus.Failed,
                ErrorMessage = "底层网络 socket 已断开",
                ErrorKind = BiliErrorKind.Network,
            };

            var viewModel = new DownloadTaskViewModel(
                item,
                engine,
                (_, _) => { },
                _ => { },
                _ => { });

            Assert.Equal("网络连接失败，请检查网络或系统代理后重试。", viewModel.ErrorSummary);
            Assert.Equal("底层网络 socket 已断开", viewModel.ErrorDetail);
            Assert.False(viewModel.NeedsLogin);
            Assert.True(viewModel.IsFailed);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void LoginFailure_ExposesReloginHint()
    {
        var directory = NewTempDirectory();
        try
        {
            using var engine = NewEngine(directory);
            var item = new DownloadTaskItem
            {
                Title = "测试视频",
                Status = DownloadStatus.Failed,
                ErrorMessage = "credential expired",
                ErrorKind = BiliErrorKind.LoginRequired,
            };

            var viewModel = new DownloadTaskViewModel(
                item,
                engine,
                (_, _) => { },
                _ => { },
                _ => { });

            Assert.True(viewModel.NeedsLogin);
            Assert.Contains("重新登录", viewModel.ErrorSummary);
            Assert.True(viewModel.HasErrorHint);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void FinishedTask_OpenCommandsUseTaskPath()
    {
        var directory = NewTempDirectory();
        try
        {
            var filePath = Path.Combine(directory, "video.mp4");
            var item = new DownloadTaskItem
            {
                Title = "测试视频",
                Status = DownloadStatus.Completed,
                FilePath = filePath,
            };
            var openedFile = string.Empty;
            var openedDirectory = string.Empty;

            using var engine = NewEngine(directory);
            var viewModel = new DownloadTaskViewModel(
                item,
                engine,
                (_, _) => { },
                path => openedFile = path,
                path => openedDirectory = path);

            Assert.True(viewModel.CanOpenFile);
            Assert.True(viewModel.CanOpenDirectory);

            viewModel.OpenFileCommand.Execute(null);
            viewModel.OpenDirectoryCommand.Execute(null);

            Assert.Equal(filePath, openedFile);
            Assert.Equal(directory, openedDirectory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static DownloadEngine NewEngine(string directory)
        => new(new DownloadEngineOptions
        {
            DownloadDirectory = directory,
            Downloader = new ImmediateDownloader(),
            MaxRetries = 0,
            RetryDelay = TimeSpan.Zero,
        });

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bili-extractor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}