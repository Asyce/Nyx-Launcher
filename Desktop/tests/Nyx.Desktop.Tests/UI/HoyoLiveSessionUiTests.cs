using System.Text.RegularExpressions;
using Nyx.Desktop.Core.AccountStatus;
using Nyx_Desktop_App.ViewModels;

namespace Nyx.Desktop.Tests.UI;

public sealed class HoyoLiveSessionUiTests
{
    private static readonly string WorkspaceRoot = FindWorkspaceRoot();

    [Fact]
    public void App_registers_production_adapters_for_all_five_rows()
    {
        var app = ReadAppFile("App.xaml.cs");

        var hsr = Slice(app, "[\"hsr\"] = new(", "[\"zzz\"] = new(");
        Assert.Contains("hoyoDiscovery", hsr, StringComparison.Ordinal);
        Assert.Contains("hoyoLaunchService", hsr, StringComparison.Ordinal);
        Assert.Contains("() => GetManualInstallRoot(\"hsr\")", hsr, StringComparison.Ordinal);
        Assert.Contains("[\"zzz\"] = new(", app, StringComparison.Ordinal);
        Assert.Contains("() => GetManualInstallRoot(\"zzz\")", app, StringComparison.Ordinal);
        Assert.Contains("() => GetHoyoRenderingMode(\"zzz\")", app, StringComparison.Ordinal);
        Assert.Contains("\"hsr\" or \"zzz\" or \"pp\" => HoyoSessions[game.Id]", app, StringComparison.Ordinal);
        Assert.Contains("() => GetManualInstallRoot(\"pp\")", app, StringComparison.Ordinal);
        Assert.Contains("[\"wuwa\"] = new(", app, StringComparison.Ordinal);
        Assert.Contains("[\"ae\"] = new(", app, StringComparison.Ordinal);
        Assert.Contains("\"wuwa\" or \"ae\" => PublisherGameSessions[game.Id]", app, StringComparison.Ordinal);
        Assert.DoesNotContain("new FailClosedGameSessionAdapter", app, StringComparison.Ordinal);
    }

    [Fact]
    public void One_launch_button_allows_different_games_and_tracks_inflight_per_game()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var launch = Slice(page, "private async void LaunchButton_Click", "private async void WuWaAccountStatusToggle_Click");

        Assert.Contains("var gameId = selected.Id;", page, StringComparison.Ordinal);
        Assert.Contains("sessions.RequestLaunchAsync(gameId", launch, StringComparison.Ordinal);
        Assert.Contains("HashSet<string> gameActionsInFlight", page, StringComparison.Ordinal);
        Assert.Contains("if (!gameActionsInFlight.Add(gameId))", launch, StringComparison.Ordinal);
        Assert.Contains("gameActionsInFlight.Remove(gameId)", launch, StringComparison.Ordinal);
        Assert.Contains("sessions.RequestLaunchAsync(gameId, cancellationToken)", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("Games.FirstOrDefault(game =>", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("sessions.GetSnapshot(game.Id)", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("Close {runningGame.DisplayName} before starting {selected.DisplayName}.", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("sessions.RequestLaunchAsync(\"gi\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Delayed_launch_admission_stays_bound_to_the_captured_game()
    {
        var page = ReadAppFile("MainPage.xaml.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        var launch = Slice(page, "private async void LaunchButton_Click", "private async void WuWaAccountStatusToggle_Click");
        var admission = Slice(
            launch,
            "async cancellationToken =>",
            "},\n                lease.CancellationToken");

        Assert.Contains("var gameId = selected.Id;", launch, StringComparison.Ordinal);
        Assert.Contains("var admissionSnapshot = sessions.GetSnapshot(gameId);", admission, StringComparison.Ordinal);
        Assert.Contains("admissionSnapshot.Status is LocalGameStatus.Running", admission, StringComparison.Ordinal);
        Assert.Contains("sessions.RequestLaunchAsync(gameId, cancellationToken)", admission, StringComparison.Ordinal);
        Assert.DoesNotContain("gameSnapshot?.Status", launch, StringComparison.Ordinal);
        var checkedAt = admission.IndexOf("sessions.GetSnapshot(gameId)", StringComparison.Ordinal);
        var launchedAt = admission.IndexOf("sessions.RequestLaunchAsync(gameId", StringComparison.Ordinal);
        var ownerBoundAt = admission.IndexOf("startedByNyx = result.Outcome is GameLaunchRequestOutcome.Accepted;", StringComparison.Ordinal);
        Assert.True(checkedAt >= 0 && checkedAt < launchedAt && launchedAt < ownerBoundAt);
    }

    [Fact]
    public void Delayed_launch_result_and_failure_cannot_overwrite_another_selected_game()
    {
        var page = ReadAppFile("MainPage.xaml.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var launch = Slice(page, "private async void LaunchButton_Click", "private async void WuWaAccountStatusToggle_Click");
        const string selectionGuard =
            @"GameSelector\?\.SelectedItem is GameLauncherItem current\s*&& current\.Id == gameId\s*\)\s*\{";
        var resultUpdate = Slice(
            launch,
            "var result = await sessions.RequestLaunchAsync",
            "return result.Outcome");
        Assert.Matches(
            selectionGuard + @"[\s\S]*gameSnapshot = result\.Snapshot",
            resultUpdate);
        var failureUpdate = Slice(launch, "catch (Exception)", "finally");
        Assert.Matches(
            selectionGuard + @"[\s\S]*gameSnapshot = sessions\.GetSnapshot\(gameId\)",
            failureUpdate);
    }

    [Fact]
    public void Same_game_running_export_shortcut_still_admits_without_a_second_launch()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var launch = Slice(page, "private async void LaunchButton_Click", "private async void WuWaAccountStatusToggle_Click");
        var admission = Slice(launch, "async cancellationToken =>", "if (gameId == \"hsr\")");

        Assert.Contains("var admissionSnapshot = sessions.GetSnapshot(gameId);", admission, StringComparison.Ordinal);
        Assert.Contains("admissionSnapshot.Status is LocalGameStatus.Running", admission, StringComparison.Ordinal);
        Assert.Contains("&& arm.CanStartWhileGameRunning", admission, StringComparison.Ordinal);
        Assert.Contains("return true;", admission, StringComparison.Ordinal);
    }

    [Fact]
    public void Hsr_launch_prepares_120_fps_before_request_and_blocks_on_failure()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var launch = Slice(page, "var exportResult = await exports.RunForLaunchAsync(", "catch (OperationCanceledException)");
        var prepare = launch.IndexOf("app.PrepareHsr120FpsForLaunch()", StringComparison.Ordinal);
        var request = launch.IndexOf("sessions.RequestLaunchAsync(gameId", StringComparison.Ordinal);

        Assert.True(prepare >= 0 && request > prepare);
        Assert.Contains("if (!preparation.AllowsLaunch)", launch, StringComparison.Ordinal);
        Assert.Contains("hsr120FpsPreparationFailed = true", launch, StringComparison.Ordinal);
        Assert.Contains("return false", launch, StringComparison.Ordinal);
        Assert.Contains(
            "120 FPS safety check failed. Star Rail was not started.",
            page,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Screenshot_folder_click_resolves_freshly_and_opens_only_ready_paths()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var click = Slice(
            page,
            "private async void OpenScreenshotFolderButton_Click",
            "private void Fps120Toggle_Click");
        var catalogGate = click.IndexOf(
            "GameCatalog.TryGet(selected.Id, out var definition)",
            StringComparison.Ordinal);
        var resolve = click.IndexOf("await Task.Run(", StringComparison.Ordinal);
        var ready = click.IndexOf("result.Status is not GameScreenshotFolderStatus.Ready", StringComparison.Ordinal);
        var open = click.IndexOf("Windows.System.Launcher.LaunchFolderPathAsync", StringComparison.Ordinal);
        var finalizer = click.IndexOf("finally", StringComparison.Ordinal);
        var restored = click.IndexOf("screenshotFolderActionInFlight = false", StringComparison.Ordinal);

        Assert.Contains("var gameId = selected.Id", click, StringComparison.Ordinal);
        Assert.Contains("!definition.SupportsScreenshots", click, StringComparison.Ordinal);
        Assert.Contains("await Task.Run(", click, StringComparison.Ordinal);
        Assert.Contains("() => app.ResolveScreenshotFolder(gameId)", click, StringComparison.Ordinal);
        Assert.Contains("current.Id != gameId", click, StringComparison.Ordinal);
        Assert.Contains("GameScreenshotFolderStatus.Ready", click, StringComparison.Ordinal);
        Assert.Contains("Windows.System.Launcher.LaunchFolderPathAsync(result.FolderPath)", click, StringComparison.Ordinal);
        Assert.True(catalogGate >= 0 && resolve > catalogGate && ready > resolve && open > ready && finalizer > open && restored > finalizer);
        Assert.DoesNotContain("Directory.CreateDirectory", click, StringComparison.Ordinal);
        Assert.DoesNotContain("result.FolderPath}", click, StringComparison.Ordinal);
    }

    [Fact]
    public void Official_rail_and_controls_read_the_canonical_game_definition()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var rail = Slice(page, "private void RebuildGameRail", "private async void MainPage_Loaded");
        var controls = Slice(page, "private void SyncRedesignedControls", "private void RenderHoyoLabAccountIdentity");
        var customGate = controls.IndexOf("if (selected.IsCustom)", StringComparison.Ordinal);
        var catalogRead = controls.IndexOf("var definition = GameCatalog.GetRequired(selected.Id);", StringComparison.Ordinal);

        Assert.DoesNotContain("MaintenanceProviders", page, StringComparison.Ordinal);
        Assert.Contains("game.RailProvider", rail, StringComparison.Ordinal);
        Assert.True(customGate >= 0 && catalogRead > customGate);
        Assert.Contains("definition.Supports120Fps", controls, StringComparison.Ordinal);
        Assert.Contains("definition.SupportsScreenshots", controls, StringComparison.Ordinal);
        Assert.Contains("definition.SupportsDailyCheckIn", controls, StringComparison.Ordinal);
    }

    [Fact]
    public void Hsr_120_fps_toggle_reverts_when_the_preference_cannot_be_saved()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var toggle = Slice(
            page,
            "private void Fps120Toggle_Click",
            "private void SetOfficialLauncherStatus");
        var catalogGate = toggle.IndexOf(
            "GameCatalog.TryGet(selected.Id, out var definition)",
            StringComparison.Ordinal);
        var save = toggle.IndexOf("app.TrySet120FpsOnLaunch", StringComparison.Ordinal);

        Assert.Contains("!definition.Supports120Fps", toggle, StringComparison.Ordinal);
        Assert.True(catalogGate >= 0 && save > catalogGate);
        Assert.Contains("app.TrySet120FpsOnLaunch(selected.Id, enabled)", toggle, StringComparison.Ordinal);
        Assert.Contains("Fps120Toggle.IsChecked = app.Is120FpsOnLaunch(selected.Id)", toggle, StringComparison.Ordinal);
        Assert.Contains("Nyx could not save the 120 FPS setting.", toggle, StringComparison.Ordinal);
    }

    [Fact]
    public void Async_launcher_status_is_bound_to_the_game_that_started_the_action()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var status = Slice(
            page,
            "private void SetOfficialLauncherStatus",
            "private async void OpenUpdaterButton_Click");
        var launchFinally = Slice(
            page,
            "if (hsr120FpsPreparationFailed)",
            "private async void WuWaAccountStatusToggle_Click");
        var screenshot = Slice(
            page,
            "private async void OpenScreenshotFolderButton_Click",
            "private void Fps120Toggle_Click");

        Assert.Contains("selected.IsCustom", status, StringComparison.Ordinal);
        Assert.Contains("selected.Id != gameId", status, StringComparison.Ordinal);
        Assert.Contains("SetOfficialLauncherStatus(", launchFinally, StringComparison.Ordinal);
        Assert.Contains("gameId,", launchFinally, StringComparison.Ordinal);
        Assert.Contains("SetOfficialLauncherStatus(gameId, result.Status switch", screenshot, StringComparison.Ordinal);
        Assert.Contains("await Windows.System.Launcher.LaunchFolderPathAsync", screenshot, StringComparison.Ordinal);
        Assert.Contains("SetOfficialLauncherStatus(gameId, \"Windows could not open that screenshot folder.\")", screenshot, StringComparison.Ordinal);
    }

    [Fact]
    public void Selection_and_refresh_render_each_hoyo_game_independently()
    {
        var page = ReadAppFile("MainPage.xaml.cs");

        Assert.Contains("gameSnapshot = sessions.TryGetSnapshot(selected.Id", page, StringComparison.Ordinal);
        Assert.Contains("selected.Id is \"hsr\" or \"zzz\"", page, StringComparison.Ordinal);
        Assert.Contains("RenderHoyo(selected)", page, StringComparison.Ordinal);
        Assert.Contains("e.Snapshots.TryGetValue(selected.Id", page, StringComparison.Ordinal);
        Assert.Contains("GameRailSignalProjector.Project", page, StringComparison.Ordinal);
        Assert.Contains("PrimaryGameStatusProjector.Project", page, StringComparison.Ordinal);
        Assert.Contains("OpenUpdaterButton.Visibility = Visibility.Visible", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Selection_defers_selected_publisher_refresh_until_a_low_priority_callback()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var selection = Slice(
            page,
            "private void GameSelector_SelectionChanged",
            "private void GameSelector_DragItemsCompleted");

        var renderIndex = selection.IndexOf("RenderSelection();", StringComparison.Ordinal);
        var dispatcherIndex = selection.IndexOf(
            "DispatcherQueue.TryEnqueue(\n                    DispatcherQueuePriority.Low",
            StringComparison.Ordinal);
        var lifetimeIndex = selection.IndexOf(
            "sessionUiLifetime.TryRun(\n                        lease",
            StringComparison.Ordinal);
        var refreshIndex = selection.IndexOf(
            "RefreshPublisherResourceAutomaticallyAsync(",
            StringComparison.Ordinal);

        Assert.True(renderIndex >= 0 && dispatcherIndex > renderIndex);
        Assert.True(lifetimeIndex > dispatcherIndex && refreshIndex > lifetimeIndex);
        Assert.Contains(
            "() => sessionUiLifetime.TryRun(",
            selection,
            StringComparison.Ordinal);
        Assert.Single(Regex.Matches(selection, "RefreshPublisherResourceAutomaticallyAsync\\("));

        var refresh = selection[refreshIndex..];
        Assert.Contains("selectedForResource.Id", refresh, StringComparison.Ordinal);
        Assert.Contains("lease", refresh, StringComparison.Ordinal);
        Assert.Contains("selected: true", refresh, StringComparison.Ordinal);
    }

    [Fact]
    public void Ordinary_window_activation_refresh_does_not_reset_close_confirmation()
    {
        var app = ReadAppFile("App.xaml.cs");
        var start = app.IndexOf("private async Task RefreshAfterActivationAsync()", StringComparison.Ordinal);
        var end = app.IndexOf("private static async Task DisposeRefreshAsync", start, StringComparison.Ordinal);
        var activation = app[start..end];

        Assert.Contains("await SessionRefresh.RefreshNowAsync()", activation, StringComparison.Ordinal);
        Assert.DoesNotContain("ResetAfterResumeAndRefreshAsync", activation, StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_account_strip_expires_daily_labels_and_displays_hsr_reserve_and_recovery()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var projection = ReadAppFile(Path.Combine("ViewModels", "LauncherLayoutState.cs"));

        Assert.Contains("PublisherAccountPresentation.IsCurrentDayCheckIn(checkIn, now)", page, StringComparison.Ordinal);
        Assert.Contains("RenderLocalAccountTimeTick();", page, StringComparison.Ordinal);
        Assert.Contains("resource.Reserve is { } reserve", projection, StringComparison.Ordinal);
        Assert.Contains("RemainingRecoverySeconds(resource, now)", projection, StringComparison.Ordinal);
        Assert.Contains("RESERVE {reserve}", projection, StringComparison.Ordinal);
        Assert.Contains("FULL {label}", projection, StringComparison.Ordinal);
    }

    [Fact]
    public void Signed_out_games_hide_the_resource_strip_without_placeholder_text()
    {
        var xaml = ReadAppFile("MainPage.xaml");
        var page = ReadAppFile("MainPage.xaml.cs");
        var render = Slice(
            page,
            "private void RenderLaunchResourceMetrics(",
            "private void RenderRenderingMode");

        Assert.Contains("if (metrics is null", render, StringComparison.Ordinal);
        Assert.Contains("LaunchResourceMetricsPanel.Visibility = Visibility.Collapsed", render, StringComparison.Ordinal);
        Assert.DoesNotContain("unavailableText", page, StringComparison.Ordinal);
        Assert.DoesNotContain("LaunchResourceStatusText", xaml + page, StringComparison.Ordinal);
        Assert.DoesNotContain("Â", page, StringComparison.Ordinal);
        Assert.DoesNotContain("â", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Consented_cached_resource_stays_visible_while_refresh_remains_connection_gated()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var cachedMetrics = Slice(
            page,
            "var resource = summary.Resources.TryGetValue(selected.Id, out var capturedResource)",
            "LaunchResourceRefreshButton.Visibility");
        var refreshButton = Slice(
            page,
            "LaunchResourceRefreshButton.Visibility = entry.SupportsNumericResource",
            "LaunchResourceRefreshButton.IsEnabled = !publisherAccountActionInFlight");

        Assert.Contains("consentEnabled", cachedMetrics, StringComparison.Ordinal);
        Assert.Contains("&& resource is not null", cachedMetrics, StringComparison.Ordinal);
        Assert.DoesNotContain("connection == PublisherConnectionState.Connected", cachedMetrics, StringComparison.Ordinal);
        Assert.Contains(": null);", cachedMetrics, StringComparison.Ordinal);
        Assert.Contains("connection == PublisherConnectionState.Connected", refreshButton, StringComparison.Ordinal);
        Assert.Contains("PublisherConnectionState.LoginRequired => \"Sign In\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Endfield_uses_separate_connect_lifecycle_and_keeps_numeric_data_in_protocol_terminal()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var service = ReadAppFile("PublisherAccountService.cs");

        Assert.Contains("ConnectPublisherAccountAsync(selected.Id)", page, StringComparison.Ordinal);
        Assert.Contains("selected.Id == \"ae\"", page, StringComparison.Ordinal);
        Assert.Contains("OpenOfficialResourcePageAsync(\"ae\")", page, StringComparison.Ordinal);
        Assert.Contains("OFFICIAL PROTOCOL TERMINAL", page, StringComparison.Ordinal);
        Assert.Contains("AcquireProfileOwnership(\"SKPORT\")", service, StringComparison.Ordinal);
        Assert.DoesNotContain("RunProviderCheckInsAsync(\"SKPORT\", [\"ae\"]", service, StringComparison.Ordinal);
        Assert.Contains("oldSkportSession.CancelAsync()", service, StringComparison.Ordinal);
        Assert.Contains("skportGate.Dispose()", service, StringComparison.Ordinal);
        Assert.Contains("skportProfileOwner.Release()", service, StringComparison.Ordinal);
    }

    [Fact]
    public void Daily_stays_selected_while_periodic_energy_refresh_considers_supported_games_sequentially()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var service = ReadAppFile("PublisherAccountService.cs");
        var click = Slice(
            page,
            "private async void DailyCheckInButton_Click",
            "private async Task SetPublisherConsentAsync");
        var automatic = Slice(
            page,
            "private async Task RunAutomaticDailyCheckInOnLaunchAsync",
            "private async Task SetPublisherConsentAsync");
        var postDailyRefresh = Slice(
            page,
            "private async Task RefreshPublisherResourceAfterCheckInAsync",
            "private async Task DisconnectPublisherAccountAsync");
        var periodicRefresh = Slice(
            page,
            "private async void PublisherResourceRefreshTimer_Tick",
            "private void RenderLocalAccountTimeTick");
        var checkInBoundary = Slice(
            service,
            "public Task<DailyCheckInResult> CheckInAsync",
            "private async Task<DailyCheckInResult> CheckInCoreAsync");
        var checkInOperation = Slice(
            service,
            "private async Task<DailyCheckInResult> CheckInCoreAsync",
            "private async Task RunProviderCheckInsAsync");

        Assert.Contains("GameCatalog.TryGet(selected.Id, out var definition)", click, StringComparison.Ordinal);
        Assert.Contains("!definition.SupportsDailyCheckIn", click, StringComparison.Ordinal);
        Assert.True(
            click.IndexOf("GameCatalog.TryGet(selected.Id, out var definition)", StringComparison.Ordinal)
            < click.IndexOf("publisherAccounts.CheckInAsync(", StringComparison.Ordinal));
        Assert.DoesNotContain("PublisherAccountCatalog.Get(selected.Id).SupportsDailyCheckIn", click, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.CheckInAsync(", click, StringComparison.Ordinal);
        Assert.Contains("selected.Id,", click, StringComparison.Ordinal);
        Assert.DoesNotContain("CheckInAllAsync", click, StringComparison.Ordinal);
        Assert.Contains(
            "DailyCheckInState.Claimed or DailyCheckInState.AlreadyClaimed",
            click,
            StringComparison.Ordinal);
        Assert.Contains("selectedGameId", postDailyRefresh, StringComparison.Ordinal);
        Assert.DoesNotContain("foreach", postDailyRefresh, StringComparison.Ordinal);
        Assert.DoesNotContain("selected: false", postDailyRefresh, StringComparison.Ordinal);
        Assert.Contains("selectedId is \"gi\" or \"hsr\" or \"zzz\" ? selectedId : null", periodicRefresh, StringComparison.Ordinal);
        Assert.Contains(".Distinct(StringComparer.Ordinal)", periodicRefresh, StringComparison.Ordinal);
        var selectedFirst = periodicRefresh.IndexOf("? selectedId : null,", StringComparison.Ordinal);
        Assert.True(selectedFirst >= 0);
        Assert.True(periodicRefresh.IndexOf("\"gi\",", selectedFirst + 1, StringComparison.Ordinal) > selectedFirst);
        Assert.Contains("await RefreshPublisherResourceAutomaticallyAsync(", periodicRefresh, StringComparison.Ordinal);
        Assert.Contains("selected: string.Equals(selectedId, gameId", periodicRefresh, StringComparison.Ordinal);
        Assert.Contains("IsWuWaAccountStatusEnabled()", periodicRefresh, StringComparison.Ordinal);
        Assert.Contains("await RefreshWuWaAccountStatusAsync(lease)", periodicRefresh, StringComparison.Ordinal);
        Assert.True(
            periodicRefresh.IndexOf("await RefreshPublisherResourceAutomaticallyAsync(", StringComparison.Ordinal)
            < periodicRefresh.IndexOf("await RefreshWuWaAccountStatusAsync(lease)", StringComparison.Ordinal));
        Assert.DoesNotContain("Task.WhenAll", periodicRefresh, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ae\"", periodicRefresh, StringComparison.Ordinal);
        Assert.Contains("Interval = TimeSpan.FromMinutes(5)", page, StringComparison.Ordinal);
        Assert.Contains("!entry.SupportsDailyCheckIn", checkInBoundary, StringComparison.Ordinal);
        Assert.Contains("DailyCheckInState.Unavailable", checkInBoundary, StringComparison.Ordinal);
        Assert.Contains("checkInSingleFlights.TryGetValue(gameId", checkInBoundary, StringComparison.Ordinal);
        Assert.Contains("[entry.GameId]", checkInOperation, StringComparison.Ordinal);
        Assert.DoesNotContain("[\"gi\", \"hsr\", \"zzz\"]", checkInOperation, StringComparison.Ordinal);
        Assert.DoesNotContain("[\"ae\"]", checkInOperation, StringComparison.Ordinal);
        Assert.Contains("GameCatalog.TryGet(gameId, out var definition)", automatic, StringComparison.Ordinal);
        Assert.Contains("!definition.SupportsDailyCheckIn", automatic, StringComparison.Ordinal);
        Assert.True(
            automatic.IndexOf("GameCatalog.TryGet(gameId, out var definition)", StringComparison.Ordinal)
            < automatic.IndexOf("automaticDailyCheckInsInFlight.Add(gameId)", StringComparison.Ordinal));
        Assert.Contains(
            "var dailySupported = definition.SupportsDailyCheckIn;",
            page,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Automatic_energy_refresh_skips_fresh_cache_without_requiring_connected_ui_state()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var refresh = Slice(
            page,
            "private async Task RefreshPublisherResourceAutomaticallyAsync",
            "private async Task RefreshPublisherResourcesOnStartupAsync");

        Assert.Contains("gameId is not (\"gi\" or \"hsr\" or \"zzz\")", refresh, StringComparison.Ordinal);
        Assert.Contains("PublisherAccountCatalog.Get(gameId)", refresh, StringComparison.Ordinal);
        Assert.True(
            refresh.IndexOf("gameId is not (\"gi\" or \"hsr\" or \"zzz\")", StringComparison.Ordinal)
            < refresh.IndexOf("PublisherAccountCatalog.Get(gameId)", StringComparison.Ordinal));
        Assert.Contains("!entry.SupportsNumericResource", refresh, StringComparison.Ordinal);
        Assert.DoesNotContain("PublisherConnectionState.Connected", refresh, StringComparison.Ordinal);
        Assert.Contains("PublisherResourceRefreshPolicy.IsFresh(resource.ObservedAt, now)", refresh, StringComparison.Ordinal);
        Assert.Contains("PublisherResourceRefreshPolicy.IsDue(", refresh, StringComparison.Ordinal);
        Assert.Contains("await publisherAccounts.RefreshResourceAsync(", refresh, StringComparison.Ordinal);
        Assert.Contains("string.Equals(current.Id, gameId, StringComparison.Ordinal)", refresh, StringComparison.Ordinal);
        Assert.DoesNotContain("Visibility", refresh, StringComparison.Ordinal);
    }

    [Fact]
    public void Energy_capture_finishes_when_the_response_is_ready_instead_of_waiting_twelve_seconds()
    {
        var window = ReadAppFile("PublisherSessionWindow.xaml.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var read = Slice(window, "public async Task<PublisherResourceReadResult> ReadResourceAsync", "private async Task<PublisherCheckInProof> CaptureCheckInProofAsync");

        Assert.Contains("authority.AllResponsesCompleted", read, StringComparison.Ordinal);
        Assert.Contains("TimeSpan.FromMilliseconds(100)", read, StringComparison.Ordinal);
        Assert.DoesNotContain("Task.Delay(\n                TimeSpan.FromSeconds(ResourceCaptureTimeoutSeconds)", read, StringComparison.Ordinal);
    }

    [Fact]
    public void Publisher_account_actions_are_double_gated_by_default_off_per_publisher_consent()
    {
        var app = ReadAppFile("App.xaml.cs");
        var page = ReadAppFile("MainPage.xaml.cs");
        var service = ReadAppFile("PublisherAccountService.cs");
        var flags = File.ReadAllText(Path.Combine(
            WorkspaceRoot,
            "Desktop",
            "src",
            "Nyx.Desktop.Core",
            "Features",
            "LauncherFeatureFlags.cs"));

        Assert.Contains("public bool HoyoLabAccountAccess { get; init; }", flags, StringComparison.Ordinal);
        Assert.Contains("public bool SkportAccountAccess { get; init; }", flags, StringComparison.Ordinal);
        Assert.Contains("public bool HoyoLabAccountCleanupPending { get; init; }", flags, StringComparison.Ordinal);
        Assert.Contains("public bool SkportAccountCleanupPending { get; init; }", flags, StringComparison.Ordinal);
        Assert.Contains("accountFlags.HoyoLabAccountAccess", app, StringComparison.Ordinal);
        Assert.Contains("accountFlags.SkportAccountAccess", app, StringComparison.Ordinal);
        Assert.Contains("accountFlags.HoyoLabAccountCleanupPending", app, StringComparison.Ordinal);
        Assert.Contains("accountFlags.SkportAccountCleanupPending", app, StringComparison.Ordinal);
        Assert.Contains("LauncherState.Changed += LauncherState_Changed", app, StringComparison.Ordinal);
        Assert.Contains("_publisherAccounts?.ApplyConsentSnapshot", app, StringComparison.Ordinal);
        Assert.Contains("RecoverPendingPublisherRevocationsAsync", app, StringComparison.Ordinal);
        Assert.Contains("HasPublisherConsent(gameId)", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.RevokeConsentAsync", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.PrepareConsentEnableAsync", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.CompleteConsentRevocation", page, StringComparison.Ordinal);
        Assert.Contains(
            "launcherState.TryUpdatePublisherCleanupPending(",
            page,
            StringComparison.Ordinal);
        Assert.Contains("cleanupPending: !enabled", page, StringComparison.Ordinal);
        Assert.Contains("accountAccess: enabled", page, StringComparison.Ordinal);
        Assert.Contains("OFF · CLEANUP PENDING", page, StringComparison.Ordinal);

        var officialPage = Slice(
            service,
            "public async Task<bool> OpenOfficialResourcePageAsync",
            "public PublisherAccountSummary");
        Assert.Contains("consent.IsEnabled(entry.Provider)", officialPage, StringComparison.Ordinal);
        Assert.True(
            officialPage.IndexOf("consent.IsEnabled(entry.Provider)", StringComparison.Ordinal)
            < officialPage.IndexOf("Launcher.LaunchUriAsync", StringComparison.Ordinal));
        Assert.Contains(
            "if (!consent.IsEnabled(entry.Provider))",
            Slice(service, "public async Task<PublisherConnectionState> ConnectAsync", "public Task<PublisherResourceSnapshot?>"),
            StringComparison.Ordinal);
        Assert.Contains(
            "if (!consent.IsEnabled(entry.Provider))",
            Slice(service, "public Task<PublisherResourceSnapshot?> RefreshResourceAsync", "private async Task<PublisherResourceSnapshot?>"),
            StringComparison.Ordinal);
        Assert.Contains(
            "if (!consent.IsEnabled(entry.Provider))",
            Slice(service, "public async Task<PublisherConnectionState> DisconnectAsync", "public async Task<PublisherConnectionState> RevokeConsentAsync"),
            StringComparison.Ordinal);
        Assert.Contains("if (!consent.IsEnabled(entry.Provider))", service, StringComparison.Ordinal);
        var revoke = Slice(
            service,
            "public async Task<PublisherConnectionState> RevokeConsentAsync",
            "private async Task<PublisherConnectionState> DisconnectCoreAsync");
        Assert.True(
            revoke.IndexOf(
                "SetConsentSynchronized(entry.Provider, enabled: false)",
                StringComparison.Ordinal)
            < revoke.IndexOf(
                "revocations.MarkOptOutPending(entry.Provider)",
                StringComparison.Ordinal));
        Assert.True(
            revoke.IndexOf(
                "revocations.MarkOptOutPending(entry.Provider)",
                StringComparison.Ordinal)
            < revoke.IndexOf("DisconnectCoreAsync", StringComparison.Ordinal));
    }

    [Fact]
    public void Multiple_hoyo_roles_use_a_transient_unselected_identity_picker_and_protected_store()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var service = ReadAppFile("PublisherAccountService.cs");
        var store = File.ReadAllText(Path.Combine(
            WorkspaceRoot,
            "Desktop",
            "src",
            "Nyx.Desktop.Infrastructure",
            "AccountStatus",
            "PublisherRoleBindingStore.cs"));

        var picker = Slice(
            page,
            "private async Task<PublisherRoleBinding?> ChoosePublisherRoleAsync",
            "private async Task ConnectPublisherAccountAsync");
        Assert.Contains("IsPrimaryButtonEnabled = false", picker, StringComparison.Ordinal);
        Assert.Contains(
            "DisplayMemberPath = nameof(PublisherRoleChoice.DisplayText)",
            picker,
            StringComparison.Ordinal);
        Assert.Contains("Title = \"Choose Region\"", picker, StringComparison.Ordinal);
        Assert.Contains("Content = list", picker, StringComparison.Ordinal);
        Assert.DoesNotContain("nickname and full UID", picker, StringComparison.Ordinal);
        Assert.DoesNotContain("only in this chooser", picker, StringComparison.Ordinal);
        Assert.DoesNotContain("masked UID", picker, StringComparison.Ordinal);
        Assert.DoesNotContain("Clipboard", picker, StringComparison.Ordinal);
        Assert.Contains("list.ItemsSource = null", picker, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedIndex", picker, StringComparison.Ordinal);
        Assert.Contains("roleBindings.Save", service, StringComparison.Ordinal);
        Assert.Contains("roleBindings.DeleteProvider", service, StringComparison.Ordinal);
        Assert.Contains(
            "TryDeleteProtectedGameState(",
            service,
            StringComparison.Ordinal);
        Assert.Contains("CryptProtectData", store, StringComparison.Ordinal);
        Assert.Contains("CryptUnprotectData", store, StringComparison.Ordinal);
        Assert.Contains("CryptographicOperations.ZeroMemory", store, StringComparison.Ordinal);
        Assert.Contains("PublisherRoleRecordRules.IsValid", store, StringComparison.Ordinal);
        Assert.Contains("record.Nickname ?? string.Empty", store, StringComparison.Ordinal);
        Assert.Contains("SerializeV2(gameId, record)", store, StringComparison.Ordinal);
        Assert.Contains(
            "StrictUtf8.GetBytes($\"1\\n{gameId}\\n{binding.RoleId}\\n{binding.Server}\")",
            store,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Private_role_identity_chooser_never_exports_identity()
    {
        var page = ReadAppFile("MainPage.xaml.cs");

        Assert.DoesNotContain("publisherRoleChooserOpen", page, StringComparison.Ordinal);
        var picker = Slice(
            page,
            "private async Task<PublisherRoleBinding?> ChoosePublisherRoleAsync",
            "private async Task ConnectPublisherAccountAsync");
        Assert.DoesNotContain("Clipboard", picker, StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_publisher_resource_projection_keeps_gi_hsr_and_zzz_numbers_intact()
    {
        var now = DateTimeOffset.Parse("2026-07-29T12:00:00Z");
        var gi = PublisherAccountDisplayProjection.FormatCompactResource(
            new("gi", "Original Resin", 200, 200, now),
            now);
        var hsr = PublisherAccountDisplayProjection.FormatCompactResource(
            new("hsr", "Trailblaze Power", 300, 300, now, Reserve: 2400),
            now);
        var zzz = PublisherAccountDisplayProjection.FormatCompactResource(
            new("zzz", "Battery Charge", 240, 240, now),
            now);

        Assert.Equal("200/200", gi.Value);
        Assert.Contains("ORIGINAL RESIN", gi.Label, StringComparison.Ordinal);
        Assert.Contains("300/300", hsr.Value, StringComparison.Ordinal);
        Assert.Contains("2400", hsr.Value, StringComparison.Ordinal);
        Assert.Contains("RESERVE", hsr.Label, StringComparison.Ordinal);
        Assert.Equal("240/240", zzz.Value);
        Assert.Contains("BATTERY CHARGE", zzz.Label, StringComparison.Ordinal);
        Assert.Contains("200/200", gi.AutomationText, StringComparison.Ordinal);
        Assert.Contains("300/300", hsr.AutomationText, StringComparison.Ordinal);
        Assert.Contains("2400", hsr.AutomationText, StringComparison.Ordinal);
        Assert.Contains("240/240", zzz.AutomationText, StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_publisher_resource_projection_keeps_recovery_numbers_and_stale_semantics()
    {
        var observed = DateTimeOffset.Parse("2026-07-29T12:00:00Z");
        var fresh = PublisherAccountDisplayProjection.FormatCompactResource(
            new(
                "gi",
                "Original Resin",
                120,
                200,
                observed,
                RecoverySeconds: 3660),
            observed);
        var stale = PublisherAccountDisplayProjection.FormatCompactResource(
            new(
                "hsr",
                "Trailblaze Power",
                100,
                300,
                observed,
                IsStale: true,
                RecoverySeconds: 3600,
                Reserve: 840),
            observed);

        Assert.Contains("FULL", fresh.Label, StringComparison.Ordinal);
        Assert.Contains("1H", fresh.Value, StringComparison.Ordinal);
        Assert.Contains("1M", fresh.Value, StringComparison.Ordinal);
        Assert.Contains("STALE", stale.Label, StringComparison.Ordinal);
        Assert.Contains("100/300", stale.Value, StringComparison.Ordinal);
        Assert.Contains("840", stale.Value, StringComparison.Ordinal);
        Assert.Contains("1H", stale.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Launch_resource_projection_keeps_each_icon_value_separate()
    {
        var observed = DateTimeOffset.Parse("2026-08-04T12:00:00Z");
        var hsr = LauncherResourceMetricsProjection.FromPublisher(
            new(
                "hsr",
                "Trailblaze Power",
                119,
                300,
                observed,
                RecoverySeconds: 64_680,
                Reserve: 86),
            observed);

        Assert.Equal("119/300", hsr.Primary);
        Assert.Equal("86", hsr.Reserve);
        Assert.Equal("17H 58M", hsr.Recovery);
        Assert.Null(hsr.Daily);
        Assert.Contains("TRAILBLAZE POWER", hsr.AutomationText, StringComparison.Ordinal);

        var page = ReadAppFile("MainPage.xaml.cs");
        Assert.Contains("[\"hsr\"] = \"ms-appx:///Assets/Content/ResourceIcons/trailblaze-power.webp\"", page, StringComparison.Ordinal);
        Assert.Contains("[\"hsr\"] = \"ms-appx:///Assets/Content/ResourceIcons/reserved-trailblaze-power.webp\"", page, StringComparison.Ordinal);
        Assert.Contains("private readonly Dictionary<string, BitmapImage> imageSourceCache", page, StringComparison.Ordinal);
        Assert.Contains("var primaryIcon = ResolveImageSource(primaryIconPath)", page, StringComparison.Ordinal);
        Assert.Contains("var reserveIcon = ResolveImageSource(reserveIconPath)", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Redesigned_controls_use_icons_and_only_offer_real_export_sources()
    {
        var xaml = ReadAppFile("MainPage.xaml");
        var page = ReadAppFile("MainPage.xaml.cs");
        var launchStart = xaml.IndexOf("x:Name=\"LaunchResourceMetricsPanel\"", StringComparison.Ordinal);
        var launchSurfaceStart = xaml.LastIndexOf("<Border", launchStart, StringComparison.Ordinal);
        var launchSurfaceEnd = xaml.IndexOf('>', launchStart);
        var launchSurface = xaml[launchSurfaceStart..(launchSurfaceEnd + 1)];
        var launch = Slice(xaml, "x:Name=\"LaunchResourceMetricsPanel\"", "x:Name=\"LaunchButton\"");
        var achievementToggle = Slice(xaml, "x:Name=\"StableAchievementExportToggle\"", "/>");
        var pullToggle = Slice(xaml, "x:Name=\"StablePullExportToggle\"", "/>");
        var gameAchievementSource = Slice(xaml, "x:Name=\"GameAchievementSourceRadio\"", "/>");
        var hoyoAchievementSource = Slice(xaml, "x:Name=\"HoyoLabAchievementSourceRadio\"", "/>");
        var sourceOptions = Slice(xaml, "x:Name=\"AchievementSourceOptionsPanel\"", ">");

        Assert.Contains("x:Name=\"LaunchPrimaryResourceIcon\"", launch, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"LaunchReserveResourceIcon\"", launch, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"LaunchRecoveryResourceItem\"", launch, StringComparison.Ordinal);
        Assert.Contains("Padding=\"4,2\"", launchSurface, StringComparison.Ordinal);
        Assert.DoesNotContain("MinHeight=\"50\"", launch + launchSurface, StringComparison.Ordinal);
        Assert.Contains("!ReferenceEquals(LaunchPrimaryResourceIcon.Source, primaryIcon)", page, StringComparison.Ordinal);
        Assert.Contains("!ReferenceEquals(LaunchReserveResourceIcon.Source, reserveIcon)", page, StringComparison.Ordinal);
        Assert.DoesNotContain("LaunchResourceLabelText", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("LaunchResourceValueText", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PullSourceOptionsPanel", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("GamePullSourceRadio", xaml, StringComparison.Ordinal);
        foreach (var control in new[] { achievementToggle, pullToggle, gameAchievementSource, hoyoAchievementSource })
        {
            Assert.Contains("Padding=\"4,0\"", control, StringComparison.Ordinal);
            Assert.Contains("VerticalContentAlignment=\"Center\"", control, StringComparison.Ordinal);
        }
        Assert.Contains("MinHeight=\"28\"", gameAchievementSource, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"28\"", hoyoAchievementSource, StringComparison.Ordinal);
        Assert.Contains("Grid.Row=\"1\"", sourceOptions, StringComparison.Ordinal);
        Assert.Contains("Grid.ColumnSpan=\"2\"", sourceOptions, StringComparison.Ordinal);
        Assert.Contains("HorizontalAlignment=\"Stretch\"", sourceOptions, StringComparison.Ordinal);
        Assert.Contains("Text=\"Export from:\"", Slice(xaml, "x:Name=\"AchievementSourcePrefix\"", "/>"), StringComparison.Ordinal);
        Assert.DoesNotContain("Choose what Nyx should export", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Use the official launcher for updates and pre-loads", xaml, StringComparison.Ordinal);
        Assert.Contains("HoyoLabAchievementSourceRadio.Visibility = showAchievementSource && !armed.PullsArmed", page, StringComparison.Ordinal);
        Assert.Contains("AchievementSourceOptionsPanel.Visibility = showAchievementSource", page, StringComparison.Ordinal);
        Assert.Contains("var sourceLocked = armed.PullsArmed", page, StringComparison.Ordinal);
        Assert.Contains("GameAchievementSourceRadio.IsEnabled = gameAchievementAvailable", page, StringComparison.Ordinal);
        Assert.Contains("&& !sourceLocked", Slice(page, "GameAchievementSourceRadio.IsEnabled", "AchievementExportToggle.Height"), StringComparison.Ordinal);
        Assert.Contains("if (existing.PullsArmed)", page, StringComparison.Ordinal);
        Assert.Contains("var pullsOffered = definition.SupportsPulls", page, StringComparison.Ordinal);
        Assert.Contains("var achievementsOffered = definition.SupportsAchievements", page, StringComparison.Ordinal);
        var achievementCard = Slice(xaml, "x:Name=\"AchievementExportCard\"", "x:Name=\"StableAchievementExportToggle\"");
        var pullCard = Slice(xaml, "x:Name=\"PullExportCard\"", "x:Name=\"StablePullExportToggle\"");
        Assert.Contains("Grid.Column=\"1\"", achievementCard, StringComparison.Ordinal);
        Assert.DoesNotContain("Grid.Column=\"1\"", pullCard, StringComparison.Ordinal);
        Assert.Contains("dailyLabel ?? resourceLabel", page, StringComparison.Ordinal);
        Assert.DoesNotContain("$\"{resourceLabel} · {dailyLabel}\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Packaged_resource_icons_match_the_reviewed_content_addresses()
    {
        var iconRoot = Path.Combine(
            WorkspaceRoot,
            "Desktop",
            "src",
            "Nyx.Desktop.App",
            "Assets",
            "Content",
            "ResourceIcons");
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["original-resin.webp"] = "fd63ab52b8646134853ae04dba16ba018bc80dc33b4fba2ecb80eb0f317472b0",
            ["trailblaze-power.webp"] = "56b4f641fc107cf0fbcb280c5b5766f8fba2f1b3e181c0bb519e1c9409318a9f",
            ["reserved-trailblaze-power.webp"] = "793337ed5dc72b3b61c3084f937046369300c93f7463a7c604f58954cdd9bf88",
            ["battery-charge.webp"] = "102fa085204b461e3d9d7b40e5ec5623820a6dc97120541115621a3195f5afee",
            ["backup-energy.webp"] = "b6c88c97b37e0497beab94da8c8799d58523e703d983dd7a62c526c688c9e900",
            ["waveplate.webp"] = "3434adc405327e4465ac5d59fa38c6bb3bbc6d35d61d4767563bcb955de36791",
            ["waveplate-crystal.webp"] = "e40291f7b29d83df1c8b5e2500cc45df434718cb2dd8de24af64d9a89a3edc41",
        };

        foreach (var (file, hash) in expected)
        {
            var bytes = File.ReadAllBytes(Path.Combine(iconRoot, file));
            Assert.Equal(hash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
        }
    }

    [Fact]
    public void Fixed_width_account_strip_trims_label_before_the_numeric_value()
    {
        var xaml = ReadAppFile("MainPage.xaml");
        var page = ReadAppFile("MainPage.xaml.cs");
        var strip = Slice(
            xaml,
            "x:Name=\"WuWaAccountStatusStrip\"",
            "x:Name=\"PengoToolsLabel\"");
        var render = Slice(
            page,
            "private void RenderPublisherAccountStatus",
            "public static string FormatPublisherResource");

        Assert.Contains("x:Name=\"PublisherResourceMetricGrid\"", strip, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WuWaAccountResourceValueText\"", strip, StringComparison.Ordinal);
        Assert.Contains("<ColumnDefinition Width=\"*\" />", strip, StringComparison.Ordinal);
        Assert.Contains("<ColumnDefinition Width=\"Auto\" />", strip, StringComparison.Ordinal);
        var value = Slice(
            strip,
            "x:Name=\"WuWaAccountResourceValueText\"",
            "/>");
        Assert.Contains("TextWrapping=\"NoWrap\"", value, StringComparison.Ordinal);
        Assert.Contains("TextTrimming=\"None\"", value, StringComparison.Ordinal);
        Assert.Contains(
            "PublisherAccountDisplayProjection.FormatCompactResource(resource, now)",
            render,
            StringComparison.Ordinal);
        Assert.Contains("WuWaAccountResourceValueText.Text = compact.Value", render, StringComparison.Ordinal);
        Assert.Contains("WuWaAccountMetricsText.Text = compact.Label", render, StringComparison.Ordinal);
        Assert.Contains("WuWaAccountResourceValueText.Text = string.Empty", render, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(", render, StringComparison.Ordinal);
        Assert.Contains("compact.AutomationText", render, StringComparison.Ordinal);
        Assert.Contains("resourceGuidance is not null", render, StringComparison.Ordinal);
        Assert.Contains("consentEnabled && summary.Resources.TryGetValue", render, StringComparison.Ordinal);
        Assert.Contains(
            "PublisherResourceState.Fresh when resource is not null",
            render,
            StringComparison.Ordinal);
        Assert.Contains(
            "PublisherResourceState.Stale when resource is not null",
            render,
            StringComparison.Ordinal);
        var stripOpeningTag = strip[..strip.IndexOf('>')];
        Assert.Contains("Height=\"58\"", stripOpeningTag, StringComparison.Ordinal);
        Assert.DoesNotContain("Width=\"", stripOpeningTag, StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_account_rows_preserve_resource_value_and_show_each_recovery_action_once()
    {
        var xaml = ReadAppFile("MainPage.xaml");
        var page = ReadAppFile("MainPage.xaml.cs");
        var strip = Slice(
            xaml,
            "x:Name=\"WuWaAccountStatusStrip\"",
            "x:Name=\"PengoToolsLabel\"");
        var header = Slice(
            strip,
            "x:Name=\"PublisherAccountHeaderGrid\"",
            "x:Name=\"AccountConnectionWarningText\"");
        var actions = Slice(
            xaml,
            "x:Name=\"PublisherAccountActionGrid\"",
            "x:Name=\"PengoToolsLabel\"");
        var render = Slice(
            page,
            "private void RenderPublisherAccountStatus",
            "public static string FormatPublisherResource");

        Assert.Contains("x:Name=\"RenderingModePanel\"", header, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WuWaAccountStatusToggle\"", header, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"PublisherResourceMetricGrid\"", header, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"PublisherResourceMetricGrid\"", actions, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WuWaAccountResourceValueText\"", actions, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"WuWaAccountStatusToggle\"", actions, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"PublisherAccountConnectButton\"", actions, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WuWaAccountStatusRefreshButton\"", actions, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DailyCheckInButton\"", actions, StringComparison.Ordinal);
        Assert.Contains("<ColumnDefinition Width=\"*\" />", actions, StringComparison.Ordinal);
        Assert.Contains("<ColumnDefinition Width=\"Auto\" />", actions, StringComparison.Ordinal);
        Assert.Single(
            System.Text.RegularExpressions.Regex.Matches(render, "SIGN IN AGAIN")
                .Cast<System.Text.RegularExpressions.Match>());
        Assert.Contains(
            "PublisherResourceState.LoginRequired => $\"{entry.ResourceName.ToUpperInvariant()}  —\"",
            render,
            StringComparison.Ordinal);
        Assert.Contains("&& connection == PublisherConnectionState.Connected", render, StringComparison.Ordinal);
    }

    [Fact]
    public void Custom_games_never_reach_the_publisher_account_catalog()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var selection = Slice(page, "private void RenderSelection()", "private void ApplySavedPanelVisibility");
        var localTick = Slice(page, "private void RenderLocalAccountTimeTick", "private async void CharacterLink_Click");

        Assert.Contains("if (!selected.IsCustom)", selection, StringComparison.Ordinal);
        Assert.Contains("RenderPublisherAccountStatus(selected.Id)", selection, StringComparison.Ordinal);
        Assert.True(
            selection.IndexOf("if (!selected.IsCustom)", StringComparison.Ordinal)
            < selection.IndexOf("RenderPublisherAccountStatus(selected.Id)", StringComparison.Ordinal));
        Assert.Contains("|| selected.IsCustom", localTick, StringComparison.Ordinal);
    }

    [Fact]
    public void Hsr_achievement_session_uses_the_current_official_session_initializer()
    {
        var source = ReadAppFile("PublisherSessionWindow.xaml.cs");
        var script = Slice(
            source,
            "private static string BuildHsrAchievementExportScript",
            "private async Task NavigateAsync");

        Assert.Contains("typeof window.Vue === 'function'", script, StringComparison.Ordinal);
        Assert.Contains("webpackRequire.n(vueModule)", script, StringComparison.Ordinal);
        Assert.Contains("Vue.prototype.$session", script, StringComparison.Ordinal);
        Assert.Contains("typeof publisherSession.init === 'function'", script, StringComparison.Ordinal);
        Assert.Contains("typeof publisherSession.recheck === 'function'", script, StringComparison.Ordinal);
        Assert.Contains("typeof publisherSession.initGameRole === 'function'", script, StringComparison.Ordinal);
        Assert.Contains("typeof roleUtil.setInitOptions === 'function'", script, StringComparison.Ordinal);
        Assert.Contains("roleUtil.setInitOptions({ tokenType: 'ltoken' });", script, StringComparison.Ordinal);
        Assert.Contains("await publisherSession.recheck();", script, StringComparison.Ordinal);
        Assert.Contains("await publisherSession.init();", script, StringComparison.Ordinal);
        Assert.Contains("const publisherState = publisherSession.state", script, StringComparison.Ordinal);
        Assert.Contains("await publisherSession.initGameRole();", script, StringComparison.Ordinal);
        Assert.Contains(
            "const FALLBACK_LIST = 'https://sg-public-api.hoyolab.com/event/rpgcultivate/achievement/list';",
            script,
            StringComparison.Ordinal);
        Assert.Contains("if (retcode === -100)", script, StringComparison.Ordinal);
        Assert.Contains("result = await request(fallbackUrl, 2097152, 'list');", script, StringComparison.Ordinal);
        Assert.True(
            script.IndexOf("roleUtil.setInitOptions({ tokenType: 'ltoken' });", StringComparison.Ordinal)
            < script.IndexOf("await publisherSession.recheck();", StringComparison.Ordinal));
        Assert.True(
            script.IndexOf("await publisherSession.recheck();", StringComparison.Ordinal)
            < script.IndexOf("await publisherSession.init();", StringComparison.Ordinal));
        var primaryRoleInit = Slice(
            script,
            "await publisherSession.initGameRole();",
            "publisherRole = publisherSession.state");
        Assert.DoesNotContain("throw new Error('session-role');", primaryRoleInit, StringComparison.Ordinal);
        Assert.Contains("publisherSession.state.role", script, StringComparison.Ordinal);
        Assert.Contains("Vue.prototype.$accountRoleUtil", script, StringComparison.Ordinal);
        Assert.Contains("await roleUtil.initGameRole({", script, StringComparison.Ordinal);
        Assert.Contains("chooseRoleExplicitly: list =>", script, StringComparison.Ordinal);
        Assert.Contains("const provenRole = Object.freeze({", script, StringComparison.Ordinal);
        Assert.Contains("publisherRole = publisherRole || explicitlySelectedRole || provenRole", script, StringComparison.Ordinal);
        Assert.Contains("matches.length !== 1", script, StringComparison.Ordinal);
        Assert.Contains("explicitlySelectedRole = matches[0]", script, StringComparison.Ordinal);
        Assert.Contains("publisherRole = publisherRole || explicitlySelectedRole", script, StringComparison.Ordinal);
        Assert.Contains("publisherRole = selectedRole", script, StringComparison.Ordinal);
        Assert.Contains("cookie.Name, \"account_id_v2\"", source, StringComparison.Ordinal);
        Assert.Contains("cookie.Name, \"ltuid_v2\"", source, StringComparison.Ordinal);
        Assert.Contains(".Distinct(StringComparer.Ordinal)", source, StringComparison.Ordinal);
        Assert.Contains("accountIds.Length != 1", source, StringComparison.Ordinal);
        Assert.Contains("accountIds[0].Length is < 1 or > 32", source, StringComparison.Ordinal);
        Assert.Contains("!accountIds[0].All(char.IsAsciiDigit)", source, StringComparison.Ordinal);
        Assert.Contains("hoyolab-api-account-mismatch", source, StringComparison.Ordinal);
        Assert.Contains(
            "throw new ExportProviderException(\"hoyolab-api-account-mismatch\");",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("$\"hoyolab-api-account-mismatch", source, StringComparison.Ordinal);
        Assert.DoesNotContain("publisherState.account", script, StringComparison.Ordinal);
        Assert.DoesNotContain("PUBLISHER_ACCOUNT_ID", script, StringComparison.Ordinal);
        Assert.DoesNotContain("getRoleInfoByAccount", script, StringComparison.Ordinal);
        Assert.DoesNotContain("getInfoByAccount", script, StringComparison.Ordinal);
        Assert.DoesNotContain("EVENT_LOGIN_ACCOUNT", script, StringComparison.Ordinal);
        Assert.DoesNotContain("bindRoleDirect", script, StringComparison.Ordinal);
        Assert.DoesNotContain("method: 'POST'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("document.querySelectorAll", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Hsr_achievement_login_recovery_opens_the_exact_tool_once_then_retries_hidden()
    {
        var service = ReadAppFile("PublisherAccountService.cs");
        var recovery = Slice(
            service,
            "private async Task<HoyoLabHsrAchievementResult> ReadHsrAchievementsWithVisibleRecoveryAsync",
            "public PublisherAccountSummary Current");
        var hiddenRead = Slice(
            recovery,
            "private async Task<HoyoLabHsrAchievementResult> ReadHsrAchievementsOnceAsync",
            "private static bool RequiresVisibleHsrAchievementLogin");

        var firstHiddenAttempt = recovery.IndexOf(
            "return await ReadHsrAchievementsOnceAsync(",
            StringComparison.Ordinal);
        var reviewedFailure = recovery.IndexOf(
            "RequiresVisibleHsrAchievementLogin(exception.Code)",
            StringComparison.Ordinal);
        var visiblePage = recovery.IndexOf("visible: true", StringComparison.Ordinal);
        var completion = recovery.IndexOf(
            "completion = await window.WaitForConnectCompletionAsync",
            StringComparison.Ordinal);
        var boundedRetry = recovery.LastIndexOf(
            "return await ReadHsrAchievementsOnceAsync(",
            StringComparison.Ordinal);
        Assert.True(
            firstHiddenAttempt >= 0
            && firstHiddenAttempt < reviewedFailure
            && reviewedFailure < visiblePage
            && visiblePage < completion
            && completion < boundedRetry);
        Assert.Contains(
            "PublisherAccountCatalog.GetAchievementPageUri(gameId)",
            recovery,
            StringComparison.Ordinal);
        Assert.Contains("purpose: PublisherSessionPurpose.Connect", recovery, StringComparison.Ordinal);
        Assert.Contains("ProfileMutationsFor(provider)", recovery, StringComparison.Ordinal);
        Assert.Contains("purpose: PublisherSessionPurpose.Achievements", hiddenRead, StringComparison.Ordinal);
        Assert.Contains("hoyolab-login-required", recovery, StringComparison.Ordinal);
        Assert.Contains("hoyolab-api-cookie-missing", recovery, StringComparison.Ordinal);
        Assert.Contains("hoyolab-login-retcode--100", recovery, StringComparison.Ordinal);
        Assert.DoesNotContain("hoyolab-list-retcode", recovery, StringComparison.Ordinal);
        Assert.Contains("completion != PublisherVisibleConnectCompletion.Done", recovery, StringComparison.Ordinal);
        Assert.Contains("hoyolab-achievement-login-canceled", recovery, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", recovery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CookieManager", recovery, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_scrolls_independently_of_the_launch_controls()
    {
        var xaml = System.Xml.Linq.XDocument.Parse(ReadAppFile("MainPage.xaml"));
        System.Xml.Linq.XNamespace names = "http://schemas.microsoft.com/winfx/2006/xaml";
        var viewport = xaml.Descendants().Single(element => (string?)element.Attribute(names + "Name") == "DashboardScrollViewer");
        var launch = xaml.Descendants().Single(element => (string?)element.Attribute(names + "Name") == "LaunchStack");
        Assert.Contains(viewport.Descendants(), element => (string?)element.Attribute(names + "Name") == "AccountAndToolsPanel");
        Assert.DoesNotContain(launch.Ancestors(), element => element == viewport);
        Assert.Equal("Auto", (string?)viewport.Attribute("VerticalScrollBarVisibility"));
    }

    [Fact]
    public void Redesigned_hoyo_account_panel_keeps_identity_separate_from_connection_state()
    {
        var xaml = ReadAppFile("MainPage.xaml");
        var page = ReadAppFile("MainPage.xaml.cs");
        var accountButton = Slice(xaml, "x:Name=\"ChangePublisherAccountButton\"", "/>");

        Assert.Contains("x:Name=\"AccountAndToolsIdentityText\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"HoYoLAB character identity\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Connect or review the selected publisher account\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Content=\"Accounts\"", accountButton, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Change region or account\"", accountButton, StringComparison.Ordinal);
        Assert.DoesNotContain("Accounts &amp; region", xaml, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.GetHoyoLabIdentity(selected.Id)", page, StringComparison.Ordinal);
        Assert.Contains("identity.CharacterSummary", page, StringComparison.Ordinal);
        Assert.Contains("AccountAndToolsIdentityText.Visibility = accountSectionExpanded && identity is { IsBound: true }", page, StringComparison.Ordinal);
        Assert.Contains("? Visibility.Visible\n            : Visibility.Collapsed", page.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("\u00B7 Choose Region", page, StringComparison.Ordinal);
        Assert.DoesNotContain("localLabel is not null", page, StringComparison.Ordinal);
        Assert.DoesNotContain("AccountAndToolsIdentityText.Text = connection", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Hoyo_account_manager_uses_single_selection_inline_labels_and_exact_slot_actions()
    {
        var page = ReadAppFile("MainPage.xaml.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("private async Task ShowHoyoLabAccountManagerAsync(string gameId)", page, StringComparison.Ordinal);
        Assert.Contains("SelectionMode = ListViewSelectionMode.Single", page, StringComparison.Ordinal);
        Assert.Contains("MaxLength = HoyoLabAccountSlotRules.MaximumLabelScalars", page, StringComparison.Ordinal);
        Assert.Contains("CreateHoyoLabManagerButton(\"Use\"", page, StringComparison.Ordinal);
        Assert.Contains("CreateHoyoLabManagerButton(\"Add\"", page, StringComparison.Ordinal);
        Assert.Contains("CreateHoyoLabManagerButton(\"Rename\"", page, StringComparison.Ordinal);
        Assert.Contains("CreateHoyoLabManagerButton(\"Remove from this PC\"", page, StringComparison.Ordinal);
        Assert.Contains("if (pendingForgetSlotId != slot.Id)", page, StringComparison.Ordinal);
        Assert.Contains("CreateHoyoLabManagerButton(\n            \"Choose Region\"", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.AddHoyoLabAccountAsync(", page, StringComparison.Ordinal);
        Assert.Contains("label,\n                        gameId,", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.RenameHoyoLabAccountAsync(", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.UseHoyoLabAccountAsync(", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.ForgetHoyoLabAccountAsync(", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.ChangeRoleAsync(", page, StringComparison.Ordinal);
        Assert.Contains("slot.Id,\n                        label,", page, StringComparison.Ordinal);
        Assert.Contains("slot.Id,\n                        gameId,", page, StringComparison.Ordinal);
        Assert.Contains("slot.Id,\n                        cancellationToken", page, StringComparison.Ordinal);
        Assert.Contains("ChoosePublisherRoleAsync,", page, StringComparison.Ordinal);
        Assert.Contains("void QueueRegionChoice(string slotId)", page, StringComparison.Ordinal);
        Assert.Contains("QueueRegionChoice(activeSlotId)", page, StringComparison.Ordinal);
        Assert.Contains("QueueRegionChoice(slot.Id)", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.GetHoyoLabIdentity(gameId)?.IsBound != true", page, StringComparison.Ordinal);
        Assert.Contains("Title = \"Choose Region\"", page, StringComparison.Ordinal);
        Assert.Contains("Content = list", page, StringComparison.Ordinal);
        Assert.Contains("if (choices.Count == 0)", page, StringComparison.Ordinal);
        Assert.Contains("PublisherConnectionState.LoginRequired => \"Sign in required\"", page, StringComparison.Ordinal);
        Assert.Contains("statuses.Add(\"Active\")", page, StringComparison.Ordinal);
        Assert.Contains("statuses.Add(\"Legacy\")", page, StringComparison.Ordinal);
        Assert.Contains("statuses.Add(\"Removal pending\")", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Email", page, StringComparison.Ordinal);
        Assert.DoesNotContain("email", page, StringComparison.Ordinal);
        Assert.DoesNotContain("slot.Id} \\u00B7", page, StringComparison.Ordinal);
        var manager = Slice(page, "private async Task ShowHoyoLabAccountManagerAsync", "private void AutomaticDailyCheckInToggle_Click");
        Assert.DoesNotContain("Distinct", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("HashSet", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("fingerprint", manager, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("merge", manager, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Choose a saved HoYoLAB sign-in", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("No account is selected automatically", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("No saved accounts", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("Select an account first", manager, StringComparison.Ordinal);
        Assert.Contains("await dialog.ShowAsync()", manager, StringComparison.Ordinal);
        Assert.Contains("var regionSlotId = pendingRegionSlotId", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("TaskCompletionSource", manager, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(slots", manager, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(labelBox", manager, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(button, accessibleName)", manager, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetLiveSetting(managerStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite)", manager, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetAutomationId(managerStatus, \"HoyoAccountManagerStatus\")", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.SetName(managerStatus", manager, StringComparison.Ordinal);
    }

    [Fact]
    public void Hoyo_account_manager_is_available_without_connection_and_missing_active_slot_opens_from_connection()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var redesigned = Slice(page, "private async void AccountConnectionButton_Click", "private async void ChangePublisherAccountButton_Click");
        var managerHandler = Slice(page, "private async void ChangePublisherAccountButton_Click", "private async Task ShowHoyoLabAccountManagerAsync");

        Assert.Contains("hoyoAccounts.Available", redesigned, StringComparison.Ordinal);
        Assert.Contains("hoyoAccounts.ActiveSlotId is null", redesigned, StringComparison.Ordinal);
        Assert.Contains("await ShowHoyoLabAccountManagerAsync(selected.Id)", redesigned, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.HoyoLabAccounts.Available", managerHandler, StringComparison.Ordinal);
        Assert.DoesNotContain("connection == PublisherConnectionState.Connected", managerHandler, StringComparison.Ordinal);
        Assert.Contains("selectedSlotId = null", page, StringComparison.Ordinal);
        Assert.Contains("clearSelection: true", page, StringComparison.Ordinal);
        Assert.Contains("slots.SelectedIndex = -1", page, StringComparison.Ordinal);
        Assert.Contains("selected!.Slot.Id", page, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.HoyoLabAccounts.ActiveSlotId", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Select the active account first.", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Hoyo_account_switch_refreshes_the_bound_slot_and_resets_every_hoyo_game_cadence()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var manager = Slice(
            page,
            "private async Task ShowHoyoLabAccountManagerAsync",
            "private void AutomaticDailyCheckInToggle_Click");

        Assert.Contains("async Task RefreshBoundSlotAfterChangeAsync(", manager, StringComparison.Ordinal);
        Assert.Contains("publisherResourceAutomaticAttempts.Remove(\"gi\")", manager, StringComparison.Ordinal);
        Assert.Contains("publisherResourceAutomaticAttempts.Remove(\"hsr\")", manager, StringComparison.Ordinal);
        Assert.Contains("publisherResourceAutomaticAttempts.Remove(\"zzz\")", manager, StringComparison.Ordinal);
        Assert.Contains("rolePicker: null", manager, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(manager, "await RefreshBoundSlotAfterChangeAsync\\(connectionState, cancellationToken\\)").Count);
        Assert.Contains("publisherResourceAutomaticAttempts[gameId] = AccountDisplayClock()", manager, StringComparison.Ordinal);
    }

    [Fact]
    public void Hoyo_account_manager_exposes_only_active_account_and_receiver_ready_capability_consents()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var service = ReadAppFile("PublisherAccountService.cs");
        var manager = Slice(
            page.Replace("\r\n", "\n", StringComparison.Ordinal),
            "private async Task ShowHoyoLabAccountManagerAsync",
            "private void AutomaticDailyCheckInToggle_Click");
        var controls = Slice(manager, "if (PublisherAccountService.IsHoyoLabManualSyncAvailable(gameId))", "var actionButtons");
        var buildsAt = controls.IndexOf("if ((gameId == \"gi\" && PublisherAccountService.GenshinBuildsAvailable)", StringComparison.Ordinal);
        Assert.True(buildsAt > 0);
        var existingControls = controls[..buildsAt];
        var explorationAt = controls.IndexOf("if (gameId == \"gi\" && PublisherAccountService.GenshinExplorationAvailable)", StringComparison.Ordinal);
        Assert.True(explorationAt > buildsAt);
        var buildControls = controls[buildsAt..explorationAt];
        var eventsAt = controls.IndexOf("if ((gameId == \"gi\" && PublisherAccountService.GenshinEventsAvailable)", StringComparison.Ordinal);
        Assert.True(eventsAt > explorationAt);
        var explorationControls = controls[explorationAt..eventsAt];
        var endgameAt = controls.IndexOf("if ((gameId == \"gi\" && PublisherAccountService.GenshinEndgameAvailable)", StringComparison.Ordinal);
        Assert.True(endgameAt > eventsAt);
        var eventControls = controls[eventsAt..endgameAt];
        var arbitrationAt = controls.IndexOf("if (gameId == \"hsr\" && PublisherAccountService.HsrArbitrationAvailable)", StringComparison.Ordinal);
        Assert.True(arbitrationAt > endgameAt);
        var endgameControls = controls[endgameAt..arbitrationAt];
        var currencyWarsAt = controls.IndexOf("if (gameId == \"hsr\" && PublisherAccountService.HsrCurrencyWarsAvailable)", StringComparison.Ordinal);
        Assert.True(currencyWarsAt > arbitrationAt);
        var arbitrationControls = controls[arbitrationAt..currencyWarsAt];
        var divergentUniverseAt = controls.IndexOf("if (gameId == \"hsr\" && PublisherAccountService.HsrDivergentUniverseAvailable)", StringComparison.Ordinal);
        Assert.True(divergentUniverseAt > currencyWarsAt);
        var currencyWarsControls = controls[currencyWarsAt..divergentUniverseAt];
        var divergentUniverseControls = controls[divergentUniverseAt..];
        var content = Slice(manager, "var content = new StackPanel", "content.Children.Add(slots)");
        var apply = Slice(manager, "void ApplyCapabilityConsent", "void FailClosedCapabilityConsent");
        var reload = Slice(manager, "async Task ReloadCapabilityConsentAsync", "async Task RunManagerActionAsync");
        var setter = Slice(
            manager,
            "async Task SetCapabilityConsentAsync",
            "if (rememberResources is not null)");
        var eventRefresh = Slice(
            manager,
            "if (refreshEvents is not null)",
            "RenderManagerSlots(preserveSelection: null)");

        Assert.Equal(2, Regex.Matches(existingControls, "new ToggleSwitch").Count);
        Assert.Single(Regex.Matches(buildControls, "new ToggleSwitch"));
        Assert.Single(Regex.Matches(explorationControls, "new ToggleSwitch"));
        Assert.Single(Regex.Matches(eventControls, "new ToggleSwitch"));
        Assert.Single(Regex.Matches(endgameControls, "new ToggleSwitch"));
        Assert.Single(Regex.Matches(arbitrationControls, "new ToggleSwitch"));
        Assert.Single(Regex.Matches(currencyWarsControls, "new ToggleSwitch"));
        Assert.Single(Regex.Matches(divergentUniverseControls, "new ToggleSwitch"));
        Assert.Equal(9, Regex.Matches(controls, "new ToggleSwitch").Count);
        Assert.Contains("Remember Currency Wars", currencyWarsControls, StringComparison.Ordinal);
        Assert.Contains("Remember Divergent Universe", divergentUniverseControls, StringComparison.Ordinal);
        Assert.Contains("HsrCurrencyWarsAvailable => true", ReadAppFile("PublisherAccountService.HsrCurrencyWars.cs"), StringComparison.Ordinal);
        Assert.Contains("HsrDivergentUniverseAvailable => false", ReadAppFile("PublisherAccountService.HsrDivergentUniverse.cs"), StringComparison.Ordinal);
        Assert.Contains("if (!HsrDivergentUniverseAvailable", ReadAppFile("PublisherAccountService.HsrDivergentUniverse.cs"), StringComparison.Ordinal);
        Assert.Contains("SetCapabilityConsentAsync(rememberCurrencyWars, HoyoLabGameBundleRules.CurrencyWars)", manager, StringComparison.Ordinal);
        Assert.Contains("SetCapabilityConsentAsync(rememberDivergentUniverse, HoyoLabGameBundleRules.DivergentUniverse)", manager, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.RefreshHsrCurrencyWarsAsync(activeSlotId, binding, cancellationToken)", manager, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.RefreshHsrDivergentUniverseAsync(activeSlotId, binding, cancellationToken)", manager, StringComparison.Ordinal);
        Assert.Contains("Remember Anomaly Arbitration", arbitrationControls, StringComparison.Ordinal);
        Assert.Contains("HsrArbitrationAvailable => true", ReadAppFile("PublisherAccountService.HsrArbitration.cs"), StringComparison.Ordinal);
        Assert.Contains("SetCapabilityConsentAsync(rememberArbitration, HoyoLabGameBundleRules.Arbitration)", manager, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.RefreshHsrArbitrationAsync(activeSlotId, binding, cancellationToken)", manager, StringComparison.Ordinal);
        Assert.Contains("GenshinEndgameAvailable => true", ReadAppFile("PublisherAccountService.GenshinEndgame.cs"), StringComparison.Ordinal);
        Assert.Contains("Remember Spiral Abyss records", endgameControls, StringComparison.Ordinal);
        Assert.Contains("Remember Star Rail challenge records", endgameControls, StringComparison.Ordinal);
        Assert.Contains("Remember Shiyu Defense records", endgameControls, StringComparison.Ordinal);
        Assert.Contains("ZzzManualSyncAvailable => true", ReadAppFile("PublisherAccountService.HoyoSync.cs"), StringComparison.Ordinal);
        Assert.Contains("GetZzzGameBundleSnapshotAsync", reload, StringComparison.Ordinal);
        Assert.Contains("SetZzzCapabilityConsentAsync", setter, StringComparison.Ordinal);
        Assert.Contains("HsrEndgameAvailable => true", ReadAppFile("PublisherAccountService.HsrEndgame.cs"), StringComparison.Ordinal);
        Assert.Contains("enabled && gameId == \"hsr\" && capability == HoyoLabGameBundleRules.Endgame && !HsrEndgameAvailable", service, StringComparison.Ordinal);
        Assert.Contains("SetCapabilityConsentAsync(rememberEndgame, HoyoLabGameBundleRules.Endgame)", manager, StringComparison.Ordinal);
        Assert.Contains("enabled && gameId == \"gi\" && capability == HoyoLabGameBundleRules.Endgame && !GenshinEndgameAvailable", service, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(eventControls, "rememberEvents = new ToggleSwitch"));
        Assert.Contains(
            "if ((gameId == \"gi\" && PublisherAccountService.GenshinEventsAvailable)\n                || (gameId == \"hsr\" && PublisherAccountService.HsrEventsAvailable))",
            eventControls,
            StringComparison.Ordinal);
        Assert.Contains("Header = $\"Remember {gameName} event calendar\"", eventControls, StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.SetName(rememberEvents, $\"Remember {gameName} event calendar for the active HoYoLAB account\")",
            eventControls,
            StringComparison.Ordinal);
        Assert.Contains(
            "refreshEvents = CreateHoyoLabManagerButton(\"Refresh event calendar\", $\"Refresh {gameName} events for the active HoYoLAB account\")",
            eventControls,
            StringComparison.Ordinal);
        Assert.Contains("Refresh event calendar", eventControls, StringComparison.Ordinal);
        Assert.Contains("GenshinEventsAvailable => true", ReadAppFile("PublisherAccountService.GenshinEvents.cs"), StringComparison.Ordinal);
        Assert.Contains("HsrEventsAvailable => true", ReadAppFile("PublisherAccountService.HsrEvents.cs"), StringComparison.Ordinal);
        Assert.Contains(
            "enabled && gameId == \"hsr\" && capability == HoyoLabGameBundleRules.Events && !HsrEventsAvailable",
            service,
            StringComparison.Ordinal);
        Assert.Contains("rememberGenshinEvents: GenshinEventsAvailable", service, StringComparison.Ordinal);
        Assert.Contains("rememberHsrEvents: HsrEventsAvailable", service, StringComparison.Ordinal);
        Assert.Contains("SetCapabilityConsentAsync(rememberEvents, HoyoLabGameBundleRules.Events)", manager, StringComparison.Ordinal);
        Assert.Contains("refreshEvents.IsEnabled = enabled && hasActiveRole && gameBundle?.Consents.Events == true", manager, StringComparison.Ordinal);
        Assert.Contains("if (gameId == \"hsr\")", eventRefresh, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.RefreshHsrEventsAsync(activeSlotId, binding, cancellationToken)", eventRefresh, StringComparison.Ordinal);
        Assert.Contains("HoyoLabHsrEventsReadStatus.Completed", eventRefresh, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.RefreshGenshinEventsAsync(activeSlotId, binding, cancellationToken)", eventRefresh, StringComparison.Ordinal);
        Assert.Contains("HoyoLabGenshinEventsReadStatus.Completed", eventRefresh, StringComparison.Ordinal);
        Assert.Contains("Remember Genshin exploration", explorationControls, StringComparison.Ordinal);
        Assert.Contains("Refresh exploration", explorationControls, StringComparison.Ordinal);
        Assert.Contains("GenshinExplorationAvailable => false", ReadAppFile("PublisherAccountService.GenshinExploration.cs"), StringComparison.Ordinal);
        Assert.Contains("(gameId == \"hsr\" && PublisherAccountService.HsrBuildsAvailable)", buildControls, StringComparison.Ordinal);
        Assert.Contains("GenshinBuildsAvailable => true", File.ReadAllText(Path.Combine(
            WorkspaceRoot,
            "Desktop",
            "src",
            "Nyx.Desktop.App",
            "PublisherAccountService.GenshinBuilds.cs")), StringComparison.Ordinal);
        Assert.Contains("HsrBuildsAvailable => true", File.ReadAllText(Path.Combine(
            WorkspaceRoot,
            "Desktop",
            "src",
            "Nyx.Desktop.App",
            "PublisherAccountService.HsrBuilds.cs")), StringComparison.Ordinal);
        Assert.Contains("var gameName = gameId switch { \"hsr\" => \"Star Rail\", \"zzz\" => \"ZZZ\", _ => \"Genshin\" };", controls, StringComparison.Ordinal);
        Assert.Contains("var resourceName = gameId switch { \"hsr\" => \"resources\", \"zzz\" => \"Battery Charge\", _ => \"Resin\" };", controls, StringComparison.Ordinal);
        Assert.Contains("Header = $\"Remember {gameName} {resourceName}\"", controls, StringComparison.Ordinal);
        Assert.Contains("Header = \"Remember Star Rail achievements\"", controls, StringComparison.Ordinal);
        Assert.Contains(
            "These switches apply to the active HoYoLAB account, not the highlighted account. Turning one off removes only Nyx's extra remembered copy; the existing energy display and earlier achievement exports stay unchanged.",
            controls,
            StringComparison.Ordinal);
        Assert.Contains("TextWrapping = TextWrapping.Wrap", controls, StringComparison.Ordinal);
        Assert.DoesNotContain("Width =", content, StringComparison.Ordinal);
        Assert.Contains(
            "$\"Remember {gameName} {resourceName} for the active HoYoLAB account\"",
            controls,
            StringComparison.Ordinal);
        Assert.Contains(
            "Remember Star Rail achievements for the active HoYoLAB account",
            controls,
            StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(existingControls, "AutomationProperties.SetHelpText\\(").Count);
        Assert.Single(Regex.Matches(buildControls, "AutomationProperties.SetHelpText\\("));
        Assert.Contains("Header = $\"Remember {gameName} characters & equipped builds\"", buildControls, StringComparison.Ordinal);
        Assert.Contains("Remember {gameName} characters and equipped builds for the active HoYoLAB account", buildControls, StringComparison.Ordinal);
        Assert.Contains("Includes levels, traces, eidolons, memosprites and equipped gear from HoYoLAB.", buildControls, StringComparison.Ordinal);
        Assert.Contains("This is not a full-bag artifact export.", buildControls, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetLiveSetting(managerStatus", manager, StringComparison.Ordinal);
        Assert.Contains("IsEnabled = false", controls, StringComparison.Ordinal);
        Assert.Contains("if (gameId == \"hsr\")", controls, StringComparison.Ordinal);
        Assert.Contains("GetHsrGameBundleSnapshotAsync", reload, StringComparison.Ordinal);
        Assert.Contains("GetGenshinGameBundleSnapshotAsync", reload, StringComparison.Ordinal);
        Assert.Contains("snapshot?.SelectedRole is { } activeRole", apply, StringComparison.Ordinal);
        Assert.Contains("rememberResources.IsEnabled = enabled && hasActiveRole", manager, StringComparison.Ordinal);
        Assert.Contains("rememberAchievements.IsEnabled = enabled && hasActiveRole", manager, StringComparison.Ordinal);
        Assert.Contains("suppressCapabilityChanged = true", apply, StringComparison.Ordinal);
        Assert.Contains("suppressCapabilityChanged = false", apply, StringComparison.Ordinal);
        Assert.Contains("await ReloadCapabilityConsentAsync(", manager, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.SetHsrCapabilityConsentAsync(", setter, StringComparison.Ordinal);
        Assert.Contains("publisherAccounts.SetGenshinCapabilityConsentAsync(", setter, StringComparison.Ordinal);
        Assert.Contains("if (suppressCapabilityChanged)", setter, StringComparison.Ordinal);
        Assert.Contains("if (managerActionInFlight || publisherAccountActionInFlight)", setter, StringComparison.Ordinal);
        Assert.Contains("toggle.IsOn = gameBundle?.Consents.IsEnabled(capability) == true", setter, StringComparison.Ordinal);
        Assert.Contains("if (completed && (!saved || gameBundle is null))", setter, StringComparison.Ordinal);
        Assert.Contains("the switch was reverted", setter, StringComparison.Ordinal);
        Assert.Contains("HoyoLabGameBundleRules.Resources", manager, StringComparison.Ordinal);
        Assert.Contains("HoyoLabGameBundleRules.Achievements", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("HoyoLabGameBundleRules.Inventory", manager, StringComparison.Ordinal);
        Assert.Contains("SetCapabilityConsentAsync(rememberBuilds, HoyoLabGameBundleRules.Builds)", manager, StringComparison.Ordinal);
        Assert.Contains("refreshBuilds.IsEnabled = enabled && hasActiveRole && gameBundle?.Consents.Builds == true", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("selectedSlotId", reload, StringComparison.Ordinal);
    }

    [Fact]
    public void Star_rail_account_manager_stays_busy_through_slot_render_and_bundle_reload()
    {
        var manager = Slice(
            ReadAppFile("MainPage.xaml.cs").Replace("\r\n", "\n", StringComparison.Ordinal),
            "private async Task ShowHoyoLabAccountManagerAsync",
            "private void AutomaticDailyCheckInToggle_Click");
        var action = Slice(manager, "async Task RunManagerActionAsync", "void QueueRegionChoice");

        AssertOrdered(
            action,
            "managerActionInFlight = true",
            "publisherAccountActionInFlight = true",
            "finally",
            "RenderManagerSlots(clearSelection ? null : preserveSelection)",
            "await ReloadCapabilityConsentAsync(",
            "finally",
            "managerActionInFlight = false",
            "publisherAccountActionInFlight = false",
            "UpdateManagerActionStates()",
            "RenderSelection()");
        Assert.Single(Regex.Matches(action, "managerActionInFlight = false"));
        Assert.Single(Regex.Matches(action, "publisherAccountActionInFlight = false"));
    }

    [Fact]
    public void Hoyo_toggle_tasks_fail_closed_and_report_non_page_failures()
    {
        var manager = Slice(
            ReadAppFile("MainPage.xaml.cs").Replace("\r\n", "\n", StringComparison.Ordinal),
            "private async Task ShowHoyoLabAccountManagerAsync",
            "private void AutomaticDailyCheckInToggle_Click");
        var apply = Slice(manager, "void ApplyCapabilityConsent", "void FailClosedCapabilityConsent");
        var failClosed = Slice(manager, "void FailClosedCapabilityConsent", "async Task ReloadCapabilityConsentAsync");
        var reload = Slice(manager, "async Task ReloadCapabilityConsentAsync", "async Task RunManagerActionAsync");
        var setter = Slice(
            manager,
            "async Task SetCapabilityConsentAsync",
            "if (rememberResources is not null)");

        AssertOrdered(
            apply,
            "gameBundle = snapshot",
            "suppressCapabilityChanged = true",
            "rememberResources.IsOn",
            "rememberAchievements.IsOn",
            "rememberBuilds.IsOn",
            "rememberExploration.IsOn",
            "rememberEvents.IsOn",
            "suppressCapabilityChanged = false",
            "UpdateManagerActionStates()");
        AssertOrdered(
            failClosed,
            "ApplyCapabilityConsent(snapshot: null)",
            "managerStatus.Text = \"Remembered data controls are temporarily unavailable.\"");
        AssertOrdered(
            reload,
            "catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)",
            "ApplyCapabilityConsent(snapshot: null)",
            "catch (Exception)",
            "FailClosedCapabilityConsent()");
        AssertOrdered(
            setter,
            "try",
            "if (suppressCapabilityChanged)",
            "if (managerActionInFlight || publisherAccountActionInFlight)");
        Assert.Contains("await RunManagerActionAsync(", setter, StringComparison.Ordinal);
        Assert.Contains("catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)", setter, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(setter, "catch \\(Exception\\)").Count);
        Assert.Equal(2, Regex.Matches(setter, "FailClosedCapabilityConsent\\(\\)").Count);
        Assert.Equal(9, Regex.Matches(manager, "_ = SetCapabilityConsentAsync\\(").Count);
        Assert.Contains("if (completed && (!saved || gameBundle is null))", setter, StringComparison.Ordinal);
        Assert.Contains("the switch was reverted", setter, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetLiveSetting(managerStatus", manager, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Exploration", "Genshin", "gi")]
    [InlineData("Events", "Genshin", "gi")]
    [InlineData("Events", "Hsr", "hsr")]
    [InlineData("Endgame", "Genshin", "gi")]
    [InlineData("Arbitration", "Hsr", "hsr")]
    [InlineData("CurrencyWars", "Hsr", "hsr")]
    [InlineData("DivergentUniverse", "Hsr", "hsr")]
    public void Hoyo_refresh_keeps_slot_role_consent_and_generation_guards(
        string capability,
        string gamePrefix,
        string gameId)
    {
        var service = ReadAppFile($"PublisherAccountService.{gamePrefix}{capability}.cs");
        var window = ReadAppFile($"PublisherSessionWindow.{gamePrefix}{capability}.cs");
        Assert.Contains($"if (!{gamePrefix}{capability}Available", service, StringComparison.Ordinal);
        Assert.Contains("await hoyoGate.WaitAsync(token)", service, StringComparison.Ordinal);
        Assert.Contains("ProfileAccessAllowedAfterGate", service, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(service, "operation.HoyoContext\\?\\.SlotId != expectedSlotId").Count);
        Assert.Contains($"before?.Consents.{capability} != true || before.SelectedRole != expectedBinding", service, StringComparison.Ordinal);
        Assert.Contains($"current?.Consents.{capability} != true || current.SelectedRole != expectedBinding", service, StringComparison.Ordinal);
        Assert.Contains($"CanUseGameBundle(\"{gameId}\", operation)", service, StringComparison.Ordinal);
        Assert.Contains($"PublisherAccountCatalog.Get(\"{gameId}\").ResourceUri!", service, StringComparison.Ordinal);
        Assert.Contains($"gameId: \"{gameId}\"", service, StringComparison.Ordinal);
        var roleRecordGuard = $@"TryLoadRoleRecord\(""{gameId}"", operation\)\?\.Binding != expectedBinding";
        Assert.Equal(2, Regex.Matches(service, roleRecordGuard).Count);
        AssertOrdered(service, "lock (sync)", "CanPublish(\"HoYoLAB\", operation)",
            $"current?.Consents.{capability}", $"TryRecord{gamePrefix}{capability}", "Updated?.Invoke");
        Assert.Contains("finally", service, StringComparison.Ordinal);
        Assert.Contains("if (enteredGate) hoyoGate.Release()", service, StringComparison.Ordinal);
        Assert.Contains("catch (OperationCanceledException)", service, StringComparison.Ordinal);
        Assert.Contains($"var entry = PublisherAccountCatalog.Get(\"{gameId}\")", window, StringComparison.Ordinal);
        Assert.Contains($"purpose != PublisherSessionPurpose.Resource || authorizedGameId != \"{gameId}\"", window, StringComparison.Ordinal);
        Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token)", window, StringComparison.Ordinal);
        Assert.Contains($"HoyoLab{gamePrefix}{capability}Capture.CreateScript(controllerKey, expectedBinding)", window, StringComparison.Ordinal);
        Assert.Contains($"HoyoLab{gamePrefix}{capability}Capture.ParseResult(result, expectedBinding)", window, StringComparison.Ordinal);
        Assert.Contains("catch (OperationCanceledException)", window, StringComparison.Ordinal);
        Assert.Contains("await AbortResourceFetchAsync(controllerKey)", window, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GenshinBuilds", "gi", "genshinGameBundle", "TryRecordGenshinBuilds", "HoyoLabGenshinBuildReadStatus")]
    [InlineData("GenshinExploration", "gi", "genshinGameBundle", "TryRecordGenshinExploration", "HoyoLabGenshinExplorationReadStatus")]
    [InlineData("GenshinEvents", "gi", "genshinGameBundle", "TryRecordGenshinEvents", "HoyoLabGenshinEventsReadStatus")]
    [InlineData("GenshinEndgame", "gi", "genshinGameBundle", "TryRecordGenshinEndgame", "HoyoLabGenshinEndgameReadStatus")]
    [InlineData("HsrEndgame", "hsr", "hoyoGameBundle", "TryRecordHsrEndgame", "HoyoLabHsrEndgameReadStatus")]
    [InlineData("HsrBuilds", "hsr", "hoyoGameBundle", "TryRecordHsrBuilds", "HoyoLabHsrBuildReadStatus")]
    [InlineData("HsrEvents", "hsr", "hoyoGameBundle", "TryRecordHsrEvents", "HoyoLabHsrEventsReadStatus")]
    [InlineData("HsrArbitration", "hsr", "hoyoGameBundle", "TryRecordHsrArbitration", "HoyoLabHsrArbitrationReadStatus")]
    [InlineData("HsrCurrencyWars", "hsr", "hoyoGameBundle", "TryRecordHsrCurrencyWars", "HoyoLabHsrCurrencyWarsReadStatus")]
    [InlineData("HsrDivergentUniverse", "hsr", "hoyoGameBundle", "TryRecordHsrDivergentUniverse", "HoyoLabHsrDivergentUniverseReadStatus")]
    public void Hoyo_capability_capture_queues_full_automatic_sync_only_after_successful_record(
        string partial,
        string gameId,
        string bundle,
        string recordMethod,
        string resultStatus)
    {
        var service = ReadAppFile($"PublisherAccountService.{partial}.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var queue = $"_ = SyncHoyoAfterCaptureAsync(\"{gameId}\", operation, fullRefresh: true);";

        Assert.Single(Regex.Matches(service, Regex.Escape(queue)));
        AssertOrdered(
            service,
            $"if (!{bundle}.{recordMethod}(",
            $"return new({resultStatus}.LocalStorageUnavailable);",
            queue,
            "Updated?.Invoke(this, EventArgs.Empty);",
            "return result;");
        Assert.DoesNotContain("await SyncHoyoAfterCaptureAsync", service, StringComparison.Ordinal);
    }

    [Fact]
    public void Hoyo_shared_resource_and_hsr_achievement_mirrors_queue_the_right_refresh_kind_only_after_mirror()
    {
        var service = ReadAppFile("PublisherAccountService.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var resource = Slice(service, "if (activeBinding is not null)", "if (resourceRead.Outcome is");
        AssertOrdered(
            resource,
            "if (!CanPublish(entry.Provider, operation)",
            "|| !resourceSnapshots.Save(snapshot with { IsStale = false }, activeBinding)",
            "if (HoyoLabGameBundleRules.IsSupportedGame(entry.GameId)",
            "&& TryMirrorGameResource(entry.GameId, activeBinding, snapshot, operation)",
            "_ = SyncHoyoAfterCaptureAsync(entry.GameId, operation, fullRefresh: false);");
        Assert.Single(
            Regex.Matches(
                resource,
                Regex.Escape("_ = SyncHoyoAfterCaptureAsync(entry.GameId, operation, fullRefresh: false);")));

        var achievements = Slice(
            service,
            "var artifact = await achievementWriter.WriteAsync(",
            "catch (PublisherSessionTeardownException exception)");
        AssertOrdered(
            achievements,
            "var artifact = await achievementWriter.WriteAsync(",
            "if (TryMirrorHsrAchievements(result.Role, result.AchievementIds, operation))",
            "_ = SyncHoyoAfterCaptureAsync(gameId, operation, fullRefresh: true);",
            "TrySetConnection(provider, PublisherConnectionState.Connected, operation)",
            "return artifact;");
    }

    [Fact]
    public void Hoyo_post_capture_sync_uses_fresh_provider_operation_and_preserves_pause_status()
    {
        var service = ReadAppFile("PublisherAccountService.HoyoSync.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var helper = Slice(
            service,
            "private async Task SyncHoyoAfterCaptureAsync",
            "public Task<HoyoLabManualSyncResult> StopHoyoSyncAsync");
        var helperCode = Regex.Replace(helper, @"(?m)^\s*//.*(?:\n|$)", string.Empty);

        AssertOrdered(
            helper,
            "lock (sync)",
            "if (!CanUseGameBundle(gameId, capturedOperation)",
            "slotId = context.SlotId;",
            "generation = capturedOperation.Generation;",
            "var result = await RunHoyoSyncAsync(gameId, slotId,",
            "coordinator.SyncAutomaticallyAsync(fullRefresh, token, gameId)",
            "CancellationToken.None, expectedGeneration: generation);");
        Assert.DoesNotContain("snapshot", helperCode, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("key", helperCode, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("recoveryCode", helper, StringComparison.Ordinal);
        Assert.Contains("catch (OperationCanceledException) { return; }", helper, StringComparison.Ordinal);
        Assert.Contains("catch (Exception)", helper, StringComparison.Ordinal);
        Assert.Contains("status = HoyoLabManualSyncStatus.LocalStorageUnavailable;", helper, StringComparison.Ordinal);
        AssertOrdered(
            helper,
            "if (status is HoyoLabManualSyncStatus.NotEnabled or HoyoLabManualSyncStatus.Deferred",
            "return;",
            "automaticSyncResults[gameId] = (generation, status);");

        var run = Slice(
            service,
            "private async Task<HoyoLabManualSyncResult> RunHoyoSyncAsync",
            "private HoyoLabSyncCoordinator CreateHoyoSyncCoordinator");
        AssertOrdered(
            run,
            "if (rotateSession)",
            "BeginRotatedOperation(\"HoYoLAB\", cancellationToken)",
            "else",
            "operation = CreateOperation(\"HoYoLAB\", cancellationToken)",
            "using (operation)",
            "if (previousSession is not null) await previousSession.CancelAsync();",
            "await hoyoGate.WaitAsync(operation.Cancellation.Token);",
            "ProfileAccessAllowedAfterGate(\"HoYoLAB\", consentRequired: true, operation)",
            "expectedGeneration is { } generation && operation.Generation != generation",
            "operation.HoyoContext?.SlotId != expectedSlotId",
            "using var coordinator = CreateHoyoSyncCoordinator(operation);",
            "var result = await action(coordinator, operation.Cancellation.Token);",
            "if (!CanPublish(\"HoYoLAB\", operation)) return new(HoyoLabManualSyncStatus.Canceled);");
        Assert.Contains("if (expectedGeneration is null) automaticSyncResults.Remove(gameId);", run, StringComparison.Ordinal);

        var core = ReadAppFile("PublisherAccountService.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var operationFactory = Slice(core, "private PublisherOperation CreateOperation", "private (\n");
        AssertOrdered(
            operationFactory,
            "\"HoYoLAB\" => hoyoSession.Token",
            "generation = GenerationFor(provider).Current",
            "CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown.Token, providerToken)",
            "provider == \"HoYoLAB\" ? CaptureHoyoContext() : null");
    }

    [Fact]
    public void Hoyo_automatic_switch_is_click_per_game_and_rotating_opt_out_cancels_before_gate()
    {
        var page = ReadAppFile("MainPage.HoyoSync.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var service = ReadAppFile("PublisherAccountService.HoyoSync.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var core = ReadAppFile("PublisherAccountService.cs")
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        var automaticHandler = Slice(page, "automatic.Click +=", "stop.Click +=");
        Assert.Contains("var enabled = automatic.IsChecked == true;", automaticHandler, StringComparison.Ordinal);
        Assert.Contains("SetHoyoAutomaticSyncAsync(gameId, syncSlot!, enabled, ct)", automaticHandler, StringComparison.Ordinal);
        Assert.Empty(Regex.Matches(page, @"automatic\.(?:Checked|Unchecked)\s*\+="));
        Assert.Contains("GetHoyoSyncSummaryAsync(gameId, token)", page, StringComparison.Ordinal);
        var render = Slice(page, "void Render()", "async Task RefreshAsync()");
        Assert.Contains("automatic.IsChecked = !contextInvalidated && summary.AutomaticEnabled;", render, StringComparison.Ordinal);
        Assert.Contains("automatic.Visibility = automaticHelp.Visibility = summary.Enabled ? Visibility.Visible : Visibility.Collapsed;", render, StringComparison.Ordinal);

        var summary = Slice(
            service,
            "public async Task<HoyoLabSyncSummary> GetHoyoSyncSummaryAsync",
            "public Task<HoyoLabManualSyncResult> ConnectHoyoSyncAsync");
        Assert.Contains("return coordinator.GetSummary(gameId);", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("return coordinator.GetSummary();", summary, StringComparison.Ordinal);

        var automatic = Slice(
            service,
            "public Task<HoyoLabManualSyncResult> SetHoyoAutomaticSyncAsync",
            "internal HoyoLabManualSyncStatus? GetHoyoAutomaticSyncStatus");
        Assert.Contains("rotateSession: !enabled", automatic, StringComparison.Ordinal);

        foreach (var (start, end) in new[]
        {
            ("public Task<HoyoLabManualSyncResult> StopHoyoSyncAsync", "public Task<HoyoLabManualSyncResult> RotateHoyoSyncCodeAsync"),
            ("public Task<HoyoLabManualSyncResult> RotateHoyoSyncCodeAsync", "public Task<HoyoLabManualSyncResult> DeleteHoyoCloudCopyAsync"),
            ("public Task<HoyoLabManualSyncResult> DeleteHoyoCloudCopyAsync", "public Task<HoyoLabManualSyncResult> DeleteHoyoSyncedRoleAsync"),
            ("public Task<HoyoLabManualSyncResult> DeleteHoyoSyncedRoleAsync", "public async Task<HoyoLabManualSyncResult> RemoveHoyoLabAccountEverywhereAsync"),
        })
            Assert.Contains("rotateSession: true", Slice(service, start, end), StringComparison.Ordinal);

        var capability = Slice(
            core,
            "private async Task<bool> SetGameBundleCapabilityConsentAsync",
            "public HoyoLabAccountIdentity? GetHoyoLabIdentity");
        AssertOrdered(
            capability,
            "var rotated = enabled ? default : BeginRotatedOperation(\"HoYoLAB\", cancellationToken);",
            "using var operation = rotated.Operation ?? CreateOperation(\"HoYoLAB\", cancellationToken);",
            "if (rotated.PreviousSession is not null) await rotated.PreviousSession.CancelAsync();",
            "await gate.WaitAsync(operation.Cancellation.Token);",
            "if (!enabled) _ = SyncHoyoAfterCaptureAsync(gameId, operation, fullRefresh: true);",
            "return CanPublish(\"HoYoLAB\", operation);");
        Assert.DoesNotContain("if (enabled) _ = SyncHoyoAfterCaptureAsync", capability, StringComparison.Ordinal);
    }

    [Fact]
    public void Password_setting_is_limited_to_endfield_and_clears_only_skport_passwords()
    {
        var settings = Slice(
            ReadAppFile("MainPage.xaml.cs"),
            "public async Task ShowSettingsAsync",
            "private async Task ShowAddGameDialogAsync");

        Assert.Contains("Header = \"Locally save Endfield login?\"", settings, StringComparison.Ordinal);
        Assert.Contains(
            "Keeps your Endfield login saved on this PC. Turning it off removes saved Endfield passwords.",
            settings,
            StringComparison.Ordinal);
        Assert.Contains("ClearSavedSkportPasswordsAsync()", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("ClearSavedPasswordsAsync()", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("Keeps your publisher login", settings, StringComparison.Ordinal);
    }

    [Fact]
    public void Connected_hoyo_state_is_status_only_and_the_resource_button_owns_manual_refresh()
    {
        var page = ReadAppFile("MainPage.xaml.cs");
        var connectionClick = Slice(
            page,
            "private async void AccountConnectionButton_Click",
            "private async void ChangePublisherAccountButton_Click");
        var accountRender = Slice(
            page,
            "private void SyncRedesignedControls",
            "private void RenderHoyoLabAccountIdentity");

        Assert.DoesNotContain("RefreshPublisherResourceAsync", connectionClick, StringComparison.Ordinal);
        Assert.Contains(
            "connection is not (PublisherConnectionState.Connecting or PublisherConnectionState.Connected)",
            accountRender,
            StringComparison.Ordinal);
        Assert.Contains("? $\"{entry.Provider} connected\"", accountRender, StringComparison.Ordinal);
        Assert.Contains("AccountConnectionButton.Content = enabled ? \"Stop\" : \"Start\"", accountRender, StringComparison.Ordinal);
    }

    [Fact]
    public void Manual_hoyo_sync_is_receiver_gated_and_retry_is_independent_of_new_account_consent()
    {
        var service = ReadAppFile("PublisherAccountService.HoyoSync.cs");
        var page = ReadAppFile("MainPage.HoyoSync.cs");
        var shell = ReadAppFile("MainPage.xaml.cs");
        var xaml = ReadAppFile("MainPage.xaml");
        var app = ReadAppFile("App.xaml.cs");
        var retry = Slice(service, "public async Task<HoyoLabManualSyncResult> RetryHoyoLabSyncDeletionsAsync",
            "private async Task<HoyoLabManualSyncResult> RunHoyoSyncAsync");
        Assert.Contains("HoyoLabManualSyncAvailable => true", service, StringComparison.Ordinal);
        Assert.Contains("public static bool GenshinManualSyncAvailable => true;", service, StringComparison.Ordinal);
        Assert.Contains("public static bool IsHoyoLabManualSyncAvailable(string gameId)", service, StringComparison.Ordinal);
        Assert.Contains("var fixedGame = selected.Id;", page, StringComparison.Ordinal);
        Assert.Contains("await ShowHoyoLabSyncAsync(fixedGame);", page, StringComparison.Ordinal);
        Assert.Contains("private async Task ShowHoyoLabSyncAsync(string gameId)", page, StringComparison.Ordinal);
        Assert.Contains("GetHoyoSyncSummaryAsync(gameId, token)", page, StringComparison.Ordinal);
        Assert.Contains("GetGameBundleSnapshotAsync(gameId, token)", page, StringComparison.Ordinal);
        Assert.Contains("ConnectHoyoSyncAsync(gameId, syncSlot!, enteredCode, ct)", page, StringComparison.Ordinal);
        Assert.Contains("SyncHoyoNowAsync(gameId, syncSlot!, ct)", page, StringComparison.Ordinal);
        Assert.Contains("DeleteHoyoCloudCopyAsync(gameId, syncSlot!, ct)", page, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Selected game sync, deletion status and My HoYo\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Star Rail sync, deletion status and My HoYo\"", xaml, StringComparison.Ordinal);
        Assert.Contains("HoyoLabSyncButton.Visibility = !selected.IsCustom", shell, StringComparison.Ordinal);
        Assert.Contains("PublisherAccountService.IsHoyoLabManualSyncAvailable(selected.Id)", shell, StringComparison.Ordinal);
        Assert.Contains("accounts.RetryHoyoLabSyncDeletionsAsync()", app, StringComparison.Ordinal);
        Assert.DoesNotContain("SyncHoyoNowAsync", app, StringComparison.Ordinal);
        Assert.DoesNotContain("ConnectHoyoSyncAsync", app, StringComparison.Ordinal);
        Assert.DoesNotContain("consent.IsEnabled", retry, StringComparison.Ordinal);
        Assert.Contains("coordinator.RetryDeletionsAsync", retry, StringComparison.Ordinal);
        Assert.Contains("hoyoGate.WaitAsync", retry, StringComparison.Ordinal);
        Assert.Contains("if (disposed || !ownsHoyoProfile || cancellation.IsCancellationRequested)", retry, StringComparison.Ordinal);
        AssertOrdered(service, "private async Task<HoyoLabManualSyncResult> RunHoyoSyncAsync",
            "hoyoGate.WaitAsync", "ProfileAccessAllowedAfterGate", "operation.HoyoContext?.SlotId != expectedSlotId",
            "await action", "CanPublish(\"HoYoLAB\", operation)");
        Assert.Contains("Review($\"Delete this account's {gameName} cloud copy and turn off its automatic sync here?", page, StringComparison.Ordinal);
        Assert.DoesNotContain("cloud copy and stop syncing it here?", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Manual_sync_dialog_requires_opt_in_confirmation_and_clears_private_ui_state()
    {
        var page = ReadAppFile("MainPage.HoyoSync.cs");
        Assert.Contains("optIn.IsChecked == true", page, StringComparison.Ordinal);
        Assert.Contains("IsTextPredictionEnabled = false", page, StringComparison.Ordinal);
        Assert.Contains("DefaultButton = ContentDialogButton.None", page, StringComparison.Ordinal);
        Assert.Contains("cancel.Focus(FocusState.Programmatic)", page, StringComparison.Ordinal);
        Assert.Contains("var action = confirmedAction", page, StringComparison.Ordinal);
        Assert.Contains("operation", ReadAppFile("PublisherAccountService.HoyoSync.cs"), StringComparison.Ordinal);
        Assert.Contains("syncSlot == publisherAccounts.HoyoLabAccounts.ActiveSlotId", page, StringComparison.Ordinal);
        AssertOrdered(page, "void InvalidateContext()", "contextInvalidated = true", "displayedSlot = null",
            "displayedConsent = false", "Enabled = false", "recoveryCode.Text = string.Empty",
            "roles.Items.Clear()", "ClearConfirmation()", "Render()");
        Assert.Contains("var local = ready && !contextInvalidated", page, StringComparison.Ordinal);
        Assert.Contains("accountAction && (contextInvalidated", page, StringComparison.Ordinal);
        Assert.Contains("RetryHoyoLabSyncDeletionsAsync, accountAction: false", page, StringComparison.Ordinal);
        AssertOrdered(page, "void OnAccountsUpdated", "var accountChanged = syncSlot !=",
            "consentWhenOpened != HasPublisherConsent", "DispatcherQueue.TryEnqueue",
            "if (accountChanged) InvalidateContext()");
        Assert.Contains("else if (!busy)", page, StringComparison.Ordinal);
        Assert.Contains("await RefreshAsync()", page, StringComparison.Ordinal);
        AssertOrdered(page, "dialog.Closed +=", "open = false", "cancellation.Cancel()",
            "copiedTimer.Stop()", "copiedTip.IsOpen = false", "recoveryCode.Text = string.Empty",
            "roles.Items.Clear()", "bundle = null", "ClearConfirmation()");
        Assert.Contains("new Uri(\"https://pengo.gg/nyx/my-hoyo\")", page, StringComparison.Ordinal);
        var copy = Slice(page, "recoveryCode.Tapped +=", "optIn.Checked +=");
        AssertOrdered(copy, "var code = recoveryCode.Text.Trim()", "if (string.IsNullOrWhiteSpace(code)) return",
            "package.SetText(code)", "Clipboard.SetContent(package)",
            "ToolTipService.SetToolTip(recoveryCode, copiedTip)", "copiedTip.IsOpen = true",
            "copiedTimer.Start()");
        Assert.Contains("Content = Note(\"Copied!\")", page, StringComparison.Ordinal);
        Assert.Contains("ToolTipService.SetToolTip(recoveryCode, null)", page, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "var copiedTip = new ToolTip { Content = Note(\"Copied!\") };\n        ToolTipService.SetToolTip(recoveryCode, copiedTip);",
            page,
            StringComparison.Ordinal);
        Assert.Contains("Could not copy. Select the code and press Ctrl+C.", copy, StringComparison.Ordinal);
        Assert.DoesNotContain("Clipboard.Get", page, StringComparison.Ordinal);
        Assert.DoesNotContain("WriteAll", page, StringComparison.Ordinal);
        Assert.Contains("new ScrollViewer", page, StringComparison.Ordinal);
        Assert.Contains("var content = new StackPanel { Spacing = 10 };", page, StringComparison.Ordinal);
        Assert.Contains("HorizontalContentAlignment = HorizontalAlignment.Stretch", page, StringComparison.Ordinal);
        Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto", page, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(roles", page, StringComparison.Ordinal);
        Assert.Contains("Nyx cannot show the code again", page, StringComparison.Ordinal);
    }

    private static string Slice(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        var end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return text[start..end];
    }

    private static void AssertOrdered(string value, params string[] markers)
    {
        var previous = -1;
        foreach (var marker in markers)
        {
            var current = value.IndexOf(marker, previous + 1, StringComparison.Ordinal);
            Assert.True(current > previous, $"Expected '{marker}' after the prior marker.");
            previous = current;
        }
    }

    private static string ReadAppFile(string fileName) =>
        File.ReadAllText(Path.Combine(
            WorkspaceRoot,
            "Desktop",
            "src",
            "Nyx.Desktop.App",
            fileName));

    private static string FindWorkspaceRoot()
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory);
             current is not null;
             current = current.Parent)
        {
            if (Directory.Exists(Path.Combine(current.FullName, "Desktop", "src", "Nyx.Desktop.App")))
            {
                return current.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not find the Nyx workspace root.");
    }
}
