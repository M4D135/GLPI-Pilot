using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

/// <summary>A message kept in GLPI may show an image of another site. Reading it must not tell that site when, and from where, it was read.</summary>
public sealed partial class BrowserService
{
    // What the text of a ticket can load by itself. The scripts of GLPI and the pages of a sign-in are not concerned.
    private static readonly string[] EmbeddedKinds = ["Document", "Stylesheet", "Image", "Media", "Font", "Other"];
    private readonly ConcurrentDictionary<IPage, byte> _quietPages = new();

    // Firefox has no such session. The page of GLPI receives a rule of its own before its content: it covers all that GLPI adds to it
    // afterwards, as it does for the messages. Firefox may still ask in advance for an image written in the first HTML of the page.
    private const string FirefoxRule = """
        glpi => {
          if (location.origin !== glpi || !document.documentElement) return;
          const head = document.documentElement.appendChild(document.createElement('head')), rule = document.createElement('meta');
          rule.httpEquiv = 'Content-Security-Policy';
          rule.content = "img-src 'self' data: blob:; media-src 'self' data: blob:; frame-src 'self' data: blob:";
          head.append(rule); head.remove();
        }
        """;

    /// <summary>While this page shows GLPI, nothing written in it reaches another site. A sign-in on another site keeps all it needs.</summary>
    private async Task QuietAsync(IPage page, string address, CancellationToken ct)
    {
        if (!_quietPages.TryAdd(page, 0)) return;
        page.Close += (_, _) => _quietPages.TryRemove(page, out _);
        var quiet = false;
        try
        {
            if (_channel == BrowserChannels.Firefox)
            {
                await page.AddInitScriptAsync("(" + FirefoxRule + ")(" + JsonSerializer.Serialize(Origin(address)) + ")").WaitAsync(ct);
                quiet = true;
                return;
            }
            // Not RouteAsync: it turns off the cache, and each ticket would load the whole of GLPI again.
            var session = await Watched(CdpSessionAsync(page.Context.NewCDPSessionAsync(page))).WaitAsync(ct);
            var frames = await Watched(session.SendAsync("Page.getFrameTree")).WaitAsync(ct);
            var main = frames!.Value.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            string glpi = Origin(address), shown = Origin(page.Url);
            session.Event("Fetch.requestPaused").OnEvent += (_, paused) =>
            {
                var request = paused!.Value;
                var asked = Origin(request.GetProperty("request").GetProperty("url").GetString()!);
                // The page itself passes here first, redirections included: what follows belongs to it.
                if (request.GetProperty("resourceType").GetString() == "Document" && request.GetProperty("frameId").GetString() == main) shown = asked;
                _ = AnswerAsync(session, request.GetProperty("requestId").GetString()!, asked.Length > 0 && asked != glpi && shown == glpi);
            };
            await Watched(session.SendAsync("Fetch.enable", new() { ["patterns"] = EmbeddedKinds.Select(kind => new Dictionary<string, object> { ["resourceType"] = kind }).ToArray() })).WaitAsync(ct);
            quiet = true;
        }
        catch (PlaywrightException) when (!page.IsClosed)
        {
            Log?.Invoke("LECTURE · les images d’autres sites ne peuvent pas être bloquées dans cette page.");
        }
        finally { if (!quiet) _quietPages.TryRemove(page, out _); } // Failed or cancelled: the next reading tries again.
    }

    private static async Task AnswerAsync(ICDPSession session, string request, bool refused)
    {
        try
        {
            if (refused) await session.SendAsync("Fetch.failRequest", new() { ["requestId"] = request, ["errorReason"] = "BlockedByClient" });
            else await session.SendAsync("Fetch.continueRequest", new() { ["requestId"] = request });
        }
        catch (PlaywrightException) { } // The page was closed, or went elsewhere meanwhile.
    }
}
