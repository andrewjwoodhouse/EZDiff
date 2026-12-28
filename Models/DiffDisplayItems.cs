// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using EZDiff.Helpers;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Windows.UI.Text;

namespace EZDiff.Models;

/// <summary>
/// Presentation wrapper for a synchronized Text / .docx side-by-side diff row.
/// Respects OriginalOnLeft (true by default) and labels alignment gaps & moved lines clearly.
/// </summary>
public sealed class TextDiffDisplayRow
{
    public TextDiffDisplayRow(TextDiffRow source, bool originalOnLeft, bool showLineNumbers, bool wordWrap, double fontSize)
    {
        Source = source;
        OriginalOnLeft = originalOnLeft;
        LineNumberVisibility = showLineNumbers ? Visibility.Visible : Visibility.Collapsed;
        TextWrappingMode = wordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        FontSize = fontSize;

        string origLineNum = source.HasOriginalContent ? source.OriginalLineNumberDisplay : "·";
        string newLineNum = source.HasNewContent ? source.NewLineNumberDisplay : "·";

        string origMoveBadge = string.Empty;
        string newMoveBadge = string.Empty;
        string origPlaceholder = string.Empty;
        string newPlaceholder = string.Empty;

        if (source.Kind == DiffRowKind.Removed)
        {
            if (source.IsMoved)
            {
                origMoveBadge = $"Moved → L{source.MovedPartnerLineNumber}";
                newPlaceholder = $"Moved to line {source.MovedPartnerLineNumber} in New";
            }
            else
            {
                newPlaceholder = "Removed — not in New";
            }
        }
        else if (source.Kind == DiffRowKind.Added)
        {
            if (source.IsMoved)
            {
                newMoveBadge = $"Moved ← L{source.MovedPartnerLineNumber}";
                origPlaceholder = $"Moved from line {source.MovedPartnerLineNumber} in Original";
            }
            else
            {
                origPlaceholder = "Added — not in Original";
            }
        }

        (DiffSurfaceRole origSurf, DiffSurfaceRole newSurf, DiffGutterRole origGut, DiffGutterRole newGut) = source.Kind switch
        {
            DiffRowKind.Removed when source.IsMoved => (DiffSurfaceRole.Moved, DiffSurfaceRole.Filler, DiffGutterRole.Moved, DiffGutterRole.None),
            DiffRowKind.Added when source.IsMoved => (DiffSurfaceRole.Filler, DiffSurfaceRole.Moved, DiffGutterRole.None, DiffGutterRole.Moved),
            DiffRowKind.Removed => (DiffSurfaceRole.Removed, DiffSurfaceRole.Filler, DiffGutterRole.Removed, DiffGutterRole.None),
            DiffRowKind.Added => (DiffSurfaceRole.Filler, DiffSurfaceRole.Added, DiffGutterRole.None, DiffGutterRole.Added),
            DiffRowKind.Modified => (DiffSurfaceRole.Removed, DiffSurfaceRole.Added, DiffGutterRole.Modified, DiffGutterRole.Modified),
            _ => (DiffSurfaceRole.Unchanged, DiffSurfaceRole.Unchanged, DiffGutterRole.None, DiffGutterRole.None)
        };

        if (originalOnLeft)
        {
            LeftLineNumber = origLineNum;
            RightLineNumber = newLineNum;
            LeftText = source.OriginalText;
            RightText = source.NewText;
            LeftSectionTag = source.OriginalSectionTag;
            RightSectionTag = source.NewSectionTag;
            LeftMoveBadge = origMoveBadge;
            RightMoveBadge = newMoveBadge;
            LeftPlaceholder = origPlaceholder;
            RightPlaceholder = newPlaceholder;
            LeftFontWeight = source.OriginalIsHeading ? FontWeights.SemiBold : FontWeights.Normal;
            RightFontWeight = source.NewIsHeading ? FontWeights.SemiBold : FontWeights.Normal;
            LeftHighlights = source.OriginalHighlights;
            RightHighlights = source.NewHighlights;
            LeftHighlightRole = DiffHighlightRole.Removed;
            RightHighlightRole = DiffHighlightRole.Added;
            LeftSurface = origSurf;
            RightSurface = newSurf;
            LeftGutter = origGut;
            RightGutter = newGut;
        }
        else
        {
            LeftLineNumber = newLineNum;
            RightLineNumber = origLineNum;
            LeftText = source.NewText;
            RightText = source.OriginalText;
            LeftSectionTag = source.NewSectionTag;
            RightSectionTag = source.OriginalSectionTag;
            LeftMoveBadge = newMoveBadge;
            RightMoveBadge = origMoveBadge;
            LeftPlaceholder = newPlaceholder;
            RightPlaceholder = origPlaceholder;
            LeftFontWeight = source.NewIsHeading ? FontWeights.SemiBold : FontWeights.Normal;
            RightFontWeight = source.OriginalIsHeading ? FontWeights.SemiBold : FontWeights.Normal;
            LeftHighlights = source.NewHighlights;
            RightHighlights = source.OriginalHighlights;
            LeftHighlightRole = DiffHighlightRole.Added;
            RightHighlightRole = DiffHighlightRole.Removed;
            LeftSurface = newSurf;
            RightSurface = origSurf;
            LeftGutter = newGut;
            RightGutter = origGut;
        }
    }

    public TextDiffRow Source { get; }
    public bool OriginalOnLeft { get; }
    public string LeftLineNumber { get; }
    public string RightLineNumber { get; }
    public string LeftText { get; }
    public string RightText { get; }
    public string LeftSectionTag { get; }
    public string RightSectionTag { get; }
    public string LeftMoveBadge { get; }
    public string RightMoveBadge { get; }
    public string LeftPlaceholder { get; }
    public string RightPlaceholder { get; }

    public Visibility LeftSectionTagVisibility => string.IsNullOrEmpty(LeftSectionTag) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RightSectionTagVisibility => string.IsNullOrEmpty(RightSectionTag) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LeftMoveBadgeVisibility => string.IsNullOrEmpty(LeftMoveBadge) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RightMoveBadgeVisibility => string.IsNullOrEmpty(RightMoveBadge) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LeftPlaceholderVisibility => string.IsNullOrEmpty(LeftPlaceholder) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RightPlaceholderVisibility => string.IsNullOrEmpty(RightPlaceholder) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LeftTextVisibility => string.IsNullOrEmpty(LeftPlaceholder) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RightTextVisibility => string.IsNullOrEmpty(RightPlaceholder) ? Visibility.Visible : Visibility.Collapsed;

    public FontWeight LeftFontWeight { get; }
    public FontWeight RightFontWeight { get; }
    public IReadOnlyList<HighlightSpan> LeftHighlights { get; }
    public IReadOnlyList<HighlightSpan> RightHighlights { get; }
    public DiffHighlightRole LeftHighlightRole { get; }
    public DiffHighlightRole RightHighlightRole { get; }
    public DiffSurfaceRole LeftSurface { get; }
    public DiffSurfaceRole RightSurface { get; }
    public DiffGutterRole LeftGutter { get; }
    public DiffGutterRole RightGutter { get; }
    public Visibility LineNumberVisibility { get; }
    public TextWrapping TextWrappingMode { get; }
    public double FontSize { get; }
    public string CenterMarker => Source.CenterMarker;
    public int OriginalRowIndex => Source.RowIndex;
}

/// <summary>
/// Presentation wrapper for a synchronized Binary Hex + ASCII side-by-side diff row.
/// </summary>
public sealed class BinaryDiffDisplayRow
{
    public BinaryDiffDisplayRow(BinaryDiffRow source, bool originalOnLeft, double fontSize)
    {
        Source = source;
        FontSize = Math.Min(fontSize, 14.0);
        OffsetHex = source.OffsetHex;

        if (originalOnLeft)
        {
            LeftHex = source.OriginalHex;
            RightHex = source.NewHex;
            LeftAscii = source.OriginalAscii;
            RightAscii = source.NewAscii;
            LeftHexHighlights = source.OriginalHexHighlights;
            RightHexHighlights = source.NewHexHighlights;
            LeftAsciiHighlights = source.OriginalAsciiHighlights;
            RightAsciiHighlights = source.NewAsciiHighlights;
            LeftHighlightRole = DiffHighlightRole.Removed;
            RightHighlightRole = DiffHighlightRole.Added;

            (LeftSurface, RightSurface, LeftGutter, RightGutter) = source.Kind switch
            {
                DiffRowKind.Removed => (DiffSurfaceRole.Removed, DiffSurfaceRole.Filler, DiffGutterRole.Removed, DiffGutterRole.None),
                DiffRowKind.Added => (DiffSurfaceRole.Filler, DiffSurfaceRole.Added, DiffGutterRole.None, DiffGutterRole.Added),
                DiffRowKind.Modified => (DiffSurfaceRole.Removed, DiffSurfaceRole.Added, DiffGutterRole.Modified, DiffGutterRole.Modified),
                _ => (DiffSurfaceRole.Unchanged, DiffSurfaceRole.Unchanged, DiffGutterRole.None, DiffGutterRole.None)
            };
        }
        else
        {
            LeftHex = source.NewHex;
            RightHex = source.OriginalHex;
            LeftAscii = source.NewAscii;
            RightAscii = source.OriginalAscii;
            LeftHexHighlights = source.NewHexHighlights;
            RightHexHighlights = source.OriginalHexHighlights;
            LeftAsciiHighlights = source.NewAsciiHighlights;
            RightAsciiHighlights = source.OriginalAsciiHighlights;
            LeftHighlightRole = DiffHighlightRole.Added;
            RightHighlightRole = DiffHighlightRole.Removed;

            (LeftSurface, RightSurface, LeftGutter, RightGutter) = source.Kind switch
            {
                DiffRowKind.Removed => (DiffSurfaceRole.Filler, DiffSurfaceRole.Removed, DiffGutterRole.None, DiffGutterRole.Removed),
                DiffRowKind.Added => (DiffSurfaceRole.Added, DiffSurfaceRole.Filler, DiffGutterRole.Added, DiffGutterRole.None),
                DiffRowKind.Modified => (DiffSurfaceRole.Added, DiffSurfaceRole.Removed, DiffGutterRole.Modified, DiffGutterRole.Modified),
                _ => (DiffSurfaceRole.Unchanged, DiffSurfaceRole.Unchanged, DiffGutterRole.None, DiffGutterRole.None)
            };
        }
    }

    public BinaryDiffRow Source { get; }
    public string OffsetHex { get; }
    public string LeftHex { get; }
    public string RightHex { get; }
    public string LeftAscii { get; }
    public string RightAscii { get; }
    public IReadOnlyList<HighlightSpan> LeftHexHighlights { get; }
    public IReadOnlyList<HighlightSpan> RightHexHighlights { get; }
    public IReadOnlyList<HighlightSpan> LeftAsciiHighlights { get; }
    public IReadOnlyList<HighlightSpan> RightAsciiHighlights { get; }
    public DiffHighlightRole LeftHighlightRole { get; }
    public DiffHighlightRole RightHighlightRole { get; }
    public DiffSurfaceRole LeftSurface { get; }
    public DiffSurfaceRole RightSurface { get; }
    public DiffGutterRole LeftGutter { get; }
    public DiffGutterRole RightGutter { get; }
    public double FontSize { get; }
    public string CenterMarker => Source.CenterMarker;
    public int OriginalRowIndex => Source.RowIndex;
}
