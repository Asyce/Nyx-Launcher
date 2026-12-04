using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nyx_Desktop_App.ViewModels;

namespace Nyx_Desktop_App;

public sealed partial class MainPage
{
    private void RootShell_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout();

    private void ApplyLayout()
    {
        if (GameSelector is null || DashboardGrid is null) return;
        var profile = LauncherLayoutProfile.Fixed;
        var width = RootShell.ActualWidth > 0 ? RootShell.ActualWidth : LauncherLayoutProfile.DesignWidth;
        var narrow = width < 1000;
        var railWidth = width < 700 ? 76 : profile.RailExtent;
        foreach (var game in Games) game.ApplyLayout(profile with
        {
            IconSize = Math.Min(profile.IconSize, railWidth - 16),
            RailExtent = railWidth,
        });

        RailRow.Height = new GridLength(0);
        RailColumn.Width = new GridLength(railWidth);
        ContentColumn.Width = new GridLength(1, GridUnitType.Star);
        LayoutGrid.ColumnDefinitions[2].Width = new GridLength(0);
        PlaceGridItem(RailSurface, 0, 0, 3, 1);
        RailSurface.Width = railWidth;
        RailSurface.VerticalAlignment = VerticalAlignment.Stretch;
        RailBrandRow.Height = new GridLength(96);
        RailContentRow.Height = new GridLength(1, GridUnitType.Star);
        RailAddRow.Height = GridLength.Auto;
        RailSpacerRow.Height = new GridLength(0);
        RailFooterRow.Height = new GridLength(44);
        BrandLockup.Width = railWidth - 4;
        BrandLockup.Height = 90;
        BrandLogo.Width = railWidth - 10;
        BrandLogo.Height = 80;
        AddGameButton.Width = railWidth - 20;
        AddGameButton.Height = 44;
        AddGameButton.Opacity = 0.8;
        KofiButton.Width = railWidth - 12;
        GameSelector.Width = railWidth;
        GameSelector.Height = double.NaN;
        GameSelector.MaxHeight = double.PositiveInfinity;
        GameSelector.VerticalAlignment = VerticalAlignment.Stretch;

        DashboardScrollViewer.Margin = new Thickness(narrow ? 12 : 20, 40, narrow ? 12 : 20, 0);
        DashboardGrid.ColumnSpacing = narrow ? 0 : 20;
        DashboardMainColumn.Width = new GridLength(narrow ? 1 : 3, GridUnitType.Star);
        DashboardSideColumn.Width = narrow ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        PlaceGridItem(BannerContentRegion, 0, 0, 1, 1);
        PlaceGridItem(CombinedStatusPanel, 1, 0, 1, 1);
        PlaceGridItem(AccountAndToolsPanel, narrow ? 2 : 0, narrow ? 0 : 1, narrow ? 1 : 2, 1);
        foreach (var panel in new FrameworkElement[] { BannerContentRegion, ContentPanel, CombinedStatusPanel, AccountAndToolsPanel })
        {
            panel.Width = double.NaN;
            panel.MaxWidth = double.PositiveInfinity;
            panel.Height = double.NaN;
            panel.Margin = new Thickness(0);
            panel.HorizontalAlignment = HorizontalAlignment.Stretch;
            panel.VerticalAlignment = VerticalAlignment.Top;
        }
        ApplyCombinedStatusLayout();
        CombinedStatusPanel.Padding = new Thickness(14, 10, 14, 12);
        CombinedStatusGrid.RowDefinitions[2].Height = GridLength.Auto;
        SignalPanel.MinWidth = 0;
        SignalPanel.MaxHeight = double.PositiveInfinity;
        compactCodeRows = width < 600;
        SetRedemptionCodeMetadataVisibility();
        SetRedemptionCodeRowHeight(36);
        var contentWidth = Math.Max(240, width - railWidth - 56);
        ApplyToolButtonLayout(narrow ? contentWidth : contentWidth * 0.4 - 20, forceStacked: false);

        PlaceGridItem(LowerActionRegion, 2, 1, 1, 2);
        LowerActionRegion.Height = double.NaN;
        LowerActionRegion.Padding = new Thickness(12, 8, 20, 8);
        LowerActionRegion.VerticalAlignment = VerticalAlignment.Stretch;
        LowerActionGrid.ColumnDefinitions.Clear();
        LowerActionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        PlaceGridItem(LaunchStack, 0, 0, 1, 1);
        LaunchStack.Width = Math.Min(profile.LaunchWidth, contentWidth);
        LaunchStack.Height = double.NaN;
        LaunchStack.HorizontalAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        LaunchStack.Margin = new Thickness(0);
        LaunchButton.Width = double.NaN;
        LaunchButton.Height = 94;
        LaunchButton.Margin = new Thickness(0);
        LaunchUtilityButtons.Width = double.NaN;
        LaunchUtilityButtons.Margin = new Thickness(0);
        PengoToolsLabel.Visibility = Visibility.Collapsed;
        NyxToolsStatusText.Visibility = Visibility.Collapsed;
    }
}
