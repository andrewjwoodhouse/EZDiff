// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using EZDiff.Models;
using EZDiff.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EZDiff.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _isLoading = true;

    public SettingsPage()
    {
        InitializeComponent();
        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        _isLoading = true;
        AppSettings s = SettingsService.Instance.Current;

        ThemeComboBox.SelectedIndex = s.Theme switch
        {
            AppThemePreference.Light => 1,
            AppThemePreference.Dark => 2,
            _ => 0
        };

        PaneOrderComboBox.SelectedIndex = s.OriginalOnLeft ? 0 : 1;

        SelectComboByTag(FontSizeComboBox, ((int)Math.Round(s.EditorFontSize)).ToString());
        ShowLineNumbersToggle.IsOn = s.ShowLineNumbers;
        WordWrapSettingToggle.IsOn = s.WordWrap;
        IgnoreWhitespaceSettingToggle.IsOn = s.IgnoreWhitespace;
        IgnoreCaseSettingToggle.IsOn = s.IgnoreCase;
        SelectComboByTag(ContextLinesComboBox, s.ContextLines.ToString());
        SelectComboByTag(BinaryWidthComboBox, s.BinaryBytesPerRow.ToString());

        _isLoading = false;
    }

    private static void SelectComboByTag(ComboBox combo, string tagValue)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tagValue, StringComparison.Ordinal))
            {
                combo.SelectedIndex = i;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ThemeComboBox.SelectedItem is not ComboBoxItem item) return;

        AppThemePreference pref = item.Tag?.ToString() switch
        {
            "Light" => AppThemePreference.Light,
            "Dark" => AppThemePreference.Dark,
            _ => AppThemePreference.Default
        };

        SettingsService.Instance.Update(s => s.Theme = pref);
        App.ApplyTheme(pref);
    }

    private void PaneOrderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || PaneOrderComboBox.SelectedItem is not ComboBoxItem item) return;
        bool originalOnLeft = item.Tag?.ToString() != "NewLeft";
        SettingsService.Instance.Update(s => s.OriginalOnLeft = originalOnLeft);
    }

    private void FontSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || FontSizeComboBox.SelectedItem is not ComboBoxItem item) return;
        if (double.TryParse(item.Tag?.ToString(), out double size))
        {
            SettingsService.Instance.Update(s => s.EditorFontSize = size);
        }
    }

    private void ShowLineNumbersToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        SettingsService.Instance.Update(s => s.ShowLineNumbers = ShowLineNumbersToggle.IsOn);
    }

    private void WordWrapSettingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        SettingsService.Instance.Update(s => s.WordWrap = WordWrapSettingToggle.IsOn);
    }

    private void IgnoreWhitespaceSettingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        SettingsService.Instance.Update(s => s.IgnoreWhitespace = IgnoreWhitespaceSettingToggle.IsOn);
    }

    private void IgnoreCaseSettingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        SettingsService.Instance.Update(s => s.IgnoreCase = IgnoreCaseSettingToggle.IsOn);
    }

    private void ContextLinesComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ContextLinesComboBox.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out int lines))
        {
            SettingsService.Instance.Update(s => s.ContextLines = lines);
        }
    }

    private void BinaryWidthComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || BinaryWidthComboBox.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out int width))
        {
            SettingsService.Instance.Update(s => s.BinaryBytesPerRow = width);
        }
    }

    private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsService.Instance.Update(s =>
        {
            AppSettings defaults = new();
            s.Theme = defaults.Theme;
            s.OriginalOnLeft = defaults.OriginalOnLeft;
            s.IgnoreWhitespace = defaults.IgnoreWhitespace;
            s.IgnoreCase = defaults.IgnoreCase;
            s.WordWrap = defaults.WordWrap;
            s.ShowLineNumbers = defaults.ShowLineNumbers;
            s.ShowOnlyChanges = defaults.ShowOnlyChanges;
            s.ContextLines = defaults.ContextLines;
            s.EditorFontSize = defaults.EditorFontSize;
            s.BinaryBytesPerRow = defaults.BinaryBytesPerRow;
        });

        App.ApplyTheme(SettingsService.Instance.Current.Theme);
        LoadFromSettings();
    }
}
