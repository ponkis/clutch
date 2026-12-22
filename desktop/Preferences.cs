using Microsoft.Win32;
using System.Text.Json;

namespace Clutch;

internal sealed record Preferences(int Minutes = 60, string Access = "download", bool Protect = false,
    bool Dav = false, bool Turbo = false, string? Ip = null)
{
    private static readonly string Config = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clutch", "settings.json");

    public static Preferences Read()
    {
        try
        {
            var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Config));
            if (value is { Minutes: > 0 and <= 10080, Access: "browse" or "download" or "archive" })
                return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(this));
        File.Move(Config + ".tmp", Config, true);
    }
}

internal static class ExplorerMenu
{
    private static readonly string[] Classes = ["*", "Directory", "Drive"];
    private static string Key(string type) => $@"Software\Classes\{type}\shell\Clutch.Share";
    // A quoted drive root ends in backslash. Pass a final marker inside the
    // quotes so Windows never interprets that backslash as a quote escape.
    private static string Command => $"\"{Environment.ProcessPath}\" --explorer \"%1|\"";

    public static bool Enabled => Classes.All(type =>
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key(type) + @"\command");
        return string.Equals(key?.GetValue(null) as string, Command, StringComparison.OrdinalIgnoreCase);
    });

    public static void SetEnabled(bool enabled)
    {
        foreach (string type in Classes)
        {
            if (!enabled)
            {
                Registry.CurrentUser.DeleteSubKeyTree(Key(type), false);
                continue;
            }
            using var key = Registry.CurrentUser.CreateSubKey(Key(type));
            key.SetValue(null, "Share with Clutch");
            key.SetValue("Icon", $"\"{Environment.ProcessPath}\",0");
            key.SetValue("MultiSelectModel", "Single");
            using var command = key.CreateSubKey("command");
            command.SetValue(null, Command);
        }
    }
}
