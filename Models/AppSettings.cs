// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

namespace EZDiff.Models;

public enum AppThemePreference
{
    Default = 0,
    Light = 1,
    Dark = 2
}

public sealed class AppSettings
{
    public AppThemePreference Theme { get; set; } = AppThemePreference.Default;

    /// <summary>
    /// By default, the Original file is shown on the left and the New file on the right.
    /// </summary>
    public bool OriginalOnLeft { get; set; } = true;

    public bool IgnoreWhitespace { get; set; } = false;

    public bool IgnoreCase { get; set; } = false;

    public bool WordWrap { get; set; } = true;

    public bool ShowLineNumbers { get; set; } = true;

    public bool ShowOnlyChanges { get; set; } = false;

    public int ContextLines { get; set; } = 3;

    public double EditorFontSize { get; set; } = 13.0;

    public int BinaryBytesPerRow { get; set; } = 16;

    public AppSettings Clone() => new()
    {
        Theme = Theme,
        OriginalOnLeft = OriginalOnLeft,
        IgnoreWhitespace = IgnoreWhitespace,
        IgnoreCase = IgnoreCase,
        WordWrap = WordWrap,
        ShowLineNumbers = ShowLineNumbers,
        ShowOnlyChanges = ShowOnlyChanges,
        ContextLines = ContextLines,
        EditorFontSize = EditorFontSize,
        BinaryBytesPerRow = BinaryBytesPerRow
    };
}

