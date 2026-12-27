using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

internal sealed record RelaisWebHit(string Title, string Url, string Excerpt);

/// <summary>Only the explicit public query goes to the two search APIs. Neither
/// the pages in the results nor browser links are fetched by the application.</summary>
internal static class RelaisPublicWeb
{
    private const int MaxBytes = 512 * 1024;
    private const string Bing = "https://www.bing.com/search?q=";
    private const string Learn = "https://learn.microsoft.com/api/search?search=";
    private const string Wiki = "https://fr.wikipedia.org/w/api.php?action=query&list=search&format=json&srnamespace=0&srlimit=4&srprop=snippet&srsearch=";
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = true, Credentials = null,
        ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 2, MaxResponseHeadersLength = 32
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly Regex Private = new(
        @"[\p{Cc}\p{Cf}@\\]|://|%[0-9a-f]{2}|\b(?:localhost|intranet)\b|" +
        @"\b[\p{L}\d_-]+\.[\p{L}][\p{L}\d-]*\b|(?:\d{1,3}\.){3}\d{1,3}|::|(?:[a-f\d]{1,4}:){2}|" +
        @"(?:\d[ .()+-]*){9}|#\s*\d|\b(?:ticket|demande|incident|matricule|inc|req|srv|pc)\s*(?:n[°ºo]?)?[\s#:_-]*\d+|" +
        @"\bglpi[\s#:_-]+\d{4,}|\b\d{1,5}\s+(?:bis\s+|ter\s+)?(?:rue|avenue|boulevard|all[ée]e|impasse|route)\s+\p{L}|" +
        @"\b(?:nom|pr[ée]nom|utilisateur|identifiant|login|adresse|poste|serveur|t[ée]l[ée]phone|compte|domaine)\s*[:=]\s*\S|" +
        @"\b(?:monsieur|madame|mme|m\.|je m['’]appelle)\s+\p{L}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Tags = new(@"<[^<>]*>|[<>\p{Cc}\p{Cf}]", RegexOptions.NonBacktracking);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.NonBacktracking);

    private static string Query(string question)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 300)
            throw new InvalidDataException("Saisissez une recherche publique de 1 à 300 caractères.");
        string normalized;
        try { normalized = question.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { throw new InvalidDataException("Le texte de recherche est invalide."); }
        if (Private.IsMatch(normalized) || RelaisMemorySecrets.Found(normalized) is not null)
            throw new InvalidDataException("Reformulez la recherche avec des termes publics, sans nom, adresse, lien, secret ni numéro de ticket.");
        return Uri.EscapeDataString(question.Trim());
    }

    internal static string BrowserUrl(string question) => Bing + Query(question);

    internal static bool Allowed(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048 || url.Contains('\\') || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !url.StartsWith("https://" + uri.Host + "/", StringComparison.OrdinalIgnoreCase)) return false;
        if (uri.Host == "learn.microsoft.com")
            return uri.AbsolutePath.StartsWith("/fr-fr/", StringComparison.OrdinalIgnoreCase) ||
                uri.AbsolutePath.StartsWith("/en-us/", StringComparison.OrdinalIgnoreCase);
        if (uri.Host == "fr.wikipedia.org")
            return uri.AbsolutePath.StartsWith("/wiki/", StringComparison.Ordinal) && uri.AbsolutePath.Length > 6 &&
                uri.Query.Length == 0 && uri.Fragment.Length == 0;
        if (!url.StartsWith(Bing, StringComparison.Ordinal)) return false;
        try { return url == BrowserUrl(Uri.UnescapeDataString(url[Bing.Length..])); }
        catch (InvalidDataException) { return false; }
    }

    internal static async Task<RelaisWebHit[]> SearchAsync(string question, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = Query(question);
        var results = await Task.WhenAll(FetchAsync(query, true, ct), FetchAsync(query, false, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (results.All(part => part is null))
            throw new InvalidOperationException("Microsoft Learn et Wikipédia ne répondent pas. Réessayez plus tard.");
        return results.SelectMany(part => part ?? []).DistinctBy(hit => hit.Url, StringComparer.Ordinal).ToArray();
    }

    private static async Task<ReadOnlyMemory<byte>> GetJsonAsync(string query, bool learn, CancellationToken token)
    {
#if GLPI_PILOT_RUST
        if (OperatingSystem.IsWindows())
            return await RustInterop.PublicGetAsync(learn, query, MaxBytes, token).ConfigureAwait(false);
#endif
        using var request = new HttpRequestMessage(HttpMethod.Get, learn ? Learn + query + "&locale=fr-fr" : Wiki + query);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("GLPI-Pilot/1.0 (https://github.com/M4D135/GLPI-Pilot)");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes ||
            !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)) return default;
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[MaxBytes + 1];
        var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: token).ConfigureAwait(false);
        if (count > MaxBytes) return default;
        return buffer.AsMemory(0, count);
    }

    // null means a failed provider, whereas [] means a successful, empty search.
    private static async Task<RelaisWebHit[]?> FetchAsync(string query, bool learn, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var token = limit.Token;
        try
        {
            var payload = await GetJsonAsync(query, learn, token).ConfigureAwait(false);
            if (payload.IsEmpty) return null;
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 24, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!learn)
            {
                if (!root.TryGetProperty("query", out var wikiResults) || wikiResults.ValueKind != JsonValueKind.Object) return null;
                root = wikiResults;
            }
            if (!root.TryGetProperty(learn ? "results" : "search", out var rows) || rows.ValueKind != JsonValueKind.Array) return null;
            var hits = new List<RelaisWebHit>();
            foreach (var row in rows.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (row.ValueKind != JsonValueKind.Object) continue;
                var title = Clean(Field(row, "title"), 256);
                var excerpt = Clean(Field(row, learn ? "description" : "snippet"), 500);
                if (title.Length == 0 || excerpt.Length == 0 || !learn && title.Length > 256) continue;
                var url = learn ? Field(row, "url") : "https://fr.wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_'));
                if (!Allowed(url) || learn && !url.StartsWith("https://learn.microsoft.com/", StringComparison.OrdinalIgnoreCase)) continue;
                hits.Add(new(title, url, excerpt));
                if (hits.Count == 4) break;
            }
            return hits.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException or ArgumentException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static string Field(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Clean(string value, int limit)
    {
        if (value.Length > 16384) return "";
        var text = Spaces.Replace(Tags.Replace(WebUtility.HtmlDecode(value), " "), " ").Trim();
        if (text.Length <= limit) return text;
        var cut = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return text[..cut] + "…";
    }
}
