using System.Globalization;
using System.Text.Json;

namespace WinMac.Dock.Core;

/// <summary>Offline UI catalogs. English source text is the stable resource key.</summary>
public static class Localization
{
    // PowerToys installer/PowerToysSetupVNext/Resources.wxs (not WinAppSDK's language list).
    public static IReadOnlyList<string> SupportedLanguages { get; } = Array.AsReadOnly(new[] {
        "en-US", "ar-SA", "cs-CZ", "de-DE", "es-ES", "fa-IR", "fr-FR", "he-IL",
        "hu-HU", "it-IT", "ja-JP", "ko-KR", "nl-NL", "pl-PL", "pt-BR", "pt-PT",
        "ru-RU", "sv-SE", "tr-TR", "uk-UA", "zh-CN", "zh-TW" });
    private static IReadOnlyDictionary<string, string> catalog = new Dictionary<string, string>();
    public static string Language { get; private set; } = "en-US";
    public static bool IsRightToLeft => CultureInfo.GetCultureInfo(Language).TextInfo.IsRightToLeft;
    private static readonly string systemLanguage = CultureInfo.CurrentUICulture.Name;
    public static string Resolve(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) requested = systemLanguage;
        var exact = SupportedLanguages.FirstOrDefault(x => x.Equals(requested, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        try
        {
            var culture = CultureInfo.GetCultureInfo(requested);
            if (culture.TwoLetterISOLanguageName == "zh")
                return requested.Contains("Hant", StringComparison.OrdinalIgnoreCase) || requested is "zh-HK" or "zh-MO" ? "zh-TW" : "zh-CN";
            return SupportedLanguages.FirstOrDefault(x => x.StartsWith(culture.TwoLetterISOLanguageName + "-", StringComparison.OrdinalIgnoreCase)) ?? "en-US";
        }
        catch (CultureNotFoundException) { return "en-US"; }
    }
    public static void Initialize(string? requested)
    {
        Language = Resolve(requested);
        using var stream = typeof(Localization).Assembly.GetManifestResourceStream($"WinMac.Dock.Strings.{Language}.json");
        catalog = stream == null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(Language);
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture;
    }
    public static string Text(string source) => catalog.TryGetValue(source, out var value) && !string.IsNullOrWhiteSpace(value) ? value : source;
    public static string Format(FormattableString value)
    {
        try { return string.Format(CultureInfo.CurrentCulture, Text(value.Format), value.GetArguments()); }
        catch (FormatException) { return value.ToString(CultureInfo.CurrentCulture); }
    }
    // Used only where legacy settings grouping reads rendered labels.
    public static string Source(string text) => catalog.FirstOrDefault(pair => pair.Value == text).Key ?? text;
}
