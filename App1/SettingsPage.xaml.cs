using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace App1;

public sealed partial class SettingsPage : UserControl
{
    private string _theme = "Match System";
    private string? _fontUri;
    private string _material = "Mica";
    private double _transparency = 100;
    private string _solidColor = "#202124";
    private string[] _gradientColors = { "#141820", "#1C2838", "#17394A", "#1A202B" };
    private int _gradientAngle = 45;
    private string _gradientStyle = "Linear";
    private string? _accentColor;
    private string? _initialAccentColor;
    private string _installRootPath = string.Empty;
    private WindowId _windowId;
    private Action<string, string?, string, double, string, string[], int, string, string?>? _saveAppearance;
    private Func<string, bool>? _saveInstallRoot;
    private Action<string>? _saveUpdateChannel;
    private Action? _deleteLauncherData;
    private string _updateChannel = "Stable";
    private bool _initialized;

    public event EventHandler? BackRequested;
    public event EventHandler? ContentViewChanged;
    public event Action<FreeSubscriptionSettingsPage, string, string, long>? ProDownloadRequested;

    public void SetInstallRootPath(string path)
    {
        _installRootPath = path;
        if (SettingsContentHost.Content is GeneralSettingsPage page)
        {
            page.SetInstallRootPath(path);
        }
    }

    public void ResetAfterLauncherDataDeleted()
    {
        _theme = "Match System";
        _fontUri = null;
        _material = "Mica";
        _transparency = 100;
        _solidColor = "#202124";
        _gradientColors = DefaultGradientColors();
        _gradientAngle = 45;
        _gradientStyle = "Linear";
        _accentColor = null;
        _initialAccentColor = null;
        _installRootPath = string.Empty;
        _updateChannel = "Stable";

        if (SettingsContentHost.Content is GeneralSettingsPage generalPage)
        {
            generalPage.ResetAfterLauncherDataDeleted();
        }
        else
        {
            ShowGeneral();
        }
    }

    public SettingsPage()
    {
        InitializeComponent();
    }

    public void Initialize(
        string? theme,
        string? fontUri,
        string? material,
        double transparency,
        string? solidColor,
        string[]? gradientColors,
        int gradientAngle,
        string? gradientStyle,
        string? accentColor,
        WindowId windowId,
        Action<string, string?, string, double, string, string[], int, string, string?> saveAppearance,
        string? installRootPath,
        Func<string, bool> saveInstallRoot,
        string? updateChannel,
        Action<string> saveUpdateChannel,
        Action deleteLauncherData)
    {
        _theme = string.IsNullOrWhiteSpace(theme) ? "Match System" : theme;
        _fontUri = fontUri;
        _material = material is "Mica" or "Mica Alt" or "Solid color" or "Gradient" ? material : "Mica";
        _transparency = Math.Clamp(transparency, 0, 100);
        _solidColor = string.IsNullOrWhiteSpace(solidColor) ? "#202124" : solidColor;
        _gradientColors = NormalizeGradientColors(gradientColors);
        _gradientAngle = Math.Clamp(gradientAngle, 0, 360);
        _gradientStyle = gradientStyle == "Radial" ? "Radial" : "Linear";
        _accentColor = accentColor;
        _initialAccentColor = accentColor;
        _windowId = windowId;
        _saveAppearance = saveAppearance;
        _installRootPath = installRootPath ?? string.Empty;
        _saveInstallRoot = saveInstallRoot;
        _updateChannel = string.IsNullOrWhiteSpace(updateChannel) ? "Stable" : updateChannel;
        _saveUpdateChannel = saveUpdateChannel;
        _deleteLauncherData = deleteLauncherData;
        _initialized = true;

        SettingsCategoryList.SelectedIndex = 0;
        ShowGeneral();
    }

    private void SettingsCategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || SettingsCategoryList.SelectedItem is not ListViewItem item)
        {
            return;
        }

        if (string.Equals(item.Tag as string, "Appearance", StringComparison.Ordinal))
        {
            ShowAppearance();
        }
        else if (string.Equals(item.Tag as string, "Subscription", StringComparison.Ordinal))
        {
            ShowSubscription();
        }
        else
        {
            ShowGeneral();
        }
    }

    private void ShowGeneral()
    {
        var page = new GeneralSettingsPage();
        page.Initialize(_installRootPath, _updateChannel, _windowId, SaveGeneralSettings, _deleteLauncherData ?? (() => { }));
        SettingsContentHost.Content = page;
        ContentViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool SaveGeneralSettings(string? installRootPath, string updateChannel)
    {
        if (!string.IsNullOrWhiteSpace(installRootPath) &&
            !string.Equals(installRootPath, _installRootPath, StringComparison.OrdinalIgnoreCase) &&
            _saveInstallRoot?.Invoke(installRootPath) != true)
        {
            return false;
        }

        _installRootPath = installRootPath ?? string.Empty;
        _updateChannel = updateChannel;
        _saveUpdateChannel?.Invoke(_updateChannel);
        return true;
    }

    private void ShowAppearance()
    {
        var page = new AppearanceSettingsPage();
        page.Initialize(
            _theme,
            _fontUri,
            _material,
            _transparency,
            _solidColor,
            _gradientColors,
            _gradientAngle,
            _gradientStyle,
            _accentColor,
            _initialAccentColor,
            _windowId,
            OnAppearanceChanged);
        SettingsContentHost.Content = page;
        ContentViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowSubscription()
    {
        var page = new FreeSubscriptionSettingsPage();
        page.DownloadRequested += (source, url, name, size) =>
            ProDownloadRequested?.Invoke(source, url, name, size);
        SettingsContentHost.Content = page;
        ContentViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnAppearanceChanged(
        string theme,
        string? fontUri,
        string material,
        double transparency,
        string solidColor,
        string[] gradientColors,
        int gradientAngle,
        string gradientStyle,
        string? accentColor)
    {
        _theme = theme;
        _fontUri = fontUri;
        _material = material;
        _transparency = transparency;
        _solidColor = solidColor;
        _gradientColors = NormalizeGradientColors(gradientColors);
        _gradientAngle = gradientAngle;
        _gradientStyle = gradientStyle;
        _accentColor = accentColor;
        _saveAppearance?.Invoke(
            _theme,
            _fontUri,
            _material,
            _transparency,
            _solidColor,
            (string[])_gradientColors.Clone(),
            _gradientAngle,
            _gradientStyle,
            _accentColor);
    }

    private static string[] DefaultGradientColors() => new[] { "#141820", "#1C2838", "#17394A", "#1A202B" };

    private static string[] NormalizeGradientColors(string[]? colors)
    {
        string[] normalized = DefaultGradientColors();
        if (colors is null)
        {
            return normalized;
        }

        for (int i = 0; i < Math.Min(colors.Length, normalized.Length); i++)
        {
            normalized[i] = colors[i];
        }
        return normalized;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
    }
}
