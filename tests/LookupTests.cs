using System.Net;
using System.Text.Json;
using Adistar.Preview.Deezer;
using Xunit;

namespace Adistar.Preview.Tests;

public sealed class LookupTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("preview-lookup-");
    private readonly Clock clock = new();
    private const string StreamUrl = "https://cdnt-preview.dzcdn.net/api/1/1/test.mp3";

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal("api.deezer.com", request.RequestUri!.Host);
            return Task.FromResult(respond(request.RequestUri));
        }
    }

    private static HttpResponseMessage Json(object response) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response)) };
    private static object Track(string name, string title, string version, string url) =>
        new { id = 42, readable = true, artist = new { name }, title, title_short = "I'll Never Stop", title_version = version, preview = url };

    [Fact]
    public async Task PersistsCorrectTrackAndRenewsExpiredUrlWithoutSearchingAgain()
    {
        var url = StreamUrl + "?hdnea=exp=" + clock.Now.AddMinutes(15).ToUnixTimeSeconds() + "~acl=x";
        var first = Track("*NSYNC", "I'll Never Stop (Album Version)", "(Album Version)", url);
        int searches = 0;
        using (var source = new StandalonePreviews(folder.FullName, new Handler(uri => {
            Assert.Equal("/search", uri.AbsolutePath);
            searches++;
            return Json(new { data = new[] {
                Track("*NSYNC", "I'll Never Stop", "(Live)", StreamUrl),
                Track("Cover Band", "I'll Never Stop", "", StreamUrl),
                Track("*NSYNC", "I'll Never Stop", "", "https://not-deezer.invalid/test.mp3"),
                first } });
        }), clock))
        {
            var lookups = await Task.WhenAll(source.FindAsync("★N Sync", "I’ll Never Stop", default),
                source.FindAsync("NSYNC", "I'll Never Stop", default));
            Assert.All(lookups, value => Assert.Equal(url, value?.AbsoluteUri));
            Assert.Equal(1, searches);
        }
        var lookupsById = 0;
        using var reopened = new StandalonePreviews(folder.FullName, new Handler(uri => {
            Assert.Equal("/track/42", uri.AbsolutePath);
            lookupsById++;
            return Json(Track("*NSYNC", "I'll Never Stop", "", StreamUrl));
        }), clock);
        Assert.Equal(url, (await reopened.FindAsync("*NSYNC", "I'll Never Stop", default))?.AbsoluteUri);
        Assert.Equal(0, lookupsById);
        clock.Now = clock.Now.AddMinutes(16);
        Assert.Equal(StreamUrl, (await reopened.FindAsync("*NSYNC", "I'll Never Stop", default))?.AbsoluteUri);
        Assert.Equal(1, lookupsById);
    }

    [Fact]
    public async Task AServiceErrorRetriesAndOnlyConfirmedMissesAreCached()
    {
        var calls = 0;
        using var source = new StandalonePreviews(folder.FullName, new Handler(_ => {
            calls++;
            return calls == 1 ? Json(new { error = new { code = 4 } }) : Json(new { data = Array.Empty<object>() });
        }), clock);
        await Assert.ThrowsAsync<HttpRequestException>(() => source.FindAsync("Artist", "Song", default));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Null(await source.FindAsync("Artist", "Song", default));
        Assert.Null(await source.FindAsync("Artist", "Song", default));
        Assert.Equal(2, calls);
        clock.Now = clock.Now.AddDays(2);
        Assert.Null(await source.FindAsync("Artist", "Song", default));
        Assert.Equal(3, calls);
    }

    public void Dispose() => folder.Delete(true);
}
