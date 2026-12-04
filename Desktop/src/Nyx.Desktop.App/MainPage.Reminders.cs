using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.AccountStatus;

namespace Nyx_Desktop_App;

public sealed partial class MainPage
{
    private HoyoLabGameBundleRole? reminderRole;
    private string? reminderGame;
    private string? reminderSlot;
    private DateTimeOffset reminderLoadedAt;
    private int reminderGeneration;

    private async Task RefreshAccountRemindersAsync(string game, bool force = false)
    {
        var slot = publisherAccounts.HoyoLabAccounts.ActiveSlotId;
        if (game is not ("gi" or "hsr" or "zzz") || !HasPublisherConsent(game) || slot is null)
        {
            reminderGeneration++;
            reminderRole = null;
            reminderGame = null;
            RenderAccountReminderPreview();
            return;
        }
        if (!force && reminderGame == game && reminderSlot == slot
            && AccountDisplayClock() - reminderLoadedAt < TimeSpan.FromMinutes(1))
        {
            RenderAccountReminderPreview();
            return;
        }
        var generation = ++reminderGeneration;
        reminderRole = null;
        reminderGame = game;
        reminderSlot = slot;
        reminderLoadedAt = AccountDisplayClock();
        RenderAccountReminderPreview();
        var token = pageLease?.CancellationToken ?? CancellationToken.None;
        try
        {
            var bundle = await publisherAccounts.GetGameBundleSnapshotAsync(game, token);
            if (token.IsCancellationRequested || generation != reminderGeneration
                || slot != publisherAccounts.HoyoLabAccounts.ActiveSlotId || !HasPublisherConsent(game)
                || GameSelector?.SelectedItem is not GameLauncherItem selected || selected.Id != game) return;
            reminderRole = bundle?.Roles.FirstOrDefault(role => role.Role.Binding == bundle.SelectedRole);
            RenderAccountReminderPreview();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (generation == reminderGeneration) AccountRemindersButtonText.Text = "Events & resets · unavailable";
        }
    }

    private void RenderAccountReminderPreview()
    {
        if (AccountRemindersButton is null) return;
        AccountRemindersButtonText.Text = "Events & resets";
        if (reminderRole is null || reminderGame is null || reminderSlot is null) return;
        var now = AccountDisplayClock();
        var rows = AccountReminderProjection.Project(reminderGame, reminderRole, now);
        var store = new AccountReminderStore(launcherState.DataDirectory);
        var pending = rows.Count(row => !store.IsDone(
            AccountReminderProjection.MarkerKey(reminderSlot, reminderGame, reminderRole.Role.Binding, row), row, now));
        AccountRemindersButtonText.Text = pending > 0 ? $"Events & resets · {pending} to check"
            : rows.Count > 0 ? "Events & resets · marked done" : "Events & resets · refresh calendar";
        AutomationProperties.SetName(AccountRemindersButton, AccountRemindersButtonText.Text);
    }

    private async void AccountRemindersButton_Click(object sender, RoutedEventArgs e)
    {
        if (publisherAccountActionInFlight || GameSelector?.SelectedItem is not GameLauncherItem selected
            || selected.Id is not ("gi" or "hsr" or "zzz")) return;
        try
        {
            await RefreshAccountRemindersAsync(selected.Id, force: true);
            var role = reminderRole;
            var slot = reminderSlot;
            var game = reminderGame;
            var panel = new StackPanel { Spacing = 12 };
            TextBlock Note(string text) => new()
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                Foreground = (Brush)Application.Current.Resources["MoonBrush"],
            };
            var status = Note(string.Empty);
            AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            bool CurrentContext() => slot is not null && game is not null && role is not null
                && publisherAccounts.HoyoLabAccounts.ActiveSlotId == slot && HasPublisherConsent(game)
                && GameSelector?.SelectedItem is GameLauncherItem current && current.Id == game
                && reminderRole?.Role.Binding == role.Role.Binding;
            void Render()
            {
                panel.Children.Clear();
                if (!CurrentContext())
                {
                    panel.Children.Add(Note("Choose a game account and enable its calendar in Accounts, then reopen Events & resets."));
                    return;
                }
                panel.Children.Add(Note($"{role!.Role.Nickname ?? "Selected account"} · {role.Role.ReadableRegion} · UID {role.Role.Binding.RoleId}"));
                panel.Children.Add(Note("Done is saved on this device for this period. It does not confirm full rewards."));
                var now = AccountDisplayClock();
                var rows = AccountReminderProjection.Project(game!, role, now);
                if (rows.Count == 0) panel.Children.Add(Note("No current period is available in this saved snapshot. Refresh its calendar in Accounts."));
                var store = new AccountReminderStore(launcherState.DataDirectory);
                foreach (var row in rows)
                {
                    var key = AccountReminderProjection.MarkerKey(slot!, game!, role.Role.Binding, row);
                    var done = store.IsDone(key, row, now);
                    var remaining = row.End - now;
                    var deadline = remaining.TotalDays >= 1 ? $"{(int)remaining.TotalDays}d {remaining.Hours}h"
                        : remaining.TotalHours >= 1 ? $"{(int)remaining.TotalHours}h {remaining.Minutes}m" : $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))}m";
                    panel.Children.Add(Note(row.Name));
                    panel.Children.Add(Note($"Ends in {deadline} · {row.End.ToLocalTime():g}"));
                    panel.Children.Add(Note(done ? "Marked done for this period" : row.Incomplete ? "Incomplete in the latest snapshot"
                        : row.ReportedClear ? "A clear is recorded · full rewards not verified" : "Full rewards not verified"));
                    var button = new Button { Content = done ? "Undo done" : "Done for this period", MinHeight = 40 };
                    AutomationProperties.SetName(button, $"{button.Content}: {row.Name}");
                    button.Click += (_, _) =>
                    {
                        if (!CurrentContext()) { Render(); return; }
                        try
                        {
                            var currentTime = AccountDisplayClock();
                            store.SetDone(key, row, !store.IsDone(key, row, currentTime), currentTime);
                            status.Text = string.Empty;
                        }
                        catch (Exception) { status.Text = "The reminder could not be saved. Check that the period is still active and try again."; }
                        Render();
                        RenderAccountReminderPreview();
                    };
                    panel.Children.Add(button);
                }
                panel.Children.Add(status);
            }
            Render();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += (_, _) => Render();
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Events & resets",
                CloseButtonText = "Close",
                Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(160, ActualHeight - 180), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            };
            timer.Start();
            try { await dialog.ShowAsync(); }
            finally { timer.Stop(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { HeroDescription.Text = "Events & resets could not open. Your saved data is unchanged."; }
    }
}
