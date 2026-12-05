using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.AccountStatus;
using Nyx.Desktop.Infrastructure.Accounts;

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
            var syncRefreshFailed = false;
            try
            {
                var linked = app.PengoAccounts.CurrentDevice;
                if (linked is not null && linked.ExpiresAt > AccountDisplayClock() && reminderRole is { } currentRole)
                {
                    var profile = new AccountReminderProfile(game, currentRole.Role.Binding.Server, currentRole.Role.Binding.RoleId);
                    var saved = app.PengoAccounts.GetReminders(linked, profile);
                    if (saved.Enabled)
                    {
                        var now = AccountDisplayClock();
                        var source = AccountReminderSyncRules.FromLocal(profile, AccountReminderProjection.Project(game, currentRole, now), _ => false, now);
                        app.PengoAccounts.RefreshReminderSchedule(linked, source, saved.LocalRevision);
                    }
                }
            }
            catch (Exception) { syncRefreshFailed = true; }
            RenderAccountReminderPreview();
            if (syncRefreshFailed) AccountRemindersButtonText.Text += " · sync needs review";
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
        LauncherReminderView? synced = null;
        try
        {
            var linked = app.PengoAccounts.CurrentDevice;
            if (linked is not null && linked.ExpiresAt > now)
                synced = app.PengoAccounts.GetReminders(linked, new(reminderGame, reminderRole.Role.Binding.Server, reminderRole.Role.Binding.RoleId));
            if (synced is { Enabled: true, Snapshot: not null }) rows = AccountReminderSyncRules.Project(synced.Snapshot, now);
        }
        catch (Exception) { /* Local markers remain usable when sync is unavailable. */ }
        var pending = rows.Count(row => synced is { Enabled: true, Snapshot: not null }
            ? !synced.Snapshot.Payload.Rows.Any(saved => saved.Id == AccountReminderSyncRules.PeriodId(row) && AccountReminderSyncRules.IsDone(saved, now))
            : !store.IsDone(AccountReminderProjection.MarkerKey(reminderSlot, reminderGame, reminderRole.Role.Binding, row), row, now));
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
            var linked = app.PengoAccounts.CurrentDevice;
            var profile = role is null || game is null ? null : new AccountReminderProfile(game, role.Role.Binding.Server, role.Role.Binding.RoleId);
            LauncherReminderReview? reviewed = null;
            var syncBusy = false;
            using var reminderLifetime = new CancellationTokenSource();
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
            bool LinkedContext() => CurrentContext() && linked is not null && profile is not null
                && app.PengoAccounts.CurrentDevice == linked && linked.ExpiresAt > AccountDisplayClock();
            AccountReminderSyncSnapshot LocalSnapshot()
            {
                var now = AccountDisplayClock();
                var store = new AccountReminderStore(launcherState.DataDirectory);
                return AccountReminderSyncRules.FromLocal(profile!, AccountReminderProjection.Project(game!, role!, now),
                    row => store.IsDone(AccountReminderProjection.MarkerKey(slot!, game!, role!.Role.Binding, row), row, now), now);
            }
            async Task SyncAction(Func<Task> action)
            {
                if (!LinkedContext() || syncBusy) return;
                syncBusy = true; Render();
                try { await action(); if (LinkedContext()) status.Text = "Review the reminder state and any pending changes above."; }
                catch (Exception) { if (CurrentContext()) status.Text = "Reminder sync was not confirmed. Saved local data and pending operations are preserved."; }
                finally { syncBusy = false; if (!reminderLifetime.IsCancellationRequested) Render(); }
            }
            if (LinkedContext())
            {
                try
                {
                    var saved = app.PengoAccounts.GetReminders(linked!, profile!);
                    if (saved.Enabled) app.PengoAccounts.RefreshReminderSchedule(linked!, LocalSnapshot(), saved.LocalRevision);
                }
                catch (Exception) { status.Text = "Saved reminder sync needs review. Local marks are still available."; }
            }
            void Render()
            {
                panel.Children.Clear();
                if (!CurrentContext())
                {
                    panel.Children.Add(Note("Choose a game account and enable its calendar in Accounts, then reopen Events & resets."));
                    return;
                }
                panel.Children.Add(Note($"{role!.Role.Nickname ?? "Selected account"} · {role.Role.ReadableRegion} · UID {role.Role.Binding.RoleId}"));
                panel.Children.Add(Note("Done applies to this exact account and period. It does not confirm full rewards."));
                var now = AccountDisplayClock();
                var rows = AccountReminderProjection.Project(game!, role, now);
                var store = new AccountReminderStore(launcherState.DataDirectory);
                LauncherReminderView? synced = null;
                if (LinkedContext())
                {
                    try { synced = app.PengoAccounts.GetReminders(linked!, profile!); }
                    catch (Exception) { status.Text = "Saved reminder sync could not be read. Local marks are shown."; }
                }
                if (synced is { Enabled: true, Snapshot: not null }) rows = AccountReminderSyncRules.Project(synced.Snapshot, now);
                if (rows.Count == 0) panel.Children.Add(Note("No current period is available in this saved snapshot. Refresh its calendar in Accounts."));
                panel.Children.Add(Note(synced?.Enabled == true
                    ? $"Using reminders for Pengo account …{linked!.OwnerId[^Math.Min(6, linked.OwnerId.Length)..]}. {(synced.NeedsReview ? "Cloud changes need a choice." : synced.Waiting ? "Changes are saved here and waiting for confirmation." : "Last saved cloud revision confirmed.")}"
                    : "Local marks remain on this device until you explicitly choose to sync them."));
                foreach (var row in rows)
                {
                    var key = AccountReminderProjection.MarkerKey(slot!, game!, role.Role.Binding, row);
                    var periodId = AccountReminderSyncRules.PeriodId(row);
                    var savedRow = synced?.Enabled == true ? synced.Snapshot?.Payload.Rows.SingleOrDefault(item => item.Id == periodId) : null;
                    var done = synced?.Enabled == true ? savedRow is not null && AccountReminderSyncRules.IsDone(savedRow, now) : store.IsDone(key, row, now);
                    var remaining = row.End - now;
                    var deadline = remaining.TotalDays >= 1 ? $"{(int)remaining.TotalDays}d {remaining.Hours}h"
                        : remaining.TotalHours >= 1 ? $"{(int)remaining.TotalHours}h {remaining.Minutes}m" : $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))}m";
                    panel.Children.Add(Note(row.Name));
                    if (AccountReminderProjection.IsDueSoon(row, now, done))
                    {
                        var urgency = Note("Ends within 24 hours");
                        urgency.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                        panel.Children.Add(new Border
                        {
                            BorderBrush = urgency.Foreground,
                            BorderThickness = new Thickness(3, 0, 0, 0),
                            Padding = new Thickness(10, 4, 0, 4),
                            Child = urgency,
                        });
                    }
                    panel.Children.Add(Note($"Ends in {deadline} · {row.End.ToLocalTime():g}"));
                    panel.Children.Add(Note(done ? "Marked done for this period" : row.Incomplete ? "Incomplete in the latest snapshot"
                        : row.ReportedClear ? "A clear is recorded · full rewards not verified" : "Full rewards not verified"));
                    var button = new Button { Content = done ? "Undo done" : "Done for this period", MinHeight = 40, IsEnabled = !syncBusy };
                    AutomationProperties.SetName(button, $"{button.Content}: {row.Name}");
                    button.Click += async (_, _) =>
                    {
                        if (!CurrentContext()) { Render(); return; }
                        var updated = false;
                        try
                        {
                            var currentTime = AccountDisplayClock();
                            if (synced?.Enabled == true)
                            {
                                if (!LinkedContext()) { Render(); return; }
                                app.PengoAccounts.SetReminderDone(linked!, profile!, periodId, !done, synced.LocalRevision);
                            }
                            else store.SetDone(key, row, !store.IsDone(key, row, currentTime), currentTime);
                            reviewed = null;
                            updated = true;
                            status.Text = string.Empty;
                        }
                        catch (Exception) { status.Text = "The reminder could not be saved. Check that the period is still active and try again."; }
                        Render();
                        RenderAccountReminderPreview();
                        if (updated && synced?.Enabled == true) await SyncAction(() => app.PengoAccounts.SendRemindersAsync(linked!, profile!, reminderLifetime.Token));
                    };
                    panel.Children.Add(button);
                }
                if (LinkedContext())
                {
                    var review = new Button { Content = "Review reminder sync", IsEnabled = !syncBusy };
                    review.Click += async (_, _) => await SyncAction(async () =>
                    {
                        var result = await app.PengoAccounts.ReviewRemindersAsync(linked!, profile!, reminderLifetime.Token);
                        if (LinkedContext()) reviewed = result;
                    });
                    panel.Children.Add(review);
                    if (synced is { Enabled: true, Waiting: true, NeedsReview: false })
                    {
                        var retry = new Button { Content = "Retry reminder sync", IsEnabled = !syncBusy };
                        retry.Click += async (_, _) => await SyncAction(async () => { await app.PengoAccounts.SendRemindersAsync(linked!, profile!, reminderLifetime.Token); });
                        panel.Children.Add(retry);
                    }
                    if (reviewed is { } remote)
                    {
                        panel.Children.Add(Note(remote.Deleted ? "The cloud reminder dataset was deleted. Choose explicitly whether to keep that deletion or restore your local state."
                            : remote.Snapshot is null ? "No cloud reminder dataset exists. Choosing local copies these marks to the linked Pengo account."
                            : "Cloud Done state is available for this exact server and UID. Choose which copy to use; both are retained for recovery."));
                        foreach (var useLocal in new[] { false, true })
                        {
                            var choice = new Button
                            {
                                IsEnabled = !syncBusy,
                                Content = useLocal
                                ? remote.Deleted ? "Restore local Done state" : "Back up local Done state"
                                : remote.Snapshot is not null ? "Use cloud Done state" : "Keep local only"
                            };
                            choice.Click += async (_, _) => await SyncAction(async () =>
                            {
                                if (!LinkedContext()) return;
                                var current = app.PengoAccounts.GetReminders(linked!, profile!);
                                app.PengoAccounts.ResolveReminders(linked!, current.Enabled && current.Snapshot is not null ? current.Snapshot : LocalSnapshot(), remote, useLocal);
                                reviewed = null;
                                if (useLocal) await app.PengoAccounts.SendRemindersAsync(linked!, profile!, reminderLifetime.Token);
                            });
                            panel.Children.Add(choice);
                        }
                    }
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
            finally { timer.Stop(); reminderLifetime.Cancel(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { HeroDescription.Text = "Events & resets could not open. Your saved data is unchanged."; }
    }
}
