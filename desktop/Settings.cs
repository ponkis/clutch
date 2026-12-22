using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Clutch;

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
        RenderSettingsPage();
        SetPage(SettingsView);
        return Task.CompletedTask;
    }

    private async Task OpenSettingsNetwork()
    {
        cachedNetworks = await host.Send<Network[]>(new { op = "networks" });
        settingsRoute = SettingsRoute.Network;
        RenderSettingsPage();
        SetPage(SettingsView);
    }

    private void NavigateSettings(SettingsRoute route, ShareCategory? category = null)
    {
        settingsRoute = route;
        if (category is { } cat) settingsCategory = cat;
        RenderSettingsPage();
        Scroll.ChangeView(null, 0, null, true);
    }

    private async void SettingsBack_Click(object sender, RoutedEventArgs e)
    {
        switch (settingsRoute)
        {
            case SettingsRoute.Root:
                await Run(ShowHome);
                break;
            case SettingsRoute.Category:
                NavigateSettings(SettingsRoute.Defaults);
                break;
            default:
                NavigateSettings(SettingsRoute.Root);
                break;
        }
    }

    private void RenderSettingsPage()
    {
        RenderBreadcrumbs();
        SettingsCards.Children.Clear();
        switch (settingsRoute)
        {
            case SettingsRoute.Root:
                SettingsCards.Children.Add(NavCard(
                    "\uE713",
                    "General",
                    "File Explorer right-click menu and Turbo mode behavior.",
                    () => NavigateSettings(SettingsRoute.General)));
                SettingsCards.Children.Add(NavCard(
                    "\uE774",
                    "Network",
                    "Choose the default network adapter used for new links.",
                    async () => await Run(OpenSettingsNetwork)));
                SettingsCards.Children.Add(NavCard(
                    "\uE72D",
                    "Sharing defaults",
                    "Configure default expiration, permissions, password, and WebDAV by category.",
                    () => NavigateSettings(SettingsRoute.Defaults)));
                break;

            case SettingsRoute.General:
                SettingsCards.Children.Add(ToggleCard(
                    "File Explorer menu",
                    "Add “Share with Clutch” to Show more options for files, folders, and drives.",
                    ExplorerMenu.Enabled,
                    on =>
                    {
                        ExplorerMenu.SetEnabled(on);
                        Message(on ? "File Explorer menu enabled" : "File Explorer menu disabled");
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
                SettingsCards.Children.Add(InfoCard(
                    "\uE946",
                    "Local HTTP transfer",
                    "Use a trusted private network. HTTP sends links, credentials, and files without encryption. Keep Clutch running while sharing."));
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
    }

    private void RenderCategoryDefaults(ShareCategory category)
    {
        var current = settings.For(category);
        bool allowWriteAndDav = ShareCategories.SupportsWriteAndDav(category);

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

        if (allowWriteAndDav)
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

        if (allowWriteAndDav)
        {
            SettingsCards.Children.Add(ToggleCard(
                "Enable WebDAV by default",
                "Expose a WebDAV address for mounting in Files, Finder, or compatible file managers.",
                current.Dav,
                on =>
                {
                    var updated = settings.For(category) with { Dav = on };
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

    private void RenderBreadcrumbs()
    {
        SettingsBreadcrumbs.Children.Clear();
        var crumbs = new List<(string Label, Action? Click)> { ("Settings", settingsRoute == SettingsRoute.Root ? null : () => NavigateSettings(SettingsRoute.Root)) };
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
                crumbs.Add(("Sharing defaults", () => NavigateSettings(SettingsRoute.Defaults)));
                crumbs.Add((ShareCategories.Title(settingsCategory), null));
                break;
        }

        for (int i = 0; i < crumbs.Count; i++)
        {
            if (i > 0)
            {
                SettingsBreadcrumbs.Children.Add(new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 3, 2, 0),
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                });
            }
            var (label, click) = crumbs[i];
            if (click != null)
            {
                var btn = new Button
                {
                    Content = label,
                    Style = (Style)Application.Current.Resources["BreadcrumbButton"]
                };
                btn.Click += (_, _) => click();
                SettingsBreadcrumbs.Children.Add(btn);
            }
            else
            {
                SettingsBreadcrumbs.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 24,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
        }
    }

    private static string FormatCategorySummary(ShareCategory category, CategoryDefaults value)
    {
        int idx = Array.IndexOf(Durations, value.Minutes);
        string dur = idx >= 0 ? Labels[idx] : $"{value.Minutes} min";
        if (!ShareCategories.SupportsWriteAndDav(category))
            return value.Protect ? $"{dur} · Password" : dur;
        string perm = value.Access == "readwrite" ? "Read & write" : "Read";
        string extras = (value.Protect ? " · Password" : "") + (value.Dav ? " · WebDAV" : "");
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

    private Border ToggleCard(string title, string description, bool initial, Action<bool> onChanged)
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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, title);
        bool suppress = false;
        toggle.Toggled += (_, _) =>
        {
            if (suppress) return;
            state.Text = toggle.IsOn ? "On" : "Off";
            try
            {
                onChanged(toggle.IsOn);
            }
            catch (Exception ex)
            {
                suppress = true;
                toggle.IsOn = !toggle.IsOn;
                state.Text = toggle.IsOn ? "On" : "Off";
                suppress = false;
                ShowError(ex);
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

    private static Border InfoCard(string glyph, string title, string description)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 17,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"]
        };
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        text.Children.Add(new TextBlock { Text = description, Style = (Style)Application.Current.Resources["Hint"] });
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        return new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            Child = grid
        };
    }
}
