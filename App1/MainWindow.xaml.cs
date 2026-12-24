using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.System;

namespace App1;

public sealed partial class MainWindow : Window
{
    private readonly GitHubReleaseService _releaseService = new();
    private readonly ObservableCollection<GitHubRelease> _visibleReleases = new();

    private GitHubRelease? _latestRelease;
    private IReadOnlyList<GitHubRelease> _allReleases = Array.Empty<GitHubRelease>();
    private ReleaseFilter _currentFilter = ReleaseFilter.All;

    public MainWindow()
    {
        InitializeComponent();

        Title = "BlitzX Hub";

        // Use the built-in WinUI 3 TitleBar control and preserve native caption buttons.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ReleaseListView.ItemsSource = _visibleReleases;
        RootNavigationView.SelectedItem = HomeNavItem;
        RootGrid.Loaded += RootGrid_Loaded;
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        await LoadLatestReleaseAsync();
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

    private async Task LoadLatestReleaseAsync(bool forceRefresh = false)
    {
        LatestLoadingRing.IsActive = true;
        LatestReleaseName.Text = "Checking GitHub...";
        LatestReleaseTag.Text = string.Empty;
        LatestReleaseDate.Text = string.Empty;
        LatestAssetText.Text = "Fetching the latest release information.";
        LatestStatusText.Text = "Connecting to GitHub...";
        DownloadLatestButton.IsEnabled = false;

        try
        {
            _latestRelease = await _releaseService.GetLatestReleaseAsync(forceRefresh);

            LatestReleaseName.Text = _latestRelease.DisplayName;
            LatestReleaseTag.Text = _latestRelease.TagName;
            LatestReleaseDate.Text = _latestRelease.PublishedLabel;

            GitHubReleaseAsset? asset = _latestRelease.PreferredAsset;
            if (asset is null)
            {
                LatestAssetText.Text = "This release does not have a downloadable asset.";
                LatestStatusText.Text = "Release information loaded.";
                return;
            }

            LatestAssetText.Text = $"{asset.Name}  ·  {asset.SizeLabel}";
            LatestStatusText.Text = "Ready to download.";
            DownloadLatestButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _latestRelease = null;
            LatestReleaseName.Text = "Couldn't load releases";
            LatestReleaseTag.Text = string.Empty;
            LatestReleaseDate.Text = string.Empty;
            LatestAssetText.Text = "Check your connection and try again.";
            LatestStatusText.Text = ex.Message;
        }
        finally
        {
            LatestLoadingRing.IsActive = false;
        }
    }

    // Used by the Home and Downloads panels. NavigationView handles the actual view change.
    private async void ReleasesNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!Equals(RootNavigationView.SelectedItem, ReleasesNavItem))
        {
            RootNavigationView.SelectedItem = ReleasesNavItem;
            return;
        }

        await ShowReleaseBrowserAsync();
    }

    private void BackFromReleasesButton_Click(object sender, RoutedEventArgs e)
    {
        RootNavigationView.SelectedItem = HomeNavItem;
    }

    private void ShowHome()
    {
        ReleaseBrowser.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        DownloadsPanel.Visibility = Visibility.Visible;
    }

    private async Task ShowReleaseBrowserAsync(bool forceRefresh = false)
    {
        HomeView.Visibility = Visibility.Collapsed;
        DownloadsPanel.Visibility = Visibility.Collapsed;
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

    private async Task LoadAllReleasesAsync(bool forceRefresh)
    {
        ReleaseStatusText.Text = "Loading releases from GitHub...";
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
        var filtered = GitHubReleaseService.FilterReleases(_allReleases, _currentFilter).ToList();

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
        await LoadLatestReleaseAsync(forceRefresh: true);
    }

    private async void DownloadLatestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_latestRelease?.PreferredAsset is GitHubReleaseAsset asset)
        {
            await OpenDownloadAsync(asset.BrowserDownloadUrl, LatestStatusText);
        }
    }

    private async void ReleaseDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GitHubRelease release } &&
            release.PreferredAsset is GitHubReleaseAsset asset)
        {
            await OpenDownloadAsync(asset.BrowserDownloadUrl, ReleaseStatusText);
        }
    }

    private static async Task OpenDownloadAsync(string downloadUrl, TextBlock statusText)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            statusText.Text = "The download URL is invalid.";
            return;
        }

        try
        {
            bool opened = await Launcher.LaunchUriAsync(uri);
            statusText.Text = opened
                ? "Opened the release download in your browser."
                : "Windows couldn't open the download link.";
        }
        catch (Exception ex)
        {
            statusText.Text = $"Couldn't open the download: {ex.Message}";
        }
    }
}
