using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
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

    Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);

    Task<LoginResult?> ShowLoginAsync(BiliSession session);

    Task ShowSettingsAsync(MainWindowViewModel viewModel);

    Task ShowAboutAsync(string versionText, string authorText, string repositoryUrl, string disclaimerText)
        => Task.CompletedTask;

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

    public async Task<string?> ReadClipboardTextAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(_owner)?.Clipboard;
            return clipboard is null ? null : await clipboard.TryGetTextAsync();
        }
        catch (Exception)
        {
            return null;
        }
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

    public async Task ShowAboutAsync(
        string versionText,
        string authorText,
        string repositoryUrl,
        string disclaimerText)
    {
        var dialog = new Window
        {
            Title = "关于与免责声明",
            Width = 500,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowDecorations = WindowDecorations.BorderOnly,
        };

        if (Application.Current?.FindResource("StarfieldBackdropBrush") is IBrush backdropBrush)
        {
            dialog.Background = backdropBrush;
        }
        else if (Application.Current?.FindResource("AppBackgroundBrush") is IBrush fallbackBrush)
        {
            dialog.Background = fallbackBrush;
        }

        var ribbon = new Grid
        {
            Height = 4,
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
        };
        string[] spectrum = ["#D93829", "#E87722", "#EBB930", "#2577B5"];
        for (var i = 0; i < spectrum.Length; i++)
        {
            var bar = new Border { Background = Brush.Parse(spectrum[i]) };
            Grid.SetColumn(bar, i);
            ribbon.Children.Add(bar);
        }

        var repoButton = new Button
        {
            Content = "访问 GitHub 仓库",
            MinWidth = 128,
        };
        repoButton.Classes.Add("tonal");
        repoButton.Click += (_, _) => OpenUrl(repositoryUrl);

        var closeButton = new Button
        {
            Content = "关闭",
            MinWidth = 88,
        };
        closeButton.Classes.Add("primary");
        closeButton.Click += (_, _) => dialog.Close();

        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                dialog.Close();
            }
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        buttons.Children.Add(repoButton);
        buttons.Children.Add(closeButton);

        var disclaimerBody = new StackPanel { Spacing = 8 };
        disclaimerBody.Children.Add(new TextBlock
        {
            Text = "免责声明",
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
        });
        disclaimerBody.Children.Add(new TextBlock
        {
            Text = disclaimerText,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            LineHeight = 19,
        });

        var disclaimerPanel = new Border
        {
            Padding = new Thickness(12, 10),
            Child = disclaimerBody,
        };
        disclaimerPanel.Classes.Add("panel");

        var contentStack = new StackPanel
        {
            Margin = new Thickness(20, 16, 20, 18),
            Spacing = 10,
        };
        contentStack.Children.Add(new TextBlock
        {
            Text = "哔哩提取器（原生版）",
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
        });
        contentStack.Children.Add(new TextBlock
        {
            Text = $"{versionText}  ·  {authorText}",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });
        contentStack.Children.Add(disclaimerPanel);
        contentStack.Children.Add(buttons);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("4,Auto"),
        };
        Grid.SetRow(ribbon, 0);
        Grid.SetRow(contentStack, 1);
        root.Children.Add(ribbon);
        root.Children.Add(contentStack);

        var frame = new Border
        {
            Background = Application.Current?.FindResource("SurfaceCardBrush") as IBrush,
            BorderThickness = new Thickness(1),
            BorderBrush = Application.Current?.FindResource("OutlineBrush") as IBrush ?? Brushes.Gray,
            Child = root,
        };

        dialog.Content = frame;
        await dialog.ShowDialog(_owner);
    }

    public void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            StartProcessQuietly(CreateOpenDirectoryStartInfo(path));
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
            StartProcessQuietly(CreateRevealFileStartInfo(path));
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
            StartProcessCore(CreateRevealFileStartInfo(path));
            return true;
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
            StartProcessCore(CreateOpenDirectoryStartInfo(path));
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = $"无法打开目录：{ex.Message}";
            return false;
        }
    }

    public void OpenUrl(string url)
        => StartProcessQuietly(new ProcessStartInfo(url) { UseShellExecute = true });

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

    internal static ProcessStartInfo CreateRevealFileStartInfo(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // explorer.exe 的 /select, 开关不能连同路径一起被整体加引号，否则含空格路径无法定位文件。
            var escaped = path.Replace("\"", "\\\"");
            return new ProcessStartInfo("explorer.exe")
            {
                Arguments = $"/select,\"{escaped}\"",
                UseShellExecute = false,
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            var startInfo = new ProcessStartInfo("open") { UseShellExecute = false };
            startInfo.ArgumentList.Add("-R");
            startInfo.ArgumentList.Add(path);
            return startInfo;
        }

        return CreateOpenDirectoryStartInfo(Path.GetDirectoryName(path) ?? Environment.CurrentDirectory);
    }

    internal static ProcessStartInfo CreateOpenDirectoryStartInfo(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var startInfo = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            startInfo.ArgumentList.Add(path);
            return startInfo;
        }

        var launcher = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
        var info = new ProcessStartInfo(launcher) { UseShellExecute = false };
        info.ArgumentList.Add(path);
        return info;
    }

    private static void StartProcessCore(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException($"未能启动系统程序：{startInfo.FileName}");
        }
    }

    private static void StartProcessQuietly(ProcessStartInfo startInfo)
    {
        try
        {
            StartProcessCore(startInfo);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 无可用系统处理器时静默失败
        }
    }
}