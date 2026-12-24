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

    // Older settings.json lacking Theme, AccentMode, Language, Animations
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
            CloseToTray: true);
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

Console.WriteLine($"\nResult: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
