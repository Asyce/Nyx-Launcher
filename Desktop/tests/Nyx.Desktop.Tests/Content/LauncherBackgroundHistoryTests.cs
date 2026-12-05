using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nyx.Desktop.Infrastructure.Content;

namespace Nyx.Desktop.Tests.Content;

public sealed class LauncherBackgroundHistoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Animation_requires_its_verified_still_image_and_cleanup_keeps_the_saved_pair(bool corruptPoster)
    {
        using var root = new TestRoot();
        var fixture = new Fixture { WithPoster = true, Failure = corruptPoster ? "poster-hash" : null };
        using var http = new HttpClient(fixture);
        await using var cache = new LauncherVisualsCache(root.Path, http);
        await cache.GetBackgroundChoicesAsync("hsr");
        if (corruptPoster)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => cache.DownloadBackgroundAsync("hsr", fixture.Id));
            Assert.Null(cache.TryLoadBackground("hsr", fixture.Id));
        }
        else
        {
            var selection = await cache.DownloadBackgroundAsync("hsr", fixture.Id);
            Assert.Equal(2, selection.Files.Count);
            Assert.Equal(0, cache.RemoveUnusedBackgrounds("hsr", fixture.Id));
            fixture.Offline = true;
            Assert.Equal(selection.Files, cache.TryLoadBackground("hsr", fixture.Id)!.Files);
        }
        Assert.Equal(1, cache.RemoveUnusedBackgrounds("hsr", null));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(root.Path, "ContentCache", "LauncherVisuals", "hsr", "archive")));
    }

    [Fact]
    public async Task Browsing_is_metadata_only_and_download_is_verified_then_reusable_offline()
    {
        using var root = new TestRoot();
        var fixture = new Fixture();
        using var http = new HttpClient(fixture);
        await using var cache = new LauncherVisualsCache(root.Path, http);
        var choices = await cache.GetBackgroundChoicesAsync("hsr");
        Assert.Single(choices);
        Assert.Equal(0, fixture.MediaRequests);
        var selected = await cache.DownloadBackgroundAsync("hsr", fixture.Id);
        Assert.Equal(1, fixture.MediaRequests);
        Assert.Equal(fixture.Video, await File.ReadAllBytesAsync(Assert.Single(selected.Files)));
        fixture.Offline = true;
        Assert.Single(await cache.GetBackgroundChoicesAsync("hsr"));
        Assert.Equal(selected.Files, cache.TryLoadBackground("hsr", fixture.Id)!.Files);
        Assert.Equal(0, cache.RemoveUnusedBackgrounds("hsr", fixture.Id));
        Assert.Equal(1, cache.RemoveUnusedBackgrounds("hsr", null));
        Assert.Null(cache.TryLoadBackground("hsr", fixture.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Downloaded_animation_and_poster_survive_catalog_removal_and_offline_restart(bool legacyDownload)
    {
        using var root = new TestRoot();
        var fixture = new Fixture { WithPoster = true };
        using var http = new HttpClient(fixture);
        string[] pair;
        await using (var cache = new LauncherVisualsCache(root.Path, http))
        {
            var choice = Assert.Single(await cache.GetBackgroundChoicesAsync("hsr"));
            Assert.True(choice.HasPoster);
            var preview = await cache.GetBackgroundPosterAsync("hsr", choice.Id);
            Assert.Equal(fixture.Poster, File.ReadAllBytes(preview!));
            Assert.Equal(1, fixture.MediaRequests);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(preview!)!, "*.mp4"));
            pair = (await cache.DownloadBackgroundAsync("hsr", choice.Id)).Files.ToArray();
            if (legacyDownload) File.Delete(Path.ChangeExtension(pair[0], ".json"));
            fixture.OmitEntry = true;
            Assert.Empty(await cache.GetBackgroundChoicesAsync("hsr"));
            Assert.Equal(0, cache.RemoveUnusedBackgrounds("hsr", choice.Id));
        }
        fixture.Offline = true;
        await using var reopened = new LauncherVisualsCache(root.Path, http);
        Assert.Equal(pair, reopened.TryLoadBackground("hsr", fixture.Id)!.Files);
        Assert.True(File.Exists(pair[1]));
        var oldTime = File.GetLastWriteTimeUtc(pair[0]);
        var different = File.ReadAllBytes(pair[0]);
        different[^1]++;
        File.WriteAllBytes(pair[0], different);
        File.SetLastWriteTimeUtc(pair[0], oldTime);
        Assert.Null(reopened.TryLoadBackground("hsr", fixture.Id));
        Assert.Equal(1, reopened.RemoveUnusedBackgrounds("hsr", null));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(pair[0])!));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("truncated")]
    [InlineData("redirect")]
    [InlineData("content-type")]
    public async Task Failed_download_never_becomes_a_usable_pin(string failure)
    {
        using var root = new TestRoot();
        var fixture = new Fixture { Failure = failure };
        using var http = new HttpClient(fixture);
        await using var cache = new LauncherVisualsCache(root.Path, http);
        Assert.Single(await cache.GetBackgroundChoicesAsync("hsr"));
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.DownloadBackgroundAsync("hsr", fixture.Id));
        Assert.Null(cache.TryLoadBackground("hsr", fixture.Id));
        Assert.Empty(Directory.GetFiles(root.Path, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("https://example.com/animation.mp4")]
    [InlineData("https://assets.pengo.gg/launcher-visuals/../../private")]
    public async Task Untrusted_catalog_assets_are_rejected_without_fetching_media(string url)
    {
        using var root = new TestRoot();
        var fixture = new Fixture { AssetUrl = url };
        using var http = new HttpClient(fixture);
        await using var cache = new LauncherVisualsCache(root.Path, http);
        Assert.Empty(await cache.GetBackgroundChoicesAsync("hsr"));
        Assert.Equal(0, fixture.MediaRequests);
    }

    [Fact]
    public async Task Cancelled_download_leaves_no_usable_pin_or_temporary_file()
    {
        using var root = new TestRoot();
        var fixture = new Fixture();
        using var http = new HttpClient(fixture);
        await using var cache = new LauncherVisualsCache(root.Path, http);
        await cache.GetBackgroundChoicesAsync("hsr");
        using var canceled = new CancellationTokenSource();
        fixture.BlockMedia = true;
        var downloading = cache.DownloadBackgroundAsync("hsr", fixture.Id, cancellationToken: canceled.Token);
        await fixture.MediaStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloading);
        Assert.Null(cache.TryLoadBackground("hsr", fixture.Id));
        Assert.Empty(Directory.GetFiles(root.Path, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("wuwa")]
    [InlineData("ae")]
    public async Task Publisher_catalog_pins_survive_offline_with_their_still_and_do_not_replace_hoyo_history(string game)
    {
        using var root = new TestRoot();
        var fixture = new Fixture { WithPoster = true, PublisherGame = game };
        using var http = new HttpClient(fixture);
        await using var cache = new LauncherVisualsCache(root.Path, http);
        Assert.Single(await cache.GetBackgroundChoicesAsync("hsr"));
        Assert.Single(await cache.GetBackgroundChoicesAsync(game));
        await cache.DownloadBackgroundAsync(game, fixture.Id);
        fixture.Offline = true;
        Assert.Single(await cache.GetBackgroundChoicesAsync("hsr"));
        Assert.Single(await cache.GetBackgroundChoicesAsync(game));
        Assert.NotNull(cache.TryLoadBackground(game, fixture.Id));
        Assert.Empty(await cache.GetBackgroundChoicesAsync(game == "ae" ? "wuwa" : "ae"));
    }

    [Fact]
    public async Task Publisher_archive_rejects_an_unqualified_origin_before_media_fetch()
    {
        using var root = new TestRoot();
        var fixture = new Fixture { PublisherGame = "ae", SourceOverride = "https://example.com/unqualified.mp4" };
        using var http = new HttpClient(fixture);
        await using var cache = new LauncherVisualsCache(root.Path, http);
        Assert.Empty(await cache.GetBackgroundChoicesAsync("ae"));
        Assert.Equal(0, fixture.MediaRequests);
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public byte[] Video { get; } = [0, 0, 0, 24, 102, 116, 121, 112, 105, 115, 111, 109, 0, 0, 0, 0, 105, 115, 111, 109, 109, 112, 52, 50];
        public byte[] Poster { get; } = Encoding.ASCII.GetBytes("RIFF0000WEBPsynthetic-still-image");
        public string PosterId => Convert.ToHexStringLower(SHA256.HashData(Poster));
        public bool WithPoster { get; set; }
        public string Id => Convert.ToHexStringLower(SHA256.HashData(Video));
        public bool Offline { get; set; }
        public bool OmitEntry { get; set; }
        public string? Failure { get; set; }
        public string? AssetUrl { get; set; }
        public string? PublisherGame { get; set; }
        public string? SourceOverride { get; set; }
        public int MediaRequests { get; private set; }
        public bool BlockMedia { get; set; }
        public TaskCompletionSource MediaStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static async Task<HttpResponseMessage> WaitUntilCanceled(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Offline) throw new HttpRequestException("Offline fixture");
            bool publisher = request.RequestUri == LauncherVisualsCache.PublisherBackgroundCatalogUri;
            if (publisher || request.RequestUri == LauncherVisualsCache.BackgroundCatalogUri)
            {
                var json = JsonSerializer.Serialize(new
                {
                    schema = 1,
                    revision = new string('a', 64),
                    entries = OmitEntry ? [] : new[] { new {
                    game = publisher ? PublisherGame : "hsr", id = Id, label = "Official animation · 2026-10-30", date = "2026-10-30",
                    asset = new { url = AssetUrl ?? $"https://assets.pengo.gg/launcher-visuals/{Id}.mp4", sha256 = Id, size = Video.Length, mediaType = "video/mp4" },
                    poster = WithPoster ? new { url = $"https://assets.pengo.gg/launcher-visuals/{PosterId}.webp", sha256 = PosterId, size = Poster.Length, mediaType = "image/webp" } : null,
                    source = new { url = publisher ? SourceOverride ?? (PublisherGame == "wuwa" ?
                        "https://hw-pcdownload-qcloud.aki-game.net/launcher/clientUpload/abcd5678.mp4" :
                        $"https://gl-utils-public.hg-cdn.com/hg-utils/prod/eppcsuwqpaueijqk/YDUTE5gscDZ229CW/aa/bb/{new string('b', 32)}.mp4") :
                        $"https://fastcdn.hoyoverse.com/static-resource-v2/2026/10/30/{new string('b', 32)}_12.webm",
                        backgroundId = publisher && PublisherGame == "wuwa" ? "abcd5678" : null,
                        md5 = new string('b', 32), sha256 = publisher ? Id : new string('c', 64) },
                } }
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
            }
            MediaRequests++;
            MediaStarted.TrySetResult();
            if (BlockMedia) return WaitUntilCanceled(cancellationToken);
            var isPoster = request.RequestUri!.AbsolutePath.EndsWith(".webp", StringComparison.Ordinal);
            var bytes = isPoster ? Poster.ToArray() : Failure == "truncated" ? Video[..12] : Video.ToArray();
            if (Failure == "hash" || isPoster && Failure == "poster-hash") bytes[^1]++;
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new(Failure == "content-type" ? "text/html" : isPoster ? "image/webp" : "video/mp4");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
                RequestMessage = Failure == "redirect" ? new(HttpMethod.Get, "https://example.com/redirect") : request
            });
        }
    }

    private sealed class TestRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nyx-background-test-" + Guid.NewGuid().ToString("N"));
        public TestRoot() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
