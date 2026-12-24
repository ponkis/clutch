using System.Diagnostics;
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
    private readonly MarqueeText label;

    public BreadcrumbLink(string text, Action onClick, double fontSize = 26)
    {
        this.onClick = onClick;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        AutomationProperties.SetName(this, text);

        label = new MarqueeText
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextStyle = (Style)Application.Current.Resources["SecondaryText"]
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
            label.TextStyle = (Style)Application.Current.Resources["SecondaryText"];
            label.Opacity = 1.0;
        }
        else if (isLight)
        {
            label.TextStyle = (Style)Application.Current.Resources["PrimaryText"];
            label.Opacity = pressed ? 0.72 : 0.90;
        }
        else
        {
            label.TextStyle = (Style)Application.Current.Resources["SecondaryText"];
            label.Opacity = pressed ? 0.45 : 0.62;
        }
    }
}

public sealed partial class MainWindow
{
    private enum SettingsRoute
    {
        Root,
        General,
        Appearance,
        Network,
        Defaults,
        Category,
        Updates,
        About
    }

    private SettingsRoute settingsRoute = SettingsRoute.Root;
    private ShareCategory settingsCategory = ShareCategory.Folder;
    private Network[] cachedNetworks = [];

    private Task OpenSettingsRoot()
    {
        settingsRoute = SettingsRoute.Root;
        RenderSettingsPage(animate: false, back: false);
        SetPage(SettingsView, back: false);
        return Task.CompletedTask;
    }

    private Task OpenSettingsUpdates()
    {
        settingsRoute = SettingsRoute.Updates;
        RenderSettingsPage(animate: false, back: false);
        SetPage(SettingsView, back: false);
        return Task.CompletedTask;
    }

    private async Task OpenSettingsNetwork()
    {
        cachedNetworks = await host.Send<Network[]>(new { op = "networks" });
        await EnsureSessionDeviceNameAsync(forceRefresh: true);
        settingsRoute = SettingsRoute.Network;
        RenderSettingsPage(animate: true, back: false);
        SetPage(SettingsView, back: false);
    }

    private async Task OpenSettingsAbout()
    {
        await EnsureSessionDeviceNameAsync(forceRefresh: true);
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
        updatesCardProgressBar = null;
        updatesCardProgressLabel = null;
        aboutVersionPillProgressLabel = null;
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
                    "\uE895",
                    Loc.Get("SettingsUpdates"),
                    Loc.Get("SettingsUpdatesDesc"),
                    () => NavigateSettings(SettingsRoute.Updates)));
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
                RenderNetworkSettings();
                break;

            case SettingsRoute.Defaults:
                foreach (var cat in new[] { ShareCategory.Folder, ShareCategory.Image, ShareCategory.Media, ShareCategory.File, ShareCategory.Drive })
                {
                    SettingsCards.Children.Add(NavCard(
                        ShareCategories.Glyph(cat),
                        ShareCategories.Title(cat),
                        null,
                        () => NavigateSettings(SettingsRoute.Category, cat)));
                }
                break;

            case SettingsRoute.Category:
                RenderCategoryDefaults(settingsCategory);
                break;

            case SettingsRoute.Updates:
                RenderUpdatesSettings();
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
        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("StartWithWindowsTitle"),
            Loc.Get("StartWithWindowsDesc"),
            Startup.Enabled,
            on =>
            {
                string status = Startup.SetEnabled(on);
                Message(status, on ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
            }));
        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("CloseToTrayTitle"),
            Loc.Get("CloseToTrayDesc"),
            settings.CloseToTray,
            on =>
            {
                SaveSettings(settings with { CloseToTray = on });
                Message(
                    Loc.Get(on ? "CloseToTrayEnabled" : "CloseToTrayDisabled"),
                    on ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
            }));
        SettingsCards.Children.Add(AsyncToggleCard(
            Loc.Get("TurboModeTitle"),
            Loc.Get("TurboModeDesc"),
            settings.Turbo,
            on => SetTurboEnabledAsync(on, syncSettingsPage: false)));

        // Language picker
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

        SettingsCards.Children.Add(ControlCard(
            Loc.Get("LanguageTitle"),
            Loc.Get("LanguageDesc"),
            langPicker,
            stackInCompact: true));
    }

    private void RenderNetworkSettings()
    {
        bool compact = layoutTier.IsCompactWidth;
        string initialName = sessionDeviceName ?? settings.DeviceName ?? "";
        string committedText = initialName;
        bool updating = false;

        var modeLabel = new TextBlock
        {
            Text = settings.DeviceName != null ? Loc.Get("DeviceNameModeSaved") : Loc.Get("DeviceNameModeAuto"),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryText"]
        };

        var nameTitleRow = new Grid { ColumnSpacing = 12 };
        nameTitleRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        nameTitleRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        nameTitleRow.Children.Add(new TextBlock
        {
            Text = Loc.Get("DeviceNameTitle"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(modeLabel, 1);
        nameTitleRow.Children.Add(modeLabel);

        var nameTextStack = new StackPanel { Spacing = 2 };
        nameTextStack.Children.Add(nameTitleRow);
        nameTextStack.Children.Add(new TextBlock
        {
            Text = Loc.Get("DeviceNameDesc"),
            Style = (Style)Application.Current.Resources["Hint"]
        });

        var nameBox = new TextBox
        {
            Text = initialName,
            MaxLength = InputSanitizer.MaxDeviceNameLength,
            PlaceholderText = Loc.Get("DeviceNamePlaceholder"),
            VerticalAlignment = VerticalAlignment.Center
        };
        AttachInputFilter(nameBox, InputSanitizer.SanitizeDeviceNameInput);
        AutomationProperties.SetName(nameBox, Loc.Get("DeviceNameTitle"));

        var saveBtn = new Button
        {
            Content = Loc.Get("Save"),
            Style = (Style)Application.Current.Resources["Action"],
            Height = 32,
            Padding = compact ? new Thickness(12, 0, 12, 0) : new Thickness(14, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false
        };

        var randomizeIcon = new FontIcon
        {
            Glyph = "\uE8B1",
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var randomizeRing = new ProgressRing
        {
            Width = 16,
            Height = 16,
            MinWidth = 16,
            MinHeight = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsActive = false,
            Visibility = Visibility.Collapsed
        };
        var randomizeContent = new Grid { Width = 18, Height = 18 };
        randomizeContent.Children.Add(randomizeIcon);
        randomizeContent.Children.Add(randomizeRing);

        var randomizeBtn = new Button
        {
            Style = (Style)Application.Current.Resources["Choice"],
            Width = 36,
            Height = 32,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = randomizeContent
        };
        ToolTipService.SetToolTip(randomizeBtn, Loc.Get("RandomizeDeviceName"));
        AutomationProperties.SetName(randomizeBtn, Loc.Get("RandomizeDeviceName"));

        bool IsDirty() => !string.Equals(nameBox.Text.Trim(), committedText.Trim(), StringComparison.Ordinal);

        async Task CommitCustomNameAsync()
        {
            if (updating || !IsDirty()) return;
            updating = true;
            saveBtn.IsEnabled = false;
            randomizeBtn.IsEnabled = false;
            nameBox.IsEnabled = false;
            using var loading = BeginGlobalLoading();
            try
            {
                string? normalized = Preferences.NormalizeDeviceName(nameBox.Text);
                if (normalized is null)
                {
                    host.ConfigureDeviceName(null);
                    SaveSettings(settings with { DeviceName = null });
                    var info = await host.Send<SessionInfo>(new { op = "randomizeDeviceName" });
                    sessionDeviceName = info.DeviceName;
                    committedText = info.DeviceName;
                    nameBox.Text = info.DeviceName;
                    modeLabel.Text = Loc.Get("DeviceNameModeAuto");
                    Message(Loc.Get("DeviceNameResetAuto", info.DeviceName), InfoBarSeverity.Informational);
                }
                else
                {
                    var info = await host.Send<SessionInfo>(new { op = "setDeviceName", name = normalized });
                    sessionDeviceName = info.DeviceName;
                    host.ConfigureDeviceName(info.DeviceName);
                    SaveSettings(settings with { DeviceName = info.DeviceName });
                    committedText = info.DeviceName;
                    nameBox.Text = info.DeviceName;
                    modeLabel.Text = Loc.Get("DeviceNameModeSaved");
                    Message(Loc.Get("DeviceNameUpdated", info.DeviceName));
                }
            }
            catch (Exception ex)
            {
                nameBox.Text = committedText;
                ShowError(ex);
            }
            finally
            {
                updating = false;
                nameBox.IsEnabled = true;
                randomizeBtn.IsEnabled = true;
                saveBtn.IsEnabled = IsDirty();
            }
        }

        async Task RandomizeNameAsync()
        {
            if (updating) return;
            updating = true;
            saveBtn.IsEnabled = false;
            nameBox.IsEnabled = false;
            try
            {
                await RunButtonLoadingAsync(randomizeBtn, randomizeIcon, randomizeRing, async _ =>
                {
                    try
                    {
                        var info = await host.Send<SessionInfo>(new { op = "randomizeDeviceName" });
                        sessionDeviceName = info.DeviceName;
                        host.ConfigureDeviceName(info.DeviceName);
                        SaveSettings(settings with { DeviceName = info.DeviceName });
                        committedText = info.DeviceName;
                        nameBox.Text = info.DeviceName;
                        modeLabel.Text = Loc.Get("DeviceNameModeSaved");
                        Message(Loc.Get("DeviceNameUpdated", info.DeviceName));
                    }
                    catch (Exception ex) { ShowError(ex); }
                });
            }
            finally
            {
                updating = false;
                nameBox.IsEnabled = true;
                saveBtn.IsEnabled = IsDirty();
            }
        }

        nameBox.TextChanged += (_, _) => saveBtn.IsEnabled = !updating && IsDirty();
        nameBox.KeyDown += async (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                args.Handled = true;
                await CommitCustomNameAsync();
            }
            else if (args.Key == Windows.System.VirtualKey.Escape)
            {
                args.Handled = true;
                nameBox.Text = committedText;
                saveBtn.IsEnabled = false;
            }
        };
        nameBox.LostFocus += async (_, _) =>
        {
            var focused = Root.XamlRoot is { } xamlRoot ? FocusManager.GetFocusedElement(xamlRoot) : null;
            if (ReferenceEquals(focused, randomizeBtn) || ReferenceEquals(focused, saveBtn))
                return;
            await CommitCustomNameAsync();
        };
        saveBtn.Click += async (_, _) => await CommitCustomNameAsync();
        randomizeBtn.Click += async (_, _) => await RandomizeNameAsync();

        var inputGrid = new Grid { ColumnSpacing = 8 };
        inputGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        inputGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(saveBtn, 1);
        Grid.SetColumn(randomizeBtn, 2);
        inputGrid.Children.Add(nameBox);
        inputGrid.Children.Add(saveBtn);
        inputGrid.Children.Add(randomizeBtn);

        var nameCardStack = new StackPanel { Spacing = 10 };
        nameCardStack.Children.Add(nameTextStack);
        nameCardStack.Children.Add(inputGrid);

        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = SettingsCardPadding(),
            Child = nameCardStack
        });

        var networkPicker = new ComboBox
        {
            Width = compact ? double.NaN : (layoutTier.IsExpandedWidth ? 235 : 205),
            HorizontalAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        networkPicker.ItemsSource = cachedNetworks;
        networkPicker.SelectedItem = cachedNetworks.FirstOrDefault(n => n.Ip == settings.Ip)
            ?? cachedNetworks.FirstOrDefault();
        bool refreshingNetworks = false;
        networkPicker.SelectionChanged += (_, _) =>
        {
            if (refreshingNetworks) return;
            if (networkPicker.SelectedItem is Network net && net.Ip != settings.Ip)
            {
                SaveSettings(settings with { Ip = net.Ip });
                Message(Loc.Get("DefaultNetworkSet", net.DisplayName));
            }
        };

        var refreshNetIcon = new FontIcon
        {
            Glyph = "\uE72C",
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var refreshNetRing = new ProgressRing
        {
            Width = 16,
            Height = 16,
            MinWidth = 16,
            MinHeight = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsActive = false,
            Visibility = Visibility.Collapsed
        };
        var refreshNetContent = new Grid { Width = 18, Height = 18 };
        refreshNetContent.Children.Add(refreshNetIcon);
        refreshNetContent.Children.Add(refreshNetRing);
        var refreshNetBtn = new Button
        {
            Style = (Style)Application.Current.Resources["Choice"],
            Width = 34,
            Height = 32,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = refreshNetContent
        };
        ToolTipService.SetToolTip(refreshNetBtn, Loc.Get("Refresh"));
        AutomationProperties.SetName(refreshNetBtn, Loc.Get("Refresh"));
        refreshNetBtn.Click += async (_, _) =>
        {
            await RunButtonLoadingAsync(refreshNetBtn, refreshNetIcon, refreshNetRing, async _ =>
            {
                refreshingNetworks = true;
                try
                {
                    cachedNetworks = await host.Send<Network[]>(new { op = "networks" });
                    networkPicker.ItemsSource = cachedNetworks;
                    networkPicker.SelectedItem = cachedNetworks.FirstOrDefault(n => n.Ip == settings.Ip)
                        ?? cachedNetworks.FirstOrDefault();
                }
                catch (Exception ex) { ShowError(ex); }
                finally { refreshingNetworks = false; }
            });
        };

        var networkControl = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        networkControl.ColumnDefinitions.Add(new() { Width = compact ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        networkControl.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(refreshNetBtn, 1);
        networkControl.Children.Add(networkPicker);
        networkControl.Children.Add(refreshNetBtn);

        SettingsCards.Children.Add(ControlCard(
            Loc.Get("DefaultConnection"),
            Loc.Get("DefaultConnectionDesc"),
            networkControl,
            stackInCompact: true));
        SettingsCards.Children.Add(CautionCard(
            Loc.Get("CautionTitle"),
            Loc.Get("CautionBody")));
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

        // 2. Accent color card (System swatch | 8 preset swatches | Custom ColorPicker swatch)
        bool isSystemAccent = settings.AccentMode == "system";
        string? activeHex = settings.AccentMode == "custom" ? settings.AccentColor : null;
        var matchedPreset = activeHex != null
            ? AccentPalette.Presets.FirstOrDefault(p => string.Equals(p.Hex, activeHex, StringComparison.OrdinalIgnoreCase))
            : null;
        bool isCustomNonPreset = !isSystemAccent && matchedPreset == null;
        RgbColor sysRgb = ReadSystemAccentRamp().Base;
        RgbColor? activeCustomRgb = isCustomNonPreset && RgbColor.TryParseHex(activeHex, out var parsedCustom)
            ? parsedCustom
            : null;

        string activeAccentLabel = isSystemAccent
            ? Loc.Get("AccentSystem")
            : matchedPreset != null
                ? Loc.Get(matchedPreset.LabelKey)
                : activeHex ?? Loc.Get("AccentCustom");

        var accentCardStack = new StackPanel { Spacing = 12 };
        var accentTitleRow = new Grid { ColumnSpacing = 12 };
        accentTitleRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        accentTitleRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        accentTitleRow.Children.Add(new TextBlock
        {
            Text = Loc.Get("AccentTitle"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        });
        var activeLabelBlock = new TextBlock
        {
            Text = activeAccentLabel,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryText"]
        };
        if (isCustomNonPreset)
            activeLabelBlock.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
        Grid.SetColumn(activeLabelBlock, 1);
        accentTitleRow.Children.Add(activeLabelBlock);

        var accentText = new StackPanel { Spacing = 2 };
        accentText.Children.Add(accentTitleRow);
        accentText.Children.Add(new TextBlock { Text = Loc.Get("AccentDesc"), Style = (Style)Application.Current.Resources["Hint"] });
        accentCardStack.Children.Add(accentText);

        // Custom ColorPicker flyout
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

        // Unified circular swatch row: [System] | [8 Presets] | [Custom]
        bool compact = layoutTier.IsCompactWidth;
        var swatchPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = compact ? 4 : 6 };
        swatchPanel.Children.Add(BuildColorSwatch(sysRgb, Loc.Get("AccentSystem"), isSystemAccent, () =>
        {
            if (settings.AccentMode == "system") return;
            SaveSettings(settings with { AccentMode = "system" });
            ApplyAppearance(refreshThemeResources: true);
            RenderSettingsPage(animate: false, back: false);
        }));
        swatchPanel.Children.Add(BuildSwatchDivider());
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
        swatchPanel.Children.Add(BuildSwatchDivider());
        swatchPanel.Children.Add(BuildCustomColorSwatch(activeCustomRgb, pickerFlyout));
        accentCardStack.Children.Add(swatchPanel);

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

    private static Microsoft.UI.Xaml.Shapes.Rectangle BuildSwatchDivider() => new()
    {
        Style = (Style)Application.Current.Resources["DividerLine"],
        Width = 1,
        Height = 18,
        VerticalAlignment = VerticalAlignment.Center
    };

    private Button BuildCustomColorSwatch(RgbColor? activeCustomColor, Flyout flyout)
    {
        Brush fill;
        string label = Loc.Get("AccentPickColor");
        string tooltip;

        if (activeCustomColor is { } custom)
        {
            fill = new SolidColorBrush(ToWinColor(custom));
            tooltip = $"{label} ({custom.ToHex()})";
        }
        else
        {
            var spectrum = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1)
            };
            spectrum.GradientStops.Add(new GradientStop { Offset = 0.00, Color = Color.FromArgb(255, 0xE8, 0x43, 0x93) });
            spectrum.GradientStops.Add(new GradientStop { Offset = 0.34, Color = Color.FromArgb(255, 0x74, 0x4D, 0xA9) });
            spectrum.GradientStops.Add(new GradientStop { Offset = 0.68, Color = Color.FromArgb(255, 0x00, 0x78, 0xD4) });
            spectrum.GradientStops.Add(new GradientStop { Offset = 1.00, Color = Color.FromArgb(255, 0x00, 0xA8, 0x96) });
            fill = spectrum;
            tooltip = label;
        }

        var inner = new Grid
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = fill
        };

        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["ColorSwatchButton"],
            Content = inner,
            Flyout = flyout
        };
        if (activeCustomColor is { } selectedCustom)
        {
            btn.BorderThickness = new Thickness(2);
            btn.BorderBrush = new SolidColorBrush(ToWinColor(selectedCustom));
        }
        ToolTipService.SetToolTip(btn, tooltip);
        AutomationProperties.SetName(btn, label);
        return btn;
    }

    private Button BuildColorSwatch(RgbColor color, string label, bool isSelected, Action onClick)
    {
        Color winColor = ToWinColor(color);

        var inner = new Grid
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(winColor)
        };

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

    private void RenderUpdatesSettings()
    {
        bool compact = layoutTier.IsCompactWidth;

        // 1. Live Update Status & Manual Action Card
        string statusTitle;
        string statusSubtitle;
        string actionLabel;
        bool accentAction = false;
        bool actionEnabled = !checkingUpdates;

        if (backgroundDownloading && downloadingVersion != null)
        {
            statusTitle = Loc.Get("DownloadingUpdate");
            statusSubtitle = $"{AppMetadata.Name} {downloadingVersion}";
            actionLabel = Loc.Get("Downloading");
            actionEnabled = false;
        }
        else if (readyUpdate is { } staged)
        {
            statusTitle = Loc.Get("UpdateReady", staged.Version);
            bool nextLaunch = UpdateService.Installed && UpdateService.AutoInstall(settings);
            statusSubtitle = nextLaunch
                ? Loc.Get("UpdateNextLaunch")
                : Loc.Get("UpdateReadyManualHint");
            actionLabel = Loc.Get("InstallUpdate");
            accentAction = true;
            actionEnabled = !checkingUpdates;
        }
        else if (checkingUpdates)
        {
            statusTitle = Loc.Get("Checking");
            statusSubtitle = Loc.Get("UpdateStatusCurrent", AppMetadata.Version);
            actionLabel = Loc.Get("Checking");
            actionEnabled = false;
        }
        else
        {
            statusTitle = Loc.Get("UpdateStatusCurrent", AppMetadata.Version);
            statusSubtitle = UpdateService.Installed
                ? Loc.Get("UpdateModeInstalled")
                : Loc.Get("UpdateModePortable");
            actionLabel = Loc.Get("CheckForUpdates");
        }

        UIElement actionLeading = checkingUpdates && !backgroundDownloading
            ? new Grid
            {
                Width = 18,
                Height = 18,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new ProgressRing
                    {
                        Width = 16,
                        Height = 16,
                        MinWidth = 16,
                        MinHeight = 16,
                        IsActive = true,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
            : new FontIcon { Glyph = (readyUpdate != null || backgroundDownloading) ? "\uE896" : "\uE895", FontSize = 13.5 };
        var actionBtn = new Button
        {
            Style = (Style)Application.Current.Resources[accentAction ? "Action" : "Choice"],
            Padding = compact ? new Thickness(12, 6, 12, 6) : new Thickness(14, 7, 14, 7),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = actionEnabled,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    actionLeading,
                    new TextBlock { Text = actionLabel, FontSize = 13 }
                }
            }
        };
        actionBtn.Click += async (_, _) => await CheckUpdatesManuallyAsync();

        var statusCardContent = new StackPanel { Spacing = 10 };
        var headerText = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        headerText.Children.Add(new TextBlock { Text = statusTitle, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        headerText.Children.Add(new TextBlock { Text = statusSubtitle, Style = (Style)Application.Current.Resources["Hint"] });

        var topGrid = new Grid { ColumnSpacing = compact ? 12 : 16 };
        topGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(actionBtn, 1);
        topGrid.Children.Add(headerText);
        topGrid.Children.Add(actionBtn);
        statusCardContent.Children.Add(topGrid);

        if (backgroundDownloading && downloadingVersion != null)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = downloadTotal <= 0 };
            var label = new TextBlock { Style = (Style)Application.Current.Resources["Hint"] };
            updatesCardProgressBar = bar;
            updatesCardProgressLabel = label;
            UpdateLiveDownloadProgress();
            statusCardContent.Children.Add(bar);
            statusCardContent.Children.Add(label);
        }

        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = SettingsCardPadding(),
            Child = statusCardContent
        });

        // 2. Cascading automatic update toggles
        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("CheckForUpdatesOnStartupTitle"),
            Loc.Get("CheckForUpdatesOnStartupDesc"),
            settings.CheckForUpdatesOnStartup,
            on =>
            {
                SaveSettings(settings with { CheckForUpdatesOnStartup = on });
                ConfigureUpdates();
                RenderSettingsPage(animate: false, back: false);
            }));

        bool autoDownloadEnabled = settings.CheckForUpdatesOnStartup;
        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("AutoDownloadUpdatesTitle"),
            Loc.Get("AutoDownloadUpdatesDesc"),
            settings.AutoDownloadUpdates,
            on =>
            {
                SaveSettings(settings with { AutoDownloadUpdates = on });
                ConfigureUpdates();
                RenderSettingsPage(animate: false, back: false);
            },
            isEnabled: autoDownloadEnabled));

        bool autoInstallEnabled = settings.CheckForUpdatesOnStartup && settings.AutoDownloadUpdates;
        SettingsCards.Children.Add(ToggleCard(
            Loc.Get("InstallUpdatesOnLaunchTitle"),
            Loc.Get("InstallUpdatesOnLaunchDesc"),
            settings.InstallUpdatesOnLaunch,
            on =>
            {
                SaveSettings(settings with { InstallUpdatesOnLaunch = on });
                RenderSettingsPage(animate: false, back: false);
            },
            isEnabled: autoInstallEnabled));
    }

    private void RenderAboutSettings()
    {
        bool compact = layoutTier.IsCompactWidth;
        double logoSize = compact ? 52 : 60;

        // 1. Clean centered brand hero
        var hero = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, compact ? 4 : 8, 0, compact ? 12 : 16)
        };
        hero.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/ClutchLogo.png")),
            Width = logoSize,
            Height = logoSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        });

        hero.Children.Add(new TextBlock
        {
            Text = "Clutch",
            FontSize = compact ? 20 : 22,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        hero.Children.Add(BuildAboutVersionPill());

        hero.Children.Add(new TextBlock
        {
            Text = Loc.Get("AboutTagline"),
            Style = (Style)Application.Current.Resources["Hint"],
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = compact ? 340 : 420
        });

        var heroActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        heroActions.Children.Add(AboutLinkButton("\uE774", Loc.Get("AboutGitHub"), () => OpenShellTarget(AppMetadata.RepoUrl)));
        heroActions.Children.Add(AboutLinkButton("\uE939", Loc.Get("AboutReportIssue"), () => OpenShellTarget(AppMetadata.IssuesUrl)));
        hero.Children.Add(heroActions);
        SettingsCards.Children.Add(hero);

        // 2. Settings & translations folder card (preserved as-is)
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
                Loc.PrepareUserDirectory();
                OpenShellTarget(Preferences.SettingsDirectory);
            }
            catch (Exception ex) { ShowError(ex); }
        };
        SettingsCards.Children.Add(ControlCard(
            Loc.Get("AboutSettingsFolder"),
            Loc.Get("AboutSettingsFolderDesc"),
            openSettingsBtn,
            stackInCompact: true));

        // 3. Compact session & legal card
        var detailsStack = new StackPanel();
        detailsStack.Children.Add(AboutSessionRow(
            Loc.Get("AboutSessionName"),
            Loc.Get("AboutSessionNameDesc"),
            sessionDeviceName ?? "—"));
        detailsStack.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Style = (Style)Application.Current.Resources["DividerLine"] });
        detailsStack.Children.Add(AboutActionRow("\uE72E", Loc.Get("AboutLicense"), () =>
        {
            string licensePath = Path.Combine(AppContext.BaseDirectory, "LICENSE");
            OpenShellTarget(File.Exists(licensePath) ? licensePath : AppMetadata.LicenseUrl);
        }));
        detailsStack.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Style = (Style)Application.Current.Resources["DividerLine"] });
        detailsStack.Children.Add(AboutActionRow("\uE8A5", Loc.Get("AboutThirdPartyNotices"), () =>
        {
            string noticesPath = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
            if (File.Exists(noticesPath)) OpenShellTarget(noticesPath);
            else Message(Loc.Get("AboutNoticesMissing"), InfoBarSeverity.Informational);
        }));

        SettingsCards.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Padding = new Thickness(0),
            Child = detailsStack
        });

        // 4. Quiet centered credits footer
        SettingsCards.Children.Add(new TextBlock
        {
            Text = Loc.Get("AboutCreditsBody"),
            Style = (Style)Application.Current.Resources["Hint"],
            FontSize = 11.5,
            Opacity = 0.85,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 440,
            Margin = new Thickness(8, 12, 8, 4)
        });
    }

    private Grid AboutSessionRow(string label, string subtitle, string value)
    {
        bool compact = layoutTier.IsCompactWidth;
        var grid = new Grid
        {
            Padding = compact ? new Thickness(14, 11, 14, 11) : new Thickness(18, 13, 18, 13),
            ColumnSpacing = 12,
            RowSpacing = 6
        };

        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        left.Children.Add(new TextBlock { Text = subtitle, Style = (Style)Application.Current.Resources["Hint"] });

        var badge = new Border
        {
            Style = (Style)Application.Current.Resources["PillBadge"],
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            Child = new TextBlock
            {
                Text = value,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 12,
                Style = (Style)Application.Current.Resources["SecondaryText"],
                IsTextSelectionEnabled = true
            }
        };

        if (compact)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(badge, 1);
        }
        else
        {
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(badge, 1);
        }

        grid.Children.Add(left);
        grid.Children.Add(badge);
        return grid;
    }

    private Button AboutActionRow(string glyph, string label, Action onClick)
    {
        bool compact = layoutTier.IsCompactWidth;
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryIcon"]
        };
        var title = new MarqueeText
        {
            Text = label,
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var external = new FontIcon
        {
            Glyph = "\uE8A7",
            FontSize = 11,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryIcon"]
        };

        Grid.SetColumn(title, 1);
        Grid.SetColumn(external, 2);
        grid.Children.Add(icon);
        grid.Children.Add(title);
        grid.Children.Add(external);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(4),
            Padding = compact ? new Thickness(10, 9, 10, 9) : new Thickness(14, 10, 14, 10),
            Content = grid
        };
        btn.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex) { ShowError(ex); }
        };
        return btn;
    }

    private Button BuildAboutVersionPill()
    {
        var mono = new FontFamily("Cascadia Mono, Consolas, monospace");
        var accentBrush = new SolidColorBrush(liveAccentColor);
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new TextBlock
        {
            Text = $"v{AppMetadata.Version}",
            FontFamily = mono,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryText"]
        });

        var pill = new Button
        {
            Style = (Style)Application.Current.Resources["VersionPillButton"],
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 2),
            Content = content
        };

        if (backgroundDownloading && downloadingVersion != null)
        {
            double pct = downloadTotal > 0 ? Math.Clamp(100.0 * downloadBytes / downloadTotal, 0, 100) : 0;
            var pctLabel = new TextBlock
            {
                Text = $"{Math.Round(pct):0}%",
                FontFamily = mono,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            aboutVersionPillProgressLabel = pctLabel;
            content.Children.Add(new FontIcon
            {
                Glyph = "\uE896",
                FontSize = 10.5,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(pctLabel);
            pill.Background = new SolidColorBrush(WithAlpha(accentColor, isLightTheme ? (byte)0x16 : (byte)0x22));
            pill.BorderBrush = new SolidColorBrush(WithAlpha(liveAccentColor, isLightTheme ? (byte)0x40 : (byte)0x4A));
            string tip = $"{Loc.Get("DownloadingUpdate")} ({AppMetadata.Name} {downloadingVersion})";
            ToolTipService.SetToolTip(pill, tip);
            AutomationProperties.SetName(pill, tip);
            pill.Click += (_, _) => NavigateSettings(SettingsRoute.Updates);
        }
        else if (readyUpdate is { } staged)
        {
            content.Children.Add(new TextBlock
            {
                Text = "→",
                FontSize = 11,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(new TextBlock
            {
                Text = $"v{staged.Version}",
                FontFamily = mono,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(new FontIcon
            {
                Glyph = "\uE896",
                FontSize = 10.5,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            pill.Background = new SolidColorBrush(WithAlpha(accentColor, isLightTheme ? (byte)0x16 : (byte)0x22));
            pill.BorderBrush = new SolidColorBrush(WithAlpha(liveAccentColor, isLightTheme ? (byte)0x40 : (byte)0x4A));
            string tip = $"{Loc.Get("UpdateReady", staged.Version)} — {Loc.Get("InstallUpdate")}";
            ToolTipService.SetToolTip(pill, tip);
            AutomationProperties.SetName(pill, tip);
            pill.Click += async (_, _) => await InstallReadyUpdateAsync();
        }
        else if (checkingUpdates)
        {
            content.Children.Add(new TextBlock
            {
                Text = "·",
                FontSize = 11,
                Opacity = 0.6,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["SecondaryText"]
            });
            content.Children.Add(new TextBlock
            {
                Text = Loc.Get("Checking"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["SecondaryText"]
            });
            pill.IsEnabled = false;
            ToolTipService.SetToolTip(pill, Loc.Get("Checking"));
            AutomationProperties.SetName(pill, Loc.Get("Checking"));
        }
        else
        {
            ToolTipService.SetToolTip(pill, Loc.Get("CheckForUpdates"));
            AutomationProperties.SetName(pill, $"v{AppMetadata.Version} — {Loc.Get("CheckForUpdates")}");
            pill.Click += async (_, _) => await CheckUpdatesManuallyAsync();
        }

        return pill;
    }

    private Button AboutLinkButton(string glyph, string label, Action onClick)
    {
        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["Choice"],
            Padding = new Thickness(14, 6, 14, 6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 13 },
                    new MarqueeText { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }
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
            case SettingsRoute.Updates:
                crumbs.Add((Loc.Get("SettingsUpdates"), null));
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
            bool suppressPerm = false;
            permPicker.SelectionChanged += async (_, _) =>
            {
                if (suppressPerm || permPicker.SelectedIndex < 0) return;
                string access = Permissions[permPicker.SelectedIndex];
                var existing = settings.For(category);
                if (category == ShareCategory.Drive && access == "readwrite" && existing.Access != "readwrite")
                {
                    permPicker.IsEnabled = false;
                    bool allowed = false;
                    try
                    {
                        allowed = await ConfirmDriveReadWriteAsync();
                    }
                    finally
                    {
                        permPicker.IsEnabled = true;
                    }
                    if (!allowed)
                    {
                        suppressPerm = true;
                        try { permPicker.SelectedIndex = 0; }
                        finally { suppressPerm = false; }
                        return;
                    }
                }
                var updated = settings.For(category) with { Access = access };
                SaveSettings(settings.WithCategory(category, updated));
                if (!permPicker.IsLoaded && SettingsView.Visibility == Visibility.Visible && settingsRoute == SettingsRoute.Category)
                    RenderSettingsPage(animate: false, back: false);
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

    private Thickness SettingsCardPadding() => layoutTier.IsCompactWidth
        ? new Thickness(14, 11, 14, 11)
        : new Thickness(18, 14, 18, 14);

    private Button NavCard(string glyph, string title, string? description, Action onClick)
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
        if (!string.IsNullOrEmpty(description))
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
        if (string.IsNullOrEmpty(description))
            button.MinHeight = compact ? 52 : 56;
        button.Click += (_, _) => onClick();
        return button;
    }

    private Border ToggleCard(string title, string description, bool initial, Action<bool> onChanged, bool isEnabled = true) =>
        AsyncToggleCard(title, description, initial, on => { onChanged(on); return Task.CompletedTask; }, isEnabled);

    private Border AsyncToggleCard(string title, string description, bool initial, Func<bool, Task> onChanged, bool isEnabled = true) =>
        AsyncToggleCard(title, description, initial, async on => { await onChanged(on); return true; }, isEnabled);

    private Border AsyncToggleCard(string title, string description, bool initial, Func<bool, Task<bool>> onChanged, bool isEnabled = true)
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
            IsEnabled = isEnabled,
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
                toggle.IsEnabled = isEnabled;
            }
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(state);
        right.Children.Add(toggle);
        var card = ControlCard(title, description, right);
        if (!isEnabled)
            card.Opacity = 0.55;
        return card;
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
