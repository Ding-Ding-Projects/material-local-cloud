namespace LocalCloud.Desktop.Services;

public enum Language { English, Cantonese, Both }

/// <summary>One string in each language, with an optional playful variant for the funny levels.</summary>
public sealed record Str(string En, string Yue, string? Fun = null);

/// <summary>Localization. Pages register their own dictionaries; a missing key shows the key, never nothing.</summary>
public static class Loc
{
    private static readonly Dictionary<string, Str> Table = new(StringComparer.Ordinal);
    public static Language Language { get; private set; } = Language.English;
    public static int FunnyLevel { get; private set; }
    public static bool Emoji { get; private set; } = true;
    public static event Action? Changed;

    public static void Register(IReadOnlyDictionary<string, Str> strings)
    {
        foreach (var (k, v) in strings) Table[k] = v;
    }

    public static void Configure(Language language, int funnyLevel, bool emoji)
    {
        Language = language;
        FunnyLevel = Math.Clamp(funnyLevel, 0, 3);
        Emoji = emoji;
        Changed?.Invoke();
    }

    public static bool Has(string key) => Table.ContainsKey(key);
    public static IEnumerable<string> Keys => Table.Keys;

    public static string T(string key, params object[] args)
    {
        if (!Table.TryGetValue(key, out var s)) return key;
        var en = FunnyLevel >= 2 && s.Fun is not null ? s.Fun : s.En;
        // Personal wording changes only the English words; Cantonese keeps its own wording.
        en = Wording.Apply(en);
        var text = Language switch { Language.English => en, Language.Cantonese => s.Yue, _ => s.Yue == en ? en : $"{s.Yue} · {en}" };
        return args.Length == 0 ? text : string.Format(System.Globalization.CultureInfo.CurrentCulture, text, args);
    }

    public static string Code => Language switch { Language.English => "en", Language.Cantonese => "yue-Hant-HK", _ => "en+yue" };
}
