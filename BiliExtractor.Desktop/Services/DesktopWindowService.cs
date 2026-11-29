using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Desktop.Views;

namespace BiliExtractor.Desktop.Services;

public sealed record LoginResult(bool Succeeded, BiliUser? User);

public interface IDesktopWindowService
{
    Task<string?> PickFolderAsync();

    Task<LoginResult?> ShowLoginAsync(BiliSession session);

    Task ShowSettingsAsync(MainWindowViewModel viewModel);

    void OpenFolder(string path);

    void OpenFile(string path);

    void OpenUrl(string url);
}

public sealed class DesktopWindowService : IDesktopWindowService
{
    private readonly Window _owner;

    public DesktopWindowService(Window owner)
    {
        _owner = owner;
    }

    public async Task<string?> PickFolderAsync()
    {
        var folders = await _owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择保存目录",
            AllowMultiple = false,
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<LoginResult?> ShowLoginAsync(BiliSession session)
    {
        var viewModel = new LoginWindowViewModel(session, this);
        var window = new LoginWindow(viewModel);
        return await window.ShowDialog<LoginResult?>(_owner);
    }

    public async Task ShowSettingsAsync(MainWindowViewModel viewModel)
    {
        var window = new SettingsWindow(viewModel);
        await window.ShowDialog(_owner);
    }

    public void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            if (OperatingSystem.IsWindows())
            {
                StartProcess("explorer.exe", path);
            }
            else if (OperatingSystem.IsMacOS())
            {
                StartProcess("open", path);
            }
            else
            {
                StartProcess("xdg-open", path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 目录不可用时静默失败
        }
    }

    public void OpenFile(string path)
    {
        if (File.Exists(path))
        {
            if (OperatingSystem.IsWindows())
            {
                StartProcess("explorer.exe", "/select," + path);
            }
            else
            {
                OpenFolder(Path.GetDirectoryName(path) ?? Environment.CurrentDirectory);
            }

            return;
        }

        OpenFolder(path);
    }

    public void OpenUrl(string url) => StartProcess(url);

    private static void StartProcess(string fileName, string? argument = null)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                UseShellExecute = true,
            };

            if (argument is not null)
            {
                startInfo.ArgumentList.Add(argument);
            }

            Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 无可用系统处理器时静默失败
        }
    }
}