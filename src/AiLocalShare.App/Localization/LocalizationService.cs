using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AiLocalShare.App.Localization;

public sealed class LocalizationService : INotifyPropertyChanged
{
    public const string AutoLanguageCode = "auto";
    public static readonly string[] SupportedLanguages = ["zh-TW", "zh-CN", "en-US", "ja-JP"];

    public static LocalizationService Instance { get; } = new();

    private Dictionary<string, string> _currentStrings = new(StringComparer.Ordinal);
    private Dictionary<string, string> _fallbackStrings = new(StringComparer.Ordinal);

    public string LanguageSetting { get; private set; } = AutoLanguageCode;
    public string EffectiveLanguage { get; private set; } = "en-US";

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    private LocalizationService()
    {
        _fallbackStrings = LoadLocaleFile("en-US");
        SetLanguage(AutoLanguageCode);
    }

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        if (_currentStrings.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
            return value;
        if (_fallbackStrings.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback))
            return fallback;
        return key;
    }

    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        try
        {
            return string.Format(template, args);
        }
        catch
        {
            return template;
        }
    }

    public static string ResolveEffectiveLanguage(string? setting, CultureInfo? systemCulture = null)
    {
        if (!string.IsNullOrWhiteSpace(setting) &&
            !setting.Equals(AutoLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            var matched = SupportedLanguages.FirstOrDefault(l => l.Equals(setting, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
                return matched;
        }

        var culture = systemCulture ?? CultureInfo.CurrentUICulture;
        var name = culture.Name;
        if (name.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
            return "ja-JP";

        if (name.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("zh-MO", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Hant", StringComparison.OrdinalIgnoreCase))
            return "zh-TW";

        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return "zh-CN";

        return "en-US";
    }

    public void SetLanguage(string? languageSetting)
    {
        LanguageSetting = string.IsNullOrWhiteSpace(languageSetting) ? AutoLanguageCode : languageSetting;
        EffectiveLanguage = ResolveEffectiveLanguage(LanguageSetting);

        if (_fallbackStrings.Count == 0)
            _fallbackStrings = LoadLocaleFile("en-US");

        _currentStrings = EffectiveLanguage.Equals("en-US", StringComparison.OrdinalIgnoreCase)
            ? _fallbackStrings
            : LoadLocaleFile(EffectiveLanguage);

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LanguageSetting)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EffectiveLanguage)));
        LanguageChanged?.Invoke();
    }

    public string TranslateCoreMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return string.Empty;

        return message switch
        {
            "Peer disconnected" => Get("Core.PeerDisconnected"),
            "Manually disconnected" => Get("Core.ManuallyDisconnected"),
            "Remote peer manually disconnected" => Get("Core.RemoteManuallyDisconnected"),
            "Cancelled" => Get("Core.Cancelled"),
            "Receive timed out" => Get("Core.ReceiveTimedOut"),
            "Waiting for peer response timed out (peer may be offline)" => Get("Core.NegotiateTimedOut"),
            "Send timed out (peer did not respond or is offline)" => Get("Core.SendTimedOut"),
            "Peer closed the session during handshake. Please retry." => Get("Core.HandshakeClosed"),
            "TCP-only transport is configured, and both outbound and inbound TCP connections failed." => Get("Core.TcpOnlyFailed"),
            _ when message.StartsWith("Reliable UDP connection to ", StringComparison.Ordinal) &&
                   message.EndsWith(" failed.", StringComparison.Ordinal) =>
                Format("Core.RudpFailed", message["Reliable UDP connection to ".Length..^" failed.".Length]),
            _ => message
        };
    }

    private static Dictionary<string, string> LoadLocaleFile(string langCode)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Locales", $"{langCode}.json");
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (dict is not null && dict.Count > 0)
                    return new Dictionary<string, string>(dict, StringComparer.Ordinal);
            }
        }
        catch
        {
            // Fall through to embedded resource
        }

        try
        {
            var asm = typeof(LocalizationService).Assembly;
            var resName = $"AiLocalShare.App.Locales.{langCode}.json";
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is not null)
            {
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
                if (dict is not null && dict.Count > 0)
                    return new Dictionary<string, string>(dict, StringComparer.Ordinal);
            }
        }
        catch
        {
            // Ignore resource load errors
        }

        return new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
