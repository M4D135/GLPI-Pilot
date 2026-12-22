using System.Diagnostics;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private sealed record SupportSession(IPage Root, IPage Portal, string Installation, string Identity)
    {
        public bool DocumentChanged;
    }
    private SupportSession? _supportSession;

    private static bool IsSupportPortal(string address, string installation)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.UserInfo.Length != 0) return false;
        string path = u.GetLeftPart(UriPartial.Path);
        // GLPI 11 and 12 send the first address to the second one, and refuse both to an account with the full interface.
        return path == installation + "/front/helpdesk.public.php" || path == installation + "/Helpdesk" || path == installation + "/front/helpdesk.faq.php";
    }

    public bool HasRelaisSupportSession(AppSettings settings) =>
        Volatile.Read(ref _supportSession) is { } proof && HasMatchingBrowserContext(settings) &&
        !Volatile.Read(ref proof.DocumentChanged) && proof.Portal.Context == _context && !proof.Portal.IsClosed &&
        proof.Installation == ObjectIdentity.Installation(settings.PortalUrl) && IsSupportPortal(proof.Portal.Url, proof.Installation);

    internal string RequireRelaisSupportIdentity(AppSettings settings) =>
        HasRelaisSupportSession(settings) && Volatile.Read(ref _supportSession) is { } proof ? proof.Identity :
            throw new InvalidOperationException("Reconnectez-vous au portail d’assistance GLPI.");

    public async Task ForgetRelaisSupportSessionAsync()
    {
        var old = Interlocked.Exchange(ref _supportSession, null);
        if (old != null) await CloseTicketFamilyAsync(old.Root);
    }

    private static async Task<string> RelaisSupportIdentityAsync(IPage page, string installation, CancellationToken ct)
    {
        var signature = await page.EvaluateAsync<string>("""
            base => {
              const u=new URL(location.href), expected=new URL(base);
              const root=expected.pathname.replace(/\/$/,'');
              if(u.username||u.password||u.origin!==expected.origin || !u.pathname.startsWith(root+'/front/')&&u.pathname!==root+'/Helpdesk')return '';
              const shown=e=>e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
              if([...document.querySelectorAll('input[type=password],input[autocomplete=one-time-code]')].some(shown))return '';
              const logout=[...document.querySelectorAll('a[href*="logout.php"]')].some(a=>{
                try {const link=new URL(a.getAttribute('href'),location.href);return !link.username&&!link.password&&link.origin+link.pathname===base+'/front/logout.php';}
                catch{return false;}
              });
              if(!logout)return '';
              const read=e=>[e.textContent.trim().replace(/\s+/g,' '),e.getAttribute('title')||'',e.getAttribute('aria-label')||''];
              const menu=document.querySelector('.user-menu');
              const legacy=document.querySelector('#header_top');
              const account=menu?[...menu.querySelectorAll('.dropdown-header,.user-menu-dropdown-toggle .pe-2,.user-menu-dropdown-toggle [title],.dropdown-item.active[href*="newprofile="]')].map(read):
                legacy?[read(legacy),...[...legacy.querySelectorAll('[title]')].map(e=>e.title)]:[];
              const scopes=[...document.querySelectorAll('[name=newprofile],[name=active_entity],[name=active_entity_recursive],select[name=profiles_id],#global_entity_select')].map(e=>[e.name||e.id,e.value||e.textContent.trim(),e.title||'']);
              const value=JSON.stringify([account,scopes]);
              return account.flat(2).some(Boolean)&&value.length<=32000?value:'';
            }
            """, installation).WaitAsync(ct);
        return signature.Length == 0 ? "" : TicketActionService.Hash(installation + "|" + signature);
    }

    public async Task ConnectRelaisSupportAsync(AppSettings settings, CancellationToken ct)
    {
        string installation = ObjectIdentity.Installation(settings.PortalUrl);
        string home = installation + "/front/helpdesk.public.php";
        await _ticketReadGate.WaitAsync(ct);
        IPage? root = null;
        try
        {
            await ForgetRelaisSupportSessionAsync();
            if (!HasMatchingBrowserContext(settings)) await EnsureBrowserContextAsync(settings, ct, background:true);
            var context = _context ?? throw new InvalidOperationException("Ouvrez une session GLPI.");
            root = await LiveNewPageAsync(context,ct);
            OwnTicketPage(root);
            await LiveGotoAsync(root,home,settings,ct);
            var time = Stopwatch.StartNew();
            bool reappliedHome = false, alreadyVisible = !BackgroundMode;
            IPage? shownChallenge = null;
            while (time.Elapsed < TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds,5,1200)))
            {
                ct.ThrowIfCancellationRequested();
                // Only this fresh navigation and its own SSO popups can prove the session.
                var family = _ticketPageRoots.Where(x=>ReferenceEquals(x.Value,root) && !x.Key.IsClosed).Select(x=>x.Key).ToArray();
                if (family.Length == 0) throw new InvalidOperationException("La fenêtre de connexion a été fermée.");
                foreach (var page in family)
                {
                    if (!IsSupportPortal(page.Url,installation)) continue;
                    string identity;
                    try { identity = await RelaisSupportIdentityAsync(page,installation,ct); }
                    catch (PlaywrightException) { continue; } // The native login is still redirecting.
                    if (identity.Length == 0) continue;
                    ct.ThrowIfCancellationRequested();
                    var proof = new SupportSession(root,page,installation,identity);
                    // Navigating away (including a logout followed by a return to the same URL)
                    // requires a fresh proof, even if another authenticated tab remains open.
                    page.FrameNavigated += (_, frame) => { if (frame == page.MainFrame) Volatile.Write(ref proof.DocumentChanged,true); };
                    await ResumeAfterAuthenticationAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref proof.DocumentChanged) || page.IsClosed) continue;
                    Volatile.Write(ref _supportSession,proof);
                    return;
                }
                var challenge = family.FirstOrDefault(p=>!ReferenceEquals(p,root)) ?? family[0];
                if (!reappliedHome && challenge.Url.Split('?','#')[0] == installation + "/front/central.php"
                    && (await RelaisSupportIdentityAsync(challenge,installation,ct)).Length > 0)
                {
                    reappliedHome = true;
                    await LiveGotoAsync(challenge,home,settings,ct);
                }
                else if (alreadyVisible && !ReferenceEquals(challenge,shownChallenge))
                {
                    await ShowBrowserAsync(challenge,ct);
                    shownChallenge = challenge;
                }
                else await RevealAuthenticationAsync(challenge,ct);
                await Task.Delay(250,ct);
            }
            throw new TimeoutException("La connexion au portail d’assistance n’a pas été confirmée. Relancez la connexion pour poursuivre.");
        }
        finally
        {
            try
            {
                if (root != null && Volatile.Read(ref _supportSession)?.Root != root)
                {
                    await CancelAuthenticationPresentationAsync();
                    await CloseTicketFamilyAsync(root);
                }
            }
            finally { _ticketReadGate.Release(); }
        }
    }
}
