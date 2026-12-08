using System.Text.Json;
using System.Text.Json.Serialization;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Desktop.Models;

namespace BiliExtractor.Desktop.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _filePath;
    private readonly object _ioLock = new();

    public SettingsService(string? filePath = null)
    {
        _filePath = filePath ?? DefaultFilePath();
    }

    public string FilePath => _filePath;

    public AppSettings Load()
    {
        lock (_ioLock)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return new AppSettings();
                }

                var json = File.ReadAllText(_filePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                if (string.IsNullOrWhiteSpace(settings.DownloadDirectory))
                {
                    settings.DownloadDirectory = DownloadEngineOptions.DefaultDirectory();
                }

                return settings;
            }
            catch (IOException)
            {
                return new AppSettings();
            }
            catch (JsonException)
            {
                return new AppSettings();
            }
            catch (UnauthorizedAccessException)
            {
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_ioLock)
        {
            string? temporaryPath = null;
            try
            {
                var directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(settings, JsonOptions);
                temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(temporaryPath, json);
                File.Move(temporaryPath, _filePath, overwrite: true);
                temporaryPath = null;
            }
            catch (IOException)
            {
                // 设置保存失败不应影响使用
            }
            catch (UnauthorizedAccessException)
            {
                // 同上
            }
            finally
            {
                if (temporaryPath is not null)
                {
                    try
                    {
                        File.Delete(temporaryPath);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }

    public static string DefaultFilePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return Path.Combine(root, "BiliExtractor", "settings.json");
    }
}