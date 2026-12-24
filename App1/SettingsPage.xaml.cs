using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace App1;

public sealed partial class SettingsPage : UserControl
{
    private string _theme = "Match System";
    private string _accent = "Blue";
    private string? _fontUri;
    private WindowId _windowId;
    private Action<string, string, string?>? _saveAppearance;
    private bool _initialized;

    public event EventHandler? BackRequested;
    public event EventHandler? ContentViewChanged;

    public SettingsPage()
    {
        InitializeComponent();
    }

    public void Initialize(
        string? theme,
        string? accent,
        string? fontUri,
        WindowId windowId,
        Action<string, string, string?> saveAppearance)
    {
        _theme = string.IsNullOrWhiteSpace(theme) ? "Match System" : theme;
        _accent = string.IsNullOrWhiteSpace(accent) ? "Blue" : accent;
        _fontUri = fontUri;
        _windowId = windowId;
        _saveAppearance = saveAppearance;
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
        SettingsContentHost.Content = new GeneralSettingsPage();
        ContentViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowAppearance()
    {
        var page = new AppearanceSettingsPage();
        page.Initialize(_theme, _accent, _fontUri, _windowId, OnAppearanceChanged);
        SettingsContentHost.Content = page;
        ContentViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnAppearanceChanged(string theme, string accent, string? fontUri)
    {
        _theme = theme;
        _accent = accent;
        _fontUri = fontUri;
        _saveAppearance?.Invoke(_theme, _accent, _fontUri);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
    }
}
