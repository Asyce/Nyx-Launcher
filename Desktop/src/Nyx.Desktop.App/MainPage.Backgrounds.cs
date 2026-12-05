using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nyx.Desktop.Infrastructure.Content;

namespace Nyx_Desktop_App;

public sealed partial class MainPage
{
    private sealed class BackgroundPicker : IDisposable
    {
        private readonly LauncherVisualsCache cache;
        private readonly string gameId;
        private readonly string? savedPin;
        private readonly Action selectOfficial;
        private readonly CancellationTokenSource lifetime = new();
        private readonly CancellationToken lifetimeToken;
        private CancellationTokenSource? download;
        private readonly ComboBox choices = new() { Header = "Previous official animations", HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
        private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
        private readonly Button browse = new() { Content = "Browse available animations" };
        private readonly Button use = new() { Content = "Download and select", IsEnabled = false };
        private readonly Button cancel = new() { Content = "Cancel download", Visibility = Visibility.Collapsed };
        public StackPanel Panel { get; } = new() { Spacing = 8 };
        public string? SelectedId { get; private set; }
        public bool IsDownloading => download is not null;

        public BackgroundPicker(LauncherVisualsCache cache, string gameId, string? selectedId, Action selectOfficial)
        {
            this.cache = cache;
            lifetimeToken = lifetime.Token;
            this.gameId = gameId;
            savedPin = selectedId;
            SelectedId = selectedId;
            this.selectOfficial = selectOfficial;
            status.Text = selectedId is null ? "Latest official background. Older animations download only when selected."
                : "A previous animation is pinned. Save to apply changes.";
            var latest = new Button { Content = "Use latest official background" };
            var cleanup = new Button { Content = "Remove unused downloaded animations" };
            Panel.Children.Add(new TextBlock { Text = "Animated background", FontSize = 16 });
            Panel.Children.Add(status);
            Panel.Children.Add(browse);
            Panel.Children.Add(choices);
            Panel.Children.Add(use);
            Panel.Children.Add(progress);
            Panel.Children.Add(cancel);
            Panel.Children.Add(latest);
            Panel.Children.Add(cleanup);
            browse.Click += async (_, _) =>
            {
                browse.IsEnabled = false;
                status.Text = "Loading available animations…";
                try
                {
                    var entries = await cache.GetBackgroundChoicesAsync(gameId, lifetimeToken);
                    lifetimeToken.ThrowIfCancellationRequested();
                    choices.Items.Clear();
                    foreach (var entry in entries) choices.Items.Add(CreateChoice(entry));
                    status.Text = entries.Count == 0 ? "No verified archive is available yet. Your current background is unchanged."
                        : "Choose an animation to download. Date labels do not imply a verified game version.";
                }
                catch (OperationCanceledException) { }
                catch (Exception exception) when (exception is IOException or HttpRequestException or UnauthorizedAccessException)
                { status.Text = "The background archive is unavailable. Try again later."; }
                finally { browse.IsEnabled = true; }
            };
            choices.SelectionChanged += (_, _) => use.IsEnabled = download is null && choices.SelectedItem is ComboBoxItem;
            use.Click += async (_, _) =>
            {
                if (choices.SelectedItem is not ComboBoxItem { Tag: LauncherBackgroundChoice choice } || download is not null) return;
                using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
                download = pending;
                use.IsEnabled = latest.IsEnabled = cleanup.IsEnabled = false;
                cancel.Visibility = progress.Visibility = Visibility.Visible;
                progress.Value = 0;
                status.Text = "Downloading and checking the animation…";
                try
                {
                    await cache.DownloadBackgroundAsync(gameId, choice.Id, new Progress<double>(value =>
                    {
                        if (!pending.IsCancellationRequested) progress.Value = value * 100;
                    }), pending.Token);
                    pending.Token.ThrowIfCancellationRequested();
                    SelectedId = choice.Id;
                    selectOfficial();
                    status.Text = $"Selected {choice.Label}. Save to use this animation; it will stay pinned.";
                }
                catch (OperationCanceledException) { status.Text = "Download cancelled. Your saved background is unchanged."; }
                catch (Exception exception) when (exception is IOException or HttpRequestException or UnauthorizedAccessException)
                { status.Text = "The download could not be verified. Your saved background is unchanged."; }
                finally
                {
                    download = null;
                    cancel.Visibility = progress.Visibility = Visibility.Collapsed;
                    use.IsEnabled = latest.IsEnabled = cleanup.IsEnabled = true;
                }
            };
            cancel.Click += (_, _) => download?.Cancel();
            latest.Click += (_, _) => { ClearSelection(); selectOfficial(); };
            cleanup.Click += (_, _) =>
            {
                // Preserve both the last saved pin and an unsaved selection.
                if (SelectedId is not null && savedPin is not null && SelectedId != savedPin)
                { status.Text = "Save the selected animation before removing unused downloads."; return; }
                try { status.Text = $"Removed {cache.RemoveUnusedBackgrounds(gameId, SelectedId ?? savedPin)} unused animations."; }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                { status.Text = "Some animations are in use. Try cleanup after restarting Nyx."; }
            };
        }

        private ComboBoxItem CreateChoice(LauncherBackgroundChoice entry)
        {
            var label = $"{entry.Label} · {entry.Size / 1048576d:0.0} MB";
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (entry.HasPoster)
            {
                var preview = new Image { Width = 72, Height = 40, Stretch = Stretch.UniformToFill };
                CancellationTokenSource? showing = null;
                preview.Loaded += async (_, _) =>
                {
                    if (showing is not null || preview.Source is not null || lifetimeToken.IsCancellationRequested) return;
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
                    showing = request;
                    try
                    {
                        var file = await cache.GetBackgroundPosterAsync(gameId, entry.Id, request.Token);
                        if (file is not null && !request.IsCancellationRequested)
                            preview.Source = new BitmapImage { DecodePixelWidth = 144, UriSource = new Uri(file) };
                    }
                    catch (OperationCanceledException) { }
                    catch (ObjectDisposedException) when (lifetimeToken.IsCancellationRequested) { }
                    catch (Exception exception) when (exception is IOException or HttpRequestException or UnauthorizedAccessException) { }
                    finally { if (ReferenceEquals(showing, request)) showing = null; }
                };
                preview.Unloaded += (_, _) => { showing?.Cancel(); showing = null; };
                row.Children.Add(preview);
            }
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var choice = new ComboBoxItem { Content = row, Tag = entry };
            AutomationProperties.SetName(choice, label);
            return choice;
        }

        public void ClearSelection() { SelectedId = null; status.Text = "Latest official background, unless you choose a custom image. Save to apply."; }
        public void Dispose() { lifetime.Cancel(); lifetime.Dispose(); }
    }
}
