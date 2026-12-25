using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.Storage;
using Windows.UI.ViewManagement;

namespace App1;

public sealed partial class AppearanceSettingsPage : UserControl
{
    private static readonly string[] DefaultGradientColors = { "#141820", "#1C2838", "#17394A", "#1A202B" };

    private WindowId _windowId;
    private Action<string, string?, string, double, string, string[], int, string, string?>? _save;
    private bool _initializing;
    private string _theme = "Match System";
    private string? _fontUri;
    private string _material = "Mica";
    private double _transparency = 100;
    private string _solidColor = "#202124";
    private string[] _gradientColors = (string[])DefaultGradientColors.Clone();
    private int _gradientAngle = 45;
    private string _gradientStyle = "Linear";
    private string? _accentColor;
    private string? _initialAccentColor;

    public AppearanceSettingsPage()
    {
        InitializeComponent();
    }

    public void Initialize(
        string theme,
        string? fontUri,
        string material,
        double transparency,
        string solidColor,
        string[] gradientColors,
        int gradientAngle,
        string gradientStyle,
        string? accentColor,
        string? initialAccentColor,
        WindowId windowId,
        Action<string, string?, string, double, string, string[], int, string, string?> save)
    {
        _windowId = windowId;
        _save = save;
        _theme = theme;
        _fontUri = fontUri;
        _material = material is "Mica" or "Mica Alt" or "Solid color" or "Gradient" ? material : "Mica";
        _transparency = Math.Clamp(transparency, 0, 100);
        _solidColor = NormalizeColor(solidColor);
        _gradientColors = NormalizeGradientColors(gradientColors);
        _gradientAngle = Math.Clamp(gradientAngle, 0, 360);
        _gradientStyle = gradientStyle == "Radial" ? "Radial" : "Linear";
        _accentColor = NormalizeOptionalColor(accentColor);
        _initialAccentColor = NormalizeOptionalColor(initialAccentColor);
        _initializing = true;

        ThemeComboBox.SelectedIndex = theme switch
        {
            "Dark" => 1,
            "White" => 2,
            _ => 0
        };
        SelectedFontText.Text = string.IsNullOrWhiteSpace(fontUri)
            ? "Default system font"
            : "A custom font is selected";
        MaterialComboBox.SelectedIndex = _material switch
        {
            "Mica Alt" => 1,
            "Solid color" => 2,
            _ => 0
        };
        TransparencySlider.Value = _transparency;
        SolidColorPicker.Color = ParseColor(_solidColor);
        GradientStyleComboBox.SelectedIndex = _gradientStyle == "Radial" ? 1 : 0;
        GradientAngleSlider.Value = _gradientAngle;
        UpdateGradientPreviews();
        UpdateAccentPreview();
        UpdateAccentRelaunchState();
        UpdateMaterialControls();
        _initializing = false;
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || ThemeComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        _theme = item.Content?.ToString() ?? "Match System";
        SaveChanges();
    }

    private void MaterialComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        _material = MaterialComboBox.SelectedIndex switch
        {
            1 => "Mica Alt",
            2 => "Solid color",
            3 => "Gradient",
            _ => "Mica"
        };
        UpdateMaterialControls();
        AppearanceStatusText.Text = "Material saved.";
        SaveChanges();
    }

    private void TransparencySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _transparency = e.NewValue;
        TransparencyValueText.Text = $"{(int)Math.Round(_transparency)}%";
        if (!_initializing)
        {
            SaveChanges();
        }
    }

    private void SolidColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        _solidColor = FormatColor(args.NewColor);
        if (!_initializing)
        {
            AppearanceStatusText.Text = "Solid color saved.";
            SaveChanges();
        }
    }

    private void UpdateMaterialControls()
    {
        bool usesMica = _material is "Mica" or "Mica Alt";
        TransparencyPanel.Visibility = usesMica ? Visibility.Visible : Visibility.Collapsed;
        SolidColorPanel.Visibility = _material == "Solid color" ? Visibility.Visible : Visibility.Collapsed;
        GradientColorPanel.Visibility = _material == "Gradient" ? Visibility.Visible : Visibility.Collapsed;
        TransparencyValueText.Text = $"{(int)Math.Round(_transparency)}%";
        UpdateGradientStyleControls();
    }

    private void GradientStyleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        _gradientStyle = GradientStyleComboBox.SelectedIndex == 1 ? "Radial" : "Linear";
        UpdateGradientStyleControls();
        SaveChanges();
    }

    private void GradientAngleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _gradientAngle = (int)Math.Round(e.NewValue);
        GradientAngleText.Text = $"{_gradientAngle}°";
        if (!_initializing)
        {
            SaveChanges();
        }
    }

    private void UpdateGradientStyleControls()
    {
        bool isLinear = _gradientStyle == "Linear";
        GradientAnglePanel.Visibility = isLinear ? Visibility.Visible : Visibility.Collapsed;
        GradientAngleText.Text = $"{_gradientAngle}°";
    }

    private async void GradientColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || !int.TryParse(button.Tag?.ToString(), out int colorIndex) ||
            colorIndex < 0 || colorIndex >= _gradientColors.Length)
        {
            return;
        }

        var colorPicker = new ColorPicker
        {
            Color = ParseColor(_gradientColors[colorIndex]),
            IsAlphaEnabled = false,
            IsColorPreviewVisible = true,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            Width = 340
        };
        var dialog = new ContentDialog
        {
            Title = $"Gradient Color {colorIndex + 1}",
            Content = colorPicker,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        _gradientColors[colorIndex] = FormatColor(colorPicker.Color);
        UpdateGradientPreviews();
        AppearanceStatusText.Text = $"Gradient Color {colorIndex + 1} saved.";
        SaveChanges();
    }

    private void UpdateGradientPreviews()
    {
        GradientColor1Preview.Background = new SolidColorBrush(ParseColor(_gradientColors[0]));
        GradientColor2Preview.Background = new SolidColorBrush(ParseColor(_gradientColors[1]));
        GradientColor3Preview.Background = new SolidColorBrush(ParseColor(_gradientColors[2]));
        GradientColor4Preview.Background = new SolidColorBrush(ParseColor(_gradientColors[3]));
    }

    private async void ChooseAccentColorButton_Click(object sender, RoutedEventArgs e)
    {
        var colorPicker = new ColorPicker
        {
            Color = _accentColor is null ? GetSystemAccentColor() : ParseColor(_accentColor),
            IsAlphaEnabled = false,
            IsColorPreviewVisible = true,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            Width = 340
        };
        var dialog = new ContentDialog
        {
            Title = "Accent Color",
            Content = colorPicker,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        _accentColor = FormatColor(colorPicker.Color);
        UpdateAccentPreview();
        UpdateAccentRelaunchState();
        AppearanceStatusText.Text = "Accent color saved.";
        SaveChanges();
    }

    private void UseWindowsAccentButton_Click(object sender, RoutedEventArgs e)
    {
        _accentColor = null;
        UpdateAccentPreview();
        UpdateAccentRelaunchState();
        AppearanceStatusText.Text = "Using the Windows accent color.";
        SaveChanges();
    }

    private void RelaunchButton_Click(object sender, RoutedEventArgs e)
    {
        string? executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            AppearanceStatusText.Text = "Couldn't locate the launcher executable to relaunch.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true
            });
            Application.Current.Exit();
        }
        catch (Exception ex)
        {
            AppearanceStatusText.Text = $"Couldn't relaunch BlitzX Hub: {ex.Message}";
        }
    }

    private void UpdateAccentPreview()
    {
        AccentColorPreview.Background = new SolidColorBrush(
            _accentColor is null ? GetSystemAccentColor() : ParseColor(_accentColor));
        AccentColorValueText.Text = _accentColor ?? "Using Windows accent";
    }

    private void UpdateAccentRelaunchState()
    {
        bool needsRelaunch = !string.Equals(_accentColor, _initialAccentColor, StringComparison.OrdinalIgnoreCase);
        RelaunchButton.Visibility = needsRelaunch ? Visibility.Visible : Visibility.Collapsed;
        RelaunchHintText.Visibility = needsRelaunch ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Windows.UI.Color GetSystemAccentColor()
    {
        try
        {
            return new UISettings().GetColorValue(UIColorType.Accent);
        }
        catch (Exception)
        {
            return Windows.UI.Color.FromArgb(255, 0, 120, 212);
        }
    }

    private async void ChooseFontButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker(_windowId)
            {
                CommitButtonText = "Use font",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List
            };
            picker.FileTypeFilter.Add(".ttf");

            var result = await picker.PickSingleFileAsync();
            if (result is null)
            {
                return;
            }

            string? familyName = ReadTrueTypeFamilyName(result.Path);
            if (string.IsNullOrWhiteSpace(familyName))
            {
                AppearanceStatusText.Text = "That font file didn't contain a readable family name.";
                return;
            }

            string localFolder = ApplicationData.Current.LocalFolder.Path;
            string fontFolder = Path.Combine(localFolder, "BlitzXFonts");
            Directory.CreateDirectory(fontFolder);

            string destinationName = $"{Guid.NewGuid():N}.ttf";
            string destinationPath = Path.Combine(fontFolder, destinationName);
            File.Copy(result.Path, destinationPath, overwrite: true);

            _fontUri = $"ms-appdata:///local/BlitzXFonts/{destinationName}#{familyName}";
            SelectedFontText.Text = familyName;
            AppearanceStatusText.Text = "Font applied to BlitzX Hub.";
            SaveChanges();
        }
        catch (Exception ex)
        {
            AppearanceStatusText.Text = $"Couldn't load that font: {ex.Message}";
        }
    }

    private void SaveChanges()
    {
        _save?.Invoke(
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

    private void ResetToDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        _theme = "Match System";
        _fontUri = null;
        _material = "Mica";
        _transparency = 100;
        _solidColor = "#202124";
        _gradientColors = (string[])DefaultGradientColors.Clone();
        _gradientAngle = 45;
        _gradientStyle = "Linear";
        _accentColor = null;
        ThemeComboBox.SelectedIndex = 0;
        MaterialComboBox.SelectedIndex = 0;
        TransparencySlider.Value = _transparency;
        SolidColorPicker.Color = ParseColor(_solidColor);
        GradientStyleComboBox.SelectedIndex = 0;
        GradientAngleSlider.Value = _gradientAngle;
        UpdateGradientPreviews();
        UpdateAccentPreview();
        UpdateAccentRelaunchState();
        SelectedFontText.Text = "Default system font";
        UpdateMaterialControls();
        _initializing = false;
        AppearanceStatusText.Text = "Default appearance restored.";
        SaveChanges();
    }

    private static string NormalizeColor(string? color)
    {
        if (color is { Length: 7 } && color[0] == '#' &&
            byte.TryParse(color.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
            byte.TryParse(color.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
            byte.TryParse(color.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            return color.ToUpperInvariant();
        }

        return "#202124";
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

    private static string[] NormalizeGradientColors(string[]? colors)
    {
        var normalized = (string[])DefaultGradientColors.Clone();
        if (colors is null)
        {
            return normalized;
        }

        for (int i = 0; i < Math.Min(colors.Length, normalized.Length); i++)
        {
            normalized[i] = NormalizeColor(colors[i]);
        }
        return normalized;
    }

    private static Windows.UI.Color ParseColor(string value)
    {
        string normalized = NormalizeColor(value);
        return Windows.UI.Color.FromArgb(
            255,
            byte.Parse(normalized.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(normalized.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(normalized.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static string FormatColor(Windows.UI.Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string? ReadTrueTypeFamilyName(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12)
        {
            return null;
        }

        ushort tableCount = ReadUInt16(bytes, 4);
        int nameTableOffset = -1;
        int nameTableLength = 0;

        for (int i = 0; i < tableCount; i++)
        {
            int recordOffset = 12 + (i * 16);
            if (recordOffset + 16 > bytes.Length)
            {
                return null;
            }

            string tag = Encoding.ASCII.GetString(bytes, recordOffset, 4);
            if (tag == "name")
            {
                uint offset = ReadUInt32(bytes, recordOffset + 8);
                uint length = ReadUInt32(bytes, recordOffset + 12);
                if (offset > int.MaxValue || length > int.MaxValue || (ulong)offset + length > (ulong)bytes.Length)
                {
                    return null;
                }

                nameTableOffset = (int)offset;
                nameTableLength = (int)length;
                break;
            }
        }

        if (nameTableOffset < 0 || nameTableLength < 6)
        {
            return null;
        }

        ushort recordCount = ReadUInt16(bytes, nameTableOffset + 2);
        ushort stringStorageOffset = ReadUInt16(bytes, nameTableOffset + 4);
        string? preferredFamily = null;
        string? fallbackFamily = null;

        for (int i = 0; i < recordCount; i++)
        {
            int record = nameTableOffset + 6 + (i * 12);
            if (record + 12 > nameTableOffset + nameTableLength)
            {
                break;
            }

            ushort platformId = ReadUInt16(bytes, record);
            ushort nameId = ReadUInt16(bytes, record + 6);
            ushort length = ReadUInt16(bytes, record + 8);
            ushort offset = ReadUInt16(bytes, record + 10);
            if (nameId != 1 && nameId != 16)
            {
                continue;
            }

            int stringOffset = nameTableOffset + stringStorageOffset + offset;
            if (stringOffset < nameTableOffset || stringOffset + length > nameTableOffset + nameTableLength)
            {
                continue;
            }

            string value = platformId is 0 or 3
                ? Encoding.BigEndianUnicode.GetString(bytes, stringOffset, length)
                : Encoding.Latin1.GetString(bytes, stringOffset, length);
            value = value.Replace("\0", string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (nameId == 16 && (platformId is 0 or 3))
            {
                preferredFamily ??= value;
            }
            else if (nameId == 1 && (platformId is 0 or 3))
            {
                fallbackFamily ??= value;
            }
            else if (nameId == 1)
            {
                fallbackFamily ??= value;
            }
        }

        return preferredFamily ?? fallbackFamily;
    }

    private static ushort ReadUInt16(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2));
    }

    private static uint ReadUInt32(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
    }
}
