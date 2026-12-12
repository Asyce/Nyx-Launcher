using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nyx.Desktop.Infrastructure.Accounts;

namespace Nyx_Desktop_App;

public sealed partial class MainPage
{
    private bool pengoAccountDialogOpen;

    private async void PengoAccount_Click(object sender, RoutedEventArgs e)
    {
        if (pengoAccountDialogOpen) return;
        pengoAccountDialogOpen = true;
        using var lifetime = new CancellationTokenSource();
        void LeavePage(object unused, RoutedEventArgs args) => lifetime.Cancel();
        Unloaded += LeavePage;
        try
        {
            var client = app.PengoAccounts;
            var device = client.CurrentDevice;
            if (device is not null)
            {
                await ManagePengoDeviceAsync(client, device, lifetime.Token);
                return;
            }
            var start = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Pengo account",
                Content = "Approve a code in Pengo Accounts to connect. Local exports work without signing in.",
                PrimaryButtonText = "Get pairing code",
                CloseButtonText = "Close",
            };
            if (await start.ShowAsync() != ContentDialogResult.Primary) return;
            var pending = await client.BeginPairingAsync(lifetime.Token);
            await ShowPengoPairingAsync(client, pending, lifetime);
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { await ShowPengoProblemAsync("Code expired. Request a new pairing code."); }
        catch (Exception) { await ShowPengoProblemAsync("Accounts unavailable. Check your connection or try again later."); }
        finally { Unloaded -= LeavePage; pengoAccountDialogOpen = false; }
    }

    private async Task ShowPengoProblemAsync(string message)
    {
        // The dashboard redraws export status on each session tick. Keep an
        // unconfirmed account change visible until the user can read it.
        if (!IsLoaded || XamlRoot is null) return;
        try
        {
            await new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Pengo account",
                Content = message,
                CloseButtonText = "Close"
            }.ShowAsync();
        }
        catch (Exception) { if (IsLoaded) SetStableExportStatus(message); }
    }

    private async Task ManagePengoDeviceAsync(LauncherAccountClient client, LauncherAccountDevice device, CancellationToken token)
    {
        var counts = client.UploadCounts(device);
        var suffix = device.OwnerId[^Math.Min(6, device.OwnerId.Length)..];
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = $"Account …{suffix}", TextWrapping = TextWrapping.Wrap });
        var backup = new CheckBox { Content = "Back up exports from games launched by Nyx", IsChecked = device.AutomaticBackup };
        panel.Children.Add(backup);
        panel.Children.Add(new TextBlock { Text = "Exports without a UID or server stay on this PC. Use the original file to review conflicts in Accounts.", TextWrapping = TextWrapping.Wrap });
        var status = new TextBlock { Text = $"{counts.Waiting} waiting · {counts.Review} need review", TextWrapping = TextWrapping.Wrap };
        var retry = new Button { Content = "Retry uploads", IsEnabled = device.AutomaticBackup && counts.Waiting > 0 };
        retry.Click += async (_, _) =>
        {
            retry.IsEnabled = false;
            try
            {
                var sent = await client.SendPendingAsync(device, token);
                var remaining = client.UploadCounts(device);
                status.Text = $"{sent} verified · {remaining.Waiting} waiting · {remaining.Review} need review";
                retry.IsEnabled = remaining.Waiting > 0;
            }
            catch (Exception)
            {
                status.Text = "Upload unconfirmed. Your files are saved on this PC.";
                retry.IsEnabled = !token.IsCancellationRequested;
            }
        };
        panel.Children.Add(status);
        panel.Children.Add(retry);
        var localOnly = new CheckBox { Content = "Disconnect this PC when I save" };
        panel.Children.Add(localOnly);
        panel.Children.Add(new TextBlock { Text = "Disconnect signs you out here. Revoke access also ends the remote session.", TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Pengo account",
            Content = panel,
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Revoke access",
            CloseButtonText = "Close"
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            if (localOnly.IsChecked == true)
            {
                client.DisconnectLocally(device);
                SetStableExportStatus("Signed out here. Revoke remote access in Pengo Accounts.");
                return;
            }
            client.SetAutomaticBackup(device, backup.IsChecked == true);
            if (backup.IsChecked == true) _ = Task.Run(() => client.RetryWhenAvailableAsync(device with { AutomaticBackup = true }));
        }
        else if (result == ContentDialogResult.Secondary)
        {
            try
            {
                await client.RevokeAsync(device, token);
                SetStableExportStatus("Launcher access revoked.");
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                await ShowPengoProblemAsync("Revocation unconfirmed. Check connected launchers in Pengo Accounts.");
            }
        }
    }

    private async Task ShowPengoPairingAsync(LauncherAccountClient client, LauncherPairingRequest pending,
        CancellationTokenSource lifetime)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Connect Nyx Launcher",
            Content = $"Enter {pending.DisplayCode} in Pengo Accounts to approve Nyx. Expires at {pending.Deadline.LocalDateTime:t}.",
            PrimaryButtonText = "Open Pengo Accounts",
            CloseButtonText = "Cancel",
        };
        Task? polling = null;
        var completed = false;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (polling is not null) return;
            dialog.IsPrimaryButtonEnabled = false;
            polling = OpenAndWaitAsync();
        };
        async Task OpenAndWaitAsync()
        {
            try
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(pending.BrowserUri))
                    throw new InvalidOperationException("The sign-in page could not open.");
                await client.CompletePairingAsync(pending, lifetime.Token);
                completed = true;
            }
            finally { if (!lifetime.IsCancellationRequested) dialog.Hide(); }
        }
        try { await dialog.ShowAsync(); }
        finally
        {
            if (!completed) lifetime.Cancel();
            if (polling is not null) await polling;
        }
        if (completed) SetStableExportStatus("Connected. Backups are off.");
    }
}
