using System.IO;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private const string ChangedSession = "La session GLPI a changé. Rouvrez la fiche avant de continuer.";

    private async Task<IBrowserContext> TicketContextAsync(TicketReference ticket, AppSettings settings, CancellationToken ct)
    {
        _ = ValidateTicketReference(ticket, settings);
        if (_context is null) await EnsureBrowserContextAsync(settings, ct, background: true);
        var context = _context;
        if (context == null || !IsCurrentContext(context, settings)) throw new InvalidOperationException(ChangedSession);
        _ = ValidateTicketReference(ticket, settings);
        return context;
    }

    // WaitAsync only cancels the waiter. The driver can still deliver a response.
    private async Task ReleaseAfterResponseAsync(Task<IAPIResponse> pending)
    {
        try { await (await pending.ConfigureAwait(false)).DisposeAsync(); }
        catch (Exception) { /* Cancellation has already been reported to the caller. */ }
        finally { _ticketReadGate.Release(); }
    }

    private static string? Header(IAPIResponse response, string name) =>
        response.Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private Uri DocumentRedirect(IBrowserContext context, TicketReference ticket, TicketObservedItem document,
        Uri address, string location)
    {
        if (!Uri.TryCreate(address, location, out var next))
            throw new InvalidDataException("Adresse de redirection invalide.");
        if (IsAuthenticationUrl(next.AbsoluteUri) || next.AbsolutePath.EndsWith("/index.php", StringComparison.OrdinalIgnoreCase))
        {
            InvalidateSession(context);
            throw new InvalidOperationException("Reconnectez-vous au portail GLPI avant de télécharger ce document.");
        }
        return TicketLinkPolicy.Validate(ticket, new TicketObservedItem
            { Kind = document.Kind, Identity = document.Identity, Url = next.AbsoluteUri },
            requireTicket: TicketLinkPolicy.HasTicketBinding(address));
    }

    public async Task DownloadTicketDocumentAsync(TicketReference ticket, TicketObservedItem document, AppSettings settings, string path, CancellationToken ct)
    {
        _ = ValidateTicketReference(ticket, settings);
        var address = TicketLinkPolicy.Validate(ticket, document);
        if (document.Kind != "document") throw new InvalidOperationException("Sélectionnez un document lu dans la fiche.");
        var destination = Path.GetFullPath(path);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        var initial = _context;
        var queuedRevision = Interlocked.Read(ref _sessionRevision);
        Task<IAPIResponse>? draining = null;
        await _ticketReadGate.WaitAsync(ct);
        try
        {
            var context = await TicketContextAsync(ticket, settings, ct);
            var revision = Interlocked.Read(ref _sessionRevision);
            if (initial is not null && (!ReferenceEquals(initial, context) || revision != queuedRevision))
                throw new InvalidOperationException(ChangedSession);
            bool Current() => IsCurrentContext(context, settings) && revision == Interlocked.Read(ref _sessionRevision);
            var seconds = settings.DownloadTimeoutSeconds;
            var step = GlpiTransport.Advance("start", seconds, 0, Current());
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(step.TimeoutMs);
            var token = deadline.Token;
            void Publish()
            {
                lock (_bindingLock)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Current()) throw new InvalidOperationException(ChangedSession);
                    File.Move(temporary, destination, overwrite: true);
                }
            }
            const string large = "Ce document dépasse 50 Mo. Ouvrez-le directement dans GLPI.";
#if GLPI_PILOT_RUST
            if (UseChromiumStream(context))
            {
                Uri Redirect(Uri previous, string location) => DocumentRedirect(context, ticket, document, previous, location);
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await ReadAuthenticatedAsync(context, address, Redirect, output, Current, token);
                    output.Flush();
                }
                Publish();
                return;
            }
#endif
            while (step.Next is "get" or "redirect")
            {
                token.ThrowIfCancellationRequested();
                if (!Current()) throw new InvalidOperationException(ChangedSession);
                var pending = context.APIRequest.GetAsync(address.AbsoluteUri, new() { MaxRedirects = 0, Timeout = step.TimeoutMs });
                IAPIResponse response;
                try { response = await pending.WaitAsync(token); }
                catch (OperationCanceledException) { draining = pending; throw; }
                try
                {
                    token.ThrowIfCancellationRequested();
                    var location = Header(response, "location");
                    var media = Header(response, "content-type")?.Split(';')[0].Trim();
                    bool html = string.Equals(media, "text/html", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(media, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
                    var declared = Header(response, "content-length");
                    long? size = null;
                    if (declared != null)
                    {
                        if (!long.TryParse(declared, System.Globalization.NumberStyles.None,
                                System.Globalization.CultureInfo.InvariantCulture, out var length))
                            throw new InvalidDataException("La taille annoncée est invalide.");
                        size = length;
                    }
                    step = GlpiTransport.Advance("response", seconds, step.Remaining, Current(), response.Status,
                        !string.IsNullOrWhiteSpace(location), html, size);
                    if (response.Status == 401 || step.Next == "html") InvalidateSession(context);
                    switch (step.Next)
                    {
                        case "redirect":
                            address = DocumentRedirect(context, ticket, document, address, location!);
                            continue;
                        case "stale": throw new InvalidOperationException(ChangedSession);
                        case "stop": throw new InvalidOperationException("Le téléchargement redirige sans destination exploitable.");
                        case "html": throw new InvalidOperationException("Le serveur renvoie une page HTML. Vérifiez l’authentification avant de télécharger ce document.");
                        case "oversize": throw new InvalidOperationException(large);
                        case "body" when response.Ok && response.Status == 200: break;
                        default: throw new InvalidOperationException("Le document n’est pas accessible dans la session courante (HTTP " + response.Status + ").");
                    }
                    var bytes = await response.BodyAsync().WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    step = GlpiTransport.Advance("body", seconds, step.Remaining, Current(), length: bytes.LongLength);
                    if (step.Next == "oversize") throw new InvalidOperationException(large);
                    if (step.Next != "save") throw new InvalidOperationException(ChangedSession);
                    if (size.HasValue && size.Value != bytes.LongLength && Header(response, "content-encoding") is null)
                        throw new InvalidDataException("Le document reçu est incomplet.");
                    await File.WriteAllBytesAsync(temporary, bytes, token);
                }
                finally { await response.DisposeAsync(); }
                Publish();
                return;
            }
            throw new InvalidOperationException(ChangedSession);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("Le délai de téléchargement du document est dépassé."); }
        catch (PlaywrightException) { throw new InvalidOperationException("Le téléchargement du document a échoué. Vérifiez la session GLPI."); }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            // The caller returns immediately. Only the unfinished driver request
            // owns the gate now, including disposal or a late driver fault.
            if (draining == null) _ticketReadGate.Release();
            else _ = ReleaseAfterResponseAsync(draining);
        }
    }

    public async Task OpenRelatedObjectAsync(TicketReference ticket, TicketObservedItem relation, AppSettings settings, CancellationToken ct)
    {
        var target = TicketLinkPolicy.Validate(ticket, relation);
        if (relation.Kind != "relation") throw new InvalidOperationException("Sélectionnez une relation lue dans la fiche.");
        var initial = _context;
        var queuedRevision = Interlocked.Read(ref _sessionRevision);
        await _ticketReadGate.WaitAsync(ct);
        try
        {
            var context = await TicketContextAsync(ticket, settings, ct);
            var revision = Interlocked.Read(ref _sessionRevision);
            if (initial is not null && (!ReferenceEquals(initial, context) || revision != queuedRevision))
                throw new InvalidOperationException(ChangedSession);
            var page = await NewWorkPageAsync(context, ct);
            try
            {
                if (!IsCurrentContext(context, settings) || revision != Interlocked.Read(ref _sessionRevision)) throw new InvalidOperationException(ChangedSession);
                OwnTicketPage(page);
                await page.GotoAsync(target.AbsoluteUri, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = Math.Clamp(settings.DetailTimeoutSeconds, 5, 600) * 1000 }).WaitAsync(ct);
                if (!IsCurrentContext(context, settings) || revision != Interlocked.Read(ref _sessionRevision)) throw new InvalidOperationException(ChangedSession);
                await ShowBrowserAsync(page, ct);
            }
            catch { if (!page.IsClosed) await page.CloseAsync(); throw; }
        }
        finally { _ticketReadGate.Release(); }
    }
}
