namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    /// <summary>A fresh native read proves that another tab has not changed the account behind the kept portal. The caller supplies the
    /// original identity; this method never reconnects or silently adopts a different one.</summary>
    internal async Task VerifyRelaisSupportIdentityAsync(AppSettings settings, string expected, CancellationToken ct)
    {
        if (expected.Length == 0 || RequireRelaisSupportIdentity(settings) != expected)
            throw new RelaisScopeChangedException("L’identité du portail d’assistance a changé.");
        await _ticketReadGate.WaitAsync(ct);
        Microsoft.Playwright.IPage? page = null;
        try
        {
            var installation = ObjectIdentity.Installation(settings.PortalUrl);
            var proof = Volatile.Read(ref _supportSession);
            if (proof is null || RequireRelaisSupportIdentity(settings) != expected)
                throw new RelaisScopeChangedException("L’identité du portail d’assistance a changé.");
            page = await LiveNewPageAsync(proof.Portal.Context, ct);
            OwnTicketPage(page);
            await LiveGotoAsync(page, installation + "/front/helpdesk.public.php", settings, ct);
            if (RequireRelaisSupportIdentity(settings) != expected || !IsSupportPortal(page.Url, installation)
                || await RelaisSupportIdentityAsync(page, installation, ct) != expected)
            {
                await ForgetRelaisSupportSessionAsync();
                throw new RelaisScopeChangedException("L’identité ou le profil du portail d’assistance a changé. Reconnectez-vous.");
            }
        }
        finally
        {
            try { if (page is not null) await CloseTicketFamilyAsync(page); }
            finally { _ticketReadGate.Release(); }
        }
    }
}
