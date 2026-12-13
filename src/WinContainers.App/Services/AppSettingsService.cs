using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinContainers_App.Services;

public sealed record SettingsSavedEventArgs(AppSettings Settings);

public sealed class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _settingsPath;
    private readonly object _lock = new();

    /// <summary>Raised after settings are successfully written, with the saved values.</summary>
    public event EventHandler<SettingsSavedEventArgs>? SettingsSaved;

    public AppSettingsService()
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var directory = Path.Combine(appDataPath, "WinContainers");
        Directory.CreateDirectory(directory);
        _settingsPath = Path.Combine(directory, "settings.json");
    }

    public AppSettings Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_settingsPath))
            {
                return new AppSettings();
            }

            try
            {
                var json = File.ReadAllText(_settingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                settings.ApiToken = UnprotectToken(settings.ApiToken);
                settings.AiApiKey = UnprotectToken(settings.AiApiKey);
                return settings;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppSettingsService] Load failed: {ex}");
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        var saved = false;

        lock (_lock)
        {
            try
            {
                var originalToken = settings.ApiToken;
                settings.ApiToken = ProtectToken(originalToken);
                var originalAiKey = settings.AiApiKey;
                settings.AiApiKey = ProtectToken(originalAiKey);
                try
                {
                    var json = JsonSerializer.Serialize(settings, JsonOptions);
                    File.WriteAllText(_settingsPath, json);
                    saved = true;
                }
                finally
                {
                    settings.ApiToken = originalToken;
                    settings.AiApiKey = originalAiKey;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppSettingsService] Save failed: {ex}");
            }
        }

        // Notify outside the lock so listeners can re-read the file without contending.
        if (saved)
        {
            SettingsSaved?.Invoke(this, new SettingsSavedEventArgs(settings));
        }
    }

    private static string ProtectToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return token ?? string.Empty;
        }

        var bytes = Encoding.UTF8.GetBytes(token);
        var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    private static string UnprotectToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return token ?? string.Empty;
        }

        try
        {
            var bytes = Convert.FromBase64String(token);
            var unprotected = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(unprotected);
        }
        catch
        {
            return token;
        }
    }
}
