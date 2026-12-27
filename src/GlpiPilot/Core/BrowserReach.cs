using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

/// <summary>What the last page asked of GLPI met: an answer, nobody, or a page that asks who is there. An open session tells nothing of it: it stays
/// open on this computer while the server is down.</summary>
public sealed record GlpiReach(string State, DateTimeOffset At)
{
    public const string Answered = "answered", Silent = "silent", Closed = "closed";
}

/// <summary>The network, or the server in front of GLPI, says that nobody answers there. It tells nothing about the session, nor about what it may read.</summary>
internal sealed class GlpiSilentException(string message = "GLPI ne répond pas. Réessayez dans un moment.") : PlaywrightException(message);

public sealed partial class BrowserService
{
    private sealed record ReachedGlpi(string Installation, GlpiReach Reach);
    private ReachedGlpi? _reached;

    /// <summary>Null before the first page asked of this installation.</summary>
    internal GlpiReach? Reach(AppSettings settings) =>
        Volatile.Read(ref _reached) is { } last && last.Installation == ObjectIdentity.Installation(settings.PortalUrl) ? last.Reach : null;

    private void Reached(string installation, string state) => Volatile.Write(ref _reached, new(installation, new(state, DateTimeOffset.UtcNow)));

    /// <summary>Asks GLPI for a page and keeps what came of it. A reading that the person stopped tells nothing about GLPI.</summary>
    private async Task<IResponse?> AskGlpiAsync(IPage page, string address, float timeout, AppSettings settings, CancellationToken ct)
    {
        var installation = ObjectIdentity.Installation(settings.PortalUrl);
        try
        {
            var response = await page.GotoAsync(address, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = timeout }).WaitAsync(ct);
            Reached(installation, GlpiTransport.Server(response?.Status ?? 0) is "gateway" or "server" ? GlpiReach.Silent : GlpiReach.Answered);
            return response;
        }
        catch (TimeoutException) when (!ct.IsCancellationRequested)
        {
            Reached(installation, GlpiReach.Silent);
            throw new TimeoutException($"GLPI n’a pas répondu en {timeout / 1000:0} secondes. Réessayez dans un moment.");
        }
        catch (PlaywrightException error) when (!ct.IsCancellationRequested && NetworkFailure(error.Message) is { Length: > 0 } failure)
        {
            Reached(installation, GlpiReach.Silent);
            Log?.Invoke("GLPI · page non obtenue (" + failure + ").");
            bool Names(string cause) => failure.Contains(cause, StringComparison.Ordinal);
            throw new GlpiSilentException(Names("NAME_NOT_RESOLVED") || Names("UNKNOWN_HOST") ? "Adresse de GLPI introuvable. Vérifiez la connexion au réseau de l’organisation ou au VPN, puis réessayez."
                : Names("CERT") ? "Ce poste n’accepte pas le certificat du serveur GLPI. Prévenez l’administrateur du portail."
                : "GLPI est injoignable depuis ce poste. Vérifiez le réseau ou le VPN, puis réessayez.");
        }
    }

    /// <summary>A gateway that finds nobody behind it, or a GLPI closed for maintenance, is no answer of GLPI. Any other error may be that of one page.</summary>
    private static void EnsureServed(IResponse? response)
    {
        if (response == null) return;
        var state = GlpiTransport.Server(response.Status);
        if (state == "gateway") throw new GlpiSilentException($"GLPI ne répond pas (erreur {response.Status} de son serveur). Réessayez dans un moment.");
        if (state == "server") throw new InvalidOperationException($"GLPI n’a pas pu afficher cette page (erreur {response.Status} de son serveur).");
    }

    /// <summary>The name that Chromium or Firefox gives to a page that never came. Empty for a page that closes, or that another one replaces.</summary>
    internal static string NetworkFailure(string message) =>
        Regex.Match(message, "(?:net::|NS_)ERR(?:OR)?_[A-Z0-9_]+", RegexOptions.CultureInvariant) is { Success: true } named && named.Value != "net::ERR_ABORTED" ? named.Value : "";

    /// <summary>The session of this page is over: it asks for a password, or the sign-in of the organisation took its place.</summary>
    private static async Task<bool> AsksWhoAsync(IPage page, Uri source, CancellationToken ct)
    {
        try
        {
            return await page.EvaluateAsync<bool>("""
                origin => {
                  const visible = e => e.getClientRects().length && !e.closest('[hidden],[aria-hidden=true]') && getComputedStyle(e).visibility !== 'hidden';
                  return /^https?:$/.test(location.protocol) && location.origin !== origin
                    || [...document.querySelectorAll('input[type=password],input[autocomplete=one-time-code]')].some(visible);
                }
                """, source.GetLeftPart(UriPartial.Authority)).WaitAsync(ct);
        }
        // A page that closes, or that another one replaces, tells nothing of it.
        catch (PlaywrightException) { return false; }
    }
}
