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
                Content = "Connect this launcher by approving a code on Pengo Accounts. You can keep using local exports without signing in.",
                PrimaryButtonText = "Get pairing code",
                CloseButtonText = "Close",
            };
            if (await start.ShowAsync() != ContentDialogResult.Primary) return;
            var pending = await client.BeginPairingAsync(lifetime.Token);
            await ShowPengoPairingAsync(client, pending, lifetime);
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { NyxToolsStatusText.Text = "The pairing code expired. Open Pengo account to get a new code."; }
        catch (Exception) { NyxToolsStatusText.Text = "Pengo Accounts could not confirm the connection. Check your connection or review connected launchers on the website."; }
        finally { Unloaded -= LeavePage; pengoAccountDialogOpen = false; }
    }

    private async Task ManagePengoDeviceAsync(LauncherAccountClient client, LauncherAccountDevice device, CancellationToken token)
    {
        var counts = client.UploadCounts(device);
        var suffix = device.OwnerId[^Math.Min(6, device.OwnerId.Length)..];
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = $"Connected to Pengo account …{suffix}.", TextWrapping = TextWrapping.Wrap });
        var backup = new CheckBox { Content = "Back up identified exports from games started by Nyx", IsChecked = device.AutomaticBackup };
        panel.Children.Add(backup);
        panel.Children.Add(new TextBlock { Text = "Exports with an unknown UID or server stay on this device. Review conflicts through Accounts using the original file.", TextWrapping = TextWrapping.Wrap });
        var status = new TextBlock { Text = $"{counts.Waiting} waiting · {counts.Review} need review", TextWrapping = TextWrapping.Wrap };
        var retry = new Button { Content = "Retry waiting uploads", IsEnabled = device.AutomaticBackup && counts.Waiting > 0 };
        retry.Click += async (_, _) =>
        {
            retry.IsEnabled = false;
            try
            {
                var sent = await client.SendPendingAsync(token);
                var remaining = client.UploadCounts(device);
                status.Text = $"{sent} verified · {remaining.Waiting} waiting · {remaining.Review} need review";
            }
            catch (Exception) { status.Text = "Upload could not be confirmed. Your saved files are available on this device."; }
        };
        panel.Children.Add(status);
        panel.Children.Add(retry);
        var localOnly = new CheckBox { Content = "Disconnect on this device if I save this preference" };
        panel.Children.Add(localOnly);
        panel.Children.Add(new TextBlock { Text = "Local disconnect forgets the sign-in here. Revoke access to invalidate the remote session.", TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Pengo account",
            Content = panel,
            PrimaryButtonText = "Save preference",
            SecondaryButtonText = "Revoke access",
            CloseButtonText = "Close"
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            if (localOnly.IsChecked == true)
            {
                client.DisconnectLocally(device);
                NyxToolsStatusText.Text = "Disconnected on this device. Remote access can be revoked in Pengo Accounts.";
                return;
            }
            client.SetAutomaticBackup(device, backup.IsChecked == true);
            if (backup.IsChecked == true) _ = Task.Run(client.RetryWhenAvailableAsync);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            await client.RevokeAsync(device, token);
            NyxToolsStatusText.Text = "Launcher access revoked.";
        }
    }

    private async Task ShowPengoPairingAsync(LauncherAccountClient client, LauncherPairingRequest pending,
        CancellationTokenSource lifetime)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Connect Nyx Launcher",
            Content = $"Enter {pending.DisplayCode} in Pengo Accounts and approve this launcher. Code expires at {pending.Deadline.LocalDateTime:t}.",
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
        if (completed) NyxToolsStatusText.Text = "Launcher connected. Local exports are available on this device.";
    }
}
