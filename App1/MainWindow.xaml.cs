using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Networking.Connectivity;
using Windows.System;
using Windows.UI;

namespace App1;

public sealed partial class MainWindow : Window
{
    private static readonly bool SupportsProAppearance = false;
    private static readonly string[] AccentResourceKeys =
    {
        "SystemAccentColor",
        "SystemAccentColorLight1",
        "SystemAccentColorLight2",
        "SystemAccentColorLight3",
        "SystemAccentColorDark1",
        "SystemAccentColorDark2",
        "SystemAccentColorDark3",
        "SystemControlForegroundAccentBrush",
        "SystemControlBackgroundAccentBrush",
        "SystemControlHighlightAccentBrush",
        "SystemControlHighlightAltAccentBrush",
        "SystemControlDisabledAccentBrush",
        "AccentFillColorSelectedTextBackgroundBrush",
        "AccentFillColorDefaultBrush",
        "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiaryBrush",
        "AccentFillColorDisabledBrush",
        "AccentTextFillColorPrimaryBrush",
        "AccentTextFillColorSecondaryBrush",
        "AccentTextFillColorTertiaryBrush",
        "AccentTextFillColorDisabledBrush",
        "TextOnAccentFillColorSelectedTextBrush",
        "TextOnAccentFillColorPrimaryBrush",
        "TextOnAccentFillColorSecondaryBrush",
        "TextOnAccentFillColorDisabledBrush",
        "AccentButtonBackground",
        "AccentButtonBackgroundPointerOver",
        "AccentButtonBackgroundPressed",
        "AccentButtonBackgroundDisabled",
        "AccentButtonForeground",
        "AccentButtonForegroundPointerOver",
        "AccentButtonForegroundPressed",
        "AccentButtonForegroundDisabled",
        "SliderThumbBackground",
        "SliderThumbBackgroundPointerOver",
        "SliderThumbBackgroundPressed",
        "SliderThumbBackgroundDisabled",
        "SliderTrackValueFill",
        "SliderTrackValueFillPointerOver",
        "SliderTrackValueFillPressed",
        "SliderTrackValueFillDisabled",
        "NavigationViewSelectionIndicatorForeground",
        "NavigationViewSelectionIndicatorForegroundPointerOver",
        "NavigationViewSelectionIndicatorForegroundPressed",
        "ProgressBarForeground",
        "ProgressRingForegroundThemeBrush",
        "HyperlinkButtonForeground",
        "HyperlinkForeground",
        "InfoBadgeBackground",
        "SelectorBarItemPillFill",
        "TreeViewItemSelectionIndicatorForeground",
        "TreeViewItemSelectionIndicatorForegroundPointerOver",
        "TreeViewItemSelectionIndicatorForegroundPressed",
        "ToggleButtonBackgroundChecked",
        "ToggleSwitchFillOn",
        "ToggleSwitchStrokeOn"
    };

  
    private const string GitHubOAuthClientId = "Iv23liBQdkzOfKX8xxAa";
    private const string GitHubApiUserAgent = "BlitzX-Hub/1.0";

    private static readonly HttpClient GitHubAuthHttp = CreateGitHubAuthClient();
    private readonly GitHubReleaseService _releaseService = new();
    private readonly GitHubNewsService _newsService = new();
    private readonly ObservableCollection<GitHubRelease> _visibleReleases = new();
    private readonly ObservableCollection<GitHubNewsItem> _visibleNews = new();
    private readonly ObservableCollection<QueuedTransfer> _pendingTransfers = new();
    private readonly HashSet<string> _selectedNewsTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<BlitzDXInstallation> _detectedInstallations = new();
    private readonly LauncherConfig _config = LoadLauncherConfig();

    private IReadOnlyList<GitHubRelease> _allReleases = Array.Empty<GitHubRelease>();
    private IReadOnlyList<GitHubNewsItem> _allNewsItems = Array.Empty<GitHubNewsItem>();
    private BlitzDXInstallation? _selectedInstallation;
    private ReleaseFilter _currentFilter = ReleaseFilter.All;
    private bool _newsOldestFirst;
    private GitHubProfile? _githubProfile;
    private bool _githubSessionVerified;
    private Flyout? _accountFlyout;
    private CancellationTokenSource? _deviceFlowCancellation;
    private CancellationTokenSource? _transferCancellation;
    private GitHubRelease? _pendingUpdateRelease;
    private GitHubRelease? _activeTransferRelease;
    private bool _transferRunning;
    private Stopwatch? _transferSpeedWatch;
    private long _transferInitialBytes;
    private long? _transferTotalBytes;
    private double _transferBytesPerSecond;
    private bool _transferSpeedStarted;

    public ObservableCollection<QueuedTransfer> PendingTransfers => _pendingTransfers;

    private static string AppDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlitzX Hub");

    private static string ConfigFilePath => Path.Combine(AppDataDirectory, "config.json");
    private static string EncryptedCredentialPath => Path.Combine(AppDataDirectory, "github.credential");
    private static string DefaultInstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BlitzX", "Engine");
    private static string DocumentsInstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BlitzX", "Engine");
    private static string LegacyLocalInstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlitzX", "Engine");

    public MainWindow()
    {
        InitializeComponent();

        Version? appVersion = typeof(App).Assembly.GetName().Version;
        if (appVersion is not null)
        {
            AppVersionText.Text = $"v{appVersion.Major}.{appVersion.Minor:00}";
        }

        Title = "BlitzX Hub";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ReleaseListView.ItemsSource = _visibleReleases;
        NewsListView.ItemsSource = _visibleNews;
        InstallationCardsList.ItemsSource = _detectedInstallations;
        RootNavigationView.SelectedItem = HomeNavItem;

        SettingsPageControl.Initialize(
            _config.AppearanceTheme,
            SupportsProAppearance ? _config.CustomFontUri : null,
            SupportsProAppearance ? _config.BackdropMaterial : "Mica",
            SupportsProAppearance ? _config.MaterialTransparency : 100,
            SupportsProAppearance ? _config.SolidColor : "#202124",
            NormalizeGradientColors(_config.GradientColors),
            _config.GradientAngle,
            _config.GradientStyle,
            SupportsProAppearance ? _config.AccentColor : null,
            AppWindow.Id,
            SaveAppearanceSettings,
            _config.InstallRootPath ?? ResolveDefaultInstallRoot(),
            SaveInstallRootPath,
            _config.UpdateChannel,
            SaveUpdateChannel,
            DeleteLauncherData);
        SettingsPageControl.BackRequested += SettingsPageControl_BackRequested;
        SettingsPageControl.ContentViewChanged += (_, _) => ApplySavedAppearance();
        SettingsPageControl.ProDownloadRequested += QueueProDownload;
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
                await RestoreOAuthProfileAsync();
            }
            else if (string.Equals(_config.AuthProvider, "GitHub CLI", StringComparison.Ordinal))
            {
                await RestoreGitHubCliProfileAsync();
            }
        }
        await ScanForInstallationsAsync();
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        NetworkInformation.NetworkStatusChanged -= NetworkInformation_NetworkStatusChanged;
        _deviceFlowCancellation?.Cancel();
        _deviceFlowCancellation?.Dispose();
        _transferCancellation?.Cancel();
        _transferCancellation?.Dispose();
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
        NetworkStatusDot.Background = new SolidColorBrush(online
            ? Color.FromArgb(255, 91, 190, 135)
            : Color.FromArgb(255, 220, 154, 76));
        ToolTipService.SetToolTip(NetworkStatusDot, online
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
            case "News":
                await ShowNewsAsync();
                break;
            case "DownloadManager":
                ShowDownloadManager();
                break;
        }
    }

    private void ShowHome()
    {
        SettingsView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        NewsView.Visibility = Visibility.Collapsed;
        DownloadManagerView.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        FadeIn(HomeView);
        RootNavigationView.SelectedItem = HomeNavItem;
    }

    private void ShowSettings()
    {
        _accountFlyout?.Hide();
        HomeView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        NewsView.Visibility = Visibility.Collapsed;
        DownloadManagerView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
        FadeIn(SettingsView);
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
        NewsView.Visibility = Visibility.Collapsed;
        DownloadManagerView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Visible;
        FadeIn(ReleaseBrowser);

        if (_allReleases.Count == 0 || forceRefresh)
        {
            await LoadAllReleasesAsync(forceRefresh);
        }
        else
        {
            ApplyCurrentFilter();
        }
    }

    private async Task ShowNewsAsync(bool forceRefresh = false)
    {
        HomeView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        DownloadManagerView.Visibility = Visibility.Collapsed;
        NewsView.Visibility = Visibility.Visible;
        NewsListPanel.Visibility = Visibility.Visible;
        NewsArticlePanel.Visibility = Visibility.Collapsed;
        FadeIn(NewsView);

        if (_visibleNews.Count == 0 || forceRefresh)
        {
            await LoadNewsAsync(forceRefresh);
        }
        else
        {
            ApplyNewsFilters();
        }
    }

    private void ShowDownloadManager()
    {
        HomeView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Collapsed;
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        NewsView.Visibility = Visibility.Collapsed;
        TransferPanel.Visibility = Visibility.Collapsed;
        DownloadManagerView.Visibility = Visibility.Visible;
        FadeIn(DownloadManagerView);
        RootNavigationView.SelectedItem = DownloadManagerNavItem;
    }

    #endregion

    #region Installation discovery and saved selection

    private async Task ScanForInstallationsAsync()
    {
        ShowOnlyHomePanel(SearchingPanel);
        _selectedInstallation = null;
        _detectedInstallations.Clear();
        string? installRoot = GetOrResolveInstallRoot();
        DefaultInstallRootText.Text = installRoot is null
            ? "Choose a writable install location before downloading a release."
            : $"New BlitzDX installations will use: {installRoot}";

        IReadOnlyList<BlitzDXInstallation> found = await Task.Run(() => FindBlitzDXInstallations(installRoot));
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
    private static IReadOnlyList<BlitzDXInstallation> FindBlitzDXInstallations(string? installRoot)
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<(string Path, int MaxDepth)>
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), 2),
            (Path.Combine(userProfile, "Downloads"), 1),
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), 1),
            (DefaultInstallRoot, 1),
            (DocumentsInstallRoot, 1),
            (LegacyLocalInstallRoot, 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BlitzDX"), 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BlitzX"), 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "BlitzDX"), 1),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "BlitzX"), 1)
        };
        if (!string.IsNullOrWhiteSpace(installRoot))
        {
            roots.Add((installRoot, 1));
        }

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
        return name.Contains(".stage-", StringComparison.OrdinalIgnoreCase) ||
               name.Contains(".payload-", StringComparison.OrdinalIgnoreCase) ||
               name.Contains(".backup-", StringComparison.OrdinalIgnoreCase) ||
               name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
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
        FadeIn(panel);
    }

    private static void FadeIn(UIElement element)
    {
        element.Opacity = 0;
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(160),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);
        storyboard.Begin();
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

    private async void ChooseInstallRootButton_Click(object sender, RoutedEventArgs e)
    {
        string? selectedPath = await PickInstallRootAsync();
        if (selectedPath is null)
        {
            return;
        }

        if (SaveInstallRootPath(selectedPath))
        {
            await ScanForInstallationsAsync();
        }
        else
        {
            await ShowMessageAsync("Folder isn't writable", "Choose a folder where BlitzX Hub can create files.");
        }
    }

    private async Task<string?> PickInstallRootAsync()
    {
        try
        {
            var picker = new FolderPicker(AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                CommitButtonText = "Use install folder",
                ViewMode = PickerViewMode.List
            };
            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't choose an install folder", ex.Message);
            return null;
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

    private void LaunchInstallationButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BlitzDXInstallation installation })
        {
            return;
        }

        SelectInstallation(installation);
        string[] binaryDirectories =
        {
            installation.FolderPath,
            Path.Combine(installation.FolderPath, "bin"),
            Path.Combine(installation.FolderPath, "bin", "x64"),
            Path.Combine(installation.FolderPath, "x64"),
            Path.Combine(installation.FolderPath, "bin", "x86"),
            Path.Combine(installation.FolderPath, "bin", "Win64")
        };
        string[] executableNames =
        {
            "BlitzDX.exe",
            "Blitz3D.exe",
            "BlitzIDE.exe",
            "BlitzEditor.exe",
            "BlitzEdit.exe",
            "blitzide.exe",
            "blitzdx.exe"
        };
        string? executablePath = binaryDirectories
            .SelectMany(directory => executableNames.Select(name => Path.Combine(directory, name)))
            .FirstOrDefault(File.Exists);

        if (executablePath is null)
        {
            ShowMessage("Couldn't find BlitzDX", "This installation doesn't contain BlitzDX.exe, Blitz3D.exe, or a recognized Blitz editor executable.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? installation.FolderPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowMessage("Couldn't launch BlitzDX", ex.Message);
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
        string channelLabel = _config.UpdateChannel switch
        {
            "Beta" => "Beta Only",
            "Alpha" => "Alpha Only",
            "All" => "All",
            _ => "Stable"
        };
        UpdateChannelHeadingText.Text = $"Latest {channelLabel} release";
        UpdateStatusText.Text = $"Checking for the latest {channelLabel.ToLowerInvariant()} release...";
        LatestStableDetailsPanel.Visibility = Visibility.Collapsed;

        try
        {
            _allReleases = await _releaseService.GetAllReleasesAsync(forceRefresh: true);
            ReleaseFilter selectedChannel = _config.UpdateChannel switch
            {
                "Beta" => ReleaseFilter.Beta,
                "Alpha" => ReleaseFilter.Alpha,
                "All" => ReleaseFilter.All,
                _ => ReleaseFilter.Stable
            };
            GitHubRelease? latestRelease = GitHubReleaseService
                .FilterReleases(_allReleases, selectedChannel)
                .FirstOrDefault();

            if (latestRelease is null)
            {
                UpdateStatusText.Text = $"No {channelLabel.ToLowerInvariant()} release is currently available.";
                return;
            }

            _pendingUpdateRelease = latestRelease;

            LatestStableName.Text = latestRelease.DisplayName;
            LatestStableTag.Text = latestRelease.TagName;
            LatestStableDate.Text = latestRelease.PublishedLabel;
            LatestStableAsset.Text = latestRelease.AssetLabel;
            LatestStableChannelText.Text = latestRelease.BadgeLabel;
            bool sameVersion = _selectedInstallation.ParsedVersion is Version installedVersion &&
                TryParseReleaseVersion(latestRelease.TagName, out Version? latestVersion) &&
                latestVersion <= installedVersion;
            InstallLatestUpdateButton.IsEnabled = latestRelease.HasDownloadAsset && !sameVersion;
            LatestStableDetailsPanel.Visibility = Visibility.Visible;
            UpdateStatusText.Text = sameVersion
                ? "This installation is already up to date."
                : $"Latest {channelLabel.ToLowerInvariant()} release found. Your current files will be kept during the upgrade.";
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

    private async void InstallLatestUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdateRelease is null || _selectedInstallation is null)
        {
            return;
        }

        await RunReleaseTransferAsync(_pendingUpdateRelease, _selectedInstallation.FolderPath, isUpgrade: true);
    }

    private async void UpdateWhatsNewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdateRelease is not null)
        {
            await ShowReleaseNotesAsync(_pendingUpdateRelease);
        }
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

    private async Task LoadNewsAsync(bool forceRefresh)
    {
        NewsStatusText.Text = "Loading news...";
        NewsListPanel.Visibility = Visibility.Visible;
        NewsListView.Visibility = Visibility.Visible;
        NewsEmptyPanel.Visibility = Visibility.Collapsed;
        NewsArticlePanel.Visibility = Visibility.Collapsed;

        try
        {
            IReadOnlyList<GitHubNewsItem> items = await _newsService.GetNewsAsync(forceRefresh);
            _allNewsItems = items;
            ApplyNewsFilters();
        }
        catch (Exception ex)
        {
            _visibleNews.Clear();
            NewsStatusText.Text = $"Couldn't load repository news: {ex.Message}";
            NewsEmptyText.Text = "News couldn't be loaded. Check your connection and refresh.";
            NewsListView.Visibility = Visibility.Collapsed;
            NewsEmptyPanel.Visibility = Visibility.Visible;
        }
    }

    private async void RefreshNewsButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowNewsAsync(forceRefresh: true);
    }

    private void NewsListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not GitHubNewsItem item)
        {
            return;
        }

        NewsArticleTitleText.Text = item.Title ?? string.Empty;
        NewsArticleTitleText.Visibility = item.TitleVisibility;
        NewsArticleModifiedText.Text = item.ModifiedLabel;
        NewsArticleModifiedText.Visibility = item.ModifiedVisibility;
        NewsArticleDescriptionText.Text = item.Description ?? string.Empty;
        NewsArticleDescriptionText.Visibility = item.DescriptionVisibility;
        NewsArticleTagsItemsControl.ItemsSource = item.Tags;
        NewsArticleTagsItemsControl.Visibility = item.TagsVisibility;
        NewsArticleDivider.Visibility =
            (!string.IsNullOrWhiteSpace(item.Title) || item.Tags.Count > 0) &&
            !string.IsNullOrWhiteSpace(item.Description)
                ? Visibility.Visible
                : Visibility.Collapsed;

        NewsListPanel.Visibility = Visibility.Collapsed;
        NewsArticlePanel.Visibility = Visibility.Visible;
        NewsArticlePanel.ChangeView(null, 0, null);
        FadeIn(NewsArticlePanel);
    }

    private void BackToNewsButton_Click(object sender, RoutedEventArgs e)
    {
        NewsArticlePanel.Visibility = Visibility.Collapsed;
        NewsListPanel.Visibility = Visibility.Visible;
        NewsListView.Visibility = _visibleNews.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NewsEmptyPanel.Visibility = _visibleNews.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyNewsFilters()
    {
        IEnumerable<GitHubNewsItem> filtered = _allNewsItems;
        if (_selectedNewsTags.Count > 0)
        {
            filtered = filtered.Where(item => item.Tags.Any(_selectedNewsTags.Contains));
        }

        IOrderedEnumerable<GitHubNewsItem> sorted = _newsOldestFirst
            ? filtered.OrderBy(item => item.LastModifiedUtc)
            : filtered.OrderByDescending(item => item.LastModifiedUtc);

        _visibleNews.Clear();
        foreach (GitHubNewsItem item in sorted)
        {
            _visibleNews.Add(item);
        }

        NewsStatusText.Text = _selectedNewsTags.Count == 0
            ? $"{_visibleNews.Count} news item{(_visibleNews.Count == 1 ? string.Empty : "s")}"
            : $"{_visibleNews.Count} matching news item{(_visibleNews.Count == 1 ? string.Empty : "s")}";
        NewsListView.Visibility = _visibleNews.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NewsEmptyPanel.Visibility = _visibleNews.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NewsEmptyText.Text = _allNewsItems.Count == 0
            ? "No news is available."
            : "No news matches these tags.";
    }

    private void NewsSortMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleMenuFlyoutItem { Tag: string sortTag })
        {
            return;
        }

        _newsOldestFirst = string.Equals(sortTag, "Oldest", StringComparison.Ordinal);
        LatestNewsSortItem.IsChecked = !_newsOldestFirst;
        OldestNewsSortItem.IsChecked = _newsOldestFirst;
        NewsSortButtonText.Text = _newsOldestFirst ? "Oldest" : "Latest";
        ApplyNewsFilters();
    }

    private void NewsTagCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string tag } checkBox)
        {
            return;
        }

        if (checkBox.IsChecked == true)
        {
            _selectedNewsTags.Add(tag);
        }
        else
        {
            _selectedNewsTags.Remove(tag);
        }

        UpdateNewsTagButtonText();
        ApplyNewsFilters();
    }

    private void ClearNewsTagFiltersButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedNewsTags.Clear();
        foreach (CheckBox checkBox in NewsTagFilterList.Children.OfType<CheckBox>())
        {
            checkBox.IsChecked = false;
        }

        UpdateNewsTagButtonText();
        ApplyNewsFilters();
    }

    private void UpdateNewsTagButtonText()
    {
        NewsTagsButtonText.Text = _selectedNewsTags.Count == 0
            ? "Tags"
            : $"Tags ({_selectedNewsTags.Count})";
    }

    private void ReleaseFilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleMenuFlyoutItem button || button.Tag is not string filterTag)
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
        ReleaseFilterButtonText.Text = _currentFilter switch
        {
            ReleaseFilter.Stable => "Filter: Stable releases",
            ReleaseFilter.Beta => "Filter: Beta",
            ReleaseFilter.Alpha => "Filter: Alpha",
            _ => "Filter: All releases"
        };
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
            await RunReleaseTransferAsync(release, destinationPath: null, isUpgrade: false);
        }
    }

    private async void ReleaseNotesButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GitHubRelease release })
        {
            await ShowReleaseNotesAsync(release);
        }
    }

    private async Task ShowReleaseNotesAsync(GitHubRelease release)
    {
        var notes = new TextBlock
        {
            Text = FormatReleaseNotes(release.Body),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            FontSize = 13
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = release.PublishedLabel,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 145, 145, 145))
        });
        content.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.FromArgb(255, 110, 110, 110))
        });
        content.Children.Add(notes);

        var scrollViewer = new ScrollViewer
        {
            Content = content,
            Width = 640,
            Height = 480,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var dialog = new ContentDialog
        {
            Title = $"What's New · {release.TagName}",
            Content = scrollViewer,
            CloseButtonText = "Close",
            XamlRoot = RootGrid.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private static string FormatReleaseNotes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return "No release notes were provided for this version.";
        }

        string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            line = Regex.Replace(line, @"!\[([^\]]*)\]\([^)]+\)", "$1");
            line = Regex.Replace(line, @"\[([^\]]+)\]\(([^)]+)\)", "$1 ($2)");
            line = Regex.Replace(line, @"^\s{0,3}#{1,6}\s*", string.Empty);
            line = Regex.Replace(line, @"^\s*[-*+]\s+", "• ");
            line = Regex.Replace(line, @"<[^>]+>", string.Empty);
            lines[i] = line.Replace("**", string.Empty)
                .Replace("__", string.Empty)
                .Replace("~~", string.Empty)
                .Replace("`", string.Empty);
        }

        return string.Join(Environment.NewLine, lines).Trim();
    }

    private async Task RunReleaseTransferAsync(GitHubRelease release, string? destinationPath, bool isUpgrade)
    {
        if (release.PreferredAsset is not GitHubReleaseAsset asset)
        {
            return;
        }

        string? targetPath = destinationPath;
        if (targetPath is null)
        {
            string? installRoot = GetOrResolveInstallRoot();
            if (installRoot is null)
            {
                installRoot = await PickInstallRootAsync();
                if (installRoot is null)
                {
                    return;
                }

                if (!SaveInstallRootPath(installRoot))
                {
                    await ShowMessageAsync("Folder isn't writable", "Choose a folder where BlitzX Hub can create files.");
                    return;
                }
            }

            targetPath = GetNewInstallationPath(installRoot, release.TagName);
        }

        _pendingTransfers.Add(new QueuedTransfer(release, targetPath, isUpgrade, asset.Name, asset.Size));
        RefreshTransferQueueUi();
        if (!_transferRunning)
        {
            await ProcessTransferQueueAsync();
        }
    }

    private async void QueueProDownload(
        FreeSubscriptionSettingsPage page,
        string downloadUrl,
        string assetName,
        long assetSize)
    {
        var asset = new GitHubReleaseAsset
        {
            Name = assetName,
            BrowserDownloadUrl = downloadUrl,
            Size = assetSize
        };
        var release = new GitHubRelease
        {
            Name = "BlitzX Hub Pro",
            TagName = "pro-latest",
            Assets = new List<GitHubReleaseAsset> { asset }
        };
        string destinationPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "BlitzX Hub Pro", Path.GetFileNameWithoutExtension(assetName));
        _pendingTransfers.Add(new QueuedTransfer(
            release,
            destinationPath,
            isUpgrade: false,
            assetName,
            assetSize,
            isProDownload: true,
            proPage: page));
        RefreshTransferQueueUi();
        if (!_transferRunning)
        {
            await ProcessTransferQueueAsync();
        }
    }

    private async Task ProcessTransferQueueAsync()
    {
        if (_transferRunning)
        {
            return;
        }

        _transferRunning = true;
        try
        {
            while (_pendingTransfers.Count > 0)
            {
                QueuedTransfer transfer = _pendingTransfers[0];
                _pendingTransfers.RemoveAt(0);
                RefreshTransferQueueUi();
                await ProcessQueuedTransferAsync(transfer);
            }
        }
        finally
        {
            _transferRunning = false;
            _transferCancellation?.Dispose();
            _transferCancellation = null;
            DownloadManagerCancelButton.IsEnabled = false;
            RefreshTransferQueueUi();
        }
    }

    private void RefreshTransferQueueUi()
    {
        DownloadQueueTitleText.Text = $"Up next ({_pendingTransfers.Count})";
        DownloadQueueSection.Visibility = _pendingTransfers.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async Task ProcessQueuedTransferAsync(QueuedTransfer transfer)
    {
        GitHubRelease release = transfer.Release;
        string targetPath = transfer.DestinationPath;
        bool isUpgrade = transfer.IsUpgrade;
        GitHubReleaseAsset asset = release.PreferredAsset!;

        _activeTransferRelease = release;
        _transferCancellation = new CancellationTokenSource();
        _transferSpeedWatch = Stopwatch.StartNew();
        _transferInitialBytes = 0;
        _transferTotalBytes = asset.Size > 0 ? asset.Size : null;
        _transferBytesPerSecond = 0;
        _transferSpeedStarted = false;
        TransferTitleText.Text = isUpgrade ? "Upgrading..." : "Downloading...";
        TransferDetailText.Text = $"{release.DisplayName} · {asset.Name}";
        TransferProgressBar.Value = 0;
        TransferProgressBar.IsIndeterminate = false;
        TransferAmountText.Text = FormatTransferAmount(0, _transferTotalBytes);
        TransferPercentText.Text = "0%";
        TransferEtaText.Text = "ETA: Calculating...";
        TransferCancelButton.IsEnabled = true;
        TransferDoneButton.IsEnabled = false;

        DownloadManagerTitleText.Text = isUpgrade ? "Upgrading..." : "Downloading...";
        DownloadManagerDetailText.Text = $"{release.DisplayName} · {asset.Name}";
        DownloadManagerProgressBar.Value = 0;
        DownloadManagerProgressBar.IsIndeterminate = false;
        DownloadManagerAmountText.Text = FormatTransferAmount(0, _transferTotalBytes);
        DownloadManagerPercentText.Text = "0%";
        DownloadManagerSpeedText.Text = "Speed: 0 KB/s";
        DownloadManagerEtaText.Text = "ETA: Calculating...";
        DownloadManagerCancelButton.IsEnabled = true;

        TransferPanel.Visibility = Visibility.Visible;
        FadeIn(TransferPanel);

        try
        {
            var progress = new Progress<DownloadProgress>(UpdateTransferProgress);
            string archivePath = await ReleaseDownloader.DownloadAsync(
                asset.BrowserDownloadUrl,
                progress,
                _transferCancellation.Token);

            if (transfer.IsProDownload)
            {
                string launchPath;
                if (ReleaseAssetFiles.IsExecutable(asset.Name))
                {
                    launchPath = archivePath;
                }
                else
                {
                    await Task.Run(() =>
                    {
                        Directory.CreateDirectory(targetPath);
                        ExtractReleaseArchive(archivePath, targetPath);
                    });
                    launchPath = Directory.GetFiles(targetPath, "*.exe", SearchOption.AllDirectories)
                        .OrderBy(path => path.Count(character => character == Path.DirectorySeparatorChar))
                        .FirstOrDefault()
                        ?? throw new InvalidDataException("The Pro archive doesn't contain an executable.");
                }

                transfer.ProPage?.SetQueuedDownloadCompleted(launchPath);
                TransferTitleText.Text = "Pro download complete";
                TransferDetailText.Text = $"Ready to open: {Path.GetFileName(launchPath)}";
                TransferProgressBar.Value = 100;
                TransferPercentText.Text = "100%";
                TransferEtaText.Text = "ETA: Complete";
                TransferCancelButton.IsEnabled = false;
                TransferDoneButton.IsEnabled = true;
                DownloadManagerTitleText.Text = TransferTitleText.Text;
                DownloadManagerDetailText.Text = TransferDetailText.Text;
                DownloadManagerProgressBar.Value = 100;
                DownloadManagerPercentText.Text = "100%";
                DownloadManagerEtaText.Text = "ETA: Complete";
                DownloadManagerCancelButton.IsEnabled = false;
                return;
            }

            if (ReleaseAssetFiles.IsExecutable(asset.Name))
            {
                Process.Start(new ProcessStartInfo(archivePath) { UseShellExecute = true });
                TransferTitleText.Text = "Installer opened";
                TransferDetailText.Text = "Finish installing BlitzDX in the installer window.";
                TransferEtaText.Text = "ETA: Complete";
                TransferDoneButton.IsEnabled = true;
                DownloadManagerTitleText.Text = TransferTitleText.Text;
                DownloadManagerDetailText.Text = TransferDetailText.Text;
                DownloadManagerEtaText.Text = "ETA: Complete";
                DownloadManagerCancelButton.IsEnabled = false;
                return;
            }

            TransferTitleText.Text = isUpgrade ? "Upgrading..." : "Installing...";
            TransferDetailText.Text = isUpgrade
                ? "Download complete. Applying the new engine files while keeping your existing data."
                : "Download complete. Adding BlitzDX to your Home installations.";
            TransferProgressBar.Value = 100;
            TransferProgressBar.IsIndeterminate = false;
            TransferPercentText.Text = "100%";
            TransferEtaText.Text = "ETA: Applying...";
            TransferCancelButton.IsEnabled = false;
            DownloadManagerTitleText.Text = TransferTitleText.Text;
            DownloadManagerDetailText.Text = TransferDetailText.Text;
            DownloadManagerProgressBar.Value = 100;
            DownloadManagerProgressBar.IsIndeterminate = false;
            DownloadManagerPercentText.Text = "100%";
            DownloadManagerEtaText.Text = "ETA: Applying...";
            DownloadManagerCancelButton.IsEnabled = false;

            await Task.Run(() => InstallReleaseArchive(archivePath, targetPath, release.TagName));
            await ScanForInstallationsAsync();
            BlitzDXInstallation? installed = _detectedInstallations.FirstOrDefault(item =>
                string.Equals(item.FolderPath, targetPath, StringComparison.OrdinalIgnoreCase));
            if (installed is not null)
            {
                SelectInstallation(installed);
            }
            if (DownloadManagerView.Visibility != Visibility.Visible)
            {
                ShowHome();
            }

            TransferTitleText.Text = "Done";
            TransferDetailText.Text = isUpgrade
                ? "BlitzDX was upgraded. Your existing files and data were kept."
                : "BlitzDX is installed and ready in Home.";
            TransferDoneButton.IsEnabled = true;
            DownloadManagerTitleText.Text = "Done";
            DownloadManagerDetailText.Text = TransferDetailText.Text;
            TransferEtaText.Text = "ETA: Complete";
            DownloadManagerEtaText.Text = "ETA: Complete";
        }
        catch (OperationCanceledException)
        {
            if (transfer.IsProDownload)
            {
                transfer.ProPage?.SetQueuedDownloadFailed("Pro download canceled.");
            }
            TransferTitleText.Text = "Download canceled";
            TransferDetailText.Text = "The partial download was kept. Start this release again to resume it.";
            TransferCancelButton.IsEnabled = false;
            TransferDoneButton.IsEnabled = true;
            TransferEtaText.Text = "ETA: Canceled";
            DownloadManagerTitleText.Text = TransferTitleText.Text;
            DownloadManagerDetailText.Text = TransferDetailText.Text;
            DownloadManagerCancelButton.IsEnabled = false;
            DownloadManagerEtaText.Text = "ETA: Canceled";
        }
        catch (Exception ex)
        {
            if (transfer.IsProDownload)
            {
                transfer.ProPage?.SetQueuedDownloadFailed($"Pro download failed: {ex.Message}");
            }
            TransferTitleText.Text = "Transfer failed";
            TransferDetailText.Text = ex.Message;
            TransferCancelButton.IsEnabled = false;
            TransferDoneButton.IsEnabled = true;
            TransferEtaText.Text = "ETA: Unavailable";
            DownloadManagerTitleText.Text = TransferTitleText.Text;
            DownloadManagerDetailText.Text = TransferDetailText.Text;
            DownloadManagerCancelButton.IsEnabled = false;
            DownloadManagerEtaText.Text = "ETA: Unavailable";
        }
        finally
        {
            _transferCancellation?.Dispose();
            _transferCancellation = null;
            DownloadManagerCancelButton.IsEnabled = false;
        }
    }

    private void UpdateTransferProgress(DownloadProgress progress)
    {
        if (!_transferSpeedStarted)
        {
            _transferInitialBytes = progress.BytesDownloaded;
            _transferSpeedWatch?.Restart();
            _transferSpeedStarted = true;
        }

        double downloadedMb = progress.BytesDownloaded / (1024d * 1024d);
        long transferredBytes = Math.Max(0, progress.BytesDownloaded - _transferInitialBytes);
        double elapsedSeconds = Math.Max(0.001, _transferSpeedWatch?.Elapsed.TotalSeconds ?? 0.001);
        _transferBytesPerSecond = transferredBytes / elapsedSeconds;
        if (progress.TotalBytes is long reportedTotal && reportedTotal > 0)
        {
            _transferTotalBytes = reportedTotal;
        }

        string speedLabel = FormatTransferSpeed(_transferBytesPerSecond);
        string etaLabel = FormatTransferEta(_transferTotalBytes, progress.BytesDownloaded, _transferBytesPerSecond);
        if (_transferTotalBytes is long totalBytes && totalBytes > 0)
        {
            double totalMb = totalBytes / (1024d * 1024d);
            double percent = Math.Clamp(progress.BytesDownloaded * 100d / totalBytes, 0, 100);
            TransferProgressBar.IsIndeterminate = false;
            TransferProgressBar.Value = percent;
            DownloadManagerProgressBar.IsIndeterminate = false;
            DownloadManagerProgressBar.Value = percent;
            TransferAmountText.Text = $"{downloadedMb:0.0} MB of {totalMb:0.0} MB · {speedLabel}";
            DownloadManagerAmountText.Text = $"{downloadedMb:0.0} MB of {totalMb:0.0} MB";
            TransferPercentText.Text = $"{percent:0}%";
            DownloadManagerPercentText.Text = $"{percent:0}%";
        }
        else
        {
            TransferProgressBar.IsIndeterminate = true;
            DownloadManagerProgressBar.IsIndeterminate = true;
            TransferAmountText.Text = $"{downloadedMb:0.0} MB downloaded · {speedLabel}";
            DownloadManagerAmountText.Text = $"{downloadedMb:0.0} MB downloaded";
            TransferPercentText.Text = "";
            DownloadManagerPercentText.Text = "";
        }
        TransferEtaText.Text = etaLabel;
        DownloadManagerSpeedText.Text = $"Speed: {speedLabel}";
        DownloadManagerEtaText.Text = etaLabel;
    }

    private static string FormatTransferAmount(long downloadedBytes, long? totalBytes)
    {
        double downloadedMb = downloadedBytes / (1024d * 1024d);
        return totalBytes is long total && total > 0
            ? $"{downloadedMb:0.0} MB of {total / (1024d * 1024d):0.0} MB"
            : $"{downloadedMb:0.0} MB downloaded";
    }

    private static string FormatTransferEta(long? totalBytes, long downloadedBytes, double bytesPerSecond)
    {
        if (totalBytes is not long total || total <= 0)
        {
            return "ETA: —";
        }

        long remainingBytes = Math.Max(0, total - downloadedBytes);
        if (remainingBytes == 0)
        {
            return "ETA: Complete";
        }
        if (bytesPerSecond <= 0)
        {
            return "ETA: Calculating...";
        }

        double secondsRemaining = remainingBytes / bytesPerSecond;
        if (secondsRemaining >= 3600)
        {
            TimeSpan eta = TimeSpan.FromSeconds(secondsRemaining);
            return $"ETA: {(int)eta.TotalHours}h {eta.Minutes}m";
        }
        if (secondsRemaining >= 60)
        {
            TimeSpan eta = TimeSpan.FromSeconds(secondsRemaining);
            return $"ETA: {eta.Minutes}m {eta.Seconds}s";
        }
        return $"ETA: {Math.Max(1, (int)Math.Ceiling(secondsRemaining))}s";
    }

    private static string FormatTransferSpeed(double bytesPerSecond)
    {
        const double kibibyte = 1024d;
        if (bytesPerSecond >= kibibyte * kibibyte * kibibyte)
        {
            return $"{bytesPerSecond / (kibibyte * kibibyte * kibibyte):0.0} GB/s";
        }
        if (bytesPerSecond >= kibibyte * kibibyte)
        {
            return $"{bytesPerSecond / (kibibyte * kibibyte):0.0} MB/s";
        }

        return $"{bytesPerSecond / kibibyte:0} KB/s";
    }

    private void TransferCancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_transferRunning)
        {
            TransferCancelButton.IsEnabled = false;
            DownloadManagerCancelButton.IsEnabled = false;
            TransferDetailText.Text = "Canceling download...";
            DownloadManagerDetailText.Text = TransferDetailText.Text;
            _transferCancellation?.Cancel();
        }
    }

    private void TransferHideButton_Click(object sender, RoutedEventArgs e)
    {
        TransferPanel.Visibility = Visibility.Collapsed;
    }

    private async void TransferWhatsNewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTransferRelease is not null)
        {
            await ShowReleaseNotesAsync(_activeTransferRelease);
        }
    }

    private void TransferDoneButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_transferRunning)
        {
            TransferPanel.Visibility = Visibility.Collapsed;
        }
    }

    private static string GetNewInstallationPath(string installRoot, string releaseTag)
    {
        string folderVersion = TryParseReleaseVersion(releaseTag, out Version? version)
            ? $"v{version}"
            : releaseTag;
        foreach (char invalidCharacter in Path.GetInvalidFileNameChars())
        {
            folderVersion = folderVersion.Replace(invalidCharacter, '-');
        }

        folderVersion = folderVersion.Trim().Trim('.');
        if (string.IsNullOrWhiteSpace(folderVersion))
        {
            folderVersion = "Unknown";
        }

        return Path.Combine(installRoot, $"BlitzDX-{folderVersion}");
    }

    private static bool TryParseReleaseVersion(string value, out Version? version)
    {
        Match match = Regex.Match(value, @"(?i)(?:^|[^a-z0-9])v?(\d+(?:\.\d+){1,3})(?:$|[^a-z0-9])");
        version = null;
        return match.Success && Version.TryParse(match.Groups[1].Value, out version);
    }

    private static void InstallReleaseArchive(string archivePath, string destinationPath, string releaseTag)
    {
        string destination = Path.GetFullPath(destinationPath);
        string parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("The installation folder has no parent directory.");
        Directory.CreateDirectory(parent);

        string name = Path.GetFileName(destination);
        string stagePath = Path.Combine(parent, $".{name}.stage-{Guid.NewGuid():N}");
        string payloadPath = Path.Combine(parent, $".{name}.payload-{Guid.NewGuid():N}");
        string backupPath = Path.Combine(parent, $".{name}.backup-{Guid.NewGuid():N}");
        bool oldMoved = false;

        try
        {
            Directory.CreateDirectory(stagePath);
            Directory.CreateDirectory(payloadPath);
            if (Directory.Exists(destination))
            {
                CopyDirectoryContents(destination, stagePath);
            }

            ExtractReleaseArchive(archivePath, payloadPath);
            string packageRoot = FindPackageRoot(payloadPath);
            CopyDirectoryContents(packageRoot, stagePath);

            string versionText = TryParseReleaseVersion(releaseTag, out Version? version)
                ? $"v{version}"
                : releaseTag.Trim();
            File.WriteAllText(Path.Combine(stagePath, "version.txt"), versionText);
            File.WriteAllText(
                Path.Combine(stagePath, "blitzx-install.json"),
                JsonSerializer.Serialize(new { product = "BlitzDX", version = versionText }, new JsonSerializerOptions { WriteIndented = true }));

            if (!IsValidInstallation(stagePath))
            {
                throw new InvalidDataException("This ZIP doesn't contain the BlitzDX editor/compiler and runtime files needed for an installation.");
            }

            if (Directory.Exists(destination))
            {
                Directory.Move(destination, backupPath);
                oldMoved = true;
            }

            try
            {
                Directory.Move(stagePath, destination);
            }
            catch
            {
                if (oldMoved && !Directory.Exists(destination) && Directory.Exists(backupPath))
                {
                    Directory.Move(backupPath, destination);
                    oldMoved = false;
                }

                throw;
            }

            if (oldMoved && Directory.Exists(backupPath))
            {
                try
                {
                    Directory.Delete(backupPath, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The new install is active; a leftover backup is safe to remove later.
                }
            }
        }
        finally
        {
            DeleteTemporaryDirectory(stagePath);
            DeleteTemporaryDirectory(payloadPath);
        }
    }

    private static void ExtractReleaseArchive(string archivePath, string extractionRoot)
    {
        ReleaseAssetFiles.ExtractArchive(archivePath, extractionRoot);
    }

    private static string FindPackageRoot(string extractionRoot)
    {
        string[] files = Directory.GetFiles(extractionRoot);
        string[] directories = Directory.GetDirectories(extractionRoot);
        return files.Length == 0 && directories.Length == 1 ? directories[0] : extractionRoot;
    }

    private static void CopyDirectoryContents(string sourcePath, string destinationPath)
    {
        Directory.CreateDirectory(destinationPath);
        foreach (string sourceFile in Directory.GetFiles(sourcePath))
        {
            if ((File.GetAttributes(sourceFile) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }
            File.Copy(sourceFile, Path.Combine(destinationPath, Path.GetFileName(sourceFile)), overwrite: true);
        }

        foreach (string sourceDirectory in Directory.GetDirectories(sourcePath))
        {
            var directory = new DirectoryInfo(sourceDirectory);
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            CopyDirectoryContents(sourceDirectory, Path.Combine(destinationPath, directory.Name));
        }
    }

    private static void DeleteTemporaryDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A cleanup failure must not roll back an install that already committed.
        }
    }

    #endregion

    #region Appearance settings

    private void SaveAppearanceSettings(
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
        _config.AppearanceTheme = theme;
        if (!SupportsProAppearance)
        {
            SaveLauncherConfig();
            ApplySavedAppearance();
            return;
        }

        _config.CustomFontUri = fontUri;
        _config.BackdropMaterial = material;
        _config.MaterialTransparency = Math.Clamp(transparency, 0, 100);
        _config.SolidColor = solidColor;
        _config.GradientColors = NormalizeGradientColors(gradientColors).ToList();
        _config.GradientAngle = Math.Clamp(gradientAngle, 0, 360);
        _config.GradientStyle = gradientStyle == "Radial" ? "Radial" : "Linear";
        _config.AccentColor = NormalizeOptionalColor(accentColor);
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

        if (SupportsProAppearance)
        {
            ApplyAccentResources();
        }

        string effectiveMaterial = SupportsProAppearance ? _config.BackdropMaterial : "Mica";
        double effectiveTransparency = SupportsProAppearance ? _config.MaterialTransparency : 100;

        if (effectiveMaterial == "Solid color")
        {
            SystemBackdrop = null;
            RootGrid.Background = new SolidColorBrush(ParseSolidColor(_config.SolidColor));
        }
        else if (effectiveMaterial == "Gradient")
        {
            SystemBackdrop = null;
            string[] colors = NormalizeGradientColors(_config.GradientColors);
            if (_config.GradientStyle == "Radial")
            {
                var gradientBrush = new RadialGradientBrush
                {
                    MappingMode = BrushMappingMode.RelativeToBoundingBox,
                    Center = new Windows.Foundation.Point(0.5, 0.5),
                    GradientOrigin = new Windows.Foundation.Point(0.5, 0.5),
                    RadiusX = 0.75,
                    RadiusY = 0.75
                };
                for (int i = 0; i < colors.Length; i++)
                {
                    gradientBrush.GradientStops.Add(new GradientStop
                    {
                        Color = ParseSolidColor(colors[i]),
                        Offset = i / 3.0
                    });
                }
                RootGrid.Background = gradientBrush;
            }
            else
            {
                (Windows.Foundation.Point startPoint, Windows.Foundation.Point endPoint) = GetGradientEndpoints(_config.GradientAngle);
                var gradientBrush = new LinearGradientBrush
                {
                    StartPoint = startPoint,
                    EndPoint = endPoint
                };
                for (int i = 0; i < colors.Length; i++)
                {
                    gradientBrush.GradientStops.Add(new GradientStop
                    {
                        Color = ParseSolidColor(colors[i]),
                        Offset = i / 3.0
                    });
                }
                RootGrid.Background = gradientBrush;
            }
        }
        else
        {
            MicaKind micaKind = effectiveMaterial == "Mica Alt" ? MicaKind.BaseAlt : MicaKind.Base;
            if (SystemBackdrop is MicaBackdrop micaBackdrop)
            {
                micaBackdrop.Kind = micaKind;
            }
            else
            {
                SystemBackdrop = new MicaBackdrop { Kind = micaKind };
            }

            bool isLightTheme = _config.AppearanceTheme switch
            {
                "White" => true,
                "Dark" => false,
                _ => RootGrid.ActualTheme == ElementTheme.Light
            };
            Color overlayColor = isLightTheme
                ? Color.FromArgb(255, 248, 248, 250)
                : Color.FromArgb(255, 31, 32, 36);
            byte overlayOpacity = (byte)Math.Round(255 * (100 - Math.Clamp(effectiveTransparency, 0, 100)) / 100);
            RootGrid.Background = new SolidColorBrush(Color.FromArgb(
                overlayOpacity, overlayColor.R, overlayColor.G, overlayColor.B));
        }

        if (SupportsProAppearance && !string.IsNullOrWhiteSpace(_config.CustomFontUri))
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
            Application.Current.Resources.Remove("ContentControlThemeFontFamily");
            Application.Current.Resources.Remove("TextControlThemeFontFamily");
            ClearFontFromVisualTree(RootGrid);
        }
    }

    private static Color ParseSolidColor(string? hex)
    {
        if (hex is { Length: 7 } && hex[0] == '#' &&
            byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte red) &&
            byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte green) &&
            byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte blue))
        {
            return Color.FromArgb(255, red, green, blue);
        }

        return Color.FromArgb(255, 32, 33, 36);
    }

    private static (Windows.Foundation.Point Start, Windows.Foundation.Point End) GetGradientEndpoints(int angle)
    {
        double radians = Math.Clamp(angle, 0, 360) * Math.PI / 180;
        double directionX = Math.Cos(radians);
        double directionY = Math.Sin(radians);
        double scale = 0.5 / Math.Max(Math.Abs(directionX), Math.Abs(directionY));
        return (
            new Windows.Foundation.Point(0.5 - (directionX * scale), 0.5 - (directionY * scale)),
            new Windows.Foundation.Point(0.5 + (directionX * scale), 0.5 + (directionY * scale)));
    }

    private static string? NormalizeOptionalColor(string? color)
    {
        if (color is { Length: 7 } && color[0] == '#' &&
            byte.TryParse(color.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
            byte.TryParse(color.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
            byte.TryParse(color.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            return color.ToUpperInvariant();
        }
        return null;
    }

    private void ApplyAccentResources()
    {
        ResourceDictionary resources = Application.Current.Resources;
        if (_config.AccentColor is null)
        {
            foreach (string key in AccentResourceKeys)
            {
                resources.Remove(key);
            }
            return;
        }

        Color accent = ParseSolidColor(_config.AccentColor);
        Color hoverTarget = RootGrid.ActualTheme == ElementTheme.Dark
            ? Color.FromArgb(255, 255, 255, 255)
            : Color.FromArgb(255, 0, 0, 0);
        Color pointerOver = MixColor(accent, hoverTarget, 0.12);
        Color pressed = MixColor(accent, hoverTarget, 0.22);
        Color onAccent = GetContrastingTextColor(accent);
        var defaultBrush = new SolidColorBrush(accent);
        var pointerOverBrush = new SolidColorBrush(pointerOver);
        var pressedBrush = new SolidColorBrush(pressed);
        var disabledBrush = new SolidColorBrush(Color.FromArgb(112, accent.R, accent.G, accent.B));
        var onAccentBrush = new SolidColorBrush(onAccent);
        var disabledTextBrush = new SolidColorBrush(Color.FromArgb(160, onAccent.R, onAccent.G, onAccent.B));

        foreach (string key in new[]
        {
            "SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
            "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"
        })
        {
            resources[key] = accent;
        }

        resources["SystemControlForegroundAccentBrush"] = defaultBrush;
        resources["SystemControlBackgroundAccentBrush"] = defaultBrush;
        resources["SystemControlHighlightAccentBrush"] = defaultBrush;
        resources["SystemControlHighlightAltAccentBrush"] = defaultBrush;
        resources["SystemControlDisabledAccentBrush"] = disabledBrush;
        resources["AccentFillColorSelectedTextBackgroundBrush"] = defaultBrush;
        resources["AccentFillColorDefaultBrush"] = defaultBrush;
        resources["AccentFillColorSecondaryBrush"] = pointerOverBrush;
        resources["AccentFillColorTertiaryBrush"] = pressedBrush;
        resources["AccentFillColorDisabledBrush"] = disabledBrush;
        resources["AccentTextFillColorPrimaryBrush"] = defaultBrush;
        resources["AccentTextFillColorSecondaryBrush"] = defaultBrush;
        resources["AccentTextFillColorTertiaryBrush"] = defaultBrush;
        resources["AccentTextFillColorDisabledBrush"] = disabledBrush;
        resources["TextOnAccentFillColorSelectedTextBrush"] = onAccentBrush;
        resources["TextOnAccentFillColorPrimaryBrush"] = onAccentBrush;
        resources["TextOnAccentFillColorSecondaryBrush"] = onAccentBrush;
        resources["TextOnAccentFillColorDisabledBrush"] = disabledTextBrush;
        resources["AccentButtonBackground"] = defaultBrush;
        resources["AccentButtonBackgroundPointerOver"] = pointerOverBrush;
        resources["AccentButtonBackgroundPressed"] = pressedBrush;
        resources["AccentButtonBackgroundDisabled"] = disabledBrush;
        resources["AccentButtonForeground"] = onAccentBrush;
        resources["AccentButtonForegroundPointerOver"] = onAccentBrush;
        resources["AccentButtonForegroundPressed"] = onAccentBrush;
        resources["AccentButtonForegroundDisabled"] = disabledTextBrush;

        foreach (string key in new[]
        {
            "SliderThumbBackground", "SliderTrackValueFill", "NavigationViewSelectionIndicatorForeground",
            "ProgressBarForeground", "ProgressRingForegroundThemeBrush", "HyperlinkButtonForeground",
            "HyperlinkForeground", "InfoBadgeBackground", "SelectorBarItemPillFill",
            "TreeViewItemSelectionIndicatorForeground", "ToggleButtonBackgroundChecked",
            "ToggleSwitchFillOn", "ToggleSwitchStrokeOn"
        })
        {
            resources[key] = defaultBrush;
        }
        foreach (string key in new[]
        {
            "SliderThumbBackgroundPointerOver", "SliderTrackValueFillPointerOver",
            "NavigationViewSelectionIndicatorForegroundPointerOver"
        })
        {
            resources[key] = pointerOverBrush;
        }
        foreach (string key in new[]
        {
            "SliderThumbBackgroundPressed", "SliderTrackValueFillPressed",
            "NavigationViewSelectionIndicatorForegroundPressed"
        })
        {
            resources[key] = pressedBrush;
        }
        foreach (string key in new[] { "SliderThumbBackgroundDisabled", "SliderTrackValueFillDisabled" })
        {
            resources[key] = disabledBrush;
        }
    }

    private static Color MixColor(Color color, Color target, double amount)
    {
        byte red = (byte)Math.Round(color.R + ((target.R - color.R) * amount));
        byte green = (byte)Math.Round(color.G + ((target.G - color.G) * amount));
        byte blue = (byte)Math.Round(color.B + ((target.B - color.B) * amount));
        return Color.FromArgb(255, red, green, blue);
    }

    private static Color GetContrastingTextColor(Color background)
    {
        static double ToLinear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        double luminance = (0.2126 * ToLinear(background.R)) + (0.7152 * ToLinear(background.G)) + (0.0722 * ToLinear(background.B));
        return luminance > 0.179
            ? Color.FromArgb(255, 0, 0, 0)
            : Color.FromArgb(255, 255, 255, 255);
    }

    private static string[] NormalizeGradientColors(IReadOnlyList<string>? colors)
    {
        string[] normalized = { "#141820", "#1C2838", "#17394A", "#1A202B" };
        if (colors is null)
        {
            return normalized;
        }

        for (int i = 0; i < Math.Min(colors.Count, normalized.Length); i++)
        {
            string? color = colors[i];
            if (color is { Length: 7 } && color[0] == '#' &&
                byte.TryParse(color.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
                byte.TryParse(color.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
                byte.TryParse(color.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            {
                normalized[i] = color.ToUpperInvariant();
            }
        }
        return normalized;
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
            AccountSubscriptionIdText.Text = string.Empty;
            AccountSubscriptionIdText.Visibility = Visibility.Collapsed;
            AccountAvatar.DisplayName = "Not signed in";
            AccountAvatar.Initials = "?";
            AccountAvatar.ProfilePicture = null;
            return;
        }

        AccountDisplayName.Text = _githubProfile.DisplayName;
        AccountSubText.Text = $"@{_githubProfile.Login}";
        AccountSubscriptionIdText.Text = _githubSessionVerified
            ? $"ID: {GetOrCreateSubscriptionUserId(_githubProfile.Login)}"
            : string.Empty;
        AccountSubscriptionIdText.Visibility = _githubSessionVerified ? Visibility.Visible : Visibility.Collapsed;
        AccountAvatar.DisplayName = _githubProfile.DisplayName;
        AccountAvatar.Initials = _githubProfile.Initials;
        AccountAvatar.ProfilePicture = null;
        if (Uri.TryCreate(_githubProfile.AvatarUrl, UriKind.Absolute, out Uri? avatarUri))
        {
            AccountAvatar.ProfilePicture = new BitmapImage(avatarUri);
        }
    }

    private string GetOrCreateSubscriptionUserId(string accountLogin)
    {
        _config.SubscriptionIdsByAccount ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? existingKey = _config.SubscriptionIdsByAccount.Keys.FirstOrDefault(key =>
            string.Equals(key, accountLogin, StringComparison.OrdinalIgnoreCase));
        if (existingKey is not null &&
            _config.SubscriptionIdsByAccount.TryGetValue(existingKey, out string? existingId) &&
            existingId is { Length: 24 } && existingId.All(char.IsAsciiDigit))
        {
            return existingId;
        }

        char[] digits = new char[24];
        for (int i = 0; i < digits.Length; i++)
        {
            digits[i] = (char)('0' + RandomNumberGenerator.GetInt32(0, 10));
        }

        string newId = new(digits);
        _config.SubscriptionIdsByAccount[accountLogin] = newId;
        SaveLauncherConfig();
        return newId;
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
                _githubSessionVerified = true;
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
            _githubSessionVerified = true;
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
            _githubSessionVerified = true;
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
            _githubSessionVerified = true;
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
        _githubSessionVerified = false;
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
        _githubSessionVerified = false;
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

    private void DeleteLauncherData()
    {
        string fontDirectory = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "BlitzXFonts");
        if (Directory.Exists(fontDirectory))
        {
            Directory.Delete(fontDirectory, recursive: true);
        }

        if (Directory.Exists(AppDataDirectory))
        {
            Directory.Delete(AppDataDirectory, recursive: true);
        }

        _deviceFlowCancellation?.Cancel();
        _githubProfile = null;
        _githubSessionVerified = false;
        _accountFlyout?.Hide();

        _config.SelectedInstallPath = null;
        _config.InstallRootPath = null;
        _config.AccountLogin = null;
        _config.AccountName = null;
        _config.AccountAvatarUrl = null;
        _config.AuthProvider = null;
        _config.SubscriptionIdsByAccount = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _config.AppearanceTheme = "Match System";
        _config.BackdropMaterial = "Mica";
        _config.MaterialTransparency = 100;
        _config.SolidColor = "#202124";
        _config.GradientColors = new List<string> { "#141820", "#1C2838", "#17394A", "#1A202B" };
        _config.GradientAngle = 45;
        _config.GradientStyle = "Linear";
        _config.AccentColor = null;
        _config.UpdateChannel = "Stable";
        _config.CustomFontUri = null;
        _config.IgnoredInstallPaths = new List<string>();

        SettingsPageControl.ResetAfterLauncherDataDeleted();
        UpdateAccountFooter();
        ApplySavedAppearance();
    }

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

    private string? GetOrResolveInstallRoot()
    {
        if (!string.IsNullOrWhiteSpace(_config.InstallRootPath))
        {
            if (CanWriteToDirectory(_config.InstallRootPath))
            {
                return _config.InstallRootPath;
            }

            if (string.Equals(_config.InstallRootPath, DefaultInstallRoot, StringComparison.OrdinalIgnoreCase) &&
                CanWriteToDirectory(DocumentsInstallRoot))
            {
                _config.InstallRootPath = DocumentsInstallRoot;
                SaveLauncherConfig();
                SettingsPageControl.SetInstallRootPath(DocumentsInstallRoot);
                return DocumentsInstallRoot;
            }

            return null;
        }

        string? path = ResolveDefaultInstallRoot();
        if (path is not null)
        {
            _config.InstallRootPath = path;
            SaveLauncherConfig();
        }

        return path;
    }

    private static string? ResolveDefaultInstallRoot()
    {
        if (CanWriteToDirectory(DefaultInstallRoot))
        {
            return DefaultInstallRoot;
        }

        return CanWriteToDirectory(DocumentsInstallRoot) ? DocumentsInstallRoot : null;
    }

    private bool SaveInstallRootPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !CanWriteToDirectory(path))
        {
            return false;
        }

        string normalizedPath = Path.GetFullPath(path);
        _config.InstallRootPath = normalizedPath;
        SaveLauncherConfig();
        SettingsPageControl.SetInstallRootPath(normalizedPath);
        return true;
    }

    private void SaveUpdateChannel(string channel)
    {
        _config.UpdateChannel = channel is "Beta" or "Alpha" or "All" ? channel : "Stable";
        SaveLauncherConfig();
    }

    private static bool CanWriteToDirectory(string path)
    {
        string? probePath = null;
        try
        {
            string fullPath = Path.GetFullPath(path);
            Directory.CreateDirectory(fullPath);
            probePath = Path.Combine(fullPath, $".blitzx-write-check-{Guid.NewGuid():N}.tmp");
            using (new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            File.Delete(probePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            if (probePath is not null && File.Exists(probePath))
            {
                try { File.Delete(probePath); } catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException) { }
            }
            return false;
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
        public string? InstallRootPath { get; set; }
        public string? AccountLogin { get; set; }
        public string? AccountName { get; set; }
        public string? AccountAvatarUrl { get; set; }
        public string? AuthProvider { get; set; }
        public Dictionary<string, string> SubscriptionIdsByAccount { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string AppearanceTheme { get; set; } = "Match System";
        public string BackdropMaterial { get; set; } = "Mica";
        public double MaterialTransparency { get; set; } = 100;
        public string SolidColor { get; set; } = "#202124";
        public List<string> GradientColors { get; set; } = new() { "#141820", "#1C2838", "#17394A", "#1A202B" };
        public int GradientAngle { get; set; } = 45;
        public string GradientStyle { get; set; } = "Linear";
        public string? AccentColor { get; set; }
        public string UpdateChannel { get; set; } = "Stable";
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
        ParsedVersion = ReadVersionFile(directory.FullName) ?? ParseVersion(directory.Name);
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

    private static Version? ReadVersionFile(string folderPath)
    {
        string versionPath = Path.Combine(folderPath, "version.txt");
        if (!File.Exists(versionPath))
        {
            return null;
        }

        try
        {
            return ParseVersion(File.ReadAllText(versionPath).Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder name remains the fallback when version.txt is missing or unreadable.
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
