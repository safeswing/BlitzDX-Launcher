using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.Storage;

namespace App1;

public sealed partial class AppearanceSettingsPage : UserControl
{
    private WindowId _windowId;
    private Action<string, string, string?>? _save;
    private bool _initializing;
    private string _theme = "Match System";
    private string _accent = "Blue";
    private string? _fontUri;

    public AppearanceSettingsPage()
    {
        InitializeComponent();
    }

    public void Initialize(
        string theme,
        string accent,
        string? fontUri,
        WindowId windowId,
        Action<string, string, string?> save)
    {
        _windowId = windowId;
        _save = save;
        _theme = theme;
        _accent = accent;
        _fontUri = fontUri;
        _initializing = true;

        ThemeComboBox.SelectedIndex = theme switch
        {
            "Dark" => 1,
            "White" => 2,
            _ => 0
        };
        AccentComboBox.SelectedIndex = accent switch
        {
            "Green" => 1,
            "Yellow" => 2,
            "Cyan" => 3,
            "Purple" => 4,
            _ => 0
        };
        SelectedFontText.Text = string.IsNullOrWhiteSpace(fontUri)
            ? "Default system font"
            : "A custom font is selected";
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

    private void AccentComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || AccentComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        _accent = item.Content?.ToString() ?? "Blue";
        SaveChanges();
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

    private void ResetToDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        // Suppress intermediate SelectionChanged events while resetting both selectors.
        _initializing = true;
        _theme = "Match System";
        _accent = "Blue";
        _fontUri = null;
        ThemeComboBox.SelectedIndex = 0;
        AccentComboBox.SelectedIndex = 0;
        SelectedFontText.Text = "Default system font";
        _initializing = false;

        AppearanceStatusText.Text = "Appearance settings restored to defaults.";
        SaveChanges();
    }

    private void SaveChanges()
    {
        _save?.Invoke(_theme, _accent, _fontUri);
    }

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
