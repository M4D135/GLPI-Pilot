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
    private long _supportAttempt;

    // Where GLPI receives a requester: a page of its own until version 10, an address that is no file from version 11 on.
    private const string SupportPage = "/front/helpdesk.public.php", SupportHome = "/Helpdesk", SupportHelp = "/front/helpdesk.faq.php";

    private static bool IsSupportPortal(string address, string installation)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.UserInfo.Length != 0) return false;
        string path = u.GetLeftPart(UriPartial.Path);
        return path == installation + SupportPage || path == installation + SupportHome || path == installation + SupportHelp;
    }

    private async Task OpenSupportHomeAsync(IPage page, string installation, AppSettings settings, CancellationToken ct)
    {
        var response = await AskGlpiAsync(page, installation + SupportPage, Math.Clamp(settings.ListTimeoutSeconds, 5, 120) * 1000, settings, ct);
        if (response is not { Status: >= 400 }) return;
        // Nobody stands behind the gateway: the other address would only be said not to exist.
        if (response is { Status: 502 or 503 or 504 }) EnsureServed(response);
        await LiveGotoAsync(page, installation + SupportHome, settings, ct);
    }

    public bool HasRelaisSupportSession(AppSettings settings) => CurrentSupportProof(settings) is not null;

    private SupportSession? CurrentSupportProof(AppSettings settings) =>
        Volatile.Read(ref _supportSession) is { } proof && IsCurrentContext(proof.Portal.Context, settings) &&
        !Volatile.Read(ref proof.DocumentChanged) && !proof.Portal.IsClosed &&
        proof.Installation == ObjectIdentity.Installation(settings.PortalUrl) && IsSupportPortal(proof.Portal.Url, proof.Installation) &&
        ReferenceEquals(Volatile.Read(ref _supportSession), proof) ? proof : null;

    internal string RequireRelaisSupportIdentity(AppSettings settings) =>
        CurrentSupportProof(settings)?.Identity ??
            throw new InvalidOperationException("Reconnectez-vous au portail d’assistance GLPI.");

    public async Task ForgetRelaisSupportSessionAsync()
    {
        SupportSession? old;
        lock (_bindingLock)
        {
            _supportAttempt++;
            old = Interlocked.Exchange(ref _supportSession, null);
        }
        if (old != null) await CloseTicketFamilyAsync(old.Root);
    }

    private static async Task<string> RelaisSupportIdentityAsync(IPage page, string installation, CancellationToken ct)
    {
        var signature = await page.EvaluateAsync<string>("""
            base => {
              const u=new URL(location.href), expected=new URL(base);
              const place=expected.pathname.replace(/\/$/,'');
              if(u.username||u.password||u.origin!==expected.origin || !u.pathname.startsWith(place+'/front/') && u.pathname!==place+'/Helpdesk')return '';
              const shown=e=>e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
              if([...document.querySelectorAll('input[type=password],input[autocomplete=one-time-code]')].some(shown))return '';
              const logout=[...document.querySelectorAll('a[href*="logout.php"]')].some(a=>{
                try {const link=new URL(a.getAttribute('href'),location.href);return !link.username&&!link.password&&link.origin+link.pathname===base+'/front/logout.php';}
                catch{return false;}
              });
              if(!logout)return '';
              // GLPI moves the title of a tooltip to another attribute just after it shows the page, may repeat it as a label, and draws a box beside a list:
              // the menu must read the same before and after.
              const title=e=>e.getAttribute('title')||e.getAttribute('data-bs-original-title')||'';
              const text=e=>{const own=e.cloneNode(true);own.querySelectorAll('.select2-container').forEach(x=>x.remove());return own.textContent.trim().replace(/\s+/g,' ');};
              const read=e=>{const label=e.getAttribute('aria-label')||'';return [text(e),title(e),label===title(e)?'':label];};
              const menu=document.querySelector('.user-menu');
              const legacy=document.querySelector('#header_top');
              const account=menu?[...menu.querySelectorAll('.dropdown-header,.user-menu-dropdown-toggle .pe-2,.user-menu-dropdown-toggle [title],.user-menu-dropdown-toggle [data-bs-original-title],.dropdown-item.active[href*="newprofile="]')].map(read):
                legacy?[read(legacy),...[...legacy.querySelectorAll('[title],[data-bs-original-title]')].filter(e=>!e.closest('.select2-container')).map(title)]:[];
              const scopes=[...document.querySelectorAll('[name=newprofile],[name=active_entity],[name=active_entity_recursive],select[name=profiles_id],#global_entity_select')].map(e=>[e.name||e.id,e.value||e.textContent.trim(),title(e)]);
              const value=JSON.stringify([account,scopes]);
              return account.flat(2).some(Boolean)&&value.length<=32000?value:'';
            }
            """, installation).WaitAsync(ct);
        return signature.Length == 0 ? "" : TicketActionService.Hash(installation + "|" + signature);
    }

    public async Task ConnectRelaisSupportAsync(AppSettings settings, CancellationToken ct)
    {
        string installation = ObjectIdentity.Installation(settings.PortalUrl);
        long attempt;
        lock (_bindingLock) attempt = ++_supportAttempt;
        await _ticketReadGate.WaitAsync(ct);
        IPage? root = null;
        try
        {
            SupportSession? previous;
            lock (_bindingLock)
            {
                if (attempt != _supportAttempt) throw new InvalidOperationException(ChangedSession);
                previous = Interlocked.Exchange(ref _supportSession, null);
            }
            if (previous != null) await CloseTicketFamilyAsync(previous.Root);
            if (!HasMatchingBrowserContext(settings)) await EnsureBrowserContextAsync(settings, ct, background:true);
            var context = _context ?? throw new InvalidOperationException("Ouvrez une session GLPI.");
            root = await LiveNewPageAsync(context,ct);
            OwnTicketPage(root);
            await OpenSupportHomeAsync(root,installation,settings,ct);
            var time = Stopwatch.StartNew();
            bool reappliedHome = false, alreadyVisible = !BackgroundMode;
            IPage? shownChallenge = null;
            while (time.Elapsed < TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds,5,1200)))
            {
                ct.ThrowIfCancellationRequested();
                if (attempt != Interlocked.Read(ref _supportAttempt) || !IsCurrentContext(context, settings))
                    throw new InvalidOperationException(ChangedSession);
                // Only this fresh navigation and its own SSO popups can prove the session.
                var family = _ticketPageRoots.Where(x=>ReferenceEquals(x.Value,root) && !x.Key.IsClosed).Select(x=>x.Key).ToArray();
                if (family.Length == 0) throw new InvalidOperationException("La fenêtre de connexion a été fermée.");
                foreach (var page in family)
                {
                    if (!IsSupportPortal(page.Url,installation)) continue;
                    var revision = Interlocked.Read(ref _sessionRevision);
                    _navigationTimes.TryGetValue(page, out var observed);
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
                    lock (_bindingLock)
                    {
                        if (attempt != _supportAttempt || !IsCurrentContext(page.Context, settings))
                            throw new InvalidOperationException("La session du navigateur a changé.");
                        if (revision != _sessionRevision || Volatile.Read(ref proof.DocumentChanged) || page.IsClosed
                            || !IsSupportPortal(page.Url, installation) || !_navigationTimes.TryGetValue(page, out var latest)
                            || observed != latest) continue;
                        Volatile.Write(ref _supportSession,proof);
                    }
                    return;
                }
                var challenge = family.FirstOrDefault(p=>!ReferenceEquals(p,root)) ?? family[0];
                bool central = false;
                if (!reappliedHome && challenge.Url.Split('?','#')[0] == installation + "/front/central.php")
                {
                    try { central = (await RelaisSupportIdentityAsync(challenge,installation,ct)).Length > 0; }
                    catch (PlaywrightException) { /* Another SSO navigation is in progress. */ }
                }
                if (central)
                {
                    reappliedHome = true;
                    await OpenSupportHomeAsync(challenge,installation,settings,ct);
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
