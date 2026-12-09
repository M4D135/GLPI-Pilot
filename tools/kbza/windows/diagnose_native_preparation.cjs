/* Diagnose the production bootstrap in a real, isolated Windows host.
 * This is not a release-pack qualification and never emits its success receipt.
 * The ordinary 180-second observation remains decisive; a late snapshot is
 * retained only to explain a failure, never to turn it into a pass.
 */
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const net = require('node:net');
const crypto = require('node:crypto');
const { spawn, spawnSync } = require('node:child_process');
const { once } = require('node:events');
const { performance } = require('node:perf_hooks');

const [executableArgument, evidenceArgument] = process.argv.slice(2);
if (process.platform !== 'win32' || !executableArgument || !evidenceArgument || process.argv.length !== 4)
  throw new Error('Windows only: diagnose_native_preparation.cjs EXE EVIDENCE_DIRECTORY');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE);
const sourceExecutable = path.resolve(executableArgument);
const evidence = path.resolve(evidenceArgument);
const owner = crypto.randomUUID().replaceAll('-', '');
const fixture = path.join(os.tmpdir(), 'GLPI-Pilot-Checks-Native-' + owner);
const installation = path.join(fixture, 'pack');
const profile = path.join(fixture, 'GLPI-Pilot-Checks-State');
const report = { schema: 'glpi-kbza-native-preparation-diagnostic/1',
  sourceCommit: process.env.GLPI_SOURCE_COMMIT || '', syntheticOnly: true,
  releasePackQualified: false, observationSeconds: 180, passed: false,
  samples: [], events: [], cleanup: false };
fs.mkdirSync(evidence, { recursive: true });
const log = (kind, value) => {
  const record = { utc: new Date().toISOString(), kind, ...value };
  fs.appendFileSync(path.join(evidence, 'preparation.jsonl'), JSON.stringify(record) + '\n');
  console.log(JSON.stringify(record));
};
const delay = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));
const bounded = (promise, milliseconds) => {
  let timer;
  return Promise.race([promise, new Promise((_, reject) => {
    timer = setTimeout(() => reject(new Error('Diagnostic operation deadline reached.')), milliseconds);
  })]).finally(() => clearTimeout(timer));
};
async function unusedPort() {
  const server = net.createServer();
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const port = server.address().port;
  await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()));
  return port;
}
async function call(page, operation, args, milliseconds = 20000) {
  return bounded(page.evaluate(async ({ operation, args, milliseconds }) => {
    const { api } = await import('/js/bridge.js');
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), milliseconds);
    try { return await api.call(operation, args, { signal: controller.signal }); }
    finally { clearTimeout(timer); }
  }, { operation, args, milliseconds }), milliseconds + 1000);
}

(async () => {
  let child, browser, page, exited, exitObserved = false, originalFailure;
  try {
    if (!fs.statSync(sourceExecutable).isFile()) throw new Error('The diagnostic host is absent.');
    fs.mkdirSync(fixture);
    fs.writeFileSync(path.join(fixture, 'fixture-owner.txt'), owner);
    fs.mkdirSync(profile);
    const copying = performance.now();
    log('fixture-copy', { state: 'started' });
    fs.cpSync(path.dirname(sourceExecutable), installation, { recursive: true, errorOnExist: true, force: false });
    log('fixture-copy', { state: 'finished', elapsedMs: Math.round(performance.now() - copying) });
    const executable = path.join(installation, path.basename(sourceExecutable));
    report.executableSha256 = crypto.createHash('sha256').update(fs.readFileSync(executable)).digest('hex');
    report.storage = { temporaryVolume: path.parse(fixture).root, profilePathCharacters: profile.length,
      runtimePathCharacters: path.join(profile, 'kbza-runtime', '0'.repeat(64)).length };
    fs.writeFileSync(path.join(profile, 'settings.json'), JSON.stringify({
      PortalUrl: 'https://glpi.example.invalid/front/ticket.php', Theme: 'dark', InterfaceZoomPercent: 100,
      Interface: { OnboardingCompleted: true },
      Automation: { CollectOnStartup: false, ScheduledExtraction: false, ResumeAfterReconnect: false },
      History: { RestoreLastOnStartup: false }
    }));
    const port = await unusedPort();
    const endpoint = 'http://127.0.0.1:' + port;
    child = spawn(executable, ['--test-port', String(port)], { cwd: installation, windowsHide: false,
      env: { ...process.env, GLPI_PILOT_TEST_MODE: '1', GLPI_PILOT_TEST_ROOT: profile,
        DOTNET_BUNDLE_EXTRACT_BASE_DIR: path.join(fixture, 'bundle') }, stdio: 'ignore' });
    exited = new Promise((resolve, reject) => {
      child.once('error', reject);
      child.once('exit', (code, signal) => { exitObserved = true; resolve({ code, signal }); });
    });
    // Observe rejection even if startup fails before the final close.
    exited.catch(() => {});
    log('host-start', { processId: child.pid });
    const started = performance.now();
    while (true) {
      if (exitObserved) throw new Error('The host exited before its local debugging endpoint.');
      if (performance.now() - started > 90000) throw new Error('The local debugging endpoint did not become ready.');
      try {
        const response = await fetch(endpoint + '/json/version', { signal: AbortSignal.timeout(2000) });
        if (response.ok) break;
      } catch { /* The process is still starting. */ }
      await delay(200);
    }
    browser = await chromium.connectOverCDP(endpoint, { timeout: 15000 });
    const pageStarted = performance.now();
    while (!(page = browser.contexts().flatMap(context => context.pages()).find(item => item.url().startsWith('https://glpi-pilot.local/')))) {
      if (performance.now() - pageStarted > 60000) throw new Error('The native application page is absent.');
      await delay(100);
    }
    await page.locator('body[data-ready=true]').waitFor({ timeout: 60000 });
    log('host-ready', { elapsedMs: Math.round(performance.now() - started) });
    const session = await call(page, 'session.get', {});
    if (session.profile?.active !== 'tech' || session.simulation !== false || session.testMode !== false)
      throw new Error('The diagnostic requires the normal Technician profile.');
    await page.evaluate(async () => {
      const { api } = await import('/js/bridge.js');
      window.__kbzaPreparationDiagnostic = [];
      api.on('relais.kbza.ready', value => window.__kbzaPreparationDiagnostic.push({
        utc: new Date().toISOString(), ready: value?.ready === true
      }));
    });
    const before = await call(page, 'relais.kbza.status', { diagnostic: true, retry: true });
    if (before.diagnostic?.taskState !== 'idle' || before.diagnostic?.preparation?.state !== 'idle')
      throw new Error('The read-only diagnostic unexpectedly prepared the runtime.');
    const observing = performance.now();
    const first = await call(page, 'relais.kbza.status', { source: 'cache', installation: 'poste-local' }, 20000);
    log('initial-status', { state: first.state, installed: first.installed, available: first.available, diagnostic: first.diagnostic });
    while (performance.now() - observing < 200000) {
      const remaining = Math.floor(200000 - (performance.now() - observing));
      if (remaining <= 1000 || page.isClosed() || exitObserved) break;
      let status;
      try {
        status = await call(page, 'relais.kbza.status', { source: 'cache', installation: 'poste-local', diagnostic: true },
          Math.min(20000, remaining - 1000));
      } catch (error) {
        // A busy bridge is an unavailable observation, not a bootstrap verdict.
        // Keep the same 180-second acceptance window and 200-second evidence cap.
        log('observation-unavailable', { operation: 'status', elapsedMs: Math.round(performance.now() - observing), errorType: error.name });
        await delay(100);
        continue;
      }
      const elapsedMs = Math.round(performance.now() - observing);
      const sample = { elapsedMs, diagnostic: status.diagnostic };
      report.samples.push(sample); log('preparation', sample);
      const diagnostic = status.diagnostic;
      if (['failed', 'timeout', 'cancelled'].includes(diagnostic?.taskState)) break;
      if (diagnostic?.taskState === 'ready' && diagnostic.taskStatus === 'RanToCompletion') {
        const eventRemaining = Math.floor(200000 - (performance.now() - observing));
        if (eventRemaining <= 0) break;
        try {
          report.events = await bounded(page.evaluate(() => window.__kbzaPreparationDiagnostic || []), Math.min(20000, eventRemaining));
        } catch (error) {
          log('observation-unavailable', { operation: 'ready-event', elapsedMs: Math.round(performance.now() - observing), errorType: error.name });
          await delay(100);
          continue;
        }
        if (!report.events.some(event => event.ready === true)) { await delay(100); continue; }
        report.readyObservedMs = Math.round(performance.now() - observing);
        report.passed = diagnostic.runtimeReady === true && diagnostic.taskState === 'ready'
          && report.readyObservedMs <= 180000 && diagnostic.preparation?.state === 'ready'
          && diagnostic.preparation.elapsedMs <= 180000;
        break;
      }
      await delay(2000);
    }
    report.observedReadyEvent = report.events.some(event => event.ready === true);
    report.passed &&= report.observedReadyEvent;
    if (!report.passed) throw new Error('The production bootstrap was not confirmed inside the original observation window.');
  } catch (error) {
    originalFailure = error;
    report.failureType = error.name;
    report.failure = error.message;
    if (page && !page.isClosed()) {
      try {
        report.finalDiagnostic = (await call(page, 'relais.kbza.status', { diagnostic: true }, 2000)).diagnostic;
        report.events = await bounded(page.evaluate(() => window.__kbzaPreparationDiagnostic || []), 2000);
      } catch (diagnosticError) { report.diagnosticFailureType = diagnosticError.name; }
    }
  } finally {
    const bootstrapPassed = report.passed;
    report.bootstrapPassed = bootstrapPassed;
    report.passed = false;
    report.cleanupSteps = [];
    const cleanupStep = (step, result) => {
      report.cleanupSteps.push({ step, ...result });
      fs.writeFileSync(path.join(evidence, 'preparation.json'), JSON.stringify(report, null, 2) + '\n');
      log('cleanup', { step, ...result });
    };
    let processStopped = !child?.pid, processTreeConfirmed = true;
    let browserDisconnected = !browser, logsSaved = false, fixtureRemoved = false;
    try {
      if (child?.pid && !exitObserved) {
        // Ask this isolated host to close before forcing its own process tree.
        if (page && !page.isClosed()) {
          try { await call(page, 'app.close', {}, 5000); }
          catch (error) { cleanupStep('close-request', { errorType: error.name }); }
        }
        try { await bounded(exited, 25000); }
        catch (error) { cleanupStep('graceful-exit', { errorType: error.name }); }
      }
      if (child?.pid && !exitObserved && child.exitCode === null) {
        const killing = performance.now();
        const killed = spawnSync('taskkill.exe', ['/PID', String(child.pid), '/T', '/F'], { windowsHide: true, timeout: 15000 });
        processTreeConfirmed = !killed.error && killed.status === 0;
        cleanupStep('forced-exit', { processId: child.pid, status: killed.status, signal: killed.signal,
          errorType: killed.error?.name || '', errorCode: killed.error?.code || '',
          durationMs: Math.round(performance.now() - killing),
          stderr: String(killed.stderr || '').slice(0,1000) });
        // spawnSync delays the exit callback. Observe it before classifying the
        // process as still alive; a nonzero taskkill alone is not that proof.
        await delay(0);
        try { await bounded(exited, 3000); } catch { }
      }
      processStopped = !child?.pid || exitObserved || child.exitCode !== null;
      cleanupStep('process', { stopped: processStopped, treeConfirmed: processTreeConfirmed,
        exitCode: child?.exitCode ?? null, signal: child?.signalCode ?? null });
    } catch (error) { cleanupStep('process', { stopped: false, errorType: error.name, errorCode: error.code || '' }); }
    // Every following step runs even if stopping the owned process failed.
    try {
      if (browser) await bounded(browser.close(), 5000);
      browserDisconnected = !browser || !browser.isConnected();
      cleanupStep('browser', { disconnected: browserDisconnected });
    } catch (error) {
      browserDisconnected = !browser || !browser.isConnected();
      cleanupStep('browser', { disconnected: browserDisconnected, errorType: error.name });
    }
    try {
      const logs = path.join(profile, 'Logs');
      if (fs.existsSync(logs)) {
        for (const name of fs.readdirSync(logs).filter(name => name.endsWith('.log')))
          fs.copyFileSync(path.join(logs, name), path.join(evidence, name));
      }
      logsSaved = true;
      cleanupStep('logs', { saved: true });
    } catch (error) { cleanupStep('logs', { saved: false, errorType: error.name, errorCode: error.code || '' }); }
    try {
      if (!processStopped || !processTreeConfirmed) throw new Error('The owned process tree has not been confirmed stopped.');
      if (fs.existsSync(fixture)) {
        if (fs.lstatSync(fixture).isSymbolicLink() || fs.readFileSync(path.join(fixture, 'fixture-owner.txt'), 'utf8') !== owner)
          throw new Error('The diagnostic fixture owner marker changed.');
        fs.rmSync(fixture, { recursive: true, maxRetries: 10, retryDelay: 100 });
      }
      fixtureRemoved = true;
      cleanupStep('fixture', { removed: true });
    } catch (error) { cleanupStep('fixture', { removed: false, errorType: error.name, errorCode: error.code || '', message: error.message }); }
    report.cleanup = processStopped && processTreeConfirmed && browserDisconnected && logsSaved && fixtureRemoved;
    report.passed = bootstrapPassed && report.cleanup && !originalFailure;
    fs.writeFileSync(path.join(evidence, 'preparation.json'), JSON.stringify(report, null, 2) + '\n');
    log('diagnostic-result', { passed: report.passed, cleanup: report.cleanup, releasePackQualified: false });
    // A timed-out CDP close can still own sockets. The durable receipt is already
    // written; terminate this driver only, with failure if cleanup is incomplete.
    try { await bounded(new Promise(resolve => process.stdout.write('', resolve)), 2000); } catch { }
    process.exit(report.passed ? 0 : 1);
  }
})();
