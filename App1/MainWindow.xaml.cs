using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace App1;

public sealed partial class MainWindow : Window
{
    private readonly GitHubReleaseService _releaseService = new();
    private readonly ObservableCollection<GitHubRelease> _visibleReleases = new();
    private readonly ObservableCollection<BlitzDXInstallation> _detectedInstallations = new();

    private IReadOnlyList<GitHubRelease> _allReleases = Array.Empty<GitHubRelease>();
    private BlitzDXInstallation? _selectedInstallation;
    private ReleaseFilter _currentFilter = ReleaseFilter.All;

    public MainWindow()
    {
        InitializeComponent();

        Title = "BlitzX Hub";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ReleaseListView.ItemsSource = _visibleReleases;
        InstallationListView.ItemsSource = _detectedInstallations;
        RootNavigationView.SelectedItem = HomeNavItem;
        RootGrid.Loaded += RootGrid_Loaded;
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        await ScanForInstallationsAsync();
    }

    private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        RootNavigationView.IsPaneOpen = !RootNavigationView.IsPaneOpen;
    }

    private async void RootNavigationView_SelectionChanged(
        NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem selectedItem ||
            selectedItem.Tag is not string destination)
        {
            return;
        }

        switch (destination)
        {
            case "Home":
                ShowHome();
                break;

            case "Releases":
                await ShowReleaseBrowserAsync();
                break;
        }
    }

    private void ShowHome()
    {
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
    }

    private async Task ShowReleaseBrowserAsync(bool forceRefresh = false)
    {
        HomeView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Visible;

        if (_allReleases.Count == 0 || forceRefresh)
        {
            await LoadAllReleasesAsync(forceRefresh);
        }
        else
        {
            ApplyCurrentFilter();
        }
    }

    // Searches common install locations and a shallow section of each fixed drive.
    // Folder names are checked; archives such as ZIP/RAR files are never treated as installs.
    private async Task ScanForInstallationsAsync()
    {
        ShowOnlyHomePanel(SearchingPanel);
        InstallActionsPanel.Visibility = Visibility.Collapsed;
        _selectedInstallation = null;
        InstallActionsColumn.Width = new GridLength(0);
        _detectedInstallations.Clear();

        IReadOnlyList<BlitzDXInstallation> found = await Task.Run(FindBlitzDXInstallations);

        foreach (BlitzDXInstallation installation in found)
        {
            _detectedInstallations.Add(installation);
        }

        if (found.Count == 0)
        {
            NoInstallationTitle.Text = "BlitzDX wasn't found.";
            NoInstallationDescription.Text = "Choose the folder where BlitzDX is installed.";
            ShowOnlyHomePanel(NoInstallationPanel);
            return;
        }

        if (found.Count == 1)
        {
            SelectInstallation(found[0]);
            return;
        }

        MultipleInstallationsDescription.Text = $"Found {found.Count} BlitzDX folders. Select the one you want to use.";
        InstallationListView.Visibility = Visibility.Collapsed;
        UseSelectedInstallationButton.IsEnabled = false;
        ChooseYourselfButton.Visibility = Visibility.Visible;
        ShowOnlyHomePanel(MultipleInstallationsPanel);
    }

    private static IReadOnlyList<BlitzDXInstallation> FindBlitzDXInstallations()
    {
        var roots = new List<(string Path, int MaxDepth)>();
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 5);
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), 5);
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), 4);
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), 4);
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), 4);
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), 3);
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), 3);
        AddRoot(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), 4);
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), 4);

        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.IsReady && drive.DriveType == DriveType.Fixed)
                {
                    AddRoot(roots, drive.RootDirectory.FullName, 2);
                }
            }
        }
        catch (IOException)
        {
            // Common user folders are still searched if drive enumeration is unavailable.
        }
        catch (UnauthorizedAccessException)
        {
            // Common user folders are still searched if drive enumeration is unavailable.
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var foundPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<BlitzDXInstallation>();

        foreach ((string root, int maxDepth) in roots)
        {
            ScanDirectory(root, 0, maxDepth, visited, foundPaths, results);
        }

        return results
            .OrderByDescending(item => item.ParsedVersion ?? new Version(0, 0))
            .ThenByDescending(item => item.LastModifiedUtc)
            .ToArray();
    }

    private static void AddRoot(List<(string Path, int MaxDepth)> roots, string path, int maxDepth)
    {
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) &&
            !roots.Any(root => string.Equals(root.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            roots.Add((path, maxDepth));
        }
    }

    private static void ScanDirectory(
        string currentPath,
        int depth,
        int maxDepth,
        HashSet<string> visited,
        HashSet<string> foundPaths,
        List<BlitzDXInstallation> results)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(currentPath);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return;
        }

        if (!visited.Add(fullPath) || depth > maxDepth)
        {
            return;
        }

        string[] childDirectories;
        try
        {
            childDirectories = Directory.GetDirectories(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string child in childDirectories)
        {
            try
            {
                var info = new DirectoryInfo(child);
                string name = info.Name;

                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (IsBlitzDXFolderName(name))
                {
                    string normalized = Path.GetFullPath(info.FullName);
                    if (foundPaths.Add(normalized))
                    {
                        results.Add(BlitzDXInstallation.FromDirectory(info));
                    }
                    continue;
                }

                if (depth < maxDepth && !ShouldSkipDirectory(name))
                {
                    ScanDirectory(info.FullName, depth + 1, maxDepth, visited, foundPaths, results);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Ignore folders the current user cannot inspect.
            }
        }
    }

    private static bool IsBlitzDXFolderName(string name)
    {
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return name.Contains("BlitzDX", StringComparison.OrdinalIgnoreCase) &&
               !name.Contains("Launcher", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldSkipDirectory(string name)
    {
        return name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("WinSxS", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("AppData", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Packages", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Temp", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
               name.Equals(".git", StringComparison.OrdinalIgnoreCase);
    }

    private void ShowOnlyHomePanel(FrameworkElement panel)
    {
        SearchingPanel.Visibility = Visibility.Collapsed;
        NoInstallationPanel.Visibility = Visibility.Collapsed;
        MultipleInstallationsPanel.Visibility = Visibility.Collapsed;
        InstallationSummaryPanel.Visibility = Visibility.Collapsed;
        UpdatePanel.Visibility = Visibility.Collapsed;
        UninstallPanel.Visibility = Visibility.Collapsed;
        panel.Visibility = Visibility.Visible;
    }

    private void SelectInstallation(BlitzDXInstallation installation)
    {
        _selectedInstallation = installation;
        InstallActionsColumn.Width = new GridLength(320);
        InstallActionsPanel.Visibility = Visibility.Visible;
        InstallationVersionText.Text = installation.VersionLabel;
        InstallationPathText.Text = installation.FolderPath;
        InstallActionsPanel.Visibility = Visibility.Visible;
        ShowOnlyHomePanel(InstallationSummaryPanel);
    }

    private void ChooseYourselfButton_Click(object sender, RoutedEventArgs e)
    {
        InstallationListView.Visibility = Visibility.Visible;
        ChooseYourselfButton.Visibility = Visibility.Collapsed;
        InstallationListView.SelectedItem = null;
        UseSelectedInstallationButton.IsEnabled = false;
    }

    private void InstallationListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UseSelectedInstallationButton.IsEnabled = InstallationListView.SelectedItem is BlitzDXInstallation;
    }

    private void UseSelectedInstallationButton_Click(object sender, RoutedEventArgs e)
    {
        if (InstallationListView.SelectedItem is BlitzDXInstallation installation)
        {
            SelectInstallation(installation);
        }
    }

    private async void BrowseForFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker(AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                CommitButtonText = "Choose folder",
                ViewMode = PickerViewMode.List
            };

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }

            var directory = new DirectoryInfo(folder.Path);
            if (!IsBlitzDXFolderName(directory.Name))
            {
                NoInstallationTitle.Text = "That doesn't look like a BlitzDX folder.";
                NoInstallationDescription.Text = "Choose the actual BlitzDX folder, not its parent directory or a ZIP/RAR archive.";
                ShowOnlyHomePanel(NoInstallationPanel);
                return;
            }

            SelectInstallation(BlitzDXInstallation.FromDirectory(directory));
        }
        catch (Exception ex)
        {
            NoInstallationTitle.Text = "Couldn't open the folder picker.";
            NoInstallationDescription.Text = ex.Message;
            ShowOnlyHomePanel(NoInstallationPanel);
        }
    }

    private void OpenInFileExplorerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedInstallation is null || !Directory.Exists(_selectedInstallation.FolderPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _selectedInstallation.FolderPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            InstallationPathText.Text = $"Couldn't open File Explorer: {ex.Message}";
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedInstallation is null)
        {
            return;
        }

        ShowOnlyHomePanel(UpdatePanel);
        UpdateLoadingRing.IsActive = true;
        UpdateStatusText.Text = "Checking for the latest stable release...";
        LatestStableDetailsPanel.Visibility = Visibility.Collapsed;

        try
        {
            _allReleases = await _releaseService.GetAllReleasesAsync(forceRefresh: true);
            GitHubRelease? latestStable = GitHubReleaseService
                .FilterReleases(_allReleases, ReleaseFilter.Stable)
                .FirstOrDefault();

            if (latestStable is null)
            {
                UpdateStatusText.Text = "No stable release is currently available.";
                return;
            }

            LatestStableName.Text = latestStable.DisplayName;
            LatestStableTag.Text = latestStable.TagName;
            LatestStableDate.Text = latestStable.PublishedLabel;
            LatestStableAsset.Text = latestStable.AssetLabel;
            LatestStableChannelText.Text = latestStable.BadgeLabel;
            LatestStableDetailsPanel.Visibility = Visibility.Visible;
            UpdateStatusText.Text = "Latest stable version found.";
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Couldn't check for updates: {ex.Message}";
        }
        finally
        {
            UpdateLoadingRing.IsActive = false;
        }
    }

    private void RedirectToReleasesButton_Click(object sender, RoutedEventArgs e)
    {
        _currentFilter = ReleaseFilter.Stable;
        UpdateFilterButtonStates();
        RootNavigationView.SelectedItem = ReleasesNavItem;
    }

    private void BackToInstallationButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedInstallation is not null)
        {
            SelectInstallation(_selectedInstallation);
        }
        else
        {
            ShowOnlyHomePanel(NoInstallationPanel);
        }
    }

    private async void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedInstallation is null)
        {
            return;
        }

        string folderPath = _selectedInstallation.FolderPath;
        var dialog = new ContentDialog
        {
            Title = "Uninstall BlitzDX?",
            Content = $"This will permanently delete the selected BlitzDX folder and everything inside it:\n\n{folderPath}",
            PrimaryButtonText = "Uninstall",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        ShowOnlyHomePanel(UninstallPanel);
        InstallActionsPanel.Visibility = Visibility.Collapsed;
        InstallActionsColumn.Width = new GridLength(0);
        UninstallPathText.Text = folderPath;
        UninstallDoneButton.Visibility = Visibility.Collapsed;
        UninstallProgressBar.IsIndeterminate = false;
        UninstallProgressBar.Value = 5;
        UninstallStepCheckText.Text = "● Check installation folder";
        UninstallStepRemoveText.Text = "○ Remove BlitzDX files";
        UninstallStepFinishText.Text = "○ Finish";
        UninstallStageText.Text = "Checking installation folder...";

        try
        {
            if (!IsSafeUninstallTarget(folderPath))
            {
                throw new InvalidOperationException("This folder doesn't pass the BlitzDX uninstall safety check.");
            }

            UninstallStepCheckText.Text = "✓ Installation folder checked";
            UninstallStepRemoveText.Text = "● Removing BlitzDX files";
            UninstallProgressBar.Value = 25;
            UninstallProgressBar.IsIndeterminate = true;
            UninstallStageText.Text = "Removing BlitzDX files...";
            await Task.Run(() => Directory.Delete(folderPath, recursive: true));

            UninstallProgressBar.IsIndeterminate = false;
            UninstallProgressBar.Value = 90;
            UninstallStepRemoveText.Text = "✓ BlitzDX files removed";
            UninstallStepFinishText.Text = "● Finishing";
            UninstallStageText.Text = "Finishing...";
            await Task.Yield();

            UninstallProgressBar.Value = 100;
            UninstallStepFinishText.Text = "✓ Finished";
            UninstallStageText.Text = "Done. BlitzDX has been uninstalled.";
            UninstallPathText.Text = "The selected folder was removed.";
            UninstallDoneButton.Visibility = Visibility.Visible;
            InstallActionsPanel.Visibility = Visibility.Collapsed;
            InstallActionsColumn.Width = new GridLength(0);
            _selectedInstallation = null;
        }
        catch (Exception ex)
        {
            UninstallProgressBar.IsIndeterminate = false;
            UninstallStageText.Text = "Uninstall couldn't be completed.";
            UninstallPathText.Text = ex.Message;
            UninstallDoneButton.Visibility = Visibility.Visible;
            if (_selectedInstallation is not null)
            {
                InstallActionsPanel.Visibility = Visibility.Visible;
                InstallActionsColumn.Width = new GridLength(320);
            }
        }
    }

    private static bool IsSafeUninstallTarget(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string root = Path.GetPathRoot(fullPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? string.Empty;
        string leafName = Path.GetFileName(fullPath);

        if (string.IsNullOrEmpty(leafName) ||
            string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase) ||
            !IsBlitzDXFolderName(leafName))
        {
            return false;
        }

        string appDirectory = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string appPrefix = fullPath + Path.DirectorySeparatorChar;
        if (string.Equals(fullPath, appDirectory, StringComparison.OrdinalIgnoreCase) ||
            appDirectory.StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var info = new DirectoryInfo(fullPath);
        return (info.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    private async void UninstallDoneButton_Click(object sender, RoutedEventArgs e)
    {
        await ScanForInstallationsAsync();
    }

    private async Task LoadAllReleasesAsync(bool forceRefresh)
    {
        ReleaseStatusText.Text = "Loading releases...";
        ReleaseListView.Visibility = Visibility.Visible;
        ReleaseEmptyText.Visibility = Visibility.Collapsed;

        try
        {
            _allReleases = await _releaseService.GetAllReleasesAsync(forceRefresh);
            ApplyCurrentFilter();
        }
        catch (Exception ex)
        {
            _allReleases = Array.Empty<GitHubRelease>();
            _visibleReleases.Clear();
            ReleaseStatusText.Text = $"Couldn't load releases: {ex.Message}";
            ReleaseListView.Visibility = Visibility.Collapsed;
            ReleaseEmptyText.Visibility = Visibility.Visible;
        }
    }

    private void ApplyCurrentFilter()
    {
        List<GitHubRelease> filtered = GitHubReleaseService
            .FilterReleases(_allReleases, _currentFilter)
            .ToList();

        _visibleReleases.Clear();
        foreach (GitHubRelease release in filtered)
        {
            _visibleReleases.Add(release);
        }

        ReleaseStatusText.Text = $"{filtered.Count} release{(filtered.Count == 1 ? string.Empty : "s")}";
        ReleaseListView.Visibility = filtered.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ReleaseEmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFilterButtonStates();
    }

    private void ReleaseFilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string filterTag)
        {
            return;
        }

        _currentFilter = filterTag switch
        {
            "Stable" => ReleaseFilter.Stable,
            "Beta" => ReleaseFilter.Beta,
            "Alpha" => ReleaseFilter.Alpha,
            _ => ReleaseFilter.All
        };

        ApplyCurrentFilter();
    }

    private void UpdateFilterButtonStates()
    {
        AllFilterButton.IsChecked = _currentFilter == ReleaseFilter.All;
        StableFilterButton.IsChecked = _currentFilter == ReleaseFilter.Stable;
        BetaFilterButton.IsChecked = _currentFilter == ReleaseFilter.Beta;
        AlphaFilterButton.IsChecked = _currentFilter == ReleaseFilter.Alpha;
    }

    private async void RefreshReleasesButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowReleaseBrowserAsync(forceRefresh: true);
    }

    private async void ReleaseDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GitHubRelease release } &&
            release.PreferredAsset is GitHubReleaseAsset asset)
        {
            await OpenDownloadAsync(asset.BrowserDownloadUrl);
        }
    }

    private async Task OpenDownloadAsync(string downloadUrl)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            ReleaseStatusText.Text = "The download URL is invalid.";
            return;
        }

        try
        {
            bool opened = await Launcher.LaunchUriAsync(uri);
            ReleaseStatusText.Text = opened ? "Download opened in your browser." : "Windows couldn't open the download link.";
        }
        catch (Exception ex)
        {
            ReleaseStatusText.Text = $"Couldn't open the download: {ex.Message}";
        }
    }
}

public sealed class BlitzDXInstallation
{
    private static readonly Regex VersionPattern = new(
        @"(?i)(?:^|[^a-z0-9])v?(\d+(?:\.\d+){1,3})(?:$|[^a-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CompactVersionPattern = new(
        @"(?i)\b(\d{2})v(\d+)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private BlitzDXInstallation(DirectoryInfo directory)
    {
        FolderName = directory.Name;
        FolderPath = directory.FullName;
        LastModifiedUtc = directory.LastWriteTimeUtc;
        ParsedVersion = ParseVersion(directory.Name);
        VersionLabel = ParsedVersion is null ? "Unknown Version" : $"v{ParsedVersion}";
        ModifiedLabel = $"Modified {LastModifiedUtc.ToLocalTime():MMM d, yyyy}";
    }

    public string FolderName { get; }
    public string FolderPath { get; }
    public string VersionLabel { get; }
    public string ModifiedLabel { get; }
    public DateTime LastModifiedUtc { get; }
    public Version? ParsedVersion { get; }

    public static BlitzDXInstallation FromDirectory(DirectoryInfo directory) => new(directory);

    private static Version? ParseVersion(string folderName)
    {
        Match match = VersionPattern.Match(folderName);
        if (match.Success && Version.TryParse(match.Groups[1].Value, out Version? version))
        {
            return version;
        }

        Match compactMatch = CompactVersionPattern.Match(folderName);
        if (compactMatch.Success &&
            Version.TryParse($"{compactMatch.Groups[1].Value}.{compactMatch.Groups[2].Value}", out version))
        {
            return version;
        }

        return null;
    }
}
