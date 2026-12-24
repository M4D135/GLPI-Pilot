using Microsoft.Playwright;
using System.Collections.Concurrent;
using System.Text.Json;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private readonly SemaphoreSlim _presentationGate = new(1, 1);
    private readonly ConcurrentDictionary<IPage, byte> _pendingPresentation = new();
    private long _presentationRevision;
    private long _authenticationPresentationRevision = -1;
    private IPage? _authenticationPresentedPage;
    private IPage? _authenticationSuppressedPage;
    private string _authenticationSuppressedUrl = "";
    private bool _presentationWarningLogged;
    private bool _inactiveTargetWarningLogged;
    public bool BackgroundMode { get; private set; } = true;
    public event Action<bool>? BackgroundLaunchStateChanged;

    private void SetBackgroundMode(bool value)
    {
        BackgroundMode = value;
        Interlocked.Increment(ref _presentationRevision);
        NotifyPagesChanged();
    }

    // A work tab should not become active even when the operator deliberately left
    // the browser visible. LaunchPersistentContextAsync owns Chromium's default
    // context. A supplied context may instead be private, so keep its native API.
    private async Task<IPage> NewWorkPageAsync(IBrowserContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!ReferenceEquals(context, _context)) throw new InvalidOperationException("La session GLPI a changé.");
        if (_channel is (BrowserChannels.Edge or BrowserChannels.Chrome) &&
            _playwright is not null && _profileLease is not null && context.Browser is { } browser)
        {
            try
            {
                var page = await CreateInactiveTargetAsync(context, browser, ct);
                if (page is not null) return page;
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException ||
                ex is OperationCanceledException && !ct.IsCancellationRequested) { }
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(context, _context) || !browser.IsConnected)
                throw new InvalidOperationException("La session GLPI a changé.");
            if (!_inactiveTargetWarningLogged)
            {
                _inactiveTargetWarningLogged = true;
                Log?.Invoke("FENÊTRE · création d’un onglet en arrière-plan indisponible. Le navigateur peut apparaître brièvement.");
            }
        }
        // Firefox and older Chromium channels keep the existing presentation
        // hooks. Never substitute an existing tab, even on a CDP failure.
        var pending = context.NewPageAsync();
        try { return await pending.WaitAsync(ct); }
        catch (OperationCanceledException) { _ = CloseLateTicketPageAsync(pending); throw; }
    }

    private async Task<IPage?> CreateInactiveTargetAsync(IBrowserContext context, IBrowser browser, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        var token = limit.Token;
        var marker = "about:blank#glpi-pilot-" + Guid.NewGuid().ToString("N");
        var pages = new ConcurrentQueue<IPage>();
        void Created(object? _, IPage page) => pages.Enqueue(page);
        var opening = CdpSessionAsync(browser.NewBrowserCDPSessionAsync());
        ICDPSession? control = null;
        Task<JsonElement?>? creation = null;
        context.Page += Created;
        try
        {
            control = await opening.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(context, _context)) return null;
            creation = control.SendAsync("Target.createTarget", new() { ["url"] = marker, ["background"] = true });
            var result = await creation.WaitAsync(token);
            var expected = TargetIdentifier(result);
            if (expected is null) return null;

            // Playwright may publish the Page before the command returns or
            // before the initial fragment navigation. The marker is only a
            // prefilter: the target id must also match on that exact page.
            IPage? candidate;
            while ((candidate = pages.FirstOrDefault(p => !p.IsClosed && p.Url == marker)) is null)
            {
                if (!ReferenceEquals(context, _context) || !browser.IsConnected) return null;
                await Task.Delay(20, token);
            }
            if (!ReferenceEquals(candidate.Context, context)) return null;
            var probing = CdpSessionAsync(context.NewCDPSessionAsync(candidate));
            try
            {
                var probe = await probing.WaitAsync(token);
                var reply = await Watched(probe.SendAsync("Target.getTargetInfo")).WaitAsync(token);
                if (reply is not { ValueKind: JsonValueKind.Object } info || !info.TryGetProperty("targetInfo", out var target) ||
                    TargetIdentifier(target) != expected || candidate.IsClosed || candidate.Url != marker ||
                    !ReferenceEquals(context, _context)) return null;
                token.ThrowIfCancellationRequested();
                creation = null; // Only the verified tab is handed to the caller.
                return candidate;
            }
            finally { _ = DetachAsync(probing); }
        }
        finally
        {
            context.Page -= Created;
            if (control is not null && creation is not null)
                _ = CloseUnclaimedTargetAsync(control, creation);
            else _ = DetachAsync(opening);
        }
    }

    private static string? TargetIdentifier(JsonElement? result) =>
        result is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("targetId", out var id)
        && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } text ? text : null;

    private static async Task CloseUnclaimedTargetAsync(ICDPSession control, Task<JsonElement?> creation)
    {
        // A cancelled wait can finish before Chromium answers. Keep this exact
        // browser session until the result is known; only close the returned id.
        try
        {
            if (TargetIdentifier(await creation) is { } id)
                await control.SendAsync("Target.closeTarget", new() { ["targetId"] = id }).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException or OperationCanceledException or ObjectDisposedException) { }
        finally { await DetachAsync(Task.FromResult(control)); }
    }

    // This session targets only a window owned by the dedicated Playwright
    // context. Automatic work minimizes that dedicated window without activating
    // it. Only an explicit request or a visible SSO challenge restores it.
    // Other Edge/Chrome profiles and processes are never enumerated.
    private async Task SetPageWindowAsync(IPage page, bool restore, CancellationToken ct)
    {
        var revision = Interlocked.Read(ref _presentationRevision);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var token = deadline.Token;
        var entered = false;
        Task<ICDPSession>? opening = null;
        try
        {
            await _presentationGate.WaitAsync(token);
            entered = true;
            if (_context == null || !ReferenceEquals(page.Context, _context) || page.IsClosed || revision != Interlocked.Read(ref _presentationRevision)) return;
            if (!restore && !BackgroundMode) return;
            if (_channel == BrowserChannels.Firefox)
            {
                // Firefox ne parle pas CDP : la fenêtre du build embarqué se pilote par Win32.
                var title = "";
                try { title = await page.TitleAsync().WaitAsync(token); }
                catch (Exception ex) when (ex is PlaywrightException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }
                if (page.IsClosed || !ReferenceEquals(page.Context, _context) || revision != Interlocked.Read(ref _presentationRevision)) return;
                if (!BrowserWindowFallback.TrySetWindow(title, restore) && !_presentationWarningLogged)
                {
                    _presentationWarningLogged = true;
                    Log?.Invoke("FENÊTRE · mode discret indisponible pour cette fenêtre ; le navigateur reste ouvert. Son affichage peut être repris avec Voir le navigateur.");
                }
                return;
            }
            opening = CdpSessionAsync(_context.NewCDPSessionAsync(page));
            var session = await opening.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var result = await Watched(session.SendAsync("Browser.getWindowForTarget")).WaitAsync(token);
            if (result is not { } window || !window.TryGetProperty("windowId", out var id)) return;
            if (revision != Interlocked.Read(ref _presentationRevision)) return;
            token.ThrowIfCancellationRequested();
            var state = window.TryGetProperty("bounds", out var bounds) && bounds.TryGetProperty("windowState", out var current)
                ? current.GetString() : null;
            if (restore ? state is "normal" or "maximized" : state == "minimized") return;
            if (revision != Interlocked.Read(ref _presentationRevision)) return;
            token.ThrowIfCancellationRequested();
            await Watched(session.SendAsync("Browser.setWindowBounds", new()
            {
                ["windowId"] = id.GetInt32(),
                ["bounds"] = new Dictionary<string, object> { ["windowState"] = restore ? "normal" : "minimized" }
            })).WaitAsync(token);
        }
        catch (Exception ex) when (ex is PlaywrightException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            // A download popup can lose its CDP target before IsClosed updates.
            // It does not prove that window management is unavailable for the
            // live search page, and must not consume the one-time warning.
            bool obsolete = _context == null || page.IsClosed || revision != Interlocked.Read(ref _presentationRevision);
            bool transientTarget = ex is PlaywrightException && !ReferenceEquals(page, ActivePage) && IsGoneWindowTarget(ex.Message);
            if (!_presentationWarningLogged && !obsolete && !transientTarget)
            {
                _presentationWarningLogged = true;
                Log?.Invoke("FENÊTRE · mode discret indisponible pour cette fenêtre ; le navigateur reste ouvert. Son affichage peut être repris avec Voir le navigateur.");
            }
        }
        finally
        {
            // A stalled window-management response must not retain the launch
            // foreground guard or block cancellation of the actual extraction.
            if (opening is not null) { var leaving = DetachAsync(opening); if (opening.IsCompleted) await leaving; }
            if (entered) _presentationGate.Release();
        }
    }

    private static bool IsGoneWindowTarget(string message) =>
        new[] { "No target with given id", "No web contents", "Session closed", "Target closed", "Target page, context or browser has been closed", "Not attached to an active page" }
            .Any(fragment => message.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    /// <summary>For a page that closes meanwhile, the browser gives no session at all, and no error. It is told as any other page that is gone.</summary>
    private static async Task<ICDPSession> CdpSessionAsync(Task<ICDPSession> asked) => await asked ?? throw new PlaywrightException("Target closed");

    /// <summary>Lets go of a session, as soon as it is there. A page that no longer answers is not waited for more than a second.</summary>
    private static async Task DetachAsync(Task<ICDPSession> opening)
    {
        try { await Watched((await opening).DetachAsync()).WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException or OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>What is asked of the browser can fail when nobody waits for it any more: that failure is read here, and goes no further.</summary>
    private static T Watched<T>(T asked) where T : Task
    {
        _ = asked.ContinueWith(static late => late.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return asked;
    }

    private async Task KeepPageInBackgroundAsync(IPage page)
    {
        if (!BackgroundMode || !_pendingPresentation.TryAdd(page, 0)) return;
        try { await SetPageWindowAsync(page, false, CancellationToken.None); }
        catch (Exception ex) when (ex is PlaywrightException or ObjectDisposedException or InvalidOperationException)
        { /* A popup can close immediately after starting its download. */ }
        finally { _pendingPresentation.TryRemove(page, out _); }
    }

    public Task HideBrowserAsync(CancellationToken ct) => HideBrowserAsync(ct, userRequested: true);

    private async Task HideBrowserAsync(CancellationToken ct, bool userRequested)
    {
        if (userRequested && _authenticationPresentedPage is { IsClosed: false } authentication)
        {
            _authenticationSuppressedPage = authentication;
            _authenticationSuppressedUrl = authentication.Url;
        }
        Interlocked.Exchange(ref _authenticationPresentationRevision, -1);
        _authenticationPresentedPage = null;
        SetBackgroundMode(true);
        if (_context == null) return;
        foreach (var page in _context.Pages.ToArray())
            if (!page.IsClosed) await SetPageWindowAsync(page, false, ct);
        Log?.Invoke("FENÊTRE · mode discret : fenêtre du navigateur réservée à GLPI Pilot réduite ; le suivi continue dans le logiciel.");
    }

    public async Task ShowBrowserAsync(IPage? page, CancellationToken ct)
    {
        page ??= ActivePage ?? _context?.Pages.FirstOrDefault(p => !p.IsClosed);
        if (page == null || page.IsClosed || _context == null)
            throw new InvalidOperationException("Le navigateur piloté n’est pas encore ouvert.");
        ct.ThrowIfCancellationRequested();
        Interlocked.Exchange(ref _authenticationPresentationRevision, -1);
        _authenticationPresentedPage = null;
        _authenticationSuppressedPage = null;
        _authenticationSuppressedUrl = "";
        SetBackgroundMode(false);
        var revision = Interlocked.Read(ref _presentationRevision);
        await SetPageWindowAsync(page, true, ct);
        if (!BackgroundMode && !page.IsClosed && revision == Interlocked.Read(ref _presentationRevision)) await page.BringToFrontAsync();
        Log?.Invoke("FENÊTRE · navigateur affiché à ta demande, sans recharger la recherche.");
    }

    private async Task RevealAuthenticationAsync(IPage page, CancellationToken ct)
    {
        if (page.IsClosed || _context is null) return;
        if (ReferenceEquals(_authenticationSuppressedPage, page) && _authenticationSuppressedUrl == page.Url) return;
        // Once a person explicitly shows the browser, automatic work no longer
        // owns its visibility. An automatically exposed SSO may move to a popup.
        var owned = Interlocked.Read(ref _authenticationPresentationRevision);
        if (!BackgroundMode && (owned < 0 || owned != Interlocked.Read(ref _presentationRevision)
            || ReferenceEquals(_authenticationPresentedPage, page))) return;
        ct.ThrowIfCancellationRequested();
        if (BackgroundMode) SetBackgroundMode(false);
        var revision = Interlocked.Read(ref _presentationRevision);
        Interlocked.Exchange(ref _authenticationPresentationRevision, revision);
        _authenticationPresentedPage = page;
        await SetPageWindowAsync(page, true, ct);
        if (page.IsClosed || BackgroundMode || revision != Interlocked.Read(ref _presentationRevision)) return;
        await page.BringToFrontAsync();
        Log?.Invoke("SSO · validation visible détectée : navigateur affiché temporairement. La préférence SSO reconnue peut être validée automatiquement ; toute autre intervention humaine reste accessible.");
    }

    private async Task ResumeAfterAuthenticationAsync(CancellationToken ct)
    {
        _authenticationSuppressedPage = null;
        _authenticationSuppressedUrl = "";
        var owned = Interlocked.Exchange(ref _authenticationPresentationRevision, -1);
        if (owned < 0 || owned != Interlocked.Read(ref _presentationRevision)) return;
        await HideBrowserAsync(ct, userRequested: false);
        Log?.Invoke("SSO · validation terminée ; reprise de la collecte en mode discret.");
    }

    private async Task CancelAuthenticationPresentationAsync()
    {
        var owned = Interlocked.Exchange(ref _authenticationPresentationRevision, -1);
        if (owned < 0 || owned != Interlocked.Read(ref _presentationRevision)) return;
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await HideBrowserAsync(cleanup.Token, userRequested: false); }
        catch (Exception error) when (error is OperationCanceledException or PlaywrightException or ObjectDisposedException) { }
    }

    private void ResetAuthenticationPresentation()
    {
        Interlocked.Exchange(ref _authenticationPresentationRevision, -1);
        _authenticationPresentedPage = null;
        _authenticationSuppressedPage = null;
        _authenticationSuppressedUrl = "";
    }
}
