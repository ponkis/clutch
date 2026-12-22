using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clutch;

internal static class Loc
{
    internal sealed record Language(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record Pack(string Name, Dictionary<string, string> Strings);

    private static readonly Dictionary<string, string> English = ReadEnglish();
    private static readonly Dictionary<string, Pack> Packs = new(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlyDictionary<string, string> current = English;
    private static string currentCode = "en";
    private static string? lastBundledDir;
    private static string? lastUserDir;

    public static string CurrentCode => currentCode;

    public static string UserDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clutch", "Languages");

    public static IReadOnlyList<Language> Languages => Packs
        .Select(pair => new Language(pair.Key, pair.Value.Name))
        .OrderBy(language => !string.Equals(language.Code, "en", StringComparison.OrdinalIgnoreCase))
        .ThenBy(language => language.Code, StringComparer.Ordinal)
        .ToArray();

    public static string Resolve(string? code) =>
        Packs.Keys.FirstOrDefault(key => string.Equals(code, key, StringComparison.OrdinalIgnoreCase)) ?? "en";

    public static void Initialize(string? code, string? directory = null, string? overrides = null)
    {
        lastBundledDir = directory ?? Path.Combine(AppContext.BaseDirectory, "Languages");
        lastUserDir = overrides;
        Reload(code);
    }

    public static void SetLanguage(string? code)
    {
        if (lastBundledDir is null)
        {
            Initialize(code, overrides: UserDirectory);
            return;
        }
        Reload(code);
    }

    private static void Reload(string? code)
    {
        Packs.Clear();
        Packs["en"] = new("English", new(English));
        if (lastBundledDir is not null)
            LoadDirectory(lastBundledDir);
        if (lastUserDir is not null)
            LoadDirectory(lastUserDir);

        currentCode = Resolve(code);
        var strings = new Dictionary<string, string>(Packs["en"].Strings);
        foreach (var (key, text) in Packs[currentCode].Strings)
            strings[key] = text;
        current = strings;
    }

    private static void LoadDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
            {
                try
                {
                    var pack = JsonSerializer.Deserialize<Pack>(File.ReadAllText(file));
                    if (pack?.Strings is null || string.IsNullOrWhiteSpace(pack.Name))
                        continue;

                    var id = Path.GetFileNameWithoutExtension(file);
                    var strings = Packs.TryGetValue(id, out var existing)
                        ? new Dictionary<string, string>(existing.Strings)
                        : new Dictionary<string, string>();
                    Apply(strings, pack.Strings);
                    Packs[id] = new(pack.Name.Trim(), strings);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // One malformed or unreadable translation file must not break other languages.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Embedded English remains available even if the Languages directory is inaccessible.
        }
    }

    private static Stream OpenEnglish() =>
        typeof(Loc).Assembly.GetManifestResourceStream("Clutch.English.json")
        ?? throw new InvalidOperationException("Embedded English language pack is missing.");

    private static Dictionary<string, string> ReadEnglish()
    {
        using var stream = OpenEnglish();
        return JsonSerializer.Deserialize<Pack>(stream)!.Strings;
    }

    public static void PrepareUserDirectory(string? targetDirectory = null)
    {
        string dir = targetDirectory ?? UserDirectory;
        Directory.CreateDirectory(dir);
        string template = Path.Combine(dir, "en.json.example");
        using var source = OpenEnglish();
        using var output = new FileStream(template, FileMode.Create, FileAccess.Write);
        source.CopyTo(output);
    }

    private static void Apply(Dictionary<string, string> target, Dictionary<string, string> source)
    {
        foreach (var (key, value) in source)
        {
            if (English.TryGetValue(key, out var original)
                && !string.IsNullOrWhiteSpace(value)
                && HasMatchingPlaceholders(original, value))
            {
                target[key] = value;
            }
        }
    }

    // Translators may reorder arguments, but cannot introduce format specifiers or change indices.
    internal static bool HasMatchingPlaceholders(string original, string translation)
    {
        if (!original.Contains('{'))
            return !translation.Contains('{') && !translation.Contains('}');

        static IEnumerable<string> Tokens(string text) =>
            Regex.Matches(text, @"\{\d+(?::[^{}]+)?\}|[{}]").Select(m => m.Value).Order(StringComparer.Ordinal);

        return Tokens(original).SequenceEqual(Tokens(translation));
    }

    public static string Get(string key) => current.TryGetValue(key, out var text) ? text : key;

    public static string Get(string key, params object?[] args) => string.Format(Get(key), args);

    public static Dictionary<string, string> GetWebStrings() => current
        .Where(pair => pair.Key.StartsWith("Web.", StringComparison.Ordinal))
        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    internal static IReadOnlyDictionary<string, string> EnglishStrings => English;
}
