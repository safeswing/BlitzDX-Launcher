using System;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace App1;

public sealed partial class GeneralSettingsPage : UserControl
{
    private WindowId _windowId;
    private Func<string?, string, bool>? _save;
    private Action? _deleteLauncherData;
    private string _installRootPath = string.Empty;
    private bool _initializing;

    public GeneralSettingsPage()
    {
        InitializeComponent();
    }

    public void Initialize(
        string installRootPath,
        string updateChannel,
        WindowId windowId,
        Func<string?, string, bool> save,
        Action deleteLauncherData)
    {
        _windowId = windowId;
        _save = save;
        _deleteLauncherData = deleteLauncherData;
        _installRootPath = installRootPath;
        InstallPathText.Text = string.IsNullOrWhiteSpace(installRootPath)
            ? "No writable default folder was found. Choose a folder before downloading a release."
            : installRootPath;

        _initializing = true;
        UpdateChannelComboBox.SelectedIndex = updateChannel switch
        {
            "Beta" => 1,
            "Alpha" => 2,
            "All" => 3,
            _ => 0
        };
        _initializing = false;
    }

    public void SetInstallRootPath(string path)
    {
        _installRootPath = path;
        InstallPathText.Text = path;
    }

    public void ResetAfterLauncherDataDeleted()
    {
        _initializing = true;
        _installRootPath = string.Empty;
        InstallPathText.Text = "No writable default folder was found. Choose a folder before downloading a release.";
        UpdateChannelComboBox.SelectedIndex = 0;
        _initializing = false;
        GeneralStatusText.Text = "Launcher data deleted.";
    }

    private async void ChangeInstallPathButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker(_windowId)
            {
                CommitButtonText = "Use install folder",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List
            };
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }

            if (_save?.Invoke(folder.Path, GetSelectedChannel()) == true)
            {
                _installRootPath = folder.Path;
                InstallPathText.Text = _installRootPath;
                GeneralStatusText.Text = "New installs will use this folder.";
            }
            else
            {
                GeneralStatusText.Text = "BlitzX Hub couldn't write to that folder. Choose a folder you can access.";
            }
        }
        catch (Exception ex)
        {
            GeneralStatusText.Text = $"Couldn't choose that folder: {ex.Message}";
        }
    }

    private void UpdateChannelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _save is null)
        {
            return;
        }

        if (_save(_installRootPath, GetSelectedChannel()))
        {
            GeneralStatusText.Text = "Update channel saved.";
        }
    }

    private async void DeleteLauncherDataButton_Click(object sender, RoutedEventArgs e)
    {
        var confirmation = new ContentDialog
        {
            Title = "Delete Launcher Data?",
            Content = "This removes saved settings, cached sign-in, and custom fonts. Installed BlitzDX versions will stay in place.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await confirmation.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            _deleteLauncherData?.Invoke();
            GeneralStatusText.Text = "Launcher data deleted.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GeneralStatusText.Text = $"Couldn't delete launcher data: {ex.Message}";
        }
    }

    private string GetSelectedChannel()
    {
        return UpdateChannelComboBox.SelectedIndex switch
        {
            1 => "Beta",
            2 => "Alpha",
            3 => "All",
            _ => "Stable"
        };
    }
}
