using System.Diagnostics;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace GlpiPilot.Desktop;

internal sealed partial class MainForm : Form, IPilotHost
{
    internal const string WebHost = "glpi-pilot.local";
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly PilotApplication _application;
    private readonly WebBridge _bridge;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationTokenSource _messageLoop = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15000 };
    private readonly System.Windows.Forms.Timer _browserLaunchTimer = new() { Interval = 3000 };
    private readonly NotifyIcon _notification = new();
    private readonly bool _backupPrepared;
    private readonly string[] _args;
    private bool _closing, _closed, _tick, _ready, _bootstrapped, _navigated, _placementChanged, _displayFailed;
    private Task? _shutdown;
    private readonly CloseHandshake _closeHandshake = new();
    private bool _browserLaunchShield, _browserLaunchWasTopMost;
    private long _browserLaunchRevision;
    public int ExitCode { get; private set; }
    private bool _assisting;
    private long _desktopSession;
    private static readonly string[] HostOperations = { "app.ready", "app.closeReady", "host.screens", "host.screen", "host.editor", "host.assist" };

    public MainForm(string[] args, bool backupPrepared)
    {
        _args = args; _backupPrepared = backupPrepared;
        Text = "GLPI-AIPilot"; MinimumSize = new Size(800, 560); Size = new Size(1440, 940);
        StartPosition = FormStartPosition.CenterScreen; BackColor = Color.FromArgb(13, 22, 37);
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;
        _notification.Icon = Icon; _notification.Text = "GLPI-AIPilot";
        Controls.Add(_web);
        _application = new PilotApplication(this, Publish);
        _application.Browser.BackgroundLaunchStateChanged += BrowserLaunchPresentationChanged;
        _browserLaunchTimer.Tick += (_, _) => ReleaseBrowserLaunchShield();
        Deactivate += (_, _) => ReleaseBrowserLaunchShield();
        _bridge = new WebBridge(_application.Operations.Concat(HostOperations), ExecuteAsync, Post);
        _notification.BalloonTipClicked += (_, _) => { ActivateExisting(); _bridge.Publish("app.navigate", new { page = "day" }); };
        RestorePlacement();
        Load += async (_, _) => await InitializeAsync();
        Move += (_, _) => { if (_ready) _placementChanged = true; };
        ResizeEnd += (_, _) => { if (_ready) _placementChanged = true; };
        Resize += (_, _) => { if (_ready) _placementChanged = true; };
        FormClosing += ClosingAsync;
        _timer.Tick += async (_, _) =>
        {
            if (_closing || _displayFailed || !_ready) return;
            // A scheduled collection holds its tick for minutes. Reminders do not wait for it.
            var first = !_tick; _tick = true;
            try { await Task.Run(() => first ? _application.TickAsync(_lifetime.Token) : _application.RemindAsync(_lifetime.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception error) { AppPaths.AppendLog("Planification : " + AppPaths.SafeError(error)); }
            finally { if (first) _tick = false; }
        };
        SystemEvents.SessionSwitch += SessionChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
    }

    private async Task InitializeAsync()
    {
        try
        {
#if GLPI_PILOT_RUST
            if (RustDesktop.ReadAsset("index.html") is null) throw new InvalidDataException("Interface Rust absente.");
#else
            var root = Path.Combine(AppContext.BaseDirectory, "wad", "web");
            if (!File.Exists(Path.Combine(root, "index.html"))) throw new FileNotFoundException("Le dossier de l’interface wad\\web manque dans ce pack.");
#endif
            // The complete pack carries its fixed runtime in wad\runtime\webview2. The light pack (PROD-LIGHT, see
            // UpdateService.EvergreenLoader) has none and uses the WebView2 Evergreen runtime installed on Windows,
            // unless the operator installed the fixed-runtime component on that workstation.
            var bundled = PackComponents.InstalledRootContaining(PackComponents.WebView2Fixed, Path.Combine("runtime", "webview2")) is { } componentRoot
                ? Path.Combine(componentRoot, "runtime", "webview2")
                : Path.Combine(AppContext.BaseDirectory, "wad", "runtime", "webview2");
            string? runtime = File.Exists(Path.Combine(bundled, "msedgewebview2.exe")) ? bundled : null;
            if (runtime is null)
            {
                if (Directory.Exists(bundled)) throw new FileNotFoundException("Le runtime WebView2 fourni dans wad\\runtime\\webview2 est incomplet. " + PackComponents.SocleSourceInstructions + ", puis extrayez-le à nouveau.");
                try { StartupDiagnostics.Step("Runtime WebView2 installé sur Windows : " + CoreWebView2Environment.GetAvailableBrowserVersionString()); }
                catch (Exception error) when (error is WebView2RuntimeNotFoundException or FileNotFoundException or DllNotFoundException)
                {
                    // Without any engine the WebView settings page cannot open: offer the Socle ZIP from a plain Windows dialog.
                    runtime = AppPaths.TestDataRoot is null ? InstallSocleWebView2() : null;
                    if (runtime is null)
                        throw new FileNotFoundException("Aucun moteur WebView2 sur ce poste. Installez le runtime WebView2 Evergreen de Microsoft ou utilisez le Socle. "
                            + PackComponents.SocleSourceInstructions + ", puis choisissez-le au prochain démarrage de GLPI-AIPilot.", error);
                }
            }
            foreach (var name in new[] { "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER", "WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER" })
                Environment.SetEnvironmentVariable(name, null);
            UpdateService.RuntimeOutsidePack = () => PackComponents.IsInstalled(PackComponents.WebView2Fixed) || EvergreenInstalled();
            var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = false };
            var test = AppPaths.TestDataRoot is not null;
            if (test)
            {
                var index = Array.IndexOf(_args, "--test-port");
                if (index >= 0 && index + 1 < _args.Length && int.TryParse(_args[index + 1], out var port) && port is >= 1024 and <= 65535)
                    options.AdditionalBrowserArguments = "--remote-debugging-address=127.0.0.1 --remote-debugging-port=" + port;
            }
            StartupDiagnostics.Step("Initialisation du moteur WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(runtime,
                Path.Combine(AppPaths.DataRoot, "WebView2"), options).WaitAsync(TimeSpan.FromSeconds(60));
            if (_closing || _closed) return;
            await _web.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(60));
            if (_closing || _closed) return;
            var core = _web.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false; core.Settings.AreDevToolsEnabled = test;
            core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false; core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsWebMessageEnabled = true; core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsReputationCheckingRequired = false;
#if !GLPI_PILOT_RUST
            core.SetVirtualHostNameToFolderMapping(WebHost, root, CoreWebView2HostResourceAccessKind.Deny);
#endif
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (IsLocal(e.Request.Uri))
                {
#if GLPI_PILOT_RUST
                    e.Response = RustContent.Response(environment, e.Request);
#endif
                    return;
                }
                if (e.ResourceContext == CoreWebView2WebResourceContext.Image && e.Request.Method == "GET"
                    && _application.AllowsMapTileRequest(e.Request.Uri))
                {
                    // Only visible OSM raster tiles use the network. Keep WebView's HTTP cache,
                    // origin referrer and normal conditional requests; never prefetch a region.
                    e.Request.Headers.SetHeader("User-Agent", core.Settings.UserAgent
                        + " GLPI-Pilot/" + AppPaths.ApplicationVersion + " (+https://github.com/M4D135/GLPI-Pilot)");
                    return;
                }
                e.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!IsLocal(e.Uri)) e.Cancel = true;
                else Interlocked.Increment(ref _desktopSession);
            };
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
            core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
            core.WebMessageReceived += (_, e) =>
            {
                if (_closing || _displayFailed || !IsLocal(e.Source)) return;
#if GLPI_PILOT_RUST
                _bridge.ReceiveLocal(e.Source, e.WebMessageAsJson);
#else
                _bridge.Receive(e.WebMessageAsJson);
#endif
            };
            core.NavigationCompleted += (_, e) => { _navigated = e.IsSuccess; if (!e.IsSuccess) ReportError(new IOException("Chargement de l’interface interrompu : " + e.WebErrorStatus)); };
            core.ProcessFailed += (_, e) => ProcessFailed(e.ProcessFailedKind, e.Reason, e.ExitCode);
            _web.ZoomFactor = _application.Settings.InterfaceZoomPercent / 100d;
            StartupDiagnostics.Step("Chargement des modules de l’interface locale");
            core.Navigate("https://" + WebHost + "/index.html");
            _timer.Start();
            _ = MonitorReadyAsync();
        }
        catch (Exception) when (_closing || _closed) { }
        catch (Exception error) { ExitCode = 1; Program.ReportStartupFailure(error); Close(); }
    }

    private static bool EvergreenInstalled()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or FileNotFoundException or DllNotFoundException) { return false; }
    }

    // Installs the Socle WebView2 ZIP as the webview2-fixed component (kept outside wad, so updates never remove it).
    private string? InstallSocleWebView2()
    {
        if (MessageBox.Show(this, "Aucun moteur WebView2 n’est installé sur ce poste.\n\n"
                + PackComponents.SocleSourceInstructions + ". Choisir ce ZIP maintenant ?", "GLPI-AIPilot · moteur WebView2", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return null;
        using var dialog = new OpenFileDialog { Title = "ZIP WebView2 du Socle", Filter = "ZIP WebView2 du Socle|Socle_WebView2-*_Windows-x64.zip|ZIP|*.zip" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        var installed = PackComponents.Install(dialog.FileName, "");
        StartupDiagnostics.Step("Runtime WebView2 du Socle installé : " + installed.Version);
        return PackComponents.InstalledRootContaining(PackComponents.WebView2Fixed, Path.Combine("runtime", "webview2")) is { } root ? Path.Combine(root, "runtime", "webview2") : null;
    }

    private void BrowserLaunchPresentationChanged(bool starting)
    {
        var revision = Interlocked.Increment(ref _browserLaunchRevision);
        try
        {
            // The browser starts on a worker thread. Briefly protect the already
            // active application until CDP has minimized its dedicated window.
            // Never activate GLPI-AIPilot over another application or hold this
            // shield throughout collection, an application switch or a user-operated SSO challenge.
            UiAsync(() =>
            {
                if (revision != Interlocked.Read(ref _browserLaunchRevision) || _closing || _displayFailed) return true;
                if (!starting) { ReleaseBrowserLaunchShield(); return true; }
                if (!Visible || WindowState == FormWindowState.Minimized || GetForegroundWindow() != Handle) return true;
                if (!_browserLaunchShield) { _browserLaunchWasTopMost = TopMost; _browserLaunchShield = true; TopMost = true; }
                _browserLaunchTimer.Start(); return true;
            }).WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException or ObjectDisposedException)
        { /* Window presentation must never block or replay the collection. */ }
    }

    private void ReleaseBrowserLaunchShield()
    {
        _browserLaunchTimer.Stop();
        if (!_browserLaunchShield) return;
        _browserLaunchShield = false;
        if (!IsDisposed) TopMost = _browserLaunchWasTopMost;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    private async Task MonitorReadyAsync()
    {
        try { await Task.Delay(TimeSpan.FromSeconds(60), _lifetime.Token); if (!_ready && !_closing) { ExitCode = 1; Program.ReportStartupFailure(new TimeoutException("L’interface n’a pas confirmé son premier affichage.")); Close(); } }
        catch (OperationCanceledException) { }
    }
    internal static bool IsLocal(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == WebHost && uri.IsDefaultPort && uri.UserInfo.Length == 0;
    private async Task<object?> ExecuteAsync(string op, JsonElement args, CancellationToken ct)
    {
        switch (op)
        {
            case "app.ready":
                return await UiAsync(() =>
                {
                    if (_displayFailed || !_bootstrapped || !_navigated) throw new InvalidOperationException("L’interface n’est pas encore initialisée.");
                    if (!_ready)
                    {
                        _ready = true; StartupDiagnostics.MarkReady();
                        if (_backupPrepared) try { StartupBackupService.MarkReady(AppPaths.DataRoot, AppPaths.ApplicationVersion); } catch (Exception error) { AppPaths.AppendLog("Repère de version : " + AppPaths.SafeError(error)); }
                        UpdateService.AcknowledgeStartup();
                    }
                    return (object?)new { ready = true, engine = _web.CoreWebView2.Environment.BrowserVersionString };
                });
            case "app.closeReady":
                var closingToken = args.GetProperty("token").GetString(); var allow = args.GetProperty("allow").GetBoolean();
                return await UiAsync(() =>
                {
                    if (!_closeHandshake.TryReply(closingToken, allow)) throw new InvalidOperationException("Cette demande de fermeture a expiré.");
                    if (allow) BeginInvoke(Close);
                    return (object?)new { closing = allow };
                });
            case "host.screens": return await UiAsync(() => (object?)Screen.AllScreens.Select(s => new { id = s.DeviceName, primary = s.Primary, width = s.WorkingArea.Width, height = s.WorkingArea.Height }).ToArray());
            case "host.screen":
                var id = args.GetProperty("id").GetString();
                return await UiAsync(() => { var screen = Screen.AllScreens.SingleOrDefault(s => s.DeviceName == id) ?? throw new InvalidDataException("Écran indisponible."); WindowState = FormWindowState.Normal; Bounds = Fit(Bounds, screen.WorkingArea); _placementChanged = true; return (object?)new { moved = true }; });
            case "host.editor": _application.EditorOpen = args.GetProperty("open").GetBoolean(); return new { updated = true };
            case "host.assist":
                return await UiAsync(() => AssistLocalDesktop(args, ct));
            default:
                var result = await _application.ExecuteAsync(op, args, ct).ConfigureAwait(false);
                if (op == "app.bootstrap") _bootstrapped = true;
                return result;
        }
    }
    private LocalDesktopResult AssistLocalDesktop(JsonElement args, CancellationToken ct)
    {
        // A modal dialog runs a nested message loop. Do not let another request open a second dialog.
        if (_assisting) return new(false, "Une confirmation Windows est déjà en cours.");
        LocalDesktopAccess? Access()
        {
            if (!_ready || !_navigated || _displayFailed || _closing || _closed || _closeHandshake.Ready || _lifetime.IsCancellationRequested
                || IsDisposed || !IsHandleCreated || !Visible || WindowState == FormWindowState.Minimized
                || GetForegroundWindow() != Handle || _web.CoreWebView2 is not { } core || !IsLocal(core.Source)) return null;
            return _application.ReadLocalDesktopAccess(Interlocked.Read(ref _desktopSession));
        }
        _assisting = true;
        try { return LocalDesktopCommand.Run(args, ct, Access, command => LocalDesktop.Confirm(this, command), LocalDesktop.Execute); }
        finally { _assisting = false; }
    }
    private void Publish(string name, object? data)
    {
        _bridge?.Publish(name, data);
        if (name == "settings.changed" && !_displayFailed) _ = UiAsync(() => { if (!_closing && !_displayFailed && _web.CoreWebView2 is not null) _web.ZoomFactor = _application.Settings.InterfaceZoomPercent / 100d; return true; });
    }
    private void Post(string json)
    {
        if (_closing || _displayFailed || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (_closing || _displayFailed || _web.CoreWebView2 is null) return;
                try { _web.CoreWebView2.PostWebMessageAsJson(json); }
                catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
                { DisplayFailed("Le moteur d’affichage ne répond plus aux messages de l’application.", error); }
            });
        }
        catch (InvalidOperationException) when (_closing || IsDisposed) { }
    }
    private Task<T> UiAsync<T>(Func<T> action)
    {
        if (_closed || IsDisposed || _messageLoop.IsCancellationRequested) return Task.FromException<T>(new ObjectDisposedException(nameof(MainForm)));
        if (!InvokeRequired) { try { return Task.FromResult(action()); } catch (Exception error) { return Task.FromException<T>(error); } }
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { BeginInvoke(() => { try { completion.TrySetResult(action()); } catch (Exception error) { completion.TrySetException(error); } }); }
        catch (Exception error) { completion.TrySetException(error); }
        return completion.Task.WaitAsync(_messageLoop.Token);
    }
    private async Task<T> UiTaskAsync<T>(Func<Task<T>> action)
    {
        var pending = await UiAsync(action).ConfigureAwait(false);
        return await pending.WaitAsync(_messageLoop.Token).ConfigureAwait(false);
    }
    public Task<string?> OpenFileAsync(string title, string filter) => UiAsync(() => { using var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true, Multiselect = false }; return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null; });
    public Task<string[]> OpenFilesAsync(string title, string filter) => UiAsync(() => { using var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true, Multiselect = true }; return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileNames : []; });
    public Task<string?> SaveFileAsync(string title, string filter, string suggestedName) => UiAsync(() => { using var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = Path.GetFileName(suggestedName), AddExtension = true, OverwritePrompt = true, InitialDirectory = _application.Settings.ExportFolder }; return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null; });
    public Task<string?> PickFolderAsync(string title) => UiAsync(() => { using var dialog = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true }; return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null; });
    public async Task SetClipboardAsync(string text) => await UiAsync(() => { Clipboard.SetText(text); return true; });
    public Task<(string? File, string? Text)> ReadRelaisClipboardAsync() => UiAsync<(string? File, string? Text)>(() =>
    {
        // A web message alone cannot grant access to the Windows clipboard.
        if (_application.SessionLocked || MessageBox.Show(this,
            "Joindre le fichier ou le texte actuellement copié à l’outil de fichiers de l’Assistant ?",
            "Coller depuis Windows", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
            != DialogResult.OK || _application.SessionLocked) return (null, null);
        if (Clipboard.ContainsFileDropList())
        {
            var paths = Clipboard.GetFileDropList();
            if (paths.Count != 1 || string.IsNullOrEmpty(paths[0]))
                throw new InvalidDataException("Copiez un seul fichier à la fois.");
            return (paths[0], null);
        }
        return (null, Clipboard.GetText(TextDataFormat.UnicodeText));
    });
    public Task ShowRelaisFolderAsync(string directory) => UiAsync(() =>
    {
        if (_application.SessionLocked || !Directory.Exists(directory)) throw new IOException("Dossier inaccessible.");
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { UseShellExecute = false };
        start.ArgumentList.Add(directory);
        using var explorer = Process.Start(start);
        return true;
    });
    public Task OpenExternalAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0) throw new InvalidDataException("Lien externe invalide.");
        return UiAsync(() => { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); return true; });
    }
    public async Task CloseAsync() => await UiAsync(() => { BeginInvoke(Close); return true; });
    public Task<byte[]> CapturePngAsync() => UiTaskAsync(async () => { using var image = new MemoryStream(); await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image); return image.ToArray(); });
    public async Task PrintPdfAsync(string path) => await UiTaskAsync(async () =>
    {
        var settings = _web.CoreWebView2.Environment.CreatePrintSettings(); settings.ShouldPrintBackgrounds = true;
        // A meeting selection is a separate print composition. Match its CSS page
        // size explicitly: WebView2 otherwise defaults to US Letter portrait.
        if (await _web.CoreWebView2.ExecuteScriptAsync("document.body.classList.contains('presentation-exporting') && !!document.querySelector('[data-presentation-export]')") == "true")
        {
            settings.Orientation = CoreWebView2PrintOrientation.Landscape;
            var slides = await _web.CoreWebView2.ExecuteScriptAsync("!!document.querySelector('[data-presentation-export][data-presentation-layout=slides]')") == "true";
            settings.PageWidth = (slides ? 180d : 210d) / 25.4; settings.PageHeight = (slides ? 320d : 297d) / 25.4;
            settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = slides ? 0 : 12d / 25.4;
            settings.ShouldPrintHeaderAndFooter = false;
        }
        if (!await _web.CoreWebView2.PrintToPdfAsync(path, settings)) throw new IOException("Le document PDF n’a pas été créé."); return true;
    });
    public Task<bool> NotifyAsync(string title, string message) => UiTaskAsync(async () =>
    {
        if (!NotificationPolicy.CanNotify()) return false;
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler handler = (_, _) => shown.TrySetResult(true);
        _notification.BalloonTipShown += handler;
        try { _notification.Visible = true; _notification.ShowBalloonTip(5000, title[..Math.Min(title.Length, 63)], message[..Math.Min(message.Length, 255)], ToolTipIcon.Info); return await shown.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { return false; }
        finally { _notification.BalloonTipShown -= handler; }
    });
    public void ActivateExisting()
    {
        if (IsDisposed || !IsHandleCreated) return;
        _ = UiAsync(() => { Show(); if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); return true; });
    }
    public void ReportError(Exception error)
    {
        AppPaths.AppendLog("Affichage : " + AppPaths.SafeError(error));
        if (!_ready) { ExitCode = 1; Program.ReportStartupFailure(error); Close(); }
        else if (!_displayFailed) _bridge.Publish("app.error", new { message = AppPaths.SafeError(error) });
    }
    private void ProcessFailed(CoreWebView2ProcessFailedKind kind, CoreWebView2ProcessFailedReason reason, int exitCode)
    {
        if (_closing || _closed) return;
        var detail = kind + " · " + reason + " · code " + exitCode;
        AppPaths.AppendLog("Incident du moteur d’affichage : " + detail);
        if (_displayFailed) return;
        if (kind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            DisplayFailed("Le moteur d’affichage s’est arrêté.", new IOException(detail));
    }
    private void DisplayFailed(string message, Exception error)
    {
        if (_closing || _closed || _displayFailed) return;
        _displayFailed = true; _navigated = false; _bootstrapped = false;
        _closeHandshake.Reset();
        AppPaths.AppendLog("Affichage interrompu : " + AppPaths.SafeError(error));
        if (!_ready) { ExitCode = 1; Program.ReportStartupFailure(error); Close(); return; }

        // A failed renderer cannot display an error or acknowledge the draft
        // handshake. Keep a native escape route; never replay a business action.
        _web.Visible = false;
        Text = "GLPI-AIPilot — affichage interrompu";
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28), ColumnCount = 1, RowCount = 4,
            BackColor = SystemColors.Window, ForeColor = SystemColors.WindowText, AccessibleName = "Affichage interrompu" };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label { AutoSize = true, Text = message, Margin = new Padding(0, 0, 0, 20) }, 0, 0);
        panel.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "Les brouillons dont la sauvegarde n’a pas été confirmée peuvent être perdus.\n\nFermez GLPI-AIPilot puis relancez-le. Le diagnostic est conservé dans le journal de l’application.", Margin = new Padding(0, 0, 0, 20) }, 0, 1);
        var status = new Label { AutoSize = true, Text = "Arrêt des traitements en cours…", Margin = new Padding(0, 0, 0, 20) };
        panel.Controls.Add(status, 0, 2);
        var close = new Button { AutoSize = true, Text = "Fermer l’application", Padding = new Padding(12, 6, 12, 6) };
        close.Click += (_, _) => Close(); panel.Controls.Add(close, 0, 3);
        Controls.Add(panel); panel.BringToFront(); AcceptButton = close; CancelButton = close; close.Focus();
        _ = StopAfterDisplayFailureAsync(status);
    }
    private async Task StopAfterDisplayFailureAsync(Label status)
    {
        try
        {
            await ShutdownAsync();
            if (!_closed && !status.IsDisposed) status.Text = "Traitements arrêtés. Fermeture de l’application disponible.";
        }
        catch (Exception error)
        {
            AppPaths.AppendLog("Arrêt après interruption de l’affichage : " + AppPaths.SafeError(error));
            if (!_closed && !status.IsDisposed) status.Text = "L’arrêt a rencontré une erreur. Consultez le journal après avoir fermé l’application.";
        }
    }
    private Task ShutdownAsync()
    {
        if (_shutdown is not null) return _shutdown;
        Interlocked.Increment(ref _browserLaunchRevision);
        _application.Browser.BackgroundLaunchStateChanged -= BrowserLaunchPresentationChanged;
        ReleaseBrowserLaunchShield();
        _timer.Stop(); _lifetime.Cancel();
        SystemEvents.SessionSwitch -= SessionChanged; SystemEvents.PowerModeChanged -= PowerChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
        // Service cleanup must also complete when the WinForms message loop has already exited.
        return _shutdown = Task.Run(StopServicesAsync);
    }
    private async Task StopServicesAsync()
    {
        try { await _bridge.DisposeAsync(); }
        finally { await _application.DisposeAsync(); }
    }
    internal void AfterMessageLoop()
    {
        if (_closed) return;
        // An exception or WM_QUIT can bypass FormClosing. No queued UI callback can run now.
        _closing = true;
        _messageLoop.Cancel();
        try { ShutdownAsync().GetAwaiter().GetResult(); }
        catch (Exception error) { AppPaths.AppendLog("Arrêt de l’hôte Windows : " + AppPaths.SafeError(error)); }
        finally { ReleaseWindowResources(); }
    }
    private void ReleaseWindowResources()
    {
        _closed = true;
        _notification.Dispose(); _timer.Dispose(); _browserLaunchTimer.Dispose();
        _web.Dispose(); _lifetime.Dispose(); _messageLoop.Dispose();
    }
    private void RestorePlacement()
    {
        var preferences = _application.Settings.Interface; var values = preferences.WindowPixelBounds;
        var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == preferences.PreferredMonitor) ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
        if (values.Length == 4)
        {
            var bounds = new Rectangle((int)values[0], (int)values[1], (int)values[2], (int)values[3]);
            screen = Screen.AllScreens.FirstOrDefault(s => s.WorkingArea.IntersectsWith(bounds)) ?? screen;
            StartPosition = FormStartPosition.Manual; Bounds = Fit(bounds, screen.WorkingArea);
        }
        if (values.Length != 4) Size = Fit(Bounds, screen.WorkingArea).Size;
        if (preferences.WindowMaximized) WindowState = FormWindowState.Maximized;
    }
    private static Rectangle Fit(Rectangle bounds, Rectangle area)
    {
        var width = Math.Min(Math.Max(800, bounds.Width), area.Width); var height = Math.Min(Math.Max(560, bounds.Height), area.Height);
        return new Rectangle(Math.Clamp(bounds.X, area.Left, area.Right - width), Math.Clamp(bounds.Y, area.Top, area.Bottom - height), width, height);
    }
    private void SessionChanged(object sender, SessionSwitchEventArgs e)
    {
        Interlocked.Increment(ref _desktopSession);
        _application.SessionLocked = e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect;
    }
    // A collection in progress pauses when the computer goes to sleep, and is resumed once when it wakes.
    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _application.PauseLibraryCollectionForSleep();
        else if (e.Mode == PowerModes.Resume) { _application.ResumeAutomaticSchedule(); _application.ResumeLibraryCollectionAfterSleep(); }
    }
    private void NetworkChanged(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e) { if (e.IsAvailable) _application.ResumeAutomaticSchedule(); }
    private async Task WatchCloseHandshakeAsync(string token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), _lifetime.Token);
            if (_closeHandshake.MarkDelayed(token))
            {
                AppPaths.AppendLog("Fermeture différée : la sauvegarde des brouillons n’a pas confirmé sa fin.");
                _bridge.Publish("app.closeDelayed", new { token });
            }
        }
        catch (OperationCanceledException) { }
    }
    private async void ClosingAsync(object? sender, FormClosingEventArgs e)
    {
        if (_closed) return; e.Cancel = true; if (_closing) return;
        if (!_displayFailed && !_closeHandshake.Ready && _ready && _web.CoreWebView2 is not null)
        {
            var token = _closeHandshake.Request();
            if (token is null) return;
            _bridge.Publish("app.beforeClose", new { token });
            _ = WatchCloseHandshakeAsync(token); return;
        }
        _closing = true;
        try
        {
            await ShutdownAsync();
            if (_ready && _placementChanged)
            {
                var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                var preferences = _application.Settings.Interface;
                preferences.WindowPixelBounds = new double[] { bounds.X, bounds.Y, bounds.Width, bounds.Height };
                preferences.WindowMaximized = WindowState == FormWindowState.Maximized;
                preferences.PreferredMonitor = Screen.FromRectangle(bounds).DeviceName;
                _application.Settings.Save();
            }
        }
        catch (Exception error) { AppPaths.AppendLog("Fermeture : " + AppPaths.SafeError(error)); }
        finally { ReleaseWindowResources(); Close(); }
    }
}
