using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nyx.Desktop.Core.Exports;
using Nyx.Desktop.Core.State;
using Nyx.Desktop.Infrastructure.Exports;

namespace Nyx_Desktop_App;

public sealed partial class MainPage
{
    private bool savedProfileDialogOpen;

    private async void SavedGameProfiles_Click(object sender, RoutedEventArgs e)
    {
        if (savedProfileDialogOpen) return;
        savedProfileDialogOpen = true;
        using var lifetime = new CancellationTokenSource();
        void Leave(object unused, RoutedEventArgs args) => lifetime.Cancel();
        Unloaded += Leave;
        try
        {
            var root = launcherState.DataDirectory;
            var panel = new StackPanel { Spacing = 12 };
            var profiles = new ComboBox { Header = "Game profile", HorizontalAlignment = HorizontalAlignment.Stretch };
            var copies = new ComboBox { Header = "Saved observation", HorizontalAlignment = HorizontalAlignment.Stretch };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Checking saved copies…" };
            AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            var outcome = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var refresh = new Button { Content = "Refresh", IsEnabled = false };
            var locate = new Button { Content = "Show selected file in folder", IsEnabled = false };
            foreach (var element in new FrameworkElement[] { profiles, copies, status, outcome, locate, refresh })
                panel.Children.Add(element);
            var available = Array.Empty<LocalProfileCopy>();
            var gameProfiles = Array.Empty<LocalGameProfile>();
            var observations = Array.Empty<LocalProfileCopy>();
            LocalProfileCopy? selected = null;

            void ShowSelection()
            {
                selected = copies.SelectedIndex >= 0 && copies.SelectedIndex < observations.Length ? observations[copies.SelectedIndex] : null;
                locate.IsEnabled = selected is not null;
                if (selected is null) { outcome.Text = ""; return; }
                var item = selected;
                var kind = item.Kind == "pulls" ? ExportKind.Pulls : ExportKind.Achievements;
                var configured = launcherState.Snapshot.Export.Games.GetValueOrDefault(item.Profile.Game);
                var achievementSource = item.Profile.Game == "hsr" && configured?.PullsArmed == true
                    ? AchievementExportSources.Game : configured?.AchievementSource;
                var enabled = ExportProviderCatalog.GetEnabled(item.Profile.Game, launcherState.Snapshot.Preferences.FeatureFlags, achievementSource);
                var access = enabled.Supports(kind)
                    ? "The launcher can save completed exports when this lane is enabled for a Nyx launch."
                    : "Automatic export is unavailable with the current settings.";
                outcome.Text = access + " Manual file import is available in Pengo Accounts.";
                if (!latestExportJobs.TryGetValue(item.Profile.Game, out var jobId)) return;
                var job = exports.GetSnapshot(jobId);
                var task = kind == ExportKind.Pulls ? job.Pulls : job.Achievements;
                var activity = task.State switch
                {
                    ExportTaskState.Preparing or ExportTaskState.Running => "Checking.",
                    ExportTaskState.Failed => "Failed. The previous observation is still saved.",
                    ExportTaskState.Canceled => "Canceled.",
                    ExportTaskState.Unsupported => "Unavailable.",
                    ExportTaskState.Succeeded => "Completed.",
                    _ => null
                };
                if (activity is not null) outcome.Text += "\nLatest export for the game: " + activity;
            }
            void ShowProfile()
            {
                var idx = profiles.SelectedIndex;
                observations = idx < 0 || idx >= gameProfiles.Length ? [] :
                    available.Where(v => v.Profile == gameProfiles[idx]).OrderByDescending(v => v.ObservedAt)
                        .ThenBy(v => v.Name, StringComparer.Ordinal).ToArray();
                copies.ItemsSource = observations.Select(v =>
                    $"{(v.Kind == "pulls" ? "Pull history" : "Achievements")} · {v.ObservedAt.ToLocalTime():g} · {v.Name[^13..^5]}").ToArray();
                copies.SelectedIndex = observations.Length == 0 ? -1 : 0;
                ShowSelection();
            }
            async Task RefreshAsync()
            {
                refresh.IsEnabled = false;
                var chosen = selected;
                try
                {
                    var scanned = await Task.Run(() => LocalAccountProfiles.ListAsync(root, lifetime.Token), lifetime.Token);
                    if (lifetime.IsCancellationRequested) return;
                    available = scanned.Copies.ToArray();
                    gameProfiles = available.Select(v => v.Profile).Distinct().OrderBy(v => v.Game, StringComparer.Ordinal)
                        .ThenBy(v => v.Server, StringComparer.Ordinal).ThenBy(v => v.Uid, StringComparer.Ordinal)
                        .ThenBy(v => v.LegacyId, StringComparer.Ordinal).ToArray();
                    profiles.ItemsSource = gameProfiles.Select(v =>
                        $"{Games.FirstOrDefault(g => g.Id == v.Game)?.DisplayName ?? v.Game} · {v.Server ?? "Unknown server"} · {v.Uid ?? "Unknown UID"}" +
                        (v.LegacyId is null ? "" : $" · Copy {v.LegacyId}")).ToArray();
                    profiles.SelectedIndex = gameProfiles.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(gameProfiles, chosen?.Profile));
                    ShowProfile();
                    var previous = Array.FindIndex(observations, v => v.Name == chosen?.Name);
                    if (previous >= 0) copies.SelectedIndex = previous;
                    status.Text = available.Length == 0 ? "No verified exports saved on this device." :
                        $"{available.Length} verified saved {(available.Length == 1 ? "observation" : "observations")}.";
                    if (scanned.Unreadable > 0) status.Text += $" Could not verify {scanned.Unreadable} file(s).";
                    if (scanned.Limited) status.Text += " The local storage limit was reached during review.";
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception) { if (!lifetime.IsCancellationRequested) status.Text = "The saved profiles could not be refreshed."; }
                finally { if (!lifetime.IsCancellationRequested) refresh.IsEnabled = true; }
            }
            profiles.SelectionChanged += (_, _) => ShowProfile();
            copies.SelectionChanged += (_, _) => ShowSelection();
            refresh.Click += async (_, _) => await RefreshAsync();
            locate.Click += async (_, _) =>
            {
                var item = selected;
                if (item is null) return;
                try
                {
                    var filePath = await LocalAccountProfiles.ResolveVerifiedPathAsync(root, item.Name, lifetime.Token);
                    if (lifetime.IsCancellationRequested || item != selected) return;
                    var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(filePath)!);
                    var file = await folder.GetFileAsync(item.Name);
                    var options = new Windows.System.FolderLauncherOptions();
                    options.ItemsToSelect.Add(file);
                    if (!lifetime.IsCancellationRequested && item == selected && !await Windows.System.Launcher.LaunchFolderAsync(folder, options))
                        status.Text = "Windows could not show the selected file.";
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception) { if (!lifetime.IsCancellationRequested) status.Text = "The selected copy could not be verified or opened."; }
            };
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Saved game profiles",
                CloseButtonText = "Close",
                Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(160, ActualHeight - 190) }
            };
            var initial = RefreshAsync();
            try { await dialog.ShowAsync(); }
            finally { lifetime.Cancel(); await initial; }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { NyxToolsStatusText.Text = "Saved game profiles could not open."; }
        finally { Unloaded -= Leave; savedProfileDialogOpen = false; }
    }
}
