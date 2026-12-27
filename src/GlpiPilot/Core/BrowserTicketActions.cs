using System.IO;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    public async Task DownloadTicketDocumentAsync(TicketReference ticket, TicketObservedItem document, AppSettings settings, string path, CancellationToken ct)
    {
        _ = ValidateTicketReference(ticket, settings);
        var address = TicketLinkPolicy.Validate(ticket, document);
        if (document.Kind != "document") throw new InvalidOperationException("Sélectionnez un document lu dans la fiche.");
        await _ticketReadGate.WaitAsync(ct);
        var temporary = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            if (_context == null) await OpenAsync(settings, ct, background: true);
            if (_context == null) throw new InvalidOperationException("Session navigateur indisponible.");
            var plan = GlpiTransport.Begin("document", settings.DownloadTimeoutSeconds);
            for (var remaining = plan.MaxRedirects; remaining >= 0; remaining--)
            {
                var response = await _context.APIRequest.GetAsync(address.AbsoluteUri, new() { MaxRedirects = 0, Timeout = plan.TimeoutMs }).WaitAsync(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    response.Headers.TryGetValue("location", out var location);
                    bool html = response.Headers.TryGetValue("content-type", out var media) && media.Contains("text/html", StringComparison.OrdinalIgnoreCase);
                    long? size = response.Headers.TryGetValue("content-length", out var value) && long.TryParse(value, out var length) ? length : null;
                    const string large = "Ce document dépasse 50 Mo. Ouvrez-le directement dans GLPI.";
                    switch (GlpiTransport.Download(response.Status, remaining, !string.IsNullOrWhiteSpace(location), html, size))
                    {
                        case "redirect":
                            var next = new Uri(address, location);
                            address = TicketLinkPolicy.Validate(ticket, new TicketObservedItem { Kind = document.Kind, Identity = document.Identity, Url = next.AbsoluteUri });
                            continue;
                        case "stop": throw new InvalidOperationException("Le téléchargement redirige sans destination exploitable.");
                        case "html": throw new InvalidOperationException("Le serveur renvoie une page HTML. Vérifiez l’authentification avant de télécharger ce document.");
                        case "oversize": throw new InvalidOperationException(large);
                        case "body" when response.Ok: break;
                        default: throw new InvalidOperationException("Le document n’est pas accessible dans la session courante (HTTP " + response.Status + ").");
                    }
                    var bytes = await response.BodyAsync().WaitAsync(ct);
                    if (GlpiTransport.Download(response.Status, remaining, false, false, bytes.LongLength) != "body")
                        throw new InvalidOperationException(large);
                    await File.WriteAllBytesAsync(temporary, bytes, ct); ct.ThrowIfCancellationRequested();
                    File.Move(temporary, path, overwrite: true); return;
                }
                finally { await response.DisposeAsync(); }
            }
        }
        catch (PlaywrightException) { throw new InvalidOperationException("Le téléchargement du document a échoué. Vérifiez la session GLPI ; aucun fichier final n’a été conservé."); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            _ticketReadGate.Release();
        }
    }

    public async Task OpenRelatedObjectAsync(TicketReference ticket, TicketObservedItem relation, AppSettings settings, CancellationToken ct)
    {
        _ = ValidateTicketReference(ticket, settings); var target = TicketLinkPolicy.Validate(ticket, relation);
        if (relation.Kind != "relation") throw new InvalidOperationException("Sélectionnez une relation lue dans la fiche.");
        if (_context == null) await OpenAsync(settings, ct, background: true);
        if (_context == null) throw new InvalidOperationException("Session navigateur indisponible.");
        var page = await _context.NewPageAsync().WaitAsync(ct); OwnTicketPage(page);
        try
        {
            await page.GotoAsync(target.AbsoluteUri, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = Math.Clamp(settings.DetailTimeoutSeconds, 5, 600) * 1000 }).WaitAsync(ct);
            await ShowBrowserAsync(page, ct);
        }
        catch { if (!page.IsClosed) await page.CloseAsync(); throw; }
    }
}
