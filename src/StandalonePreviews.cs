using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Adistar.Catalog;

namespace Adistar.Preview.Deezer;

public sealed class DeezerPreviewPlugin : IPreviewSourcePlugin
{
    public IPreviewSource Open(string cacheDirectory) => new StandalonePreviews(cacheDirectory);
}

internal sealed class StandalonePreviews : IPreviewSource
{
    private sealed record Entry(long? Id, Uri? Url, long Expires);
    private readonly string cache;
    private readonly HttpClient http;
    private readonly SemaphoreSlim lookup = new(1, 1);
    private readonly TimeProvider clock;
    private long retryAt;

    public StandalonePreviews(string cacheDirectory, HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        cache = Path.Combine(cacheDirectory, "deezer-preview-matches-v1");
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri("https://api.deezer.com/"), Timeout = TimeSpan.FromSeconds(6),
            MaxResponseContentBufferSize = 512 * 1024
        };
    }

    private static bool IsAudioUrl(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.Host == "cdnt-preview.dzcdn.net" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal) && uri.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

    public async Task<Uri?> FindAsync(string artist, string title, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title) || artist.Length > 240 || title.Length > 240) return null;
        var artistKey = NormalizeArtist(artist);
        var titleKey = Normalize(title);
        if (artistKey.Length == 0 || titleKey.Length == 0) return null;

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(artistKey + "\n" + titleKey));
        var path = Path.Combine(cache, Convert.ToHexString(hash) + ".json");
        await lookup.WaitAsync(token);
        try
        {
            Directory.CreateDirectory(cache);
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var cached = Read(path);
            if (cached != null && cached.Expires > now && (cached.Id == null || cached.Url != null)) return cached.Url;
            if (retryAt > now) throw new HttpRequestException("Preview source is temporarily unavailable.");
            Entry? hit = null;
            if (cached?.Id is long id)
            {
                using var track = await Fetch($"track/{id}", token, allowMissing: true);
                if (track != null) hit = Match(track.RootElement, artistKey, titleKey, now);
            }
            if (hit == null)
            {
                var query = Uri.EscapeDataString(artistKey + " " + titleKey);
                using var results = await Fetch($"search?q={query}&limit=25", token);
                if (results == null || !results.RootElement.TryGetProperty("data", out var tracks) || tracks.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("Preview source returned an invalid search result.");
                foreach (var track in tracks.EnumerateArray())
                {
                    hit = Match(track, artistKey, titleKey, now);
                    if (hit != null) break;
                }
            }
            token.ThrowIfCancellationRequested();
            var value = hit ?? new Entry(null, null, now + 86400);
            Write(path, value);
            return value.Url;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or JsonException)
        {
            if (retryAt <= clock.GetUtcNow().ToUnixTimeSeconds()) retryAt = clock.GetUtcNow().ToUnixTimeSeconds() + 15;
            throw new HttpRequestException("Preview source is temporarily unavailable.", ex);
        }
        finally { lookup.Release(); }
    }

    private static Entry? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var entry = JsonSerializer.Deserialize<Entry>(stream);
            return entry?.Url is { } url && !IsAudioUrl(url) ? null : entry;
        }
        catch (FileNotFoundException) { return null; }
        catch (JsonException) { return null; }
    }

    private static void Write(string path, Entry entry)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(entry));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private async Task<JsonDocument?> Fetch(string path, CancellationToken token, bool allowMissing = false)
    {
        using var response = await http.GetAsync(path, token);
        if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode == HttpStatusCode.TooManyRequests && response.Headers.RetryAfter is { } retry)
            retryAt = (retry.Date ?? clock.GetUtcNow() + (retry.Delta ?? TimeSpan.FromMinutes(1))).ToUnixTimeSeconds();
        response.EnsureSuccessStatusCode();
        var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            if (!doc.RootElement.TryGetProperty("error", out var error)) return doc;
            var missing = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) && number == 800;
            doc.Dispose();
            if (allowMissing && missing) return null;
        }
        else doc.Dispose();
        throw new InvalidDataException("Preview source returned an invalid response.");
    }

    private static Entry? Match(JsonElement track, string artist, string title, long now)
    {
        if (track.ValueKind != JsonValueKind.Object || !track.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
            !id.TryGetInt64(out var number) || number <= 0 || !track.TryGetProperty("artist", out var performer) ||
            NormalizeArtist(Text(performer, "name")) != artist || (track.TryGetProperty("readable", out var readable) && readable.ValueKind == JsonValueKind.False))
            return null;

        var full = Normalize(Text(track, "title"));
        var version = Normalize(Text(track, "title_version"));
        var shortTitle = Normalize(Text(track, "title_short"));
        if (version.Length > 0 && version != "album version" && !full.EndsWith(" " + version, StringComparison.Ordinal))
            full += " " + version;
        if (full != title && !(version == "album version" && shortTitle == title && full == title + " album version")) return null;
        if (!Uri.TryCreate(Text(track, "preview"), UriKind.Absolute, out var url) || !IsAudioUrl(url)) return null;
        // Deezer currently issues 15-minute signed URLs. Keep the track ID when the URL expires.
        var signature = Regex.Match(url.Query, @"(?:[?&]hdnea=|[?&~])exp=(\d+)");
        var expires = long.TryParse(signature.Groups[1].Value, out var until) ? until - 30 : now + 120;
        if (expires <= now) throw new IOException("Preview source returned an expired stream.");
        return new Entry(number, url, expires);
    }

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : "";

    private static string NormalizeArtist(string value)
    {
        var name = Normalize(value);
        return name == "n sync" ? "nsync" : name;
    }

    private static string Normalize(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace("’", "").Replace("'", "");
        return Regex.Replace(normalized, @"[^\p{L}\p{M}\p{N}]+", " ").Trim();
    }

    public void Dispose()
    {
        http.Dispose();
        lookup.Dispose();
    }
}
