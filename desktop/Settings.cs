using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Clutch;

/// <summary>
/// Clean, pill-free clickable breadcrumb segment that subtly darkens on hover
/// and never turns permanently white.
/// </summary>
internal sealed class BreadcrumbLink : ContentControl
{
    private readonly Action onClick;
    private readonly TextBlock label;

    public BreadcrumbLink(string text, Action onClick)
    {
        this.onClick = onClick;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        AutomationProperties.SetName(this, text);

        label = new TextBlock
        {
            Text = text,
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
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
            label.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
            label.Opacity = 1.0;
        }
        else if (isLight)
        {
            label.Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
            label.Opacity = pressed ? 0.72 : 0.90;
        }
        else
        {
            label.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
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
        Network,
        Defaults,
        Category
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

    private async Task OpenSettingsNetwork()
    {
        cachedNetworks = await host.Send<Network[]>(new { op = "networks" });
        settingsRoute = SettingsRoute.Network;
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
                    "General",
                    "Windows 11 File Explorer menu and Turbo mode behavior.",
                    () => NavigateSettings(SettingsRoute.General)));
                SettingsCards.Children.Add(NavCard(
                    "\uE774",
                    "Network",
                    "Choose the default network adapter used for new links.",
                    async () => await Run(OpenSettingsNetwork)));
                SettingsCards.Children.Add(NavCard(
                    "\uE72D",
                    "Sharing defaults",
                    "Configure default expiration, permissions, password, and LocalSend by category.",
                    () => NavigateSettings(SettingsRoute.Defaults)));
                break;

            case SettingsRoute.General:
                SettingsCards.Children.Add(AsyncToggleCard(
                    "File Explorer menu",
                    "Add “Share with Clutch” to the Windows 11 context menu for single and multi-selected files, folders, and drives.",
                    ExplorerMenu.Enabled,
                    async on =>
                    {
                        string status = await ExplorerMenu.SetEnabledAsync(on);
                        Message(status);
                    }));
                SettingsCards.Children.Add(ToggleCard(
                    "Turbo mode",
                    "Share from File Explorer and copy the link immediately using category defaults. Drives always ask first.",
                    settings.Turbo,
                    on =>
                    {
                        SaveSettings(settings with { Turbo = on });
                        Message(on ? "Turbo mode enabled" : "Turbo mode disabled");
                    }));
                break;

            case SettingsRoute.Network:
                var networkPicker = new ComboBox { Width = 230, VerticalAlignment = VerticalAlignment.Center };
                networkPicker.ItemsSource = cachedNetworks;
                networkPicker.SelectedItem = cachedNetworks.FirstOrDefault(n => n.Ip == settings.Ip)
                    ?? cachedNetworks.FirstOrDefault();
                networkPicker.SelectionChanged += (_, _) =>
                {
                    if (networkPicker.SelectedItem is Network net && net.Ip != settings.Ip)
                    {
                        SaveSettings(settings with { Ip = net.Ip });
                        Message($"Default network set to {net.Name}");
                    }
                };
                SettingsCards.Children.Add(ControlCard(
                    "Default connection",
                    "Preferred local IPv4 adapter when creating a new share link.",
                    networkPicker));
                SettingsCards.Children.Add(CautionCard(
                    "Local network transfer",
                    "Only share on Wi-Fi or Ethernet you trust. Browser links use unencrypted HTTP, and shares stay active only while Clutch is open."));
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
        }
        if (animate) AnimateEnter(SettingsView, back);
    }

    private void UpdateSettingsHero()
    {
        var crumbs = new List<(string Label, Action? Click)>
        {
            ("Settings", settingsRoute == SettingsRoute.Root ? null : () => NavigateSettings(SettingsRoute.Root, back: true))
        };
        switch (settingsRoute)
        {
            case SettingsRoute.General:
                crumbs.Add(("General", null));
                break;
            case SettingsRoute.Network:
                crumbs.Add(("Network", null));
                break;
            case SettingsRoute.Defaults:
                crumbs.Add(("Sharing defaults", null));
                break;
            case SettingsRoute.Category:
                crumbs.Add(("Sharing defaults", () => NavigateSettings(SettingsRoute.Defaults, back: true)));
                crumbs.Add((ShareCategories.Title(settingsCategory), null));
                break;
        }
        SetHero(crumbs, showBack: true);
    }

    private void RenderCategoryDefaults(ShareCategory category)
    {
        var current = settings.For(category);
        bool allowWrite = ShareCategories.SupportsWrite(category);
        bool allowLocalSend = ShareCategories.SupportsLocalSend(category);

        int durationIndex = Array.IndexOf(Durations, current.Minutes);
        var expiryPicker = new ComboBox
        {
            Width = 170,
            VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = Labels,
            SelectedIndex = durationIndex < 0 ? 3 : durationIndex
        };
        expiryPicker.SelectionChanged += (_, _) =>
        {
            if (expiryPicker.SelectedIndex < 0 || expiryPicker.SelectedIndex >= Durations.Length) return;
            var updated = settings.For(category) with { Minutes = Durations[expiryPicker.SelectedIndex] };
            SaveSettings(settings.WithCategory(category, updated));
        };
        SettingsCards.Children.Add(ControlCard(
            "Expires in",
            $"Default lifetime before shared {ShareCategories.Title(category).ToLowerInvariant()} expire.",
            expiryPicker));

        if (allowWrite)
        {
            var permPicker = new ComboBox
            {
                Width = 170,
                VerticalAlignment = VerticalAlignment.Center,
                ItemsSource = PermissionLabels,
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
                "Permissions",
                "Read lets recipients browse, preview, and download. Read & write also allows uploads, edits, and deletes.",
                permPicker));
        }

        SettingsCards.Children.Add(ToggleCard(
            "Require temporary password",
            "Generate a one-time password in addition to the private link.",
            current.Protect,
            on =>
            {
                var updated = settings.For(category) with { Protect = on };
                SaveSettings(settings.WithCategory(category, updated));
            }));

        if (allowLocalSend)
        {
            SettingsCards.Children.Add(ToggleCard(
                "Enable LocalSend by default",
                "Discover and send directly to nearby iPhone, Android, Mac, or PC devices running LocalSend.",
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
        int idx = Array.IndexOf(Durations, value.Minutes);
        string dur = idx >= 0 ? Labels[idx] : $"{value.Minutes} min";
        string extras = (value.Protect ? " · Password" : "") + (value.LocalSend ? " · LocalSend" : "");
        if (!ShareCategories.SupportsWrite(category))
            return $"{dur}{extras}";
        string perm = value.Access == "readwrite" ? "Read & write" : "Read";
        return $"{dur} · {perm}{extras}";
    }

    private static Button NavCard(string glyph, string title, string description, Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 16 };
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
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };

        Grid.SetColumn(text, 1);
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(chevron);

        var button = new Button
        {
            Style = (Style)Application.Current.Resources["SettingsNavButton"],
            Content = grid
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private Border ToggleCard(string title, string description, bool initial, Action<bool> onChanged) =>
        AsyncToggleCard(title, description, initial, on => { onChanged(on); return Task.CompletedTask; });

    private Border AsyncToggleCard(string title, string description, bool initial, Func<bool, Task> onChanged)
    {
        var state = new TextBlock
        {
            Text = initial ? "On" : "Off",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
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
            state.Text = next ? "On" : "Off";
            toggle.IsEnabled = false;
            try
            {
                await onChanged(next);
            }
            catch (Exception ex)
            {
                suppress = true;
                toggle.IsOn = !next;
                state.Text = toggle.IsOn ? "On" : "Off";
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

    private static Border ControlCard(string title, string description, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = description, Style = (Style)Application.Current.Resources["Hint"] });

        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);

        return new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Child = grid
        };
    }

    private static Border CautionCard(string title, string description)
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
            Foreground = (Brush)Application.Current.Resources["CautionIconBrush"]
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
            Child = grid
        };
    }
}
