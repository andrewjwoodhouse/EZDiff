// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using EZDiff.Pages;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;

namespace EZDiff;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }
        AppWindow.Resize(new SizeInt32(1360, 840));
    }

    public async Task OpenFilesInCompareAsync(string? originalPath, string? newPath)
    {
        if (NavFrame.CurrentSourcePageType != typeof(HomePage))
        {
            NavFrame.Navigate(typeof(HomePage));
        }

        if (NavFrame.Content is HomePage homePage)
        {
            await homePage.LoadFilesAsync(originalPath, newPath);
        }
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void TitleBar_BackRequested(TitleBar sender, object args)
    {
        if (NavFrame.CanGoBack)
        {
            NavFrame.GoBack();
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            if (NavFrame.CurrentSourcePageType != typeof(SettingsPage))
            {
                NavFrame.Navigate(typeof(SettingsPage));
            }
        }
        else if (args.SelectedItem is NavigationViewItem item)
        {
            Type? targetPage = item.Tag?.ToString() switch
            {
                "home" => typeof(HomePage),
                "about" => typeof(AboutPage),
                _ => null
            };

            if (targetPage is not null && NavFrame.CurrentSourcePageType != targetPage)
            {
                NavFrame.Navigate(targetPage);
            }
        }
    }

    private void NavFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (e.SourcePageType == typeof(SettingsPage))
        {
            NavView.SelectedItem = NavView.SettingsItem;
        }
        else if (e.SourcePageType == typeof(AboutPage))
        {
            NavView.SelectedItem = AboutNavItem;
        }
        else if (e.SourcePageType == typeof(HomePage))
        {
            NavView.SelectedItem = CompareNavItem;
        }
    }
}
