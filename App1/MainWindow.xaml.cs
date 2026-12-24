using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Networking.Connectivity;
using Windows.System;
using Windows.UI;

namespace App1;

public sealed partial class MainWindow : Window
{
    // Register a GitHub App with Device Flow enabled, then replace this value with its Client ID.
    // The Client ID is public application metadata; never put a client secret in a desktop app.
    private const string GitHubOAuthClientId = "Iv23liBQdkzOfKX8xxAa";
    private const string GitHubApiUserAgent = "BlitzX-Hub/1.0";

    private static readonly HttpClient GitHubAuthHttp = CreateGitHubAuthClient();
    private readonly GitHubReleaseService _releaseService = new();
    private readonly ObservableCollection<GitHubRelease> _visibleReleases = new();
    private readonly ObservableCollection<BlitzDXInstallation> _detectedInstallations = new();
    private readonly LauncherConfig _config = LoadLauncherConfig();

    private IReadOnlyList<GitHubRelease> _allReleases = Array.Empty<GitHubRelease>();
    private BlitzDXInstallation? _selectedInstallation;
    private ReleaseFilter _currentFilter = ReleaseFilter.All;
    private GitHubProfile? _githubProfile;
    private Flyout? _accountFlyout;
    private CancellationTokenSource? _deviceFlowCancellation;

    private static string AppDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlitzX Hub");

    private static string ConfigFilePath => Path.Combine(AppDataDirectory, "config.json");
    private static string EncryptedCredentialPath => Path.Combine(AppDataDirectory, "github.credential");
    private static string DefaultInstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlitzX", "Engine");

    public MainWindow()
    {
        InitializeComponent();

        Title = "BlitzX Hub";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ReleaseListView.ItemsSource = _visibleReleases;
        InstallationCardsList.ItemsSource = _detectedInstallations;
        RootNavigationView.SelectedItem = HomeNavItem;

        SettingsPageControl.Initialize(
            _config.AppearanceTheme,
            _config.AccentColor,
            _config.CustomFontUri,
            AppWindow.Id,
            SaveAppearanceSettings);
        SettingsPageControl.BackRequested += SettingsPageControl_BackRequested;
        SettingsPageControl.ContentViewChanged += (_, _) => ApplySavedAppearance();
        ApplySavedAppearance();

        RestoreCachedGitHubProfile();
        UpdateAccountFooter();

        RootGrid.Loaded += RootGrid_Loaded;
        NetworkInformation.NetworkStatusChanged += NetworkInformation_NetworkStatusChanged;
        Closed += MainWindow_Closed;
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        UpdateNetworkStatus();
        if (NetworkStatusText.Text == "Online")
        {
            if (string.Equals(_config.AuthProvider, "GitHub App", StringComparison.Ordinal))
            {
                _ = RestoreOAuthProfileAsync();
            }
            else if (string.Equals(_config.AuthProvider, "GitHub CLI", StringComparison.Ordinal))
            {
                _ = RestoreGitHubCliProfileAsync();
            }
        }
        await ScanForInstallationsAsync();
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        NetworkInformation.NetworkStatusChanged -= NetworkInformation_NetworkStatusChanged;
        _deviceFlowCancellation?.Cancel();
        _deviceFlowCancellation?.Dispose();
    }

    #region Window shell and connectivity

    private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        RootNavigationView.IsPaneOpen = !RootNavigationView.IsPaneOpen;
    }

    private void NetworkInformation_NetworkStatusChanged(object sender)
    {
        DispatcherQueue.TryEnqueue(UpdateNetworkStatus);
    }

    private void UpdateNetworkStatus()
    {
        bool online = false;
        try
        {
            ConnectionProfile? profile = NetworkInformation.GetInternetConnectionProfile();
            NetworkConnectivityLevel level = profile?.GetNetworkConnectivityLevel() ?? NetworkConnectivityLevel.None;
            online = level == NetworkConnectivityLevel.InternetAccess ||
                     level == NetworkConnectivityLevel.ConstrainedInternetAccess;
        }
        catch (Exception)
        {
            online = false;
        }

        NetworkStatusText.Text = online ? "Online" : "Offline Mode";
        NetworkStatusIcon.Glyph = online ? "\uF385" : "\uF384";
        NetworkStatusIcon.Foreground = new SolidColorBrush(online
            ? Color.FromArgb(255, 91, 190, 135)
            : Color.FromArgb(255, 220, 154, 76));
        ToolTipService.SetToolTip(NetworkStatusIcon, online
            ? "Windows reports internet connectivity."
            : "No internet connection is currently available.");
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
        SettingsView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        RootNavigationView.SelectedItem = HomeNavItem;
    }

    private void ShowSettings()
    {
        _accountFlyout?.Hide();
        HomeView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
        RootNavigationView.SelectedItem = null;
        ApplySavedAppearance();
    }

    private void SettingsPageControl_BackRequested(object? sender, EventArgs e)
    {
        ShowHome();
    }

    private async Task ShowReleaseBrowserAsync(bool forceRefresh = false)
    {
        HomeView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Collapsed;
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

    #endregion

    #region Installation discovery and saved selection

    private async Task ScanForInstallationsAsync()
    {
        ShowOnlyHomePanel(SearchingPanel);
        _selectedInstallation = null;
        _detectedInstallations.Clear();
        DefaultInstallRootText.Text = $"New BlitzDX installations will use: {DefaultInstallRoot}";

        IReadOnlyList<BlitzDXInstallation> found = await Task.Run(FindBlitzDXInstallations);
        var ignored = new HashSet<string>(
            _config.IgnoredInstallPaths ?? new List<string>(),
            StringComparer.OrdinalIgnoreCase);
        var candidates = found
            .Where(item => !ignored.Contains(Path.GetFullPath(item.FolderPath)))
            .ToList();

        // Keep a manually selected installation visible even if it was outside the scan roots.
        if (!string.IsNullOrWhiteSpace(_config.SelectedInstallPath) &&
            Directory.Exists(_config.SelectedInstallPath) &&
            IsValidInstallation(_config.SelectedInstallPath) &&
            !ignored.Contains(Path.GetFullPath(_config.SelectedInstallPath)) &&
            !candidates.Any(item => string.Equals(item.FolderPath, _config.SelectedInstallPath, StringComparison.OrdinalIgnoreCase)))
        {
            candidates.Insert(0, BlitzDXInstallation.FromDirectory(new DirectoryInfo(_config.SelectedInstallPath)));
        }

        _detectedInstallations.Clear();
        foreach (BlitzDXInstallation installation in candidates)
        {
            _detectedInstallations.Add(installation);
        }

        if (_detectedInstallations.Count == 0)
        {
            _config.SelectedInstallPath = null;
            _selectedInstallation = null;
            SaveLauncherConfig();
            NoInstallationTitle.Text = "BlitzDX wasn't found.";
            NoInstallationDescription.Text = "Choose the folder where BlitzDX is installed, or download a release.";
            ShowOnlyHomePanel(NoInstallationPanel);
            return;
        }

        _selectedInstallation = _detectedInstallations.FirstOrDefault(item =>
            string.Equals(item.FolderPath, _config.SelectedInstallPath, StringComparison.OrdinalIgnoreCase));
        if (_selectedInstallation is null && _detectedInstallations.Count == 1)
        {
            _selectedInstallation = _detectedInstallations[0];
            _config.SelectedInstallPath = _selectedInstallation.FolderPath;
            SaveLauncherConfig();
        }

        ShowOnlyHomePanel(InstallationSummaryPanel);
    }

    // Deliberately searches only known locations to a shallow, bounded depth.
    // It never crawls entire drives, and a matching folder name alone is not enough.
    private static IReadOnlyList<BlitzDXInstallation> FindBlitzDXInstallations()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<(string Path, int MaxDepth)>
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), 2),
            (Path.Combine(userProfile, "Downloads"), 1),
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), 1),
            (DefaultInstallRoot, 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BlitzDX"), 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BlitzX"), 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "BlitzDX"), 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "BlitzX"), 1)
        };

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string root, int maxDepth) in roots)
        {
            ScanKnownLocation(root, 0, maxDepth, visited, candidates);
        }

        return candidates
            .Select(path => BlitzDXInstallation.FromDirectory(new DirectoryInfo(path)))
            .OrderByDescending(item => item.ParsedVersion ?? new Version(0, 0))
            .ThenByDescending(item => item.LastModifiedUtc)
            .ToArray();
    }

    private static void ScanKnownLocation(
        string path,
        int depth,
        int maxDepth,
        HashSet<string> visited,
        HashSet<string> candidates)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return;
        }

        if (!visited.Add(normalized))
        {
            return;
        }

        // The known library roots may themselves be redirected, but do not follow
        // nested junctions/symlinks into unrelated trees while scanning.
        if (depth > 0)
        {
            try
            {
                if ((new DirectoryInfo(normalized).Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }

        AddCandidateIfValid(normalized, candidates);
        if (depth >= maxDepth)
        {
            return;
        }

        try
        {
            foreach (string child in Directory.GetDirectories(normalized))
            {
                string name = Path.GetFileName(child);
                if (ShouldSkipDirectory(name))
                {
                    continue;
                }
                ScanKnownLocation(child, depth + 1, maxDepth, visited, candidates);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Continue with the remaining known locations.
        }
    }

    private static bool ShouldSkipDirectory(string name)
    {
        return name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
               name.Equals(".vs", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("packages", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("temp", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("x64", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("x86", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("windows", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddCandidateIfValid(string path, HashSet<string> candidates)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return;
            }

            if (IsValidInstallation(directory.FullName))
            {
                candidates.Add(Path.GetFullPath(directory.FullName));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Ignore inaccessible or malformed paths.
        }
    }

    private static bool IsValidInstallation(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
            var rootInfo = new DirectoryInfo(fullPath);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }

        // A manifest is metadata, not proof by itself. If present, it must identify BlitzDX;
        // all accepted installs must also contain the compiled program and its runtime files.
        string manifestPath = Path.Combine(fullPath, "blitzx-install.json");
        bool manifestValid = !File.Exists(manifestPath);
        if (File.Exists(manifestPath))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                manifestValid = document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("product", out JsonElement product) &&
                    product.ValueKind == JsonValueKind.String &&
                    string.Equals(product.GetString(), "BlitzDX", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                manifestValid = false;
            }
        }

        string[] binaryDirectories =
        {
            fullPath,
            Path.Combine(fullPath, "bin"),
            Path.Combine(fullPath, "bin", "x64"),
            Path.Combine(fullPath, "x64"),
            Path.Combine(fullPath, "bin", "x86"),
            Path.Combine(fullPath, "bin", "Win64")
        };

        string[] existingBinaryDirectories = binaryDirectories.Where(Directory.Exists).ToArray();
        bool editorExists = existingBinaryDirectories.Any(directory =>
            File.Exists(Path.Combine(directory, "blitzide.exe")) ||
            File.Exists(Path.Combine(directory, "BlitzDX.exe")) ||
            File.Exists(Path.Combine(directory, "blitzdx.exe")));
        bool compilerExists = existingBinaryDirectories.Any(directory =>
            File.Exists(Path.Combine(directory, "blitzcc.exe")));
        bool runtimeExists = existingBinaryDirectories.Any(directory =>
            File.Exists(Path.Combine(directory, "runtime.dll")) ||
            File.Exists(Path.Combine(directory, "linker.dll")));

        // Existing BlitzDX distributions are accepted when their editor/compiler and runtime are present.
        return manifestValid && runtimeExists && (editorExists || compilerExists);
    }

    private void ShowOnlyHomePanel(FrameworkElement panel)
    {
        SearchingPanel.Visibility = Visibility.Collapsed;
        NoInstallationPanel.Visibility = Visibility.Collapsed;
        InstallationSummaryPanel.Visibility = Visibility.Collapsed;
        UpdatePanel.Visibility = Visibility.Collapsed;
        panel.Visibility = Visibility.Visible;
    }

    private void SelectInstallation(BlitzDXInstallation installation)
    {
        if (!_detectedInstallations.Any(item =>
                string.Equals(item.FolderPath, installation.FolderPath, StringComparison.OrdinalIgnoreCase)))
        {
            _detectedInstallations.Add(installation);
        }

        _selectedInstallation = installation;
        _config.IgnoredInstallPaths ??= new List<string>();
        _config.IgnoredInstallPaths.RemoveAll(path =>
            string.Equals(path, installation.FolderPath, StringComparison.OrdinalIgnoreCase));
        _config.SelectedInstallPath = installation.FolderPath;
        SaveLauncherConfig();
        ShowOnlyHomePanel(InstallationSummaryPanel);
    }

    private void RemoveInstallationFromHome_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: BlitzDXInstallation installation })
        {
            return;
        }

        string path = Path.GetFullPath(installation.FolderPath);
        _config.IgnoredInstallPaths ??= new List<string>();
        if (!_config.IgnoredInstallPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            _config.IgnoredInstallPaths.Add(path);
        }

        _detectedInstallations.Remove(installation);
        if (_selectedInstallation is not null &&
            string.Equals(_selectedInstallation.FolderPath, path, StringComparison.OrdinalIgnoreCase))
        {
            _selectedInstallation = _detectedInstallations.FirstOrDefault();
            _config.SelectedInstallPath = _selectedInstallation?.FolderPath;
        }

        SaveLauncherConfig();
        if (_detectedInstallations.Count == 0)
        {
            NoInstallationTitle.Text = "No BlitzDX installations are shown.";
            NoInstallationDescription.Text = "The removed folder is still on disk. You can add it again by browsing to it.";
            ShowOnlyHomePanel(NoInstallationPanel);
        }
        else
        {
            ShowOnlyHomePanel(InstallationSummaryPanel);
        }
    }

    private async void BrowseForFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker(AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                CommitButtonText = "Use selected folder",
                ViewMode = PickerViewMode.List
            };

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }

            if (!IsValidInstallation(folder.Path))
            {
                NoInstallationTitle.Text = "That doesn't look like a BlitzDX installation.";
                NoInstallationDescription.Text =
                    "The folder must contain BlitzDX editor files, compiler/runtime binaries, or a BlitzX Hub installation manifest.";
                ShowOnlyHomePanel(NoInstallationPanel);
                return;
            }

            SelectInstallation(BlitzDXInstallation.FromDirectory(new DirectoryInfo(folder.Path)));
        }
        catch (Exception ex)
        {
            NoInstallationTitle.Text = "Couldn't open the folder picker.";
            NoInstallationDescription.Text = ex.Message;
            ShowOnlyHomePanel(NoInstallationPanel);
        }
    }

    private async void ScanAgainButton_Click(object sender, RoutedEventArgs e)
    {
        await ScanForInstallationsAsync();
    }

    private void OpenInFileExplorerButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BlitzDXInstallation installation })
        {
            SelectInstallation(installation);
        }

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
            ShowMessage("Couldn't open File Explorer", ex.Message);
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BlitzDXInstallation installation })
        {
            SelectInstallation(installation);
        }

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
            LatestStableChannelText.Text = "STABLE";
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

    #endregion

    #region Releases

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
            ReleaseStatusText.Text = opened
                ? "Download opened in your browser."
                : "Windows couldn't open the download link.";
        }
        catch (Exception ex)
        {
            ReleaseStatusText.Text = $"Couldn't open the download: {ex.Message}";
        }
    }

    #endregion

    #region Appearance settings

    private void SaveAppearanceSettings(string theme, string accent, string? fontUri)
    {
        _config.AppearanceTheme = theme;
        _config.AccentColor = accent;
        _config.CustomFontUri = fontUri;
        SaveLauncherConfig();
        ApplySavedAppearance();
    }

    private void ApplySavedAppearance()
    {
        RootGrid.RequestedTheme = _config.AppearanceTheme switch
        {
            "Dark" => ElementTheme.Dark,
            "White" => ElementTheme.Light,
            _ => ElementTheme.Default
        };

        ApplyAccentColor(_config.AccentColor);

        if (!string.IsNullOrWhiteSpace(_config.CustomFontUri))
        {
            try
            {
                var fontFamily = new FontFamily(_config.CustomFontUri);
                Application.Current.Resources["ContentControlThemeFontFamily"] = fontFamily;
                Application.Current.Resources["TextControlThemeFontFamily"] = fontFamily;
                ApplyFontToVisualTree(RootGrid, fontFamily);
            }
            catch (Exception)
            {
                // Ignore a missing or invalid custom font and keep the system default.
            }
        }
        else
        {
            // Remove the app-level overrides first, then clear fonts applied directly to
            // existing controls so WinUI's default font resources can take over again.
            Application.Current.Resources.Remove("ContentControlThemeFontFamily");
            Application.Current.Resources.Remove("TextControlThemeFontFamily");
            ClearFontFromVisualTree(RootGrid);
        }
    }

    private void ApplyAccentColor(string? accentName)
    {
        Color accent = (accentName ?? "Blue") switch
        {
            "Green" => Color.FromArgb(255, 22, 163, 74),
            "Yellow" => Color.FromArgb(255, 202, 138, 4),
            "Cyan" => Color.FromArgb(255, 8, 145, 178),
            "Purple" => Color.FromArgb(255, 147, 51, 234),
            _ => Color.FromArgb(255, 0, 120, 212)
        };

        Color white = Color.FromArgb(255, 255, 255, 255);
        Color black = Color.FromArgb(255, 0, 0, 0);
        Color light1 = BlendColor(accent, white, 0.22);
        Color light2 = BlendColor(accent, white, 0.42);
        Color light3 = BlendColor(accent, white, 0.62);
        Color dark1 = BlendColor(accent, black, 0.22);
        Color dark2 = BlendColor(accent, black, 0.42);
        Color dark3 = BlendColor(accent, black, 0.62);
        Color disabled = BlendColor(accent, RootGrid.ActualTheme == ElementTheme.Dark
            ? Color.FromArgb(255, 75, 75, 75)
            : Color.FromArgb(255, 190, 190, 190), 0.55);

        // Accent text uses a stronger shade for readability. Accent-filled controls
        // get a contrasting foreground, rather than inheriting ordinary body text.
        bool lightTheme = RootGrid.ActualTheme == ElementTheme.Light ||
                          RootGrid.RequestedTheme == ElementTheme.Light;
        Color accentText = lightTheme ? dark1 : light1;
        Color textOnAccent = GetRelativeLuminance(accent) > 0.48 ? black : white;

        var accentBrush = new SolidColorBrush(accent);
        var light1Brush = new SolidColorBrush(light1);
        var dark1Brush = new SolidColorBrush(dark1);
        var disabledBrush = new SolidColorBrush(disabled);
        var accentTextBrush = new SolidColorBrush(accentText);
        var textOnAccentBrush = new SolidColorBrush(textOnAccent);

        void SetResource(string key, object value)
        {
            // Application scope makes the palette available to flyouts and every page;
            // window scope ensures local ThemeResource lookups refresh immediately.
            Application.Current.Resources[key] = value;
            RootGrid.Resources[key] = value;
        }

        SetResource("SystemAccentColor", accent);
        SetResource("SystemAccentColorLight1", light1);
        SetResource("SystemAccentColorLight2", light2);
        SetResource("SystemAccentColorLight3", light3);
        SetResource("SystemAccentColorDark1", dark1);
        SetResource("SystemAccentColorDark2", dark2);
        SetResource("SystemAccentColorDark3", dark3);

        SetResource("AccentFillColorDefaultBrush", accentBrush);
        SetResource("AccentFillColorSecondaryBrush", light1Brush);
        SetResource("AccentFillColorTertiaryBrush", dark1Brush);
        SetResource("AccentFillColorDisabledBrush", disabledBrush);
        SetResource("AccentFillColorSelectedTextBackgroundBrush", accentBrush);
        SetResource("AccentTextFillColorPrimaryBrush", accentTextBrush);
        SetResource("AccentTextFillColorSecondaryBrush", accentTextBrush);
        SetResource("AccentTextFillColorTertiaryBrush", dark1Brush);
        SetResource("AccentTextFillColorDisabledBrush", disabledBrush);
        SetResource("TextOnAccentFillColorPrimaryBrush", textOnAccentBrush);
        SetResource("TextOnAccentFillColorSecondaryBrush", textOnAccentBrush);
        SetResource("AccentControlElevationBorderBrush", accentBrush);
        SetResource("SystemControlHighlightAccentBrush", accentBrush);
    }

    private static double GetRelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(color.R)) +
               (0.7152 * Linearize(color.G)) +
               (0.0722 * Linearize(color.B));
    }

    private static Color BlendColor(Color source, Color target, double amount)
    {
        byte Blend(byte a, byte b) => (byte)Math.Clamp(a + ((b - a) * amount), 0, 255);
        return Color.FromArgb(255,
            Blend(source.R, target.R),
            Blend(source.G, target.G),
            Blend(source.B, target.B));
    }

    private static void ApplyFontToVisualTree(DependencyObject root, FontFamily fontFamily)
    {
        if (root is TextBlock textBlock)
        {
            textBlock.FontFamily = fontFamily;
        }
        if (root is Control control)
        {
            control.FontFamily = fontFamily;
        }

        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < children; i++)
        {
            ApplyFontToVisualTree(VisualTreeHelper.GetChild(root, i), fontFamily);
        }
    }

    private static void ClearFontFromVisualTree(DependencyObject root)
    {
        if (root is TextBlock textBlock)
        {
            textBlock.ClearValue(TextBlock.FontFamilyProperty);
        }
        if (root is Control control)
        {
            control.ClearValue(Control.FontFamilyProperty);
        }

        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < children; i++)
        {
            ClearFontFromVisualTree(VisualTreeHelper.GetChild(root, i));
        }
    }

    #endregion

    #region GitHub account menu and authentication

    private void AccountButton_Click(object sender, RoutedEventArgs e)
    {
        _accountFlyout = new Flyout
        {
            Placement = FlyoutPlacementMode.Top,
            Content = _githubProfile is null
                ? BuildSignedOutAccountMenu()
                : BuildSignedInAccountMenu()
        };
        if (!string.IsNullOrWhiteSpace(_config.CustomFontUri))
        {
            try
            {
                if (_accountFlyout.Content is DependencyObject flyoutContent)
                {
                    ApplyFontToVisualTree(flyoutContent, new FontFamily(_config.CustomFontUri));
                }
            }
            catch (Exception)
            {
                // Keep the default font if the saved font is unavailable.
            }
        }
        _accountFlyout.ShowAt(AccountButton);
    }

    private FrameworkElement BuildSignedOutAccountMenu()
    {
        var panel = new StackPanel { Width = 285, Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = "GitHub account",
            FontSize = 17,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Sign in to connect your GitHub profile to BlitzX Hub.",
            TextWrapping = TextWrapping.Wrap
        });

        var signInButton = new Button
        {
            Content = "Sign in with GitHub",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        signInButton.Click += SignInWithGitHubButton_Click;
        panel.Children.Add(signInButton);

        var moreOptionsButton = new Button
        {
            Content = "More options",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        moreOptionsButton.Click += MoreAccountOptionsButton_Click;
        panel.Children.Add(moreOptionsButton);
        return new Border { Padding = new Thickness(14), Child = panel };
    }

    private FrameworkElement BuildMoreAccountOptionsMenu()
    {
        var panel = new StackPanel { Width = 285, Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = "More sign-in options",
            FontSize = 17,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Check for an existing GitHub CLI account. Git alone stores commit identity, not a GitHub sign-in.",
            TextWrapping = TextWrapping.Wrap
        });

        var scanButton = new Button
        {
            Content = "Scan GitHub CLI for accounts",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        scanButton.Click += ScanGitHubCliButton_Click;
        panel.Children.Add(scanButton);

        var backButton = new Button
        {
            Content = "Back",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        backButton.Click += (_, _) =>
        {
            if (_accountFlyout is not null)
            {
                _accountFlyout.Content = BuildSignedOutAccountMenu();
            }
        };
        panel.Children.Add(backButton);
        return new Border { Padding = new Thickness(14), Child = panel };
    }

    private FrameworkElement BuildSignedInAccountMenu()
    {
        var panel = new StackPanel { Width = 285, Spacing = 12 };
        var profileRow = new Grid { ColumnSpacing = 10 };
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var avatar = new PersonPicture
        {
            Width = 44,
            Height = 44,
            DisplayName = _githubProfile?.DisplayName ?? "GitHub user",
            Initials = _githubProfile?.Initials ?? "GH"
        };
        if (!string.IsNullOrWhiteSpace(_githubProfile?.AvatarUrl) &&
            Uri.TryCreate(_githubProfile.AvatarUrl, UriKind.Absolute, out Uri? avatarUri))
        {
            avatar.ProfilePicture = new BitmapImage(avatarUri);
        }

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        nameStack.Children.Add(new TextBlock
        {
            Text = _githubProfile?.DisplayName ?? "GitHub user",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        nameStack.Children.Add(new TextBlock
        {
            Text = $"@{_githubProfile?.Login ?? "unknown"}",
            FontSize = 12
        });
        Grid.SetColumn(nameStack, 1);
        profileRow.Children.Add(avatar);
        profileRow.Children.Add(nameStack);
        panel.Children.Add(profileRow);

        panel.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(0, 3, 0, 3),
            Background = new SolidColorBrush(Color.FromArgb(45, 128, 128, 128))
        });

        var settingsButton = new Button
        {
            Content = "Settings",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        settingsButton.Click += (_, _) => ShowSettings();
        panel.Children.Add(settingsButton);

        var logOutButton = new Button
        {
            Content = "Log out",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        logOutButton.Click += LogOutButton_Click;
        panel.Children.Add(logOutButton);
        return new Border { Padding = new Thickness(14), Child = panel };
    }

    private void UpdateAccountFooter()
    {
        if (_githubProfile is null)
        {
            AccountDisplayName.Text = "Sign in";
            AccountSubText.Text = "GitHub account";
            AccountAvatar.DisplayName = "Not signed in";
            AccountAvatar.Initials = "?";
            AccountAvatar.ProfilePicture = null;
            return;
        }

        AccountDisplayName.Text = _githubProfile.DisplayName;
        AccountSubText.Text = $"@{_githubProfile.Login}";
        AccountAvatar.DisplayName = _githubProfile.DisplayName;
        AccountAvatar.Initials = _githubProfile.Initials;
        AccountAvatar.ProfilePicture = null;
        if (Uri.TryCreate(_githubProfile.AvatarUrl, UriKind.Absolute, out Uri? avatarUri))
        {
            AccountAvatar.ProfilePicture = new BitmapImage(avatarUri);
        }
    }

    private void MoreAccountOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_accountFlyout is not null)
        {
            _accountFlyout.Content = BuildMoreAccountOptionsMenu();
        }
    }

    private async void SignInWithGitHubButton_Click(object sender, RoutedEventArgs e)
    {
        _accountFlyout?.Hide();
        await StartGitHubDeviceFlowAsync();
    }

    private async Task StartGitHubDeviceFlowAsync()
    {
        if (string.IsNullOrWhiteSpace(GitHubOAuthClientId) ||
            GitHubOAuthClientId.StartsWith("REPLACE_", StringComparison.Ordinal))
        {
            await ShowMessageAsync(
                "GitHub sign-in needs one setup step",
                "Register a GitHub App with Device Flow enabled, then put its Client ID in GitHubOAuthClientId near the top of MainWindow.xaml.cs. A client secret must never be embedded in this desktop app. The GitHub CLI sign-in option can be used meanwhile.");
            return;
        }

        try
        {
            using var requestContent = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = GitHubOAuthClientId,
                ["scope"] = "offline_access"
            });
            using HttpResponseMessage response = await GitHubAuthHttp.PostAsync(
                "https://github.com/login/device/code", requestContent);
            string responseText = await response.Content.ReadAsStringAsync();
            response.EnsureSuccessStatusCode();

            using JsonDocument document = JsonDocument.Parse(responseText);
            JsonElement root = document.RootElement;
            var flow = new DeviceFlowState
            {
                DeviceCode = root.GetProperty("device_code").GetString() ?? string.Empty,
                UserCode = root.GetProperty("user_code").GetString() ?? string.Empty,
                VerificationUri = root.GetProperty("verification_uri").GetString() ?? "https://github.com/login/device",
                ExpiresInSeconds = root.GetProperty("expires_in").GetInt32(),
                PollIntervalSeconds = root.TryGetProperty("interval", out JsonElement interval)
                    ? Math.Max(5, interval.GetInt32()) : 5
            };

            await ShowDeviceFlowDialogAsync(flow);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't start GitHub sign-in", ex.Message);
        }
    }

    private async Task ShowDeviceFlowDialogAsync(DeviceFlowState flow)
    {
        _deviceFlowCancellation?.Cancel();
        _deviceFlowCancellation?.Dispose();
        _deviceFlowCancellation = new CancellationTokenSource();

        var statusText = new TextBlock
        {
            Text = "Enter this one-time code on GitHub.",
            TextWrapping = TextWrapping.Wrap
        };
        var codeBox = new TextBox
        {
            Text = flow.UserCode,
            IsReadOnly = true,
            FontSize = 24,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsSpellCheckEnabled = false
        };
        var openGitHubButton = new Button
        {
            Content = "Open GitHub",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        openGitHubButton.Click += async (_, _) =>
        {
            await Launcher.LaunchUriAsync(new Uri(flow.VerificationUri));
        };
        var copyCodeButton = new Button
        {
            Content = "Copy code",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        copyCodeButton.Click += (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(flow.UserCode);
            Clipboard.SetContent(package);
            statusText.Text = "Code copied. Enter it on GitHub, then select Check sign-in.";
        };
        var checkButton = new Button
        {
            Content = "Check sign-in",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var panel = new StackPanel { Width = 340, Spacing = 10 };
        panel.Children.Add(statusText);
        panel.Children.Add(codeBox);
        panel.Children.Add(openGitHubButton);
        panel.Children.Add(copyCodeButton);
        panel.Children.Add(checkButton);

        var dialog = new ContentDialog
        {
            Title = "Sign in to GitHub",
            Content = panel,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };
        dialog.Closed += (_, _) => _deviceFlowCancellation?.Cancel();
        checkButton.Click += async (_, _) =>
        {
            checkButton.IsEnabled = false;
            openGitHubButton.IsEnabled = false;
            copyCodeButton.IsEnabled = false;
            statusText.Text = "Waiting for GitHub authorization...";
            try
            {
                GitHubTokenBundle tokens = await PollDeviceFlowAsync(flow, statusText, _deviceFlowCancellation.Token);
                GitHubProfile profile = await GetGitHubProfileAsync(tokens.AccessToken, _deviceFlowCancellation.Token);
                SaveProtectedCredential(tokens);
                _githubProfile = profile;
                _config.AccountLogin = profile.Login;
                _config.AccountName = profile.Name;
                _config.AccountAvatarUrl = profile.AvatarUrl;
                _config.AuthProvider = "GitHub App";
                SaveLauncherConfig();
                UpdateAccountFooter();
                _accountFlyout?.Hide();
                dialog.Hide();
            }
            catch (OperationCanceledException)
            {
                statusText.Text = "Sign-in was cancelled.";
            }
            catch (Exception ex)
            {
                statusText.Text = ex.Message;
                checkButton.IsEnabled = true;
                openGitHubButton.IsEnabled = true;
                copyCodeButton.IsEnabled = true;
            }
        };

        await dialog.ShowAsync();
    }

    private static async Task<GitHubTokenBundle> PollDeviceFlowAsync(
        DeviceFlowState flow,
        TextBlock statusText,
        CancellationToken cancellationToken)
    {
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddSeconds(flow.ExpiresInSeconds);
        int interval = flow.PollIntervalSeconds;

        while (DateTimeOffset.UtcNow < expiresAt)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), cancellationToken);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = GitHubOAuthClientId,
                ["device_code"] = flow.DeviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
            });
            using HttpResponseMessage response = await GitHubAuthHttp.PostAsync(
                "https://github.com/login/oauth/access_token", content, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;

            if (root.TryGetProperty("access_token", out JsonElement accessTokenElement))
            {
                return new GitHubTokenBundle
                {
                    AccessToken = accessTokenElement.GetString() ?? string.Empty,
                    RefreshToken = root.TryGetProperty("refresh_token", out JsonElement refreshElement)
                        ? refreshElement.GetString() ?? string.Empty : string.Empty,
                    AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(
                        root.TryGetProperty("expires_in", out JsonElement expiresElement) ? expiresElement.GetInt32() : 28800),
                    RefreshTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(
                        root.TryGetProperty("refresh_token_expires_in", out JsonElement refreshExpiresElement)
                            ? refreshExpiresElement.GetInt32() : 0)
                };
            }

            string error = root.TryGetProperty("error", out JsonElement errorElement)
                ? errorElement.GetString() ?? "unknown_error"
                : "unknown_error";

            switch (error)
            {
                case "authorization_pending":
                    statusText.Text = "Waiting for you to approve BlitzX Hub in GitHub...";
                    break;
                case "slow_down":
                    interval += 5;
                    statusText.Text = "GitHub asked us to slow down. Checking again shortly...";
                    break;
                case "expired_token":
                    throw new InvalidOperationException("The device code expired. Start sign-in again.");
                case "access_denied":
                    throw new InvalidOperationException("GitHub sign-in was denied.");
                default:
                    throw new InvalidOperationException($"GitHub sign-in failed: {error}.");
            }
        }

        throw new InvalidOperationException("The GitHub device code expired. Start sign-in again.");
    }

    private static async Task<GitHubProfile> GetGitHubProfileAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd(GitHubApiUserAgent);

        using HttpResponseMessage response = await GitHubAuthHttp.SendAsync(request, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.EnsureSuccessStatusCode();
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;

        return new GitHubProfile
        {
            Login = root.TryGetProperty("login", out JsonElement login) ? login.GetString() ?? string.Empty : string.Empty,
            Name = root.TryGetProperty("name", out JsonElement name) ? name.GetString() ?? string.Empty : string.Empty,
            AvatarUrl = root.TryGetProperty("avatar_url", out JsonElement avatar) ? avatar.GetString() ?? string.Empty : string.Empty
        };
    }

    private async void ScanGitHubCliButton_Click(object sender, RoutedEventArgs e)
    {
        if (_accountFlyout is not null)
        {
            _accountFlyout.Hide();
        }

        try
        {
            GhCommandResult status = await RunGitHubCliAsync("auth", "status", "--active", "--hostname", "github.com");
            if (status.ExitCode != 0)
            {
                await ShowMessageAsync("No active GitHub CLI account", "GitHub CLI is installed, but it doesn't have an active GitHub.com account. Sign in with `gh auth login` and try again.");
                return;
            }

            GhCommandResult user = await RunGitHubCliAsync("api", "user");
            if (user.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(user.StandardError)
                    ? "GitHub CLI couldn't retrieve the signed-in profile."
                    : user.StandardError.Trim());
            }

            using JsonDocument document = JsonDocument.Parse(user.StandardOutput);
            JsonElement root = document.RootElement;
            _githubProfile = new GitHubProfile
            {
                Login = root.TryGetProperty("login", out JsonElement login) ? login.GetString() ?? string.Empty : string.Empty,
                Name = root.TryGetProperty("name", out JsonElement name) ? name.GetString() ?? string.Empty : string.Empty,
                AvatarUrl = root.TryGetProperty("avatar_url", out JsonElement avatar) ? avatar.GetString() ?? string.Empty : string.Empty
            };
            _config.AccountLogin = _githubProfile.Login;
            _config.AccountName = _githubProfile.Name;
            _config.AccountAvatarUrl = _githubProfile.AvatarUrl;
            _config.AuthProvider = "GitHub CLI";
            SaveLauncherConfig();
            UpdateAccountFooter();
            await ShowMessageAsync("GitHub connected", $"Signed in as @{_githubProfile.Login}. BlitzX Hub will use the existing GitHub CLI account.");
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't scan GitHub CLI", ex.Message);
        }
    }

    private static async Task<GhCommandResult> RunGitHubCliAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "gh",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("GitHub CLI couldn't be started.");
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("GitHub CLI (`gh`) wasn't found. Install GitHub CLI or use GitHub App sign-in.");
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("GitHub CLI took too long to respond.");
        }

        await Task.WhenAll(stdoutTask, stderrTask);
        return new GhCommandResult(process.ExitCode, stdoutTask.Result, stderrTask.Result);
    }

    private void RestoreCachedGitHubProfile()
    {
        if (!string.IsNullOrWhiteSpace(_config.AccountLogin))
        {
            _githubProfile = new GitHubProfile
            {
                Login = _config.AccountLogin,
                Name = _config.AccountName ?? string.Empty,
                AvatarUrl = _config.AccountAvatarUrl ?? string.Empty
            };
        }
    }

    private async Task RestoreOAuthProfileAsync()
    {
        if (!string.Equals(_config.AuthProvider, "GitHub App", StringComparison.Ordinal) ||
            !File.Exists(EncryptedCredentialPath))
        {
            return;
        }

        try
        {
            GitHubTokenBundle? tokens = LoadProtectedCredential();
            if (tokens is null || string.IsNullOrWhiteSpace(tokens.AccessToken))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(tokens.RefreshToken) &&
                tokens.AccessTokenExpiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(2))
            {
                tokens = await RefreshGitHubTokenAsync(tokens);
                SaveProtectedCredential(tokens);
            }

            GitHubProfile profile = await GetGitHubProfileAsync(tokens.AccessToken);
            _githubProfile = profile;
            _config.AccountLogin = profile.Login;
            _config.AccountName = profile.Name;
            _config.AccountAvatarUrl = profile.AvatarUrl;
            SaveLauncherConfig();
            UpdateAccountFooter();
        }
        catch (Exception)
        {
            // Keep the last cached profile visible when offline. A later sign-in can replace it.
        }
    }

    private async Task RestoreGitHubCliProfileAsync()
    {
        try
        {
            GhCommandResult status = await RunGitHubCliAsync("auth", "status", "--active", "--hostname", "github.com");
            if (status.ExitCode != 0)
            {
                ClearCachedAccount();
                return;
            }

            GhCommandResult user = await RunGitHubCliAsync("api", "user");
            if (user.ExitCode != 0)
            {
                return;
            }

            using JsonDocument document = JsonDocument.Parse(user.StandardOutput);
            JsonElement root = document.RootElement;
            _githubProfile = new GitHubProfile
            {
                Login = root.TryGetProperty("login", out JsonElement login) ? login.GetString() ?? string.Empty : string.Empty,
                Name = root.TryGetProperty("name", out JsonElement name) ? name.GetString() ?? string.Empty : string.Empty,
                AvatarUrl = root.TryGetProperty("avatar_url", out JsonElement avatar) ? avatar.GetString() ?? string.Empty : string.Empty
            };
            _config.AccountLogin = _githubProfile.Login;
            _config.AccountName = _githubProfile.Name;
            _config.AccountAvatarUrl = _githubProfile.AvatarUrl;
            SaveLauncherConfig();
            UpdateAccountFooter();
        }
        catch (Exception)
        {
            // Keep the cached profile visible when the CLI is temporarily unavailable.
        }
    }

    private void ClearCachedAccount()
    {
        _githubProfile = null;
        _config.AccountLogin = null;
        _config.AccountName = null;
        _config.AccountAvatarUrl = null;
        _config.AuthProvider = null;
        SaveLauncherConfig();
        UpdateAccountFooter();
    }

    private static async Task<GitHubTokenBundle> RefreshGitHubTokenAsync(GitHubTokenBundle current)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = GitHubOAuthClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = current.RefreshToken
        });
        using HttpResponseMessage response = await GitHubAuthHttp.PostAsync(
            "https://github.com/login/oauth/access_token", content);
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("access_token", out JsonElement accessToken))
        {
            throw new InvalidOperationException("GitHub couldn't refresh the sign-in session.");
        }

        return new GitHubTokenBundle
        {
            AccessToken = accessToken.GetString() ?? string.Empty,
            RefreshToken = root.TryGetProperty("refresh_token", out JsonElement refreshToken)
                ? refreshToken.GetString() ?? current.RefreshToken : current.RefreshToken,
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(
                root.TryGetProperty("expires_in", out JsonElement expires) ? expires.GetInt32() : 28800),
            RefreshTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(
                root.TryGetProperty("refresh_token_expires_in", out JsonElement refreshExpires)
                    ? refreshExpires.GetInt32() : Math.Max(0, (int)(current.RefreshTokenExpiresAtUtc - DateTimeOffset.UtcNow).TotalSeconds))
        };
    }

    private async void LogOutButton_Click(object sender, RoutedEventArgs e)
    {
        _githubProfile = null;
        _config.AccountLogin = null;
        _config.AccountName = null;
        _config.AccountAvatarUrl = null;
        _config.AuthProvider = null;
        SaveLauncherConfig();

        try
        {
            if (File.Exists(EncryptedCredentialPath))
            {
                File.Delete(EncryptedCredentialPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ShowMessageAsync("Signed out locally", $"BlitzX Hub couldn't remove the cached credential file: {ex.Message}");
        }

        _accountFlyout?.Hide();
        UpdateAccountFooter();
    }

    #endregion

    #region Configuration and protected credential storage

    private static LauncherConfig LoadLauncherConfig()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                return JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(ConfigFilePath)) ?? new LauncherConfig();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Start with defaults if the settings file is missing or damaged.
        }

        return new LauncherConfig();
    }

    private void SaveLauncherConfig()
    {
        try
        {
            Directory.CreateDirectory(AppDataDirectory);
            string temporaryPath = ConfigFilePath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, ConfigFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ShowMessageAsync("Couldn't save settings", ex.Message);
        }
    }

    private static HttpClient CreateGitHubAuthClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(GitHubApiUserAgent);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private static void SaveProtectedCredential(GitHubTokenBundle tokens)
    {
        Directory.CreateDirectory(AppDataDirectory);
        byte[] plainText = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tokens));
        try
        {
            byte[] protectedBytes = Dpapi.Protect(plainText);
            File.WriteAllBytes(EncryptedCredentialPath, protectedBytes);
            Array.Clear(protectedBytes, 0, protectedBytes.Length);
        }
        finally
        {
            Array.Clear(plainText, 0, plainText.Length);
        }
    }

    private static GitHubTokenBundle? LoadProtectedCredential()
    {
        byte[] protectedBytes = File.ReadAllBytes(EncryptedCredentialPath);
        byte[] plainText = Dpapi.Unprotect(protectedBytes);
        try
        {
            return JsonSerializer.Deserialize<GitHubTokenBundle>(plainText);
        }
        finally
        {
            Array.Clear(plainText, 0, plainText.Length);
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
            CloseButtonText = "OK",
            XamlRoot = RootGrid.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private void ShowMessage(string title, string message)
    {
        _ = ShowMessageAsync(title, message);
    }

    #endregion

    private sealed class LauncherConfig
    {
        public string? SelectedInstallPath { get; set; }
        public string? AccountLogin { get; set; }
        public string? AccountName { get; set; }
        public string? AccountAvatarUrl { get; set; }
        public string? AuthProvider { get; set; }
        public string AppearanceTheme { get; set; } = "Match System";
        public string AccentColor { get; set; } = "Blue";
        public string? CustomFontUri { get; set; }
        public List<string> IgnoredInstallPaths { get; set; } = new();
    }

    private sealed class GitHubProfile
    {
        public string Login { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string AvatarUrl { get; set; } = string.Empty;
        public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Login : Name;
        public string Initials => string.IsNullOrWhiteSpace(DisplayName)
            ? "GH"
            : new string(DisplayName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Take(2).Select(part => char.ToUpperInvariant(part[0])).ToArray());
    }

    private sealed class DeviceFlowState
    {
        public string DeviceCode { get; set; } = string.Empty;
        public string UserCode { get; set; } = string.Empty;
        public string VerificationUri { get; set; } = string.Empty;
        public int ExpiresInSeconds { get; set; }
        public int PollIntervalSeconds { get; set; }
    }

    private sealed class GitHubTokenBundle
    {
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public DateTimeOffset AccessTokenExpiresAtUtc { get; set; }
        public DateTimeOffset RefreshTokenExpiresAtUtc { get; set; }
    }

    private sealed record GhCommandResult(int ExitCode, string StandardOutput, string StandardError);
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
        ParsedVersion = ReadManifestVersion(directory.FullName) ?? ParseVersion(directory.Name);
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

    private static Version? ReadManifestVersion(string folderPath)
    {
        string manifestPath = Path.Combine(folderPath, "blitzx-install.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (document.RootElement.TryGetProperty("version", out JsonElement versionElement) &&
                Version.TryParse(versionElement.GetString(), out Version? version))
            {
                return version;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // The folder name remains a fallback for older installs.
        }

        return null;
    }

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

internal static class Dpapi
{
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("Crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob input,
        string? description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        int flags,
        out DataBlob output);

    [DllImport("Crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob input,
        IntPtr description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        int flags,
        out DataBlob output);

    [DllImport("Kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    public static byte[] Protect(byte[] plainText) => Transform(plainText, protect: true);
    public static byte[] Unprotect(byte[] cipherText) => Transform(cipherText, protect: false);

    private static byte[] Transform(byte[] inputBytes, bool protect)
    {
        IntPtr inputMemory = Marshal.AllocHGlobal(inputBytes.Length);
        Marshal.Copy(inputBytes, 0, inputMemory, inputBytes.Length);
        var input = new DataBlob { Size = inputBytes.Length, Data = inputMemory };
        DataBlob output = default;

        try
        {
            bool succeeded = protect
                ? CryptProtectData(ref input, "BlitzX Hub GitHub credential", IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, CryptProtectUiForbidden, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, CryptProtectUiForbidden, out output);

            if (!succeeded)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows couldn't protect or read the GitHub credential.");
            }

            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            // Avoid leaving token bytes in unmanaged memory after DPAPI returns.
            if (inputMemory != IntPtr.Zero)
            {
                Marshal.Copy(new byte[inputBytes.Length], 0, inputMemory, inputBytes.Length);
                Marshal.FreeHGlobal(inputMemory);
            }
            if (output.Data != IntPtr.Zero)
            {
                if (!protect && output.Size > 0)
                {
                    Marshal.Copy(new byte[output.Size], 0, output.Data, output.Size);
                }
                LocalFree(output.Data);
            }
        }
    }
}
