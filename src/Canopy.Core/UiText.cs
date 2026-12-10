using System.Globalization;
using System.Text.Json;

namespace Canopy.Core;

/// <summary>UI captions only. Paths, filter identifiers and snapshot data stay unchanged.</summary>
public static class UiText
{
    private static readonly Dictionary<string, string> english = Load();
    public static bool IsEnglish { get; private set; }
    public static string Language => IsEnglish ? "en" : "uk";
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(IsEnglish ? "en-US" : "uk-UA");
    public static void SetLanguage(string language) => IsEnglish = language == "en";
    public static string T(string source) => IsEnglish ? english.GetValueOrDefault(source, source) : source;
    public static string F(string source, params object?[] values) => string.Format(Culture, T(source), values);
    public static IReadOnlyDictionary<string, string> English => english;
    private static Dictionary<string, string> Load()
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("Canopy.Core.Localization.en.json")
            ?? throw new InvalidOperationException("Missing English UI catalogue.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}
