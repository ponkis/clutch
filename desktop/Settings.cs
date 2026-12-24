using System.Diagnostics;
using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace Clutch;

/// <summary>
/// Clean, pill-free clickable breadcrumb segment that subtly darkens on hover
/// and never turns permanently white.
/// </summary>
internal sealed class BreadcrumbLink : ContentControl
{
    private readonly Action onClick;
    private readonly TextBlock label;

    public BreadcrumbLink(string text, Action onClick, double fontSize = 26)
    {
        this.onClick = onClick;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        AutomationProperties.SetName(this, text);
        ToolTipService.SetToolTip(this, text);

        label = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryText"]
        };
        Content = label;
        VerticalAlignment = VerticalAlignment.Center;

        PointerEntered += (_, _) => SetHover(true, pressed: false);
        PointerExited += (_, _) => SetHover(false, pressed: false);
        PointerCanceled += (_, _) => SetHover(false, pressed: false);
        PointerCaptureLost += (_, _) => SetHover(false, pressed: false);
        PointerPressed += (_, _) => SetHover(true, pressed: true);
        PointerReleased += (_, _) => SetHover(true, pressed: false);
        Tapped += (_, _) => onClick();
        KeyDown += (_, args) =>
        {
            if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
            {
                args.Handled = true;
                this.onClick();
            }
        };
    }

    private void SetHover(bool hovering, bool pressed)
    {
        bool isLight = ActualTheme == ElementTheme.Light;
        if (!hovering)
        {
            label.Style = (Style)Application.Current.Resources["SecondaryText"];
            label.Opacity = 1.0;
        }
        else if (isLight)
        {
            label.Style = (Style)Application.Current.Resources["PrimaryText"];
            label.Opacity = pressed ? 0.72 : 0.90;
        }
        else
        {
            label.Style = (Style)Application.Current.Resources["SecondaryText"];
            label.Opacity = pressed ? 0.45 : 0.62;
        }
    }
}

public sealed partial class MainWindow
{
    private const string RepoUrl = "https://github.com/ponkis/clutch";
    private const string IssuesUrl = "https://github.com/ponkis/clutch/issues/new/choose";
    private const string LicenseUrl = "https://github.com/ponkis/clutch/blob/main/LICENSE";

    private enum SettingsRoute
    {
        Root,
        General,
        Appearance,
        Network,
        Defaults,
        Category,
        About
    }

    private SettingsRoute settingsRoute = SettingsRoute.Root;
    private ShareCategory settingsCategory = ShareCategory.Folder;
    private Network[] cachedNetworks = [];

    private static string AppVersionString
    {
        get
        {
            var asm = typeof(MainWindow).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
            var v = asm.GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.1.0";
        }
    }

    private Task OpenSettingsRoot()
    {
        settingsRoute = SettingsRoute.Root;
        RenderSettingsPage(animate: false, back: false);
        SetPage(SettingsView, back: false);
        return Task.CompletedTask;
    }

    private async Task OpenSettingsNetwork()
    {
        cachedNetworks = await host.Send<Network[]>(new { op = "networks" });
        settingsRoute = SettingsRoute.Network;
        RenderSettingsPage(animate: true, back: false);
        SetPage(SettingsView, back: false);
    }

    private async Task OpenSettingsAbout()
    {
        await EnsureSessionDeviceNameAsync();
        settingsRoute = SettingsRoute.About;
        RenderSettingsPage(animate: true, back: false);
        SetPage(SettingsView, back: false);
    }

    private void NavigateSettings(SettingsRoute route, ShareCategory? category = null, bool back = false)
    {
        settingsRoute = route;
        if (category is { } cat) settingsCategory = cat;
        RenderSettingsPage(animate: true, back: back);
        Scroll.ChangeView(null, 0, null, true);
        SetHeroDivider(false);
    }

    private async Task HandleSettingsBack()
    {
        switch (settingsRoute)
        {
            case SettingsRoute.Root:
                await Run(() => ShowHome(back: true));
                break;
            case SettingsRoute.Category:
                NavigateSettings(SettingsRoute.Defaults, back: true);
                break;
            default:
                NavigateSettings(SettingsRoute.Root, back: true);
                break;
        }
    }

    private void RenderSettingsPage(bool animate, bool back)
    {
        UpdateSettingsHero();
        SettingsCards.Children.Clear();
        switch (settingsRoute)
        {
            case SettingsRoute.Root:
                SettingsCards.Children.Add(NavCard(
                    "\uE713",
                    Loc.Get("SettingsGeneral"),
                    Loc.Get("SettingsGeneralDesc"),
                    () => NavigateSettings(SettingsRoute.General)));
                SettingsCards.Children.Add(NavCard(
                    "\uE790",
                    Loc.Get("SettingsAppearance"),
                    Loc.Get("SettingsAppearanceDesc"),
                    () => NavigateSettings(SettingsRoute.Appearance)));
                SettingsCards.Children.Add(NavCard(
                    "\uE774",
                    Loc.Get("SettingsNetwork"),
                    Loc.Get("SettingsNetworkDesc"),
                    async () => await Run(OpenSettingsNetwork)));
                SettingsCards.Children.Add(NavCard(
                    "\uE72D",
                    Loc.Get("SettingsDefaults"),
                    Loc.Get("SettingsDefaultsDesc"),
                    () => NavigateSettings(SettingsRoute.Defaults)));
                SettingsCards.Children.Add(NavCard(
                    "\uE946",
                    Loc.Get("SettingsAbout"),
                    Loc.Get("SettingsAboutDesc"),
                    async () => await Run(OpenSettingsAbout)));
                break;

            case SettingsRoute.General:
                RenderGeneralSettings();
                break;

            case SettingsRoute.Appearance:
                RenderAppearanceSettings();
                break;

            case SettingsRoute.Network:
                var networkPicker = new ComboBox
                {
                    Width = layoutTier.IsCompactWidth ? double.NaN : (layoutTier.IsExpandedWidth ? 260 : 230),
                    HorizontalAlignment = layoutTier.IsCompactWidth ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                networkPicker.ItemsSource = cachedNetworks;
                networkPicker.SelectedItem = cachedNetworks.FirstOrDefault(n => n.Ip == settings.Ip)
                    ?? cachedNetworks.FirstOrDefault();
                networkPicker.SelectionChanged += (_, _) =>
                {
                    if (networkPicker.SelectedItem is Network net && net.Ip != settings.Ip)
                    {
                        SaveSettings(settings with { Ip = net.Ip });
                        Message(Loc.Get("DefaultNetworkSet", net.DisplayName));
                    }
                };
                SettingsCards.Children.Add(ControlCard(
                    Loc.Get("DefaultConnection"),
                    Loc.Get("DefaultConnectionDesc"),
                    networkPicker,
                    stackInCompact: true));
                SettingsCards.Children.Add(CautionCard(
                    Loc.Get("CautionTitle"),
                    Loc.Get("CautionBody")));
                break;

            case SettingsRoute.Defaults:
                foreach (var cat in new[] { ShareCategory.Folder, ShareCategory.Image, ShareCategory.Media, ShareCategory.File, ShareCategory.Drive })
                {
                    var current = settings.For(cat);
                    string summary = FormatCategorySummary(cat, current);
                    SettingsCards.Children.Add(NavCard(
                        ShareCategories.Glyph(cat),
                        ShareCategories.Title(cat),
                        $"{ShareCategories.Subtitle(cat)}  ({summary})",
                        () => NavigateSettings(SettingsRoute.Category, cat)));
                }
                break;

            case SettingsRoute.Category:
                RenderCategoryDefaults(settingsCategory);
                break;

            case SettingsRoute.About:
                RenderAboutSettings();
                break;
        }
        if (animate) AnimateEnter(SettingsView, back);
    }

    private void RenderGeneralSettings()
    {
        SettingsCards.Children.Add(AsyncToggleCard(
            Loc.Get("ExplorerMenuTitle"),
            Loc.Get("ExplorerMenuDesc"),
            ExplorerMenu.Enabled,
            async on =>
            {
                string status = await ExplorerMenu.SetEnabledAsync(on);
                Message(status);
            }));
        SettingsCards.Children.Add(AsyncToggleCard(
            Loc.Get("TurboModeTitle"),
            Loc.Get("TurboModeDesc"),
            settings.Turbo,
            on => SetTurboEnabledAsync(on, syncSettingsPage: false)));

        // Language picker + Open translations folder button
        bool compact = layoutTier.IsCompactWidth;
        var languages = Loc.Languages;
        var langPicker = new ComboBox
        {
            Width = compact ? double.NaN : (layoutTier.IsExpandedWidth ? 220 : 190),
            HorizontalAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = languages,
            SelectedItem = languages.FirstOrDefault(l => string.Equals(l.Code, Loc.CurrentCode, StringComparison.OrdinalIgnoreCase))
                ?? languages.FirstOrDefault()
        };
        langPicker.SelectionChanged += (_, _) =>
        {
            if (langPicker.SelectedItem is Loc.Language chosen
                && !string.Equals(chosen.Code, Loc.CurrentCode, StringComparison.OrdinalIgnoreCase))
            {
                Loc.SetLanguage(chosen.Code);
                SaveSettings(settings with { Language = Loc.CurrentCode });
                ApplyLocalizationLive();
            }
        };

        var openFolderBtn = new Button
        {
            Style = (Style)Application.Current.Resources["Choice"],
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE8B7", FontSize = 14 },
                    new TextBlock { Text = Loc.Get("OpenTranslationsFolder") }
                }
            }
        };
        openFolderBtn.Click += (_, _) =>
        {
            try
            {
                Loc.PrepareUserDirectory();
                OpenShellTarget(Loc.UserDirectory);
            }
            catch (Exception ex) { ShowError(ex); }
        };

        var langStack = new StackPanel { Spacing = 10 };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = Loc.Get("LanguageTitle"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = Loc.Get("LanguageDesc"), Style = (Style)Application.Current.Resources["Hint"] });
        if (compact)
        {
            langStack.Children.Add(text);
            langStack.Children.Add(langPicker);
        }
        else
        {
            var topRow = new Grid { ColumnSpacing = 16 };
            topRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(langPicker, 1);
            topRow.Children.Add(text);
            topRow.Children.Add(langPicker);
            langStack.Children.Add(topRow);
        }
        langStack.Children.Add(openFolderBtn);

        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = SettingsCardPadding(),
            Child = langStack
        });
    }

    private void RenderAppearanceSettings()
    {
        // 1. Theme selector (System / Dark / Light)
        var themeSwitcher = new Border
        {
            Style = (Style)Application.Current.Resources["SegmentContainer"],
            VerticalAlignment = VerticalAlignment.Center
        };
        var themeGrid = new Grid { ColumnSpacing = 3 };
        var themeChoices = new (string Id, string Label)[]
        {
            ("system", Loc.Get("ThemeSystem")),
            ("dark", Loc.Get("ThemeDark")),
            ("light", Loc.Get("ThemeLight"))
        };
        for (int i = 0; i < themeChoices.Length; i++)
        {
            themeGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var (id, label) = themeChoices[i];
            bool active = settings.Theme == id;
            var btn = new Button
            {
                Content = label,
                Style = (Style)Application.Current.Resources[active ? "SegmentActive" : "SegmentInactive"],
                Padding = new Thickness(12, 6, 12, 6),
                FontSize = 12.5,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
            };
            btn.Click += (_, _) =>
            {
                if (settings.Theme == id) return;
                SaveSettings(settings with { Theme = id });
                ApplyAppearance(refreshThemeResources: true);
                RenderSettingsPage(animate: false, back: false);
            };
            Grid.SetColumn(btn, i);
            themeGrid.Children.Add(btn);
        }
        themeSwitcher.Child = themeGrid;

        var themeCardStack = new StackPanel { Spacing = 10 };
        var themeText = new StackPanel { Spacing = 2 };
        themeText.Children.Add(new TextBlock { Text = Loc.Get("ThemeTitle"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        themeText.Children.Add(new TextBlock { Text = Loc.Get("ThemeDesc"), Style = (Style)Application.Current.Resources["Hint"] });
        themeCardStack.Children.Add(themeText);
        themeCardStack.Children.Add(themeSwitcher);
        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = SettingsCardPadding(),
            Child = themeCardStack
        });

        // 2. Accent color card (System + 8 preset swatches + native WinUI ColorPicker flyout)
        bool isSystemAccent = settings.AccentMode == "system";
        string? activeHex = settings.AccentMode == "custom" ? settings.AccentColor : null;
        bool isPresetMatch = activeHex != null && AccentPalette.Presets.Any(p =>
            string.Equals(p.Hex, activeHex, StringComparison.OrdinalIgnoreCase));
        bool isCustomNonPreset = !isSystemAccent && !isPresetMatch;

        var accentCardStack = new StackPanel { Spacing = 12 };
        var accentHeader = new Grid { ColumnSpacing = 12 };
        accentHeader.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        accentHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var accentText = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        accentText.Children.Add(new TextBlock { Text = Loc.Get("AccentTitle"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        accentText.Children.Add(new TextBlock { Text = Loc.Get("AccentDesc"), Style = (Style)Application.Current.Resources["Hint"] });

        var systemAccentBtn = new Button
        {
            Style = (Style)Application.Current.Resources[isSystemAccent ? "Action" : "Choice"],
            Padding = new Thickness(13, 6, 13, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Content = Loc.Get("AccentSystem")
        };
        systemAccentBtn.Click += (_, _) =>
        {
            if (settings.AccentMode == "system") return;
            SaveSettings(settings with { AccentMode = "system" });
            ApplyAppearance(refreshThemeResources: true);
            RenderSettingsPage(animate: false, back: false);
        };

        Grid.SetColumn(systemAccentBtn, 1);
        accentHeader.Children.Add(accentText);
        accentHeader.Children.Add(systemAccentBtn);
        accentCardStack.Children.Add(accentHeader);

        // Swatches row + custom picker button
        var swatchPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var preset in AccentPalette.Presets)
        {
            bool selectedSwatch = !isSystemAccent && string.Equals(activeHex, preset.Hex, StringComparison.OrdinalIgnoreCase);
            swatchPanel.Children.Add(BuildColorSwatch(preset.Color, Loc.Get(preset.LabelKey), selectedSwatch, () =>
            {
                SaveSettings(settings with { AccentMode = "custom", AccentColor = preset.Hex });
                ApplyAppearance(refreshThemeResources: true);
                RenderSettingsPage(animate: false, back: false);
            }));
        }

        // Custom ColorPicker button + Flyout
        RgbColor pickerInitial = RgbColor.TryParseHex(settings.AccentColor, out var savedRgb)
            ? savedRgb
            : new RgbColor(accentColor.R, accentColor.G, accentColor.B);

        var picker = new ColorPicker
        {
            Color = ToWinColor(pickerInitial),
            IsAlphaEnabled = false,
            IsAlphaSliderVisible = false,
            IsAlphaTextInputVisible = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
            IsMoreButtonVisible = false,
            ColorSpectrumShape = ColorSpectrumShape.Box
        };
        var applyColorBtn = new Button
        {
            Content = Loc.Get("AccentApplyColor"),
            Style = (Style)Application.Current.Resources["Action"],
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var pickerStack = new StackPanel { Spacing = 10, RequestedTheme = ResolveRequestedTheme() };
        pickerStack.Children.Add(picker);
        pickerStack.Children.Add(applyColorBtn);

        var pickerFlyout = new Flyout { Content = pickerStack };
        applyColorBtn.Click += (_, _) =>
        {
            var chosen = new RgbColor(picker.Color.R, picker.Color.G, picker.Color.B);
            SaveSettings(settings with { AccentMode = "custom", AccentColor = chosen.ToHex() });
            pickerFlyout.Hide();
            ApplyAppearance(refreshThemeResources: true);
            RenderSettingsPage(animate: false, back: false);
        };

        var customBtnContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        if (isCustomNonPreset && RgbColor.TryParseHex(activeHex, out var customDotRgb))
        {
            customBtnContent.Children.Add(new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(ToWinColor(customDotRgb)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            });
            customBtnContent.Children.Add(new TextBlock { Text = activeHex, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            customBtnContent.Children.Add(new FontIcon { Glyph = "\uE790", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            customBtnContent.Children.Add(new TextBlock
            {
                Text = Loc.Get("AccentPickColor"),
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        bool compact = layoutTier.IsCompactWidth;
        var customPickerBtn = new Button
        {
            Style = (Style)Application.Current.Resources[isCustomNonPreset ? "Action" : "Choice"],
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Content = customBtnContent,
            Flyout = pickerFlyout
        };

        if (compact)
        {
            var colorStack = new StackPanel { Spacing = 10 };
            colorStack.Children.Add(swatchPanel);
            colorStack.Children.Add(customPickerBtn);
            accentCardStack.Children.Add(colorStack);
        }
        else
        {
            var colorRow = new Grid { ColumnSpacing = 10 };
            colorRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            colorRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(customPickerBtn, 1);
            colorRow.Children.Add(swatchPanel);
            colorRow.Children.Add(customPickerBtn);
            accentCardStack.Children.Add(colorRow);
        }

        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = SettingsCardPadding(),
            Child = accentCardStack
        });

        // 3. Animations toggle
        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("AnimationsTitle"),
            Loc.Get("AnimationsDesc"),
            settings.Animations,
            on =>
            {
                SaveSettings(settings with { Animations = on });
                ApplyAnimationsSetting();
                Message(on ? Loc.Get("AnimationsEnabled") : Loc.Get("AnimationsDisabled"));
            }));

        // 4. Status bar toggle
        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("StatusBarTitle"),
            Loc.Get("StatusBarDesc"),
            settings.ShowStatusBar,
            on =>
            {
                SaveSettings(settings with { ShowStatusBar = on });
                UpdateStatusBar();
                Message(on ? Loc.Get("StatusBarEnabled") : Loc.Get("StatusBarDisabled"));
            }));
    }

    private Button BuildColorSwatch(RgbColor color, string label, bool isSelected, Action onClick)
    {
        Color winColor = ToWinColor(color);
        Color checkColor = ToWinColor(AccentPalette.ContrastingForeground(color));

        var inner = new Grid
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(winColor)
        };
        if (isSelected)
        {
            inner.Children.Add(new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 12,
                Foreground = new SolidColorBrush(checkColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["ColorSwatchButton"],
            Content = inner
        };
        if (isSelected)
        {
            btn.BorderThickness = new Thickness(2);
            btn.BorderBrush = new SolidColorBrush(winColor);
        }
        ToolTipService.SetToolTip(btn, $"{label} ({color.ToHex()})");
        AutomationProperties.SetName(btn, label);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void RenderAboutSettings()
    {
        // 1. Logo + Identity + Description hero card
        var logoImg = new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/ClutchLogo.png")),
            Width = 60,
            Height = 60,
            VerticalAlignment = VerticalAlignment.Top
        };
        var logoFrame = new Border
        {
            Style = (Style)Application.Current.Resources["AboutLogoFrame"],
            VerticalAlignment = VerticalAlignment.Top,
            Child = logoImg
        };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new TextBlock { Text = "Clutch", FontSize = 22, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        titleRow.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["PillBadge"],
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"v{AppVersionString}",
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Style = (Style)Application.Current.Resources["SecondaryText"]
            }
        });

        var headerInfo = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        headerInfo.Children.Add(titleRow);
        headerInfo.Children.Add(new TextBlock { Text = Loc.Get("AboutTagline"), FontSize = 13.5, TextWrapping = TextWrapping.Wrap });

        var heroTop = new Grid { ColumnSpacing = 16 };
        heroTop.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heroTop.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(headerInfo, 1);
        heroTop.Children.Add(logoFrame);
        heroTop.Children.Add(headerInfo);

        var heroBody = new StackPanel { Spacing = 12 };
        heroBody.Children.Add(heroTop);
        heroBody.Children.Add(new TextBlock
        {
            Text = Loc.Get("AboutDescription"),
            Style = (Style)Application.Current.Resources["Hint"]
        });

        bool compact = layoutTier.IsCompactWidth;
        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = compact ? new Thickness(14, 13, 14, 13) : new Thickness(18, 16, 18, 16),
            Child = heroBody
        });

        // 2. Useful session & runtime information card
        var infoStack = new StackPanel();
        infoStack.Children.Add(AboutInfoRow(
            Loc.Get("AboutSessionName"),
            Loc.Get("AboutSessionNameDesc"),
            sessionDeviceName ?? "—",
            monospace: true));
        infoStack.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Style = (Style)Application.Current.Resources["DividerLine"] });
        infoStack.Children.Add(AboutInfoRow(
            Loc.Get("AboutProtocols"),
            null,
            Loc.Get("AboutProtocolsValue"),
            monospace: false));
        infoStack.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Style = (Style)Application.Current.Resources["DividerLine"] });
        infoStack.Children.Add(AboutInfoRow(
            Loc.Get("AboutRuntime"),
            null,
            Loc.Get("AboutRuntimeValue"),
            monospace: false));

        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = new Thickness(0),
            Child = infoStack
        });

        // 3. Settings & translations quick folder card
        var openSettingsBtn = new Button
        {
            Style = (Style)Application.Current.Resources["Choice"],
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new FontIcon { Glyph = "\uE8B7", FontSize = 14 },
                    new TextBlock { Text = Loc.Get("OpenFolder") }
                }
            }
        };
        openSettingsBtn.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Preferences.SettingsDirectory);
                OpenShellTarget(Preferences.SettingsDirectory);
            }
            catch (Exception ex) { ShowError(ex); }
        };
        SettingsCards.Children.Add(ControlCard(
            Loc.Get("AboutSettingsFolder"),
            Loc.Get("AboutSettingsFolderDesc"),
            openSettingsBtn,
            stackInCompact: true));

        // 4. Credits & external links card
        var creditsStack = new StackPanel { Spacing = 10 };
        creditsStack.Children.Add(new TextBlock { Text = Loc.Get("AboutCreditsHeading"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        creditsStack.Children.Add(new TextBlock { Text = Loc.Get("AboutCreditsBody"), Style = (Style)Application.Current.Resources["Hint"] });

        var linksGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        linksGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        linksGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        linksGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        linksGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });

        var ghBtn = AboutLinkButton("\uE774", Loc.Get("AboutGitHub"), () => OpenShellTarget(RepoUrl));
        var issueBtn = AboutLinkButton("\uE939", Loc.Get("AboutReportIssue"), () => OpenShellTarget(IssuesUrl));
        var noticesBtn = AboutLinkButton("\uE8A5", Loc.Get("AboutThirdPartyNotices"), () =>
        {
            string noticesPath = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
            if (File.Exists(noticesPath)) OpenShellTarget(noticesPath);
            else Message(Loc.Get("AboutNoticesMissing"), InfoBarSeverity.Informational);
        });
        var licenseBtn = AboutLinkButton("\uE72E", Loc.Get("AboutLicense"), () =>
        {
            string licensePath = Path.Combine(AppContext.BaseDirectory, "LICENSE");
            OpenShellTarget(File.Exists(licensePath) ? licensePath : LicenseUrl);
        });

        Grid.SetRow(ghBtn, 0); Grid.SetColumn(ghBtn, 0);
        Grid.SetRow(issueBtn, 0); Grid.SetColumn(issueBtn, 1);
        Grid.SetRow(noticesBtn, 1); Grid.SetColumn(noticesBtn, 0);
        Grid.SetRow(licenseBtn, 1); Grid.SetColumn(licenseBtn, 1);
        linksGrid.Children.Add(ghBtn);
        linksGrid.Children.Add(issueBtn);
        linksGrid.Children.Add(noticesBtn);
        linksGrid.Children.Add(licenseBtn);
        creditsStack.Children.Add(linksGrid);

        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = compact ? new Thickness(14, 12, 14, 12) : new Thickness(18, 15, 18, 15),
            Child = creditsStack
        });
    }

    private Grid AboutInfoRow(string label, string? subtitle, string value, bool monospace)
    {
        bool compact = layoutTier.IsCompactWidth;
        var grid = new Grid
        {
            Padding = compact ? new Thickness(14, 10, 14, 10) : new Thickness(18, 12, 18, 12),
            ColumnSpacing = 12,
            RowSpacing = 3
        };

        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        if (!string.IsNullOrEmpty(subtitle))
            left.Children.Add(new TextBlock { Text = subtitle, Style = (Style)Application.Current.Resources["Hint"] });

        var right = new TextBlock
        {
            Text = value,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["SecondaryText"],
            IsTextSelectionEnabled = true
        };
        if (monospace)
            right.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");

        if (compact)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(right, 1);
        }
        else
        {
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            right.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(right, 1);
        }

        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private Button AboutLinkButton(string glyph, string label, Action onClick)
    {
        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["Choice"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 7, 12, 7),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 13 },
                    new TextBlock { Text = label, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis }
                }
            }
        };
        btn.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex) { ShowError(ex); }
        };
        return btn;
    }

    private static void OpenShellTarget(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private void UpdateSettingsHero()
    {
        var crumbs = new List<(string Label, Action? Click)>
        {
            (Loc.Get("Settings"), settingsRoute == SettingsRoute.Root ? null : () => NavigateSettings(SettingsRoute.Root, back: true))
        };
        switch (settingsRoute)
        {
            case SettingsRoute.General:
                crumbs.Add((Loc.Get("SettingsGeneral"), null));
                break;
            case SettingsRoute.Appearance:
                crumbs.Add((Loc.Get("SettingsAppearance"), null));
                break;
            case SettingsRoute.Network:
                crumbs.Add((Loc.Get("SettingsNetwork"), null));
                break;
            case SettingsRoute.Defaults:
                crumbs.Add((Loc.Get("SettingsDefaults"), null));
                break;
            case SettingsRoute.Category:
                crumbs.Add((Loc.Get("SettingsDefaults"), () => NavigateSettings(SettingsRoute.Defaults, back: true)));
                crumbs.Add((ShareCategories.Title(settingsCategory), null));
                break;
            case SettingsRoute.About:
                crumbs.Add((Loc.Get("SettingsAbout"), null));
                break;
        }
        SetHero(crumbs, showBack: true);
    }

    private void RenderCategoryDefaults(ShareCategory category)
    {
        var current = settings.For(category);
        bool allowWrite = ShareCategories.SupportsWrite(category);
        bool allowLocalSend = ShareCategories.SupportsLocalSend(category);
        bool compact = layoutTier.IsCompactWidth;
        double pickerWidth = compact ? double.NaN : (layoutTier.IsExpandedWidth ? 200 : 170);

        int durationIndex = Array.IndexOf(Durations, current.Minutes);
        var expiryPicker = new ComboBox
        {
            Width = pickerWidth,
            HorizontalAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = GetDurationLabels(),
            SelectedIndex = durationIndex < 0 ? 3 : durationIndex
        };
        expiryPicker.SelectionChanged += (_, _) =>
        {
            if (expiryPicker.SelectedIndex < 0 || expiryPicker.SelectedIndex >= Durations.Length) return;
            var updated = settings.For(category) with { Minutes = Durations[expiryPicker.SelectedIndex] };
            SaveSettings(settings.WithCategory(category, updated));
        };
        SettingsCards.Children.Add(ControlCard(
            Loc.Get("ExpiresIn"),
            Loc.Get("CategoryExpiryHint", ShareCategories.Title(category).ToLowerInvariant()),
            expiryPicker,
            stackInCompact: true));

        if (allowWrite)
        {
            var permPicker = new ComboBox
            {
                Width = pickerWidth,
                HorizontalAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                ItemsSource = GetPermissionLabels(),
                SelectedIndex = current.Access == "readwrite" ? 1 : 0
            };
            permPicker.SelectionChanged += (_, _) =>
            {
                if (permPicker.SelectedIndex < 0) return;
                string access = Permissions[permPicker.SelectedIndex];
                var updated = settings.For(category) with { Access = access };
                SaveSettings(settings.WithCategory(category, updated));
            };
            SettingsCards.Children.Add(ControlCard(
                Loc.Get("Permissions"),
                Loc.Get("PermissionsSettingsHint"),
                permPicker,
                stackInCompact: true));
        }

        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("RequirePinDefaultTitle"),
            Loc.Get("RequirePinDefaultHint"),
            current.Protect,
            on =>
            {
                var updated = settings.For(category) with { Protect = on };
                SaveSettings(settings.WithCategory(category, updated));
            }));

        if (allowLocalSend)
        {
            SettingsCards.Children.Add(ToggleCard(
                Loc.Get("LocalSendDefaultTitle"),
                Loc.Get("LocalSendHint"),
                current.LocalSend,
                on =>
                {
                    var updated = settings.For(category) with { LocalSend = on };
                    SaveSettings(settings.WithCategory(category, updated));
                }));
        }
    }

    private void SaveSettings(Preferences next)
    {
        try
        {
            next.Save();
            settings = next.Normalized();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private static string FormatCategorySummary(ShareCategory category, CategoryDefaults value)
    {
        var durationLabels = GetDurationLabels();
        int idx = Array.IndexOf(Durations, value.Minutes);
        string dur = idx >= 0 ? durationLabels[idx] : Loc.Get("DurationMinutes", value.Minutes);
        string extras = (value.Protect ? $" · {Loc.Get("SummaryPin")}" : "")
            + (value.LocalSend ? $" · {Loc.Get("SummaryLocalSend")}" : "");
        if (!ShareCategories.SupportsWrite(category))
            return $"{dur}{extras}";
        string perm = value.Access == "readwrite" ? Loc.Get("SummaryReadWrite") : Loc.Get("SummaryRead");
        return $"{dur} · {perm}{extras}";
    }

    private Thickness SettingsCardPadding() => layoutTier.IsCompactWidth
        ? new Thickness(14, 11, 14, 11)
        : new Thickness(18, 14, 18, 14);

    private Button NavCard(string glyph, string title, string description, Action onClick)
    {
        bool compact = layoutTier.IsCompactWidth;
        var grid = new Grid { ColumnSpacing = compact ? 12 : 16 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 19,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = description, Style = (Style)Application.Current.Resources["Hint"] });
        var chevron = new FontIcon
        {
            Glyph = "\uE76C",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryIcon"]
        };

        Grid.SetColumn(text, 1);
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(chevron);

        var button = new Button
        {
            Style = (Style)Application.Current.Resources["SettingsNavButton"],
            Padding = compact ? new Thickness(14, 12, 14, 12) : new Thickness(18, 15, 18, 15),
            Content = grid
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private Border ToggleCard(string title, string description, bool initial, Action<bool> onChanged) =>
        AsyncToggleCard(title, description, initial, on => { onChanged(on); return Task.CompletedTask; });

    private Border AsyncToggleCard(string title, string description, bool initial, Func<bool, Task> onChanged) =>
        AsyncToggleCard(title, description, initial, async on => { await onChanged(on); return true; });

    private Border AsyncToggleCard(string title, string description, bool initial, Func<bool, Task<bool>> onChanged)
    {
        var state = new TextBlock
        {
            Text = initial ? Loc.Get("On") : Loc.Get("Off"),
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryText"],
            FontSize = 13
        };
        var toggle = new ToggleSwitch
        {
            IsOn = initial,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            Margin = new Thickness(0, 0, -10, 0)
        };
        AutomationProperties.SetName(toggle, title);
        bool suppress = false;
        toggle.Toggled += async (_, _) =>
        {
            if (suppress) return;
            bool next = toggle.IsOn;
            state.Text = next ? Loc.Get("On") : Loc.Get("Off");
            toggle.IsEnabled = false;
            try
            {
                if (!await onChanged(next))
                {
                    suppress = true;
                    toggle.IsOn = !next;
                    state.Text = toggle.IsOn ? Loc.Get("On") : Loc.Get("Off");
                    suppress = false;
                }
            }
            catch (Exception ex)
            {
                suppress = true;
                toggle.IsOn = !next;
                state.Text = toggle.IsOn ? Loc.Get("On") : Loc.Get("Off");
                suppress = false;
                ShowError(ex);
            }
            finally
            {
                toggle.IsEnabled = true;
            }
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(state);
        right.Children.Add(toggle);
        return ControlCard(title, description, right);
    }

    private Border ControlCard(string title, string description, FrameworkElement control, bool stackInCompact = false)
    {
        bool compact = layoutTier.IsCompactWidth;
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = description, Style = (Style)Application.Current.Resources["Hint"] });

        UIElement body;
        if (stackInCompact && compact)
        {
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(text);
            stack.Children.Add(control);
            body = stack;
        }
        else
        {
            var grid = new Grid { ColumnSpacing = compact ? 12 : 16 };
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(control, 1);
            grid.Children.Add(text);
            grid.Children.Add(control);
            body = grid;
        }

        return new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = SettingsCardPadding(),
            Child = body
        };
    }

    private Border CautionCard(string title, string description)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            Style = (Style)Application.Current.Resources["CautionIcon"]
        };
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        text.Children.Add(new TextBlock { Text = description, Style = (Style)Application.Current.Resources["Hint"] });
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        return new Border
        {
            Style = (Style)Application.Current.Resources["CautionCardBorder"],
            Padding = layoutTier.IsCompactWidth ? new Thickness(13, 11, 13, 11) : new Thickness(16, 13, 16, 13),
            Child = grid
        };
    }
}
