using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Clutch;

int passed = 0;
int failed = 0;

void Test(string name, Action body)
{
    try
    {
        body();
        passed++;
        Console.WriteLine($"  PASS  {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"  FAIL  {name}: {ex.Message}");
    }
}

static void Assert(bool condition, string message = "Assertion failed")
{
    if (!condition) throw new InvalidOperationException(message);
}

static void AssertEqual<T>(T expected, T actual, string? context = null)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{context ?? "Mismatch"}: expected '{expected}', got '{actual}'");
}

Console.WriteLine("Running Clutch desktop unit tests...");

string languagesDir = Path.Combine(AppContext.BaseDirectory, "Languages");

Test("Bundled language packs cover all 5 languages with complete keys and valid placeholders", () =>
{
    string[] expectedCodes = ["en", "es", "fr", "pt-BR", "zh-Hans"];
    var english = Loc.EnglishStrings;
    Assert(english.Count > 100, $"Expected >100 English strings, got {english.Count}");

    foreach (string code in expectedCodes)
    {
        string file = Path.Combine(languagesDir, $"{code}.json");
        Assert(File.Exists(file), $"Missing language pack: {file}");

        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        string? name = doc.RootElement.GetProperty("Name").GetString();
        Assert(!string.IsNullOrWhiteSpace(name), $"{code}: Name is blank");

        var strings = doc.RootElement.GetProperty("Strings");
        var packKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in strings.EnumerateObject())
        {
            packKeys.Add(prop.Name);
            string? val = prop.Value.GetString();
            Assert(!string.IsNullOrWhiteSpace(val), $"{code}: blank value for key '{prop.Name}'");
            Assert(english.TryGetValue(prop.Name, out var enVal), $"{code}: unknown extra key '{prop.Name}'");
            Assert(Loc.HasMatchingPlaceholders(enVal!, val!), $"{code}: placeholder mismatch on '{prop.Name}' ('{enVal}' vs '{val}')");
        }

        foreach (string enKey in english.Keys)
            Assert(packKeys.Contains(enKey), $"{code}: missing key '{enKey}'");
    }
});

Test("Localization initialization, live switching, web strings, and user overrides work", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "clutch-loc-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "es.json"), """
            {
              "Name": "Español",
              "Strings": {
                "Settings": "Ajustes custom",
                "ShareItemsTitle": "Bad placeholder {1} {2}"
              }
            }
            """);
        File.WriteAllText(Path.Combine(tempDir, "it.json"), """
            {
              "Name": "Italiano",
              "Strings": {
                "Settings": "Impostazioni",
                "Web.PinSubmit": "Sblocca"
              }
            }
            """);

        Loc.Initialize("es", languagesDir, tempDir);
        AssertEqual("es", Loc.CurrentCode);
        AssertEqual("Ajustes custom", Loc.Get("Settings"), "User override should win");
        AssertEqual("Compartir 3 elementos", Loc.Get("ShareItemsTitle", 3), "Invalid placeholder override must be ignored");
        Assert(Loc.Languages.Any(l => l.Code == "it" && l.Name == "Italiano"), "Custom user language should be discovered");

        Loc.SetLanguage("it");
        AssertEqual("it", Loc.CurrentCode);
        AssertEqual("Impostazioni", Loc.Get("Settings"));
        AssertEqual("Cancel", Loc.Get("Cancel"), "Omitted keys must fall back to English");
        var webIt = Loc.GetWebStrings();
        AssertEqual("Sblocca", webIt["Web.PinSubmit"]);
        AssertEqual("Direct transfer", webIt["Web.DirectTransfer"]);

        Loc.SetLanguage("zh-Hans");
        AssertEqual("zh-Hans", Loc.CurrentCode);
        AssertEqual("设置", Loc.Get("Settings"));
        AssertEqual("解锁", Loc.GetWebStrings()["Web.PinSubmit"]);

        Loc.SetLanguage("nonexistent");
        AssertEqual("en", Loc.CurrentCode, "Unknown code must fall back to English");

        string templateDir = Path.Combine(tempDir, "prep");
        Loc.PrepareUserDirectory(templateDir);
        Assert(File.Exists(Path.Combine(templateDir, "en.json.example")), "Template file should be created");
    }
    finally
    {
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        Loc.Initialize("en", languagesDir);
    }
});

Test("Preferences default values, legacy migration, sanitization, and roundtrip", () =>
{
    var fresh = new Preferences().Normalized();
    AssertEqual("system", fresh.Theme);
    AssertEqual("system", fresh.AccentMode);
    AssertEqual(null, fresh.AccentColor);
    AssertEqual("en", fresh.Language);
    AssertEqual(true, fresh.Animations);
    AssertEqual(true, fresh.ShowStatusBar);
    AssertEqual(null, fresh.WindowWidth);
    AssertEqual(null, fresh.WindowHeight);
    AssertEqual(null, fresh.DeviceName);
    AssertEqual(false, fresh.CloseToTray, "CloseToTray must default to false");
    AssertEqual(true, fresh.CheckForUpdatesOnStartup, "CheckForUpdatesOnStartup must default to true");
    AssertEqual(true, fresh.AutoDownloadUpdates, "AutoDownloadUpdates must default to true");
    AssertEqual(true, fresh.InstallUpdatesOnLaunch, "InstallUpdatesOnLaunch must default to true");

    // Older settings.json lacking Theme, AccentMode, Language, Animations, update flags
    var migrated = Preferences.Parse("""
        {
          "Turbo": true,
          "Ip": "192.168.1.10",
          "Folders": { "Minutes": 30, "Access": "readwrite", "Protect": true, "Smb": true }
        }
        """);
    AssertEqual(true, migrated.Turbo);
    AssertEqual("system", migrated.Theme);
    AssertEqual("system", migrated.AccentMode);
    AssertEqual("en", migrated.Language);
    AssertEqual(true, migrated.Animations, "Missing Animations field must default to true");
    AssertEqual(true, migrated.ShowStatusBar, "Missing ShowStatusBar field must default to true");
    AssertEqual(null, migrated.DeviceName, "Missing DeviceName field must default to null");
    AssertEqual(false, migrated.CloseToTray, "Missing CloseToTray field must default to false");
    AssertEqual(true, migrated.CheckForUpdatesOnStartup, "Missing CheckForUpdatesOnStartup must default to true");
    AssertEqual(true, migrated.AutoDownloadUpdates, "Missing AutoDownloadUpdates must default to true");
    AssertEqual(true, migrated.InstallUpdatesOnLaunch, "Missing InstallUpdatesOnLaunch must default to true");
    AssertEqual(true, migrated.For(ShareCategory.Folder).LocalSend, "Legacy Smb flag should migrate to LocalSend");

    // Invalid theme/color/window-size/device-name values normalize cleanly
    var sanitized = new Preferences(
        Theme: "neon",
        AccentMode: "custom",
        AccentColor: "not-a-hex",
        Animations: false,
        WindowWidth: 100,
        WindowHeight: 4000,
        DeviceName: "   \t\r\n  ").Normalized();
    AssertEqual("system", sanitized.Theme);
    AssertEqual("system", sanitized.AccentMode, "Custom mode without valid hex must fall back to system");
    AssertEqual(null, sanitized.AccentColor);
    AssertEqual(false, sanitized.Animations);
    AssertEqual(WindowSizing.MinWidthDip, sanitized.WindowWidth, "Too-small width should clamp to MinWidthDip");
    AssertEqual(WindowSizing.MaxHeightDip, sanitized.WindowHeight, "Too-large height should clamp to MaxHeightDip");
    AssertEqual(null, sanitized.DeviceName, "Blank device name should normalize to null");

    AssertEqual("Studio PC", Preferences.NormalizeDeviceName("  Studio\tPC\r\n\0 "));
    AssertEqual(new string('a', Preferences.MaxDeviceNameLength),
        Preferences.NormalizeDeviceName(new string('a', Preferences.MaxDeviceNameLength + 12)));

    var partialWindowSize = new Preferences(WindowWidth: 700, WindowHeight: 0).Normalized();
    AssertEqual(null, partialWindowSize.WindowWidth, "Partial/invalid window size must clear both dimensions");
    AssertEqual(null, partialWindowSize.WindowHeight);

    // Full save & read roundtrip
    string tempFile = Path.Combine(Path.GetTempPath(), $"clutch-prefs-{Guid.NewGuid():N}.json");
    try
    {
        var saved = new Preferences(
            Turbo: true,
            Theme: "dark",
            AccentMode: "custom",
            AccentColor: "#00998c",
            Language: "pt-BR",
            Animations: false,
            ShowStatusBar: false,
            WindowWidth: 740,
            WindowHeight: 780,
            DeviceName: "  Studio PC  ",
            CloseToTray: true,
            CheckForUpdatesOnStartup: false,
            AutoDownloadUpdates: false,
            InstallUpdatesOnLaunch: false);
        saved.Save(tempFile);
        var loaded = Preferences.Read(tempFile);
        AssertEqual("dark", loaded.Theme);
        AssertEqual("custom", loaded.AccentMode);
        AssertEqual("#00998C", loaded.AccentColor);
        AssertEqual("pt-BR", loaded.Language);
        AssertEqual(false, loaded.Animations);
        AssertEqual(false, loaded.ShowStatusBar);
        AssertEqual(740, loaded.WindowWidth);
        AssertEqual(780, loaded.WindowHeight);
        AssertEqual("Studio PC", loaded.DeviceName);
        AssertEqual(true, loaded.CloseToTray);
        AssertEqual(false, loaded.CheckForUpdatesOnStartup);
        AssertEqual(false, loaded.AutoDownloadUpdates);
        AssertEqual(false, loaded.InstallUpdatesOnLaunch);
    }
    finally
    {
        if (File.Exists(tempFile)) File.Delete(tempFile);
    }
});

Test("AccentPalette hex parsing, presets, ramp monotonicity, and WCAG contrast", () =>
{
    Assert(RgbColor.TryParseHex("#2559ed", out var blue));
    AssertEqual("#2559ED", blue.ToHex());
    Assert(RgbColor.TryParseHex("FF10893E", out var green));
    AssertEqual("#10893E", green.ToHex());
    Assert(!RgbColor.TryParseHex("#12345", out _));
    Assert(!RgbColor.TryParseHex("zzzzzz", out _));

    Assert(AccentPalette.Presets.Count >= 8, "Should provide at least 8 default presets");
    foreach (var preset in AccentPalette.Presets)
    {
        Assert(RgbColor.TryParseHex(preset.Hex, out _), $"Invalid preset hex: {preset.Hex}");
        Assert(Loc.EnglishStrings.ContainsKey(preset.LabelKey), $"Missing preset label key: {preset.LabelKey}");
    }

    var ramp = AccentPalette.ComputeRamp(blue);
    Assert(ramp.Light1.RelativeLuminance() > ramp.Base.RelativeLuminance(), "Light1 should be brighter than Base");
    Assert(ramp.Light2.RelativeLuminance() > ramp.Light1.RelativeLuminance(), "Light2 should be brighter than Light1");
    Assert(ramp.Dark1.RelativeLuminance() < ramp.Base.RelativeLuminance(), "Dark1 should be darker than Base");
    Assert(ramp.Dark2.RelativeLuminance() < ramp.Dark1.RelativeLuminance(), "Dark2 should be darker than Dark1");

    var onYellow = AccentPalette.ContrastingForeground(new RgbColor(255, 224, 0));
    Assert(onYellow.R < 50, "Bright yellow should use dark text");
    var onNavy = AccentPalette.ContrastingForeground(new RgbColor(16, 24, 64));
    Assert(onNavy.R > 240, "Dark navy should use white text");
});

Test("ShareCategories classification and capability flags", () =>
{
    AssertEqual(ShareCategory.Drive, ShareCategories.Classify(@"C:\", true, true));
    AssertEqual(ShareCategory.Folder, ShareCategories.Classify(@"C:\Docs", true, false));
    AssertEqual(ShareCategory.Image, ShareCategories.Classify(@"C:\a.webp", false, false));
    AssertEqual(ShareCategory.Media, ShareCategories.Classify(@"C:\a.mp4", false, false));
    AssertEqual(ShareCategory.File, ShareCategories.Classify(@"C:\a.pdf", false, false));
    Assert(ShareCategories.SupportsWrite(ShareCategory.Folder));
    Assert(ShareCategories.SupportsWrite(ShareCategory.Drive));
    Assert(!ShareCategories.SupportsWrite(ShareCategory.File));
    Assert(!ShareCategories.SupportsLocalSend(ShareCategory.Drive));
    Assert(ShareCategories.SupportsLocalSend(ShareCategory.Folder));
});

Test("WindowSizing bounds, DPI scaling, work-area capping, and responsive breakpoints", () =>
{
    Assert(WindowSizing.MinWidthDip < WindowSizing.DefaultWidthDip && WindowSizing.DefaultWidthDip < WindowSizing.MaxWidthDip);
    Assert(WindowSizing.MinHeightDip < WindowSizing.DefaultHeightDip && WindowSizing.DefaultHeightDip < WindowSizing.MaxHeightDip);

    AssertEqual(WindowSizing.DefaultDip, WindowSizing.ResolveInitialDip(null, null));
    AssertEqual(new WindowSizeDip(WindowSizing.MinWidthDip, WindowSizing.MaxHeightDip), WindowSizing.ResolveInitialDip(200, 1400));

    // 100% DPI on 1920x1040 work area
    var bounds96 = WindowSizing.ComputeTrackBoundsPx(96, 1920, 1040);
    AssertEqual(WindowSizing.MinWidthDip, bounds96.MinWidth);
    AssertEqual(WindowSizing.MinHeightDip, bounds96.MinHeight);
    AssertEqual(WindowSizing.MaxWidthDip, bounds96.MaxWidth);
    AssertEqual(WindowSizing.MaxHeightDip, bounds96.MaxHeight);

    // 150% DPI (144) on 1920x1040 work area (max height 860*1.5=1290 must clamp to 1040)
    var bounds144 = WindowSizing.ComputeTrackBoundsPx(144, 1920, 1040);
    AssertEqual(720, bounds144.MinWidth);
    AssertEqual(810, bounds144.MinHeight);
    AssertEqual(1230, bounds144.MaxWidth);
    AssertEqual(1040, bounds144.MaxHeight);

    // Tiny screen smaller than MinDip must keep min <= max
    var tinyBounds = WindowSizing.ComputeTrackBoundsPx(144, 640, 600);
    AssertEqual(640, tinyBounds.MinWidth);
    AssertEqual(640, tinyBounds.MaxWidth);
    AssertEqual(600, tinyBounds.MinHeight);
    AssertEqual(600, tinyBounds.MaxHeight);

    // DPI conversion roundtrip preserves DIP dimensions across monitors
    var px144 = WindowSizing.ToPixelsClamped(new WindowSizeDip(700, 740), 144, 2560, 1400);
    AssertEqual(new WindowSizePx(1050, 1110), px144);
    AssertEqual(new WindowSizeDip(700, 740), WindowSizing.ToDipClamped(px144.Width, px144.Height, 144));

    // Centering and clamping rect inside work area
    var centered = WindowSizing.ComputeWindowRectPx(WindowSizing.DefaultDip, 96, 100, 50, 1200, 900, center: true);
    AssertEqual(new WindowRectPx(390, 160, 620, 680), centered);
    var clampedPos = WindowSizing.ComputeWindowRectPx(WindowSizing.DefaultDip, 96, 0, 0, 1200, 900, center: false, currentX: 900, currentY: 500);
    AssertEqual(new WindowRectPx(580, 220, 620, 680), clampedPos);

    // Responsive tiers across min, default, and max client sizes
    var compact = WindowSizing.ClassifyTier(466, 533);
    AssertEqual(WidthTier.Compact, compact.Width);
    AssertEqual(HeightTier.Short, compact.Height);

    var medium = WindowSizing.ClassifyTier(606, 673);
    AssertEqual(WidthTier.Medium, medium.Width);
    AssertEqual(HeightTier.Medium, medium.Height);

    var expanded = WindowSizing.ClassifyTier(806, 853);
    AssertEqual(WidthTier.Expanded, expanded.Width);
    AssertEqual(HeightTier.Tall, expanded.Height);

    // Bounded maximize resizes to current max bounds (preserving center, clamped to work area) and toggles back
    var startRect = new WindowRectPx(650, 180, 620, 680);
    var maximized = WindowSizing.ComputeMaximizeTransition(
        startRect, WindowSizing.DefaultDip, savedRestore: null, dpi: 96, 0, 0, 1920, 1040);
    Assert(!maximized.Restoring, "First maximize should expand");
    AssertEqual(new WindowRectPx(550, 90, 820, 860), maximized.TargetRect);
    AssertEqual(WindowSizing.MaxDip, maximized.TargetDip);
    Assert(maximized.NextRestore.HasValue, "Expanding should record a restore snapshot");

    // Clicking maximize again without moving restores exact previous position and size
    var restored = WindowSizing.ComputeMaximizeTransition(
        maximized.TargetRect, maximized.TargetDip, maximized.NextRestore, dpi: 96, 0, 0, 1920, 1040);
    Assert(restored.Restoring, "Second maximize at max bounds should restore");
    AssertEqual(startRect, restored.TargetRect);
    AssertEqual(WindowSizing.DefaultDip, restored.TargetDip);
    AssertEqual(null, restored.NextRestore);

    // Corner-docked window expands clamped inside work area and restores back to its original corner if unmoved
    var cornerStart = new WindowRectPx(0, 0, 620, 680);
    var cornerMax = WindowSizing.ComputeMaximizeTransition(
        cornerStart, WindowSizing.DefaultDip, savedRestore: null, dpi: 96, 0, 0, 1920, 1040);
    AssertEqual(new WindowRectPx(0, 0, 820, 860), cornerMax.TargetRect);
    var cornerRestore = WindowSizing.ComputeMaximizeTransition(
        cornerMax.TargetRect, cornerMax.TargetDip, cornerMax.NextRestore, dpi: 96, 0, 0, 1920, 1040);
    AssertEqual(cornerStart, cornerRestore.TargetRect);

    // If user drags window while at max size, restoring keeps its new center instead of jumping back
    var movedMaxRect = new WindowRectPx(1000, 120, 820, 860);
    var movedRestore = WindowSizing.ComputeMaximizeTransition(
        movedMaxRect, cornerMax.TargetDip, cornerMax.NextRestore, dpi: 96, 0, 0, 1920, 1040);
    Assert(movedRestore.Restoring);
    AssertEqual(new WindowRectPx(1100, 210, 620, 680), movedRestore.TargetRect);

    // High-DPI work-area cap (150% on 1920x1040 -> max 1230x1040) is respected as max current size
    var hiDpiStart = new WindowRectPx(495, 10, 930, 1020);
    var hiDpiMax = WindowSizing.ComputeMaximizeTransition(
        hiDpiStart, WindowSizing.DefaultDip, savedRestore: null, dpi: 144, 0, 0, 1920, 1040);
    Assert(!hiDpiMax.Restoring);
    AssertEqual(new WindowRectPx(345, 0, 1230, 1040), hiDpiMax.TargetRect);
    Assert(WindowSizing.IsAtMaxBoundsPx(hiDpiMax.TargetRect.Width, hiDpiMax.TargetRect.Height, bounds144));
    var hiDpiRestore = WindowSizing.ComputeMaximizeTransition(
        hiDpiMax.TargetRect, hiDpiMax.TargetDip, hiDpiMax.NextRestore, dpi: 144, 0, 0, 1920, 1040);
    Assert(hiDpiRestore.Restoring);
    AssertEqual(hiDpiStart, hiDpiRestore.TargetRect);

    // Already manually sized to max (no saved snapshot) stays at max bounds without shrinking
    var manualMax = WindowSizing.ComputeMaximizeTransition(
        new WindowRectPx(550, 90, 820, 860), WindowSizing.MaxDip, savedRestore: null, dpi: 96, 0, 0, 1920, 1040);
    Assert(!manualMax.Restoring);
    AssertEqual(new WindowRectPx(550, 90, 820, 860), manualMax.TargetRect);
    AssertEqual(null, manualMax.NextRestore);
});

Test("StartupPolicy command formatting, executable matching, and StartupApproved decoding", () =>
{
    string exe = @"C:\Program Files\Clutch\Clutch.exe";
    string cmd = StartupPolicy.FormatRunCommand(exe);
    AssertEqual($"\"{exe}\" --startup", cmd);
    AssertEqual(exe, StartupPolicy.ExtractExecutablePath(cmd));
    AssertEqual(@"C:\Clutch\Clutch.exe", StartupPolicy.ExtractExecutablePath(@"C:\Clutch\Clutch.exe --startup"));
    AssertEqual(null, StartupPolicy.ExtractExecutablePath("   "));
    AssertEqual(null, StartupPolicy.ExtractExecutablePath("\"unterminated"));

    Assert(StartupPolicy.MatchesExecutable(cmd, @"c:\program files\clutch\clutch.exe"), "Matching should be case-insensitive");
    Assert(!StartupPolicy.MatchesExecutable(cmd, @"D:\Portable\Clutch\Clutch.exe"), "Moved executable should not match");
    Assert(!StartupPolicy.MatchesExecutable(null, exe));

    Assert(StartupPolicy.IsApproved(null), "Missing StartupApproved entry means approved");
    Assert(StartupPolicy.IsApproved([]), "Empty StartupApproved entry means approved");
    Assert(StartupPolicy.IsApproved([0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]), "0x02 means enabled");
    Assert(StartupPolicy.IsApproved([0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]), "0x06 means enabled");
    Assert(!StartupPolicy.IsApproved([0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]), "0x03 means disabled in Task Manager");
    Assert(!StartupPolicy.IsApproved([0x07, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]), "0x07 means disabled");

    Assert(StartupPolicy.IsStartupLaunch(["--startup"]));
    Assert(StartupPolicy.IsStartupLaunch(["--STARTUP"]));
    Assert(!StartupPolicy.IsStartupLaunch(["--share", @"C:\Photos"]));
    Assert(!StartupPolicy.IsStartupLaunch([]));
});

Test("TrayPolicy close actions and tooltip formatting", () =>
{
    // Close behavior truth table
    AssertEqual(WindowCloseAction.ExitImmediately, TrayPolicy.ResolveCloseAction(closeToTray: false, hasActiveWork: false, isExplicitExit: false));
    AssertEqual(WindowCloseAction.PromptKeepSharing, TrayPolicy.ResolveCloseAction(closeToTray: false, hasActiveWork: true, isExplicitExit: false));
    AssertEqual(WindowCloseAction.HideToTray, TrayPolicy.ResolveCloseAction(closeToTray: true, hasActiveWork: false, isExplicitExit: false));
    AssertEqual(WindowCloseAction.HideToTray, TrayPolicy.ResolveCloseAction(closeToTray: true, hasActiveWork: true, isExplicitExit: false));
    AssertEqual(WindowCloseAction.ExitImmediately, TrayPolicy.ResolveCloseAction(closeToTray: true, hasActiveWork: true, isExplicitExit: true));

    // Tooltip formatting and 127-char Win32 szTip limit
    Loc.Initialize("en", languagesDir);
    AssertEqual("Clutch", TrayPolicy.FormatTooltip(0));
    AssertEqual("Clutch — 1 active link", TrayPolicy.FormatTooltip(1));
    AssertEqual("Clutch — 3 active links", TrayPolicy.FormatTooltip(3));
    string longTip = TrayPolicy.TruncateTooltip(new string('A', 200));
    AssertEqual(TrayPolicy.MaxTooltipLength, longTip.Length);
    Assert(longTip.EndsWith('…'), "Truncated tooltip must end with ellipsis");
    AssertEqual("Clutch", TrayPolicy.TruncateTooltip("   "));

    // Exit confirmation prompt resolution (always confirms, warns when links are active)
    var idlePrompt = TrayPolicy.ResolveExitPrompt(0);
    AssertEqual(TrayExitPromptKind.Idle, idlePrompt.Kind);
    AssertEqual(0, idlePrompt.ActiveLinkCount);
    Assert(!idlePrompt.HasActiveLinks);
    AssertEqual(TrayExitPromptKind.Idle, TrayPolicy.ResolveExitPrompt(-3).Kind);

    var onePrompt = TrayPolicy.ResolveExitPrompt(1);
    AssertEqual(TrayExitPromptKind.ActiveOne, onePrompt.Kind);
    AssertEqual(1, onePrompt.ActiveLinkCount);
    Assert(onePrompt.HasActiveLinks);

    var manyPrompt = TrayPolicy.ResolveExitPrompt(4);
    AssertEqual(TrayExitPromptKind.ActiveMany, manyPrompt.Kind);
    AssertEqual(4, manyPrompt.ActiveLinkCount);
    Assert(manyPrompt.HasActiveLinks);

    // Signed multi-monitor coordinate decoding from NOTIFYICON_VERSION_4 wParam
    static nuint PackPoint(short x, short y) => (nuint)(((uint)(ushort)y << 16) | (ushort)x);
    AssertEqual((1820, 1060), TrayPolicy.UnpackSignedPoint(PackPoint(1820, 1060)));
    AssertEqual((-320, -48), TrayPolicy.UnpackSignedPoint(PackPoint(-320, -48)));

    // Native Win32 menu theme mode resolution
    AssertEqual(NativeMenuThemeMode.AllowDark, TrayPolicy.ResolveMenuThemeMode("system"));
    AssertEqual(NativeMenuThemeMode.AllowDark, TrayPolicy.ResolveMenuThemeMode(null));
    AssertEqual(NativeMenuThemeMode.ForceDark, TrayPolicy.ResolveMenuThemeMode("dark"));
    AssertEqual(NativeMenuThemeMode.ForceLight, TrayPolicy.ResolveMenuThemeMode("light"));

    // 32-bit BGRA straight -> premultiplied alpha conversion for MENUITEMINFOW.hbmpItem
    byte[] bgra =
    [
        200, 100, 50, 0,     // fully transparent -> RGB zeroed
        200, 100, 50, 128,   // 50% alpha -> premultiplied
        200, 100, 50, 255    // opaque -> unchanged
    ];
    Assert(TrayPolicy.PremultiplyBgra(bgra), "Non-zero alpha pixels should return true");
    AssertEqual((byte)0, bgra[0]);
    AssertEqual((byte)0, bgra[1]);
    AssertEqual((byte)0, bgra[2]);
    AssertEqual((byte)100, bgra[4]);
    AssertEqual((byte)50, bgra[5]);
    AssertEqual((byte)25, bgra[6]);
    AssertEqual((byte)128, bgra[7]);
    AssertEqual((byte)200, bgra[8]);
    AssertEqual((byte)100, bgra[9]);
    AssertEqual((byte)50, bgra[10]);
    AssertEqual((byte)255, bgra[11]);

    byte[] allZeroAlpha = [10, 20, 30, 0, 40, 50, 60, 0];
    Assert(!TrayPolicy.PremultiplyBgra(allZeroAlpha), "All-zero alpha buffer should signal fallback");
});

Test("GitHubReleaseLinks builds safe compare URIs and rejects invalid or dev versions", () =>
{
    var stableCompare = GitHubReleaseLinks.CreateCompareUri(" v0.1.2 ", "0.1.3");
    Assert(stableCompare != null);
    AssertEqual("https://github.com/ponkis/clutch/compare/v0.1.2...v0.1.3", stableCompare!.AbsoluteUri);

    var prereleaseCompare = GitHubReleaseLinks.CreateCompareUri("0.2.0-beta.2", "v0.2.0-beta.10");
    Assert(prereleaseCompare != null);
    AssertEqual("https://github.com/ponkis/clutch/compare/v0.2.0-beta.2...v0.2.0-beta.10", prereleaseCompare!.AbsoluteUri);

    var promotionCompare = GitHubReleaseLinks.CreateCompareUri("0.2.0-rc.1", "0.2.0");
    Assert(promotionCompare != null);
    AssertEqual("https://github.com/ponkis/clutch/compare/v0.2.0-rc.1...v0.2.0", promotionCompare!.AbsoluteUri);

    AssertEqual(null, GitHubReleaseLinks.CreateCompareUri("0.1.3-dev", "0.1.4"));
    AssertEqual(null, GitHubReleaseLinks.CreateCompareUri("0.1.3", "0.1.4-dev"));
    AssertEqual(null, GitHubReleaseLinks.CreateCompareUri("0.1.3", "not a version"));
    AssertEqual(null, GitHubReleaseLinks.CreateCompareUri("0.1.3", "0.1.3/../../main"));
    AssertEqual(null, GitHubReleaseLinks.CreateCompareUri("v0.1.3", "0.1.3"));
    AssertEqual(null, GitHubReleaseLinks.CreateCompareUri("0.1.4", "0.1.3"));
    AssertEqual(null, GitHubReleaseLinks.CreateCompareUri("0.2.0", "0.2.0-rc.1"));
});

Test("UpdateFailure classifies update stages and keeps valid localization keys", () =>
{
    void VerifyKeys(UpdateFailure failure)
    {
        Assert(Loc.EnglishStrings.ContainsKey(failure.TitleKey), $"Missing TitleKey: {failure.TitleKey}");
        Assert(Loc.EnglishStrings.ContainsKey(failure.DetailKey), $"Missing DetailKey: {failure.DetailKey}");
    }

    var offline = UpdateFailure.Describe(UpdateStage.Check, new HttpRequestException("private URL"));
    AssertEqual("UpdateCheckFailed", offline.TitleKey);
    AssertEqual("UpdateCheckConnection", offline.DetailKey);
    Assert(offline.Warning);
    VerifyKeys(offline);

    var httpErr = UpdateFailure.Describe(UpdateStage.Check, new HttpRequestException("503", null, HttpStatusCode.ServiceUnavailable));
    AssertEqual("UpdateTryLater", httpErr.DetailKey);
    Assert(httpErr.Warning);
    VerifyKeys(httpErr);

    var timeout = UpdateFailure.Describe(UpdateStage.Download, new TaskCanceledException());
    AssertEqual("UpdateDownloadFailed", timeout.TitleKey);
    AssertEqual("UpdateTimeout", timeout.DetailKey);
    Assert(timeout.Warning);
    VerifyKeys(timeout);

    var diskFull = UpdateFailure.Describe(UpdateStage.Download, new IOException("no space", unchecked((int)0x80070070)));
    AssertEqual("UpdateDiskFull", diskFull.DetailKey);
    VerifyKeys(diskFull);

    var accessDenied = UpdateFailure.Describe(UpdateStage.Download, new UnauthorizedAccessException());
    AssertEqual("UpdateAccessDenied", accessDenied.DetailKey);
    VerifyKeys(accessDenied);

    var badRelease = UpdateFailure.Describe(UpdateStage.Check, new JsonException());
    AssertEqual("UpdateInvalidRelease", badRelease.DetailKey);
    VerifyKeys(badRelease);

    var tampered = UpdateFailure.Describe(UpdateStage.Install, new InvalidDataException());
    AssertEqual("UpdateRejected", tampered.TitleKey);
    Assert(!tampered.Warning);
    VerifyKeys(tampered);

    var uacCanceled = UpdateFailure.Describe(UpdateStage.Install, new Win32Exception(1223));
    AssertEqual("UpdatePostponed", uacCanceled.TitleKey);
    AssertEqual("InstallFromUpdates", uacCanceled.DetailKey);
    Assert(uacCanceled.Warning);
    VerifyKeys(uacCanceled);

    var genericInstall = UpdateFailure.Describe(UpdateStage.Install, new IOException());
    AssertEqual("UpdateInstallFailed", genericInstall.TitleKey);
    VerifyKeys(genericInstall);
});

Test("UpdateService validates releases, DPAPI staging, SHA-256 verification, and auto-install rules", () =>
{
    static void AssertThrows<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name} to be thrown.");
    }

    var defaultPrefs = new Preferences().Normalized();
    Assert(UpdateService.AutoInstall(defaultPrefs));
    Assert(!UpdateService.AutoInstall(defaultPrefs with { CheckForUpdatesOnStartup = false }));
    Assert(!UpdateService.AutoInstall(defaultPrefs with { AutoDownloadUpdates = false }));
    Assert(!UpdateService.AutoInstall(defaultPrefs with { InstallUpdatesOnLaunch = false }));

    AssertEqual("/VERYSILENT /NORESTART /CLUTCHRESTART=tray", UpdateService.InstallerArguments(installed: true, tray: true));
    AssertEqual("/VERYSILENT /NORESTART /CLUTCHRESTART=app", UpdateService.InstallerArguments(installed: true, tray: false));
    AssertEqual("", UpdateService.InstallerArguments(installed: false, tray: true));

    Assert(!UpdateService.IsNewerRelease("v0.1.3", "0.1.3"));
    Assert(UpdateService.IsNewerRelease("v0.1.3", "0.1.3-dev"));
    Assert(UpdateService.IsNewerRelease("v0.2.0", "0.1.3"));
    Assert(!UpdateService.IsNewerRelease("v0.1.2", "0.1.3"));

    string tempDir = Path.Combine(Path.GetTempPath(), $"clutch-update-test-{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    try
    {
        // Installed detection requires non-dev build + both Inno uninstaller files
        string fakeAppDir = Path.Combine(tempDir, "app");
        Directory.CreateDirectory(fakeAppDir);
        Assert(!UpdateService.IsInstalled(isDevelopment: false, fakeAppDir));
        File.WriteAllBytes(Path.Combine(fakeAppDir, "unins000.dat"), [1]);
        File.WriteAllBytes(Path.Combine(fakeAppDir, "unins000.exe"), [1]);
        Assert(UpdateService.IsInstalled(isDevelopment: false, fakeAppDir));
        Assert(!UpdateService.IsInstalled(isDevelopment: true, fakeAppDir));

        // Version transition tracking
        string verPath = Path.Combine(tempDir, "last-version");
        AssertEqual(null, UpdateService.ConsumeUpdatedFromVersion(verPath, "0.1.3"));
        AssertEqual(null, UpdateService.ConsumeUpdatedFromVersion(verPath, "0.1.3"));
        AssertEqual("0.1.3", UpdateService.ConsumeUpdatedFromVersion(verPath, "0.1.4"));
        AssertEqual(null, UpdateService.ConsumeUpdatedFromVersion(verPath, "0.1.4"));

        // Release parsing, URL pinning, digest validation, staging, and tamper detection
        string stageDir = Path.Combine(tempDir, "updates");
        var service = new UpdateService(stageDir);
        byte[] payload = [1, 2, 3, 4, 5];
        string hash = Convert.ToHexString(SHA256.HashData(payload));
        const string assetName = "Clutch-99.0.0-win-x64-setup.exe";
        const string assetUrl = "https://github.com/ponkis/clutch/releases/download/v99.0.0/" + assetName;

        UpdateRelease Parse(string link, string digest) => UpdateService.ParseRelease(
            JsonSerializer.SerializeToElement(new
            {
                tag_name = "v99.0.0",
                assets = new[] { new { name = assetName, browser_download_url = link, size = payload.Length, digest } }
            }),
            currentVersion: "0.1.3")!;

        AssertThrows<InvalidDataException>(() => Parse("https://example.test/" + assetName, "sha256:" + hash));
        AssertThrows<InvalidDataException>(() => Parse(assetUrl, ""));
        AssertThrows<InvalidDataException>(() => Parse(assetUrl, "sha256:nothex"));

        var update = Parse(assetUrl, "sha256:" + hash);
        AssertEqual("99.0.0", update.Version);

        using var okClient = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        }));

        // Cancellation cleans up partial file
        using var cancel = new CancellationTokenSource();
        AssertThrows<OperationCanceledException>(() => service.StageAsync(
            okClient, update, (_, _) => cancel.Cancel(), cancel.Token).GetAwaiter().GetResult());
        Assert(!Directory.Exists(stageDir) || !Directory.EnumerateFiles(stageDir).Any());

        // Digest mismatch rejects download and cleans up
        AssertThrows<InvalidDataException>(() => service.StageAsync(
            okClient, update with { Sha256 = new string('0', 64) }, (_, _) => { }, CancellationToken.None).GetAwaiter().GetResult());
        Assert(!Directory.EnumerateFiles(stageDir).Any());

        // Interrupted download throws IOException and cleans up .partial
        using var shortClient = new HttpClient(new StubHttpHandler(_ =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) };
            msg.Content.Headers.ContentLength = payload.Length;
            return msg;
        }));
        AssertThrows<IOException>(() => service.StageAsync(
            shortClient, update, (_, _) => { }, CancellationToken.None).GetAwaiter().GetResult());
        Assert(!File.Exists(Path.Combine(stageDir, "ClutchSetup.partial")));

        // Successful stage persists across restart via DPAPI manifest
        service.StageAsync(okClient, update, (_, _) => { }, CancellationToken.None).GetAwaiter().GetResult();
        var restarted = new UpdateService(stageDir);
        AssertEqual(update, restarted.Pending(currentVersion: "0.1.3"));

        // Truncated staged installer fails Pending() and discards artifacts
        File.WriteAllBytes(Path.Combine(stageDir, "ClutchSetup.exe"), [1]);
        AssertEqual(null, restarted.Pending(out var pendingFailure, currentVersion: "0.1.3"));
        Assert(pendingFailure is InvalidDataException);
        AssertEqual(null, restarted.Pending(out pendingFailure, currentVersion: "0.1.3"));
        AssertEqual(null, pendingFailure);

        // Same-size tampered installer fails Launch() hash check and discards artifacts
        service.StageAsync(okClient, update, (_, _) => { }, CancellationToken.None).GetAwaiter().GetResult();
        File.WriteAllBytes(Path.Combine(stageDir, "ClutchSetup.exe"), [9, 8, 7, 6, 5]);
        AssertThrows<InvalidDataException>(() => restarted.Launch(update, tray: true, installedOverride: true));
        AssertEqual(null, restarted.Pending(currentVersion: "0.1.3"));

        // Failure message helpers
        AssertEqual(Loc.Get("TheDownloadTimedOut"), UpdateService.DescribeUpdateDownloadFailure(new TaskCanceledException()));
        AssertEqual(
            "connection reset by peer",
            UpdateService.DescribeUpdateDownloadFailure(
                new HttpRequestException("Request failed.", new IOException("connection reset by peer"))));
    }
    finally
    {
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
    }
});

Test("MarqueeScrollPolicy plans loop motion, edge fades, normalized brush bounds, and smooth returns", () =>
{
    Assert(!MarqueeScrollPolicy.IsTruncated(0, 200));
    Assert(!MarqueeScrollPolicy.IsTruncated(200, 0));
    Assert(!MarqueeScrollPolicy.IsTruncated(double.NaN, 200));
    Assert(!MarqueeScrollPolicy.IsTruncated(200.4, 200));
    Assert(MarqueeScrollPolicy.IsTruncated(201.0, 200));

    var notTruncated = MarqueeScrollPolicy.CreatePlan(180, 200, 16);
    Assert(!notTruncated.IsScrollable);
    AssertEqual(0.0, MarqueeScrollPolicy.EvaluateLoopOffset(notTruncated, 2.0));

    var plan = MarqueeScrollPolicy.CreatePlan(340, 220, 16);
    Assert(plan.IsScrollable);
    Assert(plan.LoopGap is >= MarqueeScrollPolicy.MinLoopGap and <= MarqueeScrollPolicy.MaxLoopGap);
    Assert(plan.FadeFraction is > 0.0 and <= MarqueeScrollPolicy.MaxSingleEdgeFadeRatio);

    AssertEqual(0.0, MarqueeScrollPolicy.EvaluateLoopOffset(plan, 0));
    AssertEqual(plan.CycleDistance, MarqueeScrollPolicy.EvaluateLoopOffset(plan, plan.ScrollDurationSeconds));
    double previous = -1.0;
    for (int i = 0; i <= 20; i++)
    {
        double elapsed = plan.ScrollDurationSeconds * (i / 20.0);
        double offset = MarqueeScrollPolicy.EvaluateLoopOffset(plan, elapsed);
        Assert(offset >= previous, $"Offset moved backward at step {i}.");
        previous = offset;
    }

    var atStart = MarqueeScrollPolicy.EvaluateEdgeFade(plan, 0);
    AssertEqual(1.0, atStart.LeftEdgeAlpha);
    AssertEqual(0.0, atStart.RightEdgeAlpha);

    var midScroll = MarqueeScrollPolicy.EvaluateEdgeFade(plan, plan.FadeWidth + 10);
    AssertEqual(0.0, midScroll.LeftEdgeAlpha);
    AssertEqual(0.0, midScroll.RightEdgeAlpha);

    var atEnd = MarqueeScrollPolicy.EvaluateEdgeFade(plan, plan.CycleDistance);
    AssertEqual(1.0, atEnd.LeftEdgeAlpha);

    var narrowPlan = MarqueeScrollPolicy.CreatePlan(120, 30, 12);
    Assert(narrowPlan.FadeFraction <= MarqueeScrollPolicy.MaxSingleEdgeFadeRatio + 0.0001);

    // Viewport-locked normalized gradient bounds for primary and secondary text copies
    var primaryBounds = MarqueeScrollPolicy.ComputeBrushBounds(copyViewportX: -50, fullTextWidth: 340, viewportWidth: 200);
    Assert(Math.Abs(primaryBounds.StartX - (50.0 / 340.0)) < 1e-9);
    Assert(Math.Abs(primaryBounds.EndX - (250.0 / 340.0)) < 1e-9);
    var secondaryBounds = MarqueeScrollPolicy.ComputeBrushBounds(copyViewportX: 175, fullTextWidth: 340, viewportWidth: 200);
    Assert(Math.Abs(secondaryBounds.StartX - (-175.0 / 340.0)) < 1e-9);
    Assert(Math.Abs(secondaryBounds.EndX - (25.0 / 340.0)) < 1e-9);

    // Return plans: settled, rewind, and wrap-forward
    var settledReturn = MarqueeScrollPolicy.CreateReturnPlan(plan, 0.2);
    AssertEqual(0.0, settledReturn.DurationSeconds);

    var rewindReturn = MarqueeScrollPolicy.CreateReturnPlan(plan, 80);
    AssertEqual(0.0, rewindReturn.TargetOffset);
    Assert(rewindReturn.DurationSeconds >= MarqueeScrollPolicy.MinReturnDurationSeconds);
    Assert(MarqueeScrollPolicy.EvaluateReturnOffset(rewindReturn, rewindReturn.DurationSeconds * 0.5) < 40);
    AssertEqual(0.0, MarqueeScrollPolicy.EvaluateReturnOffset(rewindReturn, rewindReturn.DurationSeconds));

    var forwardReturn = MarqueeScrollPolicy.CreateReturnPlan(plan, 320);
    AssertEqual(plan.CycleDistance, forwardReturn.TargetOffset);
    Assert(MarqueeScrollPolicy.EvaluateReturnOffset(forwardReturn, forwardReturn.DurationSeconds * 0.5) > 350);
    AssertEqual(plan.CycleDistance, MarqueeScrollPolicy.EvaluateReturnOffset(forwardReturn, forwardReturn.DurationSeconds));
});

Test("InputSanitizer restricts IPv4/port, Receiver PIN, local path, and device name inputs", () =>
{
    // IPv4 + optional port live filtering
    AssertEqual("192.168.1.42", InputSanitizer.SanitizeIpv4EndpointInput("abc192.168.1.42xyz"));
    AssertEqual("192.168.1.42:53317", InputSanitizer.SanitizeIpv4EndpointInput("192.168.1.42:53317999"));
    AssertEqual("192.168.1.42", InputSanitizer.SanitizeIpv4EndpointInput("...192..168.1.42.99"));
    AssertEqual("192.168", InputSanitizer.SanitizeIpv4EndpointInput("192:80.168"));

    Assert(InputSanitizer.TryParseIpv4Endpoint("192.168.1.42", out var ip1, out int port1));
    AssertEqual("192.168.1.42", ip1.ToString());
    AssertEqual(InputSanitizer.DefaultLocalSendPort, port1);

    Assert(InputSanitizer.TryParseIpv4Endpoint("10.0.0.5:8443", out var ip2, out int port2));
    AssertEqual("10.0.0.5", ip2.ToString());
    AssertEqual(8443, port2);

    Assert(!InputSanitizer.TryParseIpv4Endpoint("127.1", out _, out _), "Shorthand IPv4 must be rejected");
    Assert(!InputSanitizer.TryParseIpv4Endpoint("192.168.01.2", out _, out _), "Leading-zero octet must be rejected");
    Assert(!InputSanitizer.TryParseIpv4Endpoint("192.168.1.256", out _, out _));
    Assert(!InputSanitizer.TryParseIpv4Endpoint("192.168.1.1:0", out _, out _));
    Assert(!InputSanitizer.TryParseIpv4Endpoint("192.168.1.1:70000", out _, out _));
    Assert(!InputSanitizer.TryParseIpv4Endpoint("192.168.1.1:", out _, out _));

    // LocalSend Receiver PIN (supports numeric and alphanumeric, strips controls, caps at 32)
    AssertEqual("12345678", InputSanitizer.NormalizeReceiverPin("  1234\r\n5678\t "));
    AssertEqual("secret-pin", InputSanitizer.NormalizeReceiverPin("secret-pin"));
    AssertEqual(new string('9', InputSanitizer.MaxReceiverPinLength),
        InputSanitizer.SanitizeReceiverPinInput(new string('9', 60)));
    AssertEqual(null, InputSanitizer.NormalizeReceiverPin("  \r\n\t "));

    // Local path sanitization and validation
    AssertEqual(@"C:\Photos\Trip 2026", InputSanitizer.NormalizeLocalPath("  \"C:\\Photos\\Trip 2026\" \r\n"));
    AssertEqual(@"C:\Docs\report.pdf", InputSanitizer.SanitizeLocalPathInput("C:\\Docs\\<report>*.pdf?|\0"));
    Assert(InputSanitizer.IsPlausibleLocalPath(@"C:\Photos"));
    Assert(InputSanitizer.IsPlausibleLocalPath("\"D:\\Work\""));
    Assert(!InputSanitizer.IsPlausibleLocalPath(@"\\server\share"));
    Assert(!InputSanitizer.IsPlausibleLocalPath("relative\\path"));

    // Device name live filter preserves internal spaces while stripping controls and capping runes
    AssertEqual("Studio PC", InputSanitizer.SanitizeDeviceNameInput("Studio\r\n\0 PC"));
    AssertEqual(new string('x', InputSanitizer.MaxDeviceNameLength),
        InputSanitizer.SanitizeDeviceNameInput(new string('x', 100)));
});

Test("AttachmentPreviewPolicy classifies supported previews, safely reads text, and scales icon badges", () =>
{
    AssertEqual(AttachmentPreviewKind.Image, AttachmentPreviewPolicy.Classify(@"C:\a.webp", false, false, false));
    AssertEqual(AttachmentPreviewKind.Image, AttachmentPreviewPolicy.Classify(@"C:\a.heic", false, false, false));
    AssertEqual(AttachmentPreviewKind.Video, AttachmentPreviewPolicy.Classify(@"C:\a.mp4", false, false, false));
    AssertEqual(AttachmentPreviewKind.Audio, AttachmentPreviewPolicy.Classify(@"C:\a.flac", false, false, false));
    AssertEqual(AttachmentPreviewKind.Pdf, AttachmentPreviewPolicy.Classify(@"C:\a.pdf", false, false, false));
    AssertEqual(AttachmentPreviewKind.Text, AttachmentPreviewPolicy.Classify(@"C:\notes.md", false, false, false));
    AssertEqual(AttachmentPreviewKind.None, AttachmentPreviewPolicy.Classify(@"C:\archive.zip", false, false, false));
    AssertEqual(AttachmentPreviewKind.None, AttachmentPreviewPolicy.Classify(@"C:\Folder", true, false, false));
    AssertEqual(AttachmentPreviewKind.None, AttachmentPreviewPolicy.Classify(@"C:\", true, true, false));
    AssertEqual(AttachmentPreviewKind.None, AttachmentPreviewPolicy.Classify(@"C:\a.png", false, false, true));

    AssertEqual(40.0, AttachmentPreviewPolicy.ComputeScaledIconSide(28, 40, 60));
    AssertEqual(52.0, AttachmentPreviewPolicy.ComputeScaledIconSide(52.3, 40, 60));
    AssertEqual(60.0, AttachmentPreviewPolicy.ComputeScaledIconSide(95, 40, 60));

    string tempDir = Path.Combine(Path.GetTempPath(), $"clutch-preview-test-{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    try
    {
        string textFile = Path.Combine(tempDir, "notes.txt");
        File.WriteAllText(textFile, "\uFEFFLine 1\r\nLine 2\r\nLine 3\r\nLine 4\r\nLine 5\r\n");
        var snippet = AttachmentPreviewPolicy.TryReadTextSnippet(textFile, maxBytes: 1024, compactMaxLines: 3);
        Assert(snippet != null);
        AssertEqual("Line 1\nLine 2\nLine 3\nLine 4\nLine 5\n", snippet!.FullSnippet);
        AssertEqual("Line 1\nLine 2\nLine 3", snippet.CompactSnippet);
        Assert(!snippet.TruncatedByBytes);
        Assert(snippet.TruncatedByLines);

        // Byte truncation trims safely without corrupting UTF-8
        string bigFile = Path.Combine(tempDir, "big.txt");
        File.WriteAllText(bigFile, new string('é', 40)); // 80 UTF-8 bytes
        var capped = AttachmentPreviewPolicy.TryReadTextSnippet(bigFile, maxBytes: 15, compactMaxLines: 10);
        Assert(capped != null);
        Assert(capped!.TruncatedByBytes);
        AssertEqual(7, capped.FullSnippet.Length, "15 bytes fits 7 two-byte UTF-8 characters cleanly");

        // Binary file with NUL bytes is rejected
        string binFile = Path.Combine(tempDir, "fake.txt");
        File.WriteAllBytes(binFile, [0x48, 0x69, 0x00, 0x21]);
        AssertEqual(null, AttachmentPreviewPolicy.TryReadTextSnippet(binFile));
    }
    finally
    {
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
    }
});

Console.WriteLine($"\nResult: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}
