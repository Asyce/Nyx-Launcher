using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nyx.Desktop.Core.Exports;
using Nyx.Desktop.Infrastructure.Exports;

namespace Nyx.Desktop.Tests.Exports;

public sealed class LocalAccountExportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "nyx-account-export-" + Guid.NewGuid().ToString("N"));
    private string OriginalRoot => Path.Combine(root, "Originals");
    private string LocalRoot => Path.Combine(root, "Local");
    private LocalAccountExportStore Store => new(() => OriginalRoot, LocalRoot);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Theory]
    [InlineData("gi", "Genshin Impact", "hk4e", "301", "character")]
    [InlineData("hsr", "Honkai Star Rail", "hkrpg", "12", "lightcone")]
    [InlineData("zzz", "Zenless Zone Zero", "nap", "2", "character")]
    [InlineData("wuwa", "Wuthering Waves", "ww", "2", "weapon")]
    public async Task Original_history_becomes_an_importable_local_copy_without_guessing_a_server(
        string game, string folder, string section, string pool, string expectedBanner)
    {
        var row = game == "wuwa"
            ? JsonSerializer.SerializeToNode(new { id = "11", cardPoolType = pool, resourceId = "22", qualityLevel = 5, name = "Fixture", resourceType = "Weapon", time = "2024-01-02 08:00:00", count = 1 })
            : JsonSerializer.SerializeToNode(new { id = "11", gacha_type = pool, item_id = "22", rank_type = game == "zzz" ? "4" : "5", name = "Fixture", item_type = "Weapon", time = "2024-01-02 08:00:00" });
        var data = new JsonObject { [section] = new JsonArray(new JsonObject { ["uid"] = "123456789", ["timezone"] = 8, ["list"] = new JsonArray(row) }) };
        var original = MakeOriginal(folder, "history.json", data.ToJsonString(), "pulls", game == "wuwa" ? "WWGF JSON" : "UIGF v4.2 JSON");
        var unmodified = File.ReadAllBytes(original.OutputPath!);
        await Task.WhenAll(Store.SaveAsync(game, original, default).AsTask(), Store.SaveAsync(game, original, default).AsTask());
        var path = Assert.Single(Saved());
        using var snapshot = JsonDocument.Parse(File.ReadAllBytes(path));
        var value = snapshot.RootElement;
        Assert.Equal(1, value.GetProperty("format").GetInt32());
        Assert.Equal("partial", value.GetProperty("completeness").GetString());
        var profile = value.GetProperty("profile");
        Assert.Equal(game, profile.GetProperty("game").GetString());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("server").ValueKind);
        Assert.Equal("123456789", profile.GetProperty("uid").GetString());
        Assert.True(Guid.TryParse(profile.GetProperty("legacyId").GetString(), out _));
        var result = value.GetProperty("payload").GetProperty("pulls")[0];
        Assert.Equal(expectedBanner, result.GetProperty("banner").GetString());
        Assert.Equal(5, result.GetProperty("rank").GetInt32());
        Assert.Equal(1704153600000, result.GetProperty("time").GetInt64());
        Assert.Equal(unmodified, File.ReadAllBytes(original.OutputPath!));
    }

    [Fact]
    public async Task Anonymous_achievements_keep_independent_identity_and_revoked_writes_preserve_the_original()
    {
        var data = """{"kind":"pengo-achievements","version":1,"game":"gi","achievements":[{"id":123,"status":"complete"}]}""";
        var first = MakeOriginal("Genshin Impact", "first.json", data, "achievements", "pengo-achievements-v1");
        var second = MakeOriginal("Genshin Impact", "second.json", data, "achievements", "pengo-achievements-v1");
        await Store.SaveAsync("gi", first, default);
        await Store.SaveAsync("gi", second, default);
        var identities = Saved().Select(f => JsonNode.Parse(File.ReadAllText(f))!["profile"]!["legacyId"]!.GetValue<string>()).ToArray();
        Assert.Equal(2, identities.Distinct().Count());
        var third = MakeOriginal("Genshin Impact", "third.json", data, "achievements", "pengo-achievements-v1");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.SaveAsync("gi", third with { HandoffAuthority = new RevokedAtPublish() }, default));
        Assert.Equal(data, File.ReadAllText(third.OutputPath!));
        Assert.Equal(2, Saved().Length);
    }

    [Fact]
    public async Task Incorrect_counts_changed_sources_and_unrelated_paths_preserve_originals_and_prior_snapshots()
    {
        var data = """{"kind":"pengo-achievements","version":1,"game":"hsr","achievements":[]}""";
        var original = MakeOriginal("Honkai Star Rail", "empty.json", data, "achievements", "pengo-achievements-v1") with { ItemCount = 0 };
        await Store.SaveAsync("hsr", original, default);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Store.SaveAsync("hsr", original with { ItemCount = 1 }, default));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Store.SaveAsync("gi", original, default));
        File.AppendAllText(original.OutputPath!, " ");
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Store.SaveAsync("hsr", original, default));
        Assert.Single(Saved());
    }

    private string[] Saved() => Directory.GetFiles(LocalAccountExportStore.GetAccountFolder(LocalRoot), "*.json");
    [Fact]
    public async Task Profile_listing_separates_servers_and_unknown_roles_and_revalidates_each_selected_copy()
    {
        var folder = LocalAccountExportStore.GetAccountFolder(LocalRoot);
        string Fixture(string? server, string? legacyId = null, string kind = "pulls")
        {
            var profile = new JsonObject { ["game"] = "hsr", ["server"] = server, ["uid"] = "700000001" };
            if (legacyId is not null) profile["legacyId"] = legacyId;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                format = 1,
                profile,
                kind,
                source = "launcher",
                completeness = "partial",
                observedAt = DateTimeOffset.UtcNow,
                payload = new { pulls = Array.Empty<string>() }
            });
            var file = "hsr-" + kind + "-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) + ".json";
            File.WriteAllBytes(Path.Combine(folder, file), bytes);
            return file;
        }
        var original = Fixture("eu");
        Fixture("us"); Fixture(null, Guid.NewGuid().ToString("D")); Fixture(null, Guid.NewGuid().ToString("D"));
        Fixture("eu", kind: "achievements");
        Fixture(null); // Missing ambiguity discriminator.
        File.WriteAllText(Path.Combine(folder, "old-file.json"), "{}");
        var list = await LocalAccountProfiles.ListAsync(LocalRoot, default);
        Assert.Equal(5, list.Copies.Count);
        Assert.Equal(4, list.Copies.Select(row => row.Profile).Distinct().Count());
        Assert.Equal(2, list.Unreadable);
        Assert.False(list.Limited);
        Assert.Equal(Path.Combine(folder, original), await LocalAccountProfiles.ResolveVerifiedPathAsync(LocalRoot, original, default));
        File.WriteAllText(Path.Combine(folder, original), "{}");
        await Assert.ThrowsAsync<InvalidDataException>(() => LocalAccountProfiles.ResolveVerifiedPathAsync(LocalRoot, original, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => LocalAccountProfiles.ResolveVerifiedPathAsync(LocalRoot, "../old-file.json", default));
        var after = await LocalAccountProfiles.ListAsync(LocalRoot, default);
        Assert.Equal(4, after.Copies.Count);
        Assert.Equal(3, after.Unreadable);
        Assert.Equal("{}", File.ReadAllText(Path.Combine(folder, original)));
    }

    [Fact]
    public async Task Profile_listing_limits_unrecognized_files_and_honors_cancellation()
    {
        var dir = LocalAccountExportStore.GetAccountFolder(LocalRoot);
        for (var i = 0; i < 129; i++) File.WriteAllText(Path.Combine(dir, i + ".json"), "{}");
        var scanned = await LocalAccountProfiles.ListAsync(LocalRoot, default);
        Assert.True(scanned.Limited);
        Assert.Equal(128, scanned.Unreadable);
        Assert.Empty(scanned.Copies);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalAccountProfiles.ListAsync(LocalRoot, cancellation.Token));
    }
    private ExportArtifactMetadata MakeOriginal(string folder, string filename, string text, string kind, string format)
    {
        var dir = Directory.CreateDirectory(Path.Combine(OriginalRoot, folder));
        var path = Path.Combine(dir.FullName, filename);
        var bytes = Encoding.UTF8.GetBytes(text);
        File.WriteAllBytes(path, bytes);
        return new(kind, 1, bytes.Length, format, DateTimeOffset.UtcNow, path);
    }
    private sealed class RevokedAtPublish : IAchievementExportPublishAuthority
    {
        public bool IsCurrent => true;
        public bool TryPublish(Action publish) => false;
    }
}
