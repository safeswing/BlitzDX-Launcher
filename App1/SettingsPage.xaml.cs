using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace App1;

public sealed partial class SettingsPage : UserControl
{
    private string _theme = "Match System";
    private string? _fontUri;
    private string _installRootPath = string.Empty;
    private WindowId _windowId;
    private Action<string, string?>? _saveAppearance;
    private Func<string, bool>? _saveInstallRoot;
    private Action<string>? _saveUpdateChannel;
    private string _updateChannel = "Stable";
    private bool _initialized;

    public event EventHandler? BackRequested;
    public event EventHandler? ContentViewChanged;

    public void SetInstallRootPath(string path)
    {
        _installRootPath = path;
        if (SettingsContentHost.Content is GeneralSettingsPage page)
        {
            page.SetInstallRootPath(path);
        }
    }

    public SettingsPage()
    {
        InitializeComponent();
    }

    public void Initialize(
        string? theme,
        string? fontUri,
        WindowId windowId,
        Action<string, string?> saveAppearance,
        string? installRootPath,
        Func<string, bool> saveInstallRoot,
        string? updateChannel,
        Action<string> saveUpdateChannel)
    {
        _theme = string.IsNullOrWhiteSpace(theme) ? "Match System" : theme;
        _fontUri = fontUri;
        _windowId = windowId;
        _saveAppearance = saveAppearance;
        _installRootPath = installRootPath ?? string.Empty;
        _saveInstallRoot = saveInstallRoot;
        _updateChannel = string.IsNullOrWhiteSpace(updateChannel) ? "Stable" : updateChannel;
        _saveUpdateChannel = saveUpdateChannel;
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
        else
        {
            ShowGeneral();
        }
    }

    private void ShowGeneral()
    {
        var page = new GeneralSettingsPage();
        page.Initialize(_installRootPath, _updateChannel, _windowId, SaveGeneralSettings);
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
        page.Initialize(_theme, _fontUri, _windowId, OnAppearanceChanged);
        SettingsContentHost.Content = page;
        ContentViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnAppearanceChanged(string theme, string? fontUri)
    {
        _theme = theme;
        _fontUri = fontUri;
        _saveAppearance?.Invoke(_theme, _fontUri);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
    }
}
