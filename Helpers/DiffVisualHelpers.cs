// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using EZDiff.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace EZDiff.Helpers;

public enum DiffSurfaceRole
{
    None,
    Unchanged,
    Added,
    Removed,
    Moved,
    Filler
}

public enum DiffGutterRole
{
    None,
    Added,
    Removed,
    Modified,
    Moved
}

public enum DiffHighlightRole
{
    None,
    Removed,
    Added
}

/// <summary>
/// Theme-reactive attached properties for rendering diff row backgrounds, gutters,
/// and inline TextHighlighter spans safely inside virtualized ListViews without leaking callbacks.
/// </summary>
public static class DiffVisualHelpers
{
    public static readonly DependencyProperty SurfaceRoleProperty =
        DependencyProperty.RegisterAttached(
            "SurfaceRole",
            typeof(DiffSurfaceRole),
            typeof(DiffVisualHelpers),
            new PropertyMetadata(DiffSurfaceRole.None, OnSurfaceRoleChanged));

    public static DiffSurfaceRole GetSurfaceRole(DependencyObject obj) => (DiffSurfaceRole)obj.GetValue(SurfaceRoleProperty);
    public static void SetSurfaceRole(DependencyObject obj, DiffSurfaceRole value) => obj.SetValue(SurfaceRoleProperty, value);

    public static readonly DependencyProperty GutterRoleProperty =
        DependencyProperty.RegisterAttached(
            "GutterRole",
            typeof(DiffGutterRole),
            typeof(DiffVisualHelpers),
            new PropertyMetadata(DiffGutterRole.None, OnGutterRoleChanged));

    public static DiffGutterRole GetGutterRole(DependencyObject obj) => (DiffGutterRole)obj.GetValue(GutterRoleProperty);
    public static void SetGutterRole(DependencyObject obj, DiffGutterRole value) => obj.SetValue(GutterRoleProperty, value);

    public static readonly DependencyProperty HighlightSpansProperty =
        DependencyProperty.RegisterAttached(
            "HighlightSpans",
            typeof(IReadOnlyList<HighlightSpan>),
            typeof(DiffVisualHelpers),
            new PropertyMetadata(null, OnHighlightsChanged));

    public static IReadOnlyList<HighlightSpan>? GetHighlightSpans(DependencyObject obj) =>
        (IReadOnlyList<HighlightSpan>?)obj.GetValue(HighlightSpansProperty);

    public static void SetHighlightSpans(DependencyObject obj, IReadOnlyList<HighlightSpan>? value) =>
        obj.SetValue(HighlightSpansProperty, value);

    public static readonly DependencyProperty HighlightRoleProperty =
        DependencyProperty.RegisterAttached(
            "HighlightRole",
            typeof(DiffHighlightRole),
            typeof(DiffVisualHelpers),
            new PropertyMetadata(DiffHighlightRole.None, OnHighlightsChanged));

    public static DiffHighlightRole GetHighlightRole(DependencyObject obj) =>
        (DiffHighlightRole)obj.GetValue(HighlightRoleProperty);

    public static void SetHighlightRole(DependencyObject obj, DiffHighlightRole value) =>
        obj.SetValue(HighlightRoleProperty, value);

    private static readonly DependencyProperty LifecycleWiredProperty =
        DependencyProperty.RegisterAttached(
            "LifecycleWired",
            typeof(bool),
            typeof(DiffVisualHelpers),
            new PropertyMetadata(false));

    private static readonly DependencyProperty IsActiveSubscriptionProperty =
        DependencyProperty.RegisterAttached(
            "IsActiveSubscription",
            typeof(bool),
            typeof(DiffVisualHelpers),
            new PropertyMetadata(false));

    private static readonly DependencyProperty TextCallbackTokenProperty =
        DependencyProperty.RegisterAttached(
            "TextCallbackToken",
            typeof(long),
            typeof(DiffVisualHelpers),
            new PropertyMetadata(0L));

    private static void OnSurfaceRoleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Panel panel)
        {
            EnsureLifecycleWired(panel);
            ApplySurface(panel, (DiffSurfaceRole)e.NewValue);
        }
        else if (d is Border border)
        {
            EnsureLifecycleWired(border);
            ApplySurface(border, (DiffSurfaceRole)e.NewValue);
        }
    }

    private static void OnGutterRoleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Border border)
        {
            EnsureLifecycleWired(border);
            ApplyGutter(border, (DiffGutterRole)e.NewValue);
        }
    }

    private static void OnHighlightsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock textBlock)
        {
            EnsureLifecycleWired(textBlock);
            ApplyHighlights(textBlock);
        }
    }

    private static void EnsureLifecycleWired(FrameworkElement element)
    {
        if (!(bool)element.GetValue(LifecycleWiredProperty))
        {
            element.SetValue(LifecycleWiredProperty, true);
            element.Loaded += OnElementLoaded;
            element.Unloaded += OnElementUnloaded;
        }

        ActivateSubscriptions(element);
    }

    private static void ActivateSubscriptions(FrameworkElement element)
    {
        if ((bool)element.GetValue(IsActiveSubscriptionProperty))
        {
            return;
        }

        element.SetValue(IsActiveSubscriptionProperty, true);
        element.ActualThemeChanged += OnElementActualThemeChanged;

        if (element is TextBlock tb)
        {
            long token = tb.RegisterPropertyChangedCallback(TextBlock.TextProperty, OnTextBlockTextChanged);
            tb.SetValue(TextCallbackTokenProperty, token);
        }
    }

    private static void DeactivateSubscriptions(FrameworkElement element)
    {
        if (!(bool)element.GetValue(IsActiveSubscriptionProperty))
        {
            return;
        }

        element.SetValue(IsActiveSubscriptionProperty, false);
        element.ActualThemeChanged -= OnElementActualThemeChanged;

        if (element is TextBlock tb)
        {
            long token = (long)tb.GetValue(TextCallbackTokenProperty);
            if (token != 0L)
            {
                tb.SetValue(TextCallbackTokenProperty, 0L);
                try
                {
                    tb.UnregisterPropertyChangedCallback(TextBlock.TextProperty, token);
                }
                catch
                {
                    // Element may already be tearing down with the XAML island.
                }
            }
        }
    }

    private static void OnElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            ActivateSubscriptions(element);
            RefreshElementVisuals(element);
        }
    }

    private static void OnElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            DeactivateSubscriptions(element);
        }
    }

    private static void OnTextBlockTextChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (sender is TextBlock tb)
        {
            ApplyHighlights(tb);
        }
    }

    private static void OnElementActualThemeChanged(FrameworkElement sender, object args)
    {
        RefreshElementVisuals(sender);
    }

    private static void RefreshElementVisuals(FrameworkElement element)
    {
        if (element is Panel panel)
        {
            ApplySurface(panel, GetSurfaceRole(panel));
        }
        else if (element is Border border)
        {
            DiffSurfaceRole surface = GetSurfaceRole(border);
            if (surface != DiffSurfaceRole.None)
            {
                ApplySurface(border, surface);
            }

            DiffGutterRole gutter = GetGutterRole(border);
            if (gutter != DiffGutterRole.None)
            {
                ApplyGutter(border, gutter);
            }
        }
        else if (element is TextBlock tb)
        {
            ApplyHighlights(tb);
        }
    }

    private static void ApplySurface(Panel panel, DiffSurfaceRole role)
    {
        try
        {
            panel.Background = ResolveSurfaceBrush(panel, role);
        }
        catch
        {
            // Ignore transient WinRT errors during visual tree teardown.
        }
    }

    private static void ApplySurface(Border border, DiffSurfaceRole role)
    {
        try
        {
            border.Background = ResolveSurfaceBrush(border, role);
        }
        catch
        {
            // Ignore transient WinRT errors during visual tree teardown.
        }
    }

    private static void ApplyGutter(Border border, DiffGutterRole role)
    {
        try
        {
            string? resourceKey = role switch
            {
                DiffGutterRole.Added => "DiffAddedGutterBrush",
                DiffGutterRole.Removed => "DiffRemovedGutterBrush",
                DiffGutterRole.Modified => "DiffModifiedGutterBrush",
                DiffGutterRole.Moved => "DiffMovedGutterBrush",
                _ => null
            };

            border.Background = resourceKey is not null
                ? ResolveThemeBrush(border, resourceKey)
                : null;
        }
        catch
        {
            // Ignore transient WinRT errors during visual tree teardown.
        }
    }

    private static void ApplyHighlights(TextBlock textBlock)
    {
        try
        {
            if (textBlock.TextHighlighters.Count > 0)
            {
                textBlock.TextHighlighters.Clear();
            }

            IReadOnlyList<HighlightSpan>? spans = GetHighlightSpans(textBlock);
            DiffHighlightRole role = GetHighlightRole(textBlock);
            if (spans is null || spans.Count == 0 || role == DiffHighlightRole.None)
            {
                return;
            }

            string text = textBlock.Text ?? string.Empty;
            if (text.Length == 0)
            {
                return;
            }

            string resourceKey = role == DiffHighlightRole.Removed
                ? "DiffRemovedInlineHighlightBrush"
                : "DiffAddedInlineHighlightBrush";

            TextHighlighter highlighter = new()
            {
                Background = ResolveThemeBrush(textBlock, resourceKey),
                Foreground = ResolveThemeBrush(textBlock, "DiffInlineHighlightForegroundBrush")
            };

            for (int i = 0; i < spans.Count; i++)
            {
                HighlightSpan span = spans[i];
                if (span.StartIndex < 0 || span.Length <= 0 || span.StartIndex >= text.Length)
                {
                    continue;
                }

                int clampedLength = Math.Min(span.Length, text.Length - span.StartIndex);
                if (clampedLength > 0)
                {
                    highlighter.Ranges.Add(new TextRange { StartIndex = span.StartIndex, Length = clampedLength });
                }
            }

            if (highlighter.Ranges.Count > 0)
            {
                textBlock.TextHighlighters.Add(highlighter);
            }
        }
        catch
        {
            // Ignore transient WinRT errors if the element is detaching during window close.
        }
    }

    private static Brush? ResolveSurfaceBrush(FrameworkElement element, DiffSurfaceRole role)
    {
        string? resourceKey = role switch
        {
            DiffSurfaceRole.Added => "DiffAddedRowBackgroundBrush",
            DiffSurfaceRole.Removed => "DiffRemovedRowBackgroundBrush",
            DiffSurfaceRole.Moved => "DiffMovedRowBackgroundBrush",
            DiffSurfaceRole.Filler => "DiffFillerBackgroundBrush",
            _ => null
        };

        return resourceKey is not null
            ? ResolveThemeBrush(element, resourceKey)
            : null;
    }

    private static Brush? ResolveThemeBrush(FrameworkElement element, string resourceKey)
    {
        try
        {
            string themeKey = element.ActualTheme == ElementTheme.Light ? "Light" : "Default";
            if (Application.Current?.Resources?.ThemeDictionaries.TryGetValue(themeKey, out object? dictObj) == true
                && dictObj is ResourceDictionary themeDict
                && themeDict.TryGetValue(resourceKey, out object? brushObj)
                && brushObj is Brush themedBrush)
            {
                return themedBrush;
            }

            if (Application.Current?.Resources?.TryGetValue(resourceKey, out object? fallbackObj) == true
                && fallbackObj is Brush fallbackBrush)
            {
                return fallbackBrush;
            }
        }
        catch
        {
            // Ignore if resources are unavailable during app shutdown.
        }

        return null;
    }
}
