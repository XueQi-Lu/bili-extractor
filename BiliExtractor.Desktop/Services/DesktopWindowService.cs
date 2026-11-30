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

    bool TryOpenFile(string path, out string? error);

    bool TryOpenDirectory(string path, out string? error);

    void OpenUrl(string url);

    void ShutdownForUpdate();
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

    public bool TryOpenFile(string path, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "任务没有可用的文件路径。";
            return false;
        }

        if (!File.Exists(path))
        {
            error = "文件不存在，可能已被移动或删除。";
            return false;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                StartProcess("explorer.exe", "/select," + path);
            }
            else
            {
                TryOpenDirectory(Path.GetDirectoryName(path) ?? Environment.CurrentDirectory, out error);
            }

            return error is null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = $"无法打开文件：{ex.Message}";
            return false;
        }
    }

    public bool TryOpenDirectory(string path, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "任务没有可用的保存目录。";
            return false;
        }

        if (!Directory.Exists(path))
        {
            error = "保存目录不存在，可能已被移动或删除。";
            return false;
        }

        try
        {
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

            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = $"无法打开目录：{ex.Message}";
            return false;
        }
    }

    public void OpenUrl(string url) => StartProcess(url);

    public void ShutdownForUpdate()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime
            is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
        else
        {
            _owner.Close();
        }
    }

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