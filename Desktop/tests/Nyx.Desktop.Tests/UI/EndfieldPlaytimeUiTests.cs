using System.Text.RegularExpressions;

namespace Nyx.Desktop.Tests.UI;

public sealed class EndfieldPlaytimeUiTests
{
    private static readonly string WorkspaceRoot = FindWorkspaceRoot();

    [Fact]
    public void App_keeps_session_observation_without_creating_a_playtime_tracker()
    {
        var app = ReadLauncherFile("App.xaml.cs");
        ContainsNormalized(app, "_sessionRefresh = new GameSessionRefreshPump(_sessions);");
        ContainsNormalized(app, "_sessionRefresh.Start();");
        ContainsNormalized(app, "await UnregisterSuspendResumeNotifications();");
        Assert.DoesNotContain("GamePlaytimeService", app, StringComparison.Ordinal);
        Assert.DoesNotContain("RenderGamePlaytime", ReadLauncherFile("MainPage.xaml.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("LaunchPlayTime", ReadLauncherFile("MainPage.xaml"), StringComparison.Ordinal);
    }

    [Fact]
    public void Native_suspend_resume_registration_is_rooted_guarded_and_fail_closed()
    {
        var app = ReadLauncherFile("App.xaml.cs");
        var startup = Slice(app, "_launchStage = \"main-window-activation\"", "_launcherBanners.Start();");
        AssertBefore(startup, "_window.Activate();", "TryRegisterSuspendResumeNotifications()");
        AssertBefore(startup, "TryRegisterSuspendResumeNotifications()", "_sessionRefresh.Start();");

        ContainsNormalized(app, "PowerRegisterSuspendResumeNotification(");
        ContainsNormalized(app, "PowerUnregisterSuspendResumeNotification(");
        ContainsNormalized(app, "private DeviceNotifyCallbackRoutine? _powerCallback;");
        ContainsNormalized(app, "_powerCallback = SuspendResumeNotification;");
        ContainsNormalized(app, "GameSessionRefreshPump.ClassifyPowerBroadcast(eventType)");
        ContainsNormalized(app, "dispatcher?.TryEnqueue(");
        ContainsNormalized(app, "if (!_accountShutdownStarted");
        ContainsNormalized(app, "_powerCallbacksInFlight++;");
        ContainsNormalized(app, "await UnregisterSuspendResumeNotifications();");

        var activation = Slice(
            app,
            "private async Task RefreshAfterActivationAsync()",
            "private static async Task DisposeRefreshAsync");
        ContainsNormalized(activation, "await SessionRefresh.RefreshNowAsync();");
        Assert.DoesNotContain("RequestSystemResume", activation, StringComparison.Ordinal);
        Assert.DoesNotContain("ResetAfterResume", activation, StringComparison.Ordinal);
    }

    [Fact]
    public void Custom_adapter_changes_use_one_reserved_state_then_adapter_commit()
    {
        var page = ReadLauncherFile("MainPage.xaml.cs");
        var transaction = Slice(
            page,
            "private async Task<LauncherStateUpdateFailure> CommitCustomSessionMutationAsync",
            "private static void ApplyNyxAccentResources");
        ContainsNormalized(transaction, "previous == current");
        ContainsNormalized(transaction, "previous == game");
        ContainsNormalized(transaction, "mutations[removedId] = null;");
        AssertBefore(transaction, "TryAcquireExclusivePublicationAsync", "TryReserveCustomAdapterMutations");
        AssertBefore(transaction, "var failure = commitState();", "reservation.Commit();");
        Assert.DoesNotContain("TryRemoveCustomAdapter", page, StringComparison.Ordinal);
        Assert.DoesNotContain("TryRegisterCustomAdapter", page, StringComparison.Ordinal);
        Assert.True(
            page.Split("CommitCustomSessionMutationAsync(", StringSplitOptions.None).Length - 1 >= 6,
            "Edit, delete, add, reset, restore, and the shared helper must use the reservation path.");
    }

    [Fact]
    public void Endfield_only_playtime_control_and_private_scan_ui_are_removed()
    {
        var page = ReadLauncherFile("MainPage.xaml.cs");
        var xaml = ReadLauncherFile("MainPage.xaml");

        foreach (var forbidden in new[]
        {
            "PlaytimeStatsButton",
            "PlaytimeStatsButton_Click",
            "CreateEndfieldPlaytimeDialog",
            "EndfieldPlaytimeService",
            "endfieldPlaytime",
            "ScanEndfieldPlaytimeAsync",
            "EndfieldPlaytimeScanStatus",
            "EXPORT & STATS",
        })
        {
            Assert.DoesNotContain(forbidden, page, StringComparison.Ordinal);
            Assert.DoesNotContain(forbidden, xaml, StringComparison.Ordinal);
        }

    }

    private static void ContainsNormalized(string source, string expected)
    {
        Assert.Contains(Normalize(expected), Normalize(source), StringComparison.Ordinal);
    }

    private static void AssertBefore(string source, string first, string second)
    {
        var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = source.IndexOf(second, StringComparison.Ordinal);
        Assert.True(firstIndex >= 0 && secondIndex > firstIndex);
    }

    private static string Normalize(string source) => Regex.Replace(source, @"\s+", " ").Trim();

    private static string Slice(string source, string startValue, string endValue)
    {
        var start = source.IndexOf(startValue, StringComparison.Ordinal);
        var end = source.IndexOf(endValue, start + startValue.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return source[start..end];
    }

    private static string ReadLauncherFile(string fileName) => File.ReadAllText(Path.Combine(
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
                return current.FullName;
        }

        throw new DirectoryNotFoundException("Could not find the Nyx workspace root.");
    }
}
