'use strict';
const fs = require('node:fs'), path = require('node:path'), assert = require('node:assert/strict');
const project = path.resolve(__dirname, '../..');
// Another copy of web/ can be served to show that a check fails without its correction.
const web = path.resolve(process.env.GLPI_TEST_WEB || path.join(project, 'web'));
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || require.resolve('playwright', { paths: [path.join(project, 'tests/DomChecks')] }));
const install = require('./host.cjs');
const types = { '.js': 'text/javascript', '.css': 'text/css', '.html': 'text/html; charset=utf-8', '.png': 'image/png' };
const suites = ['identity', 'search', 'drafts', 'refresh', 'send', 'reach'].filter(name => fs.existsSync(path.join(__dirname, name + '.cjs')));

(async () => {
 const browser = await chromium.launch({ headless: true, executablePath: process.env.GLPI_TEST_CHROMIUM, args: ['--no-sandbox', '--disable-dev-shm-usage'] });
 const output = process.env.GLPI_TEST_SCREENSHOTS || path.join(project, 'artifacts/ticket-work'); fs.mkdirSync(output, { recursive: true });
 let passed = 0, failed = 0;
 const check = async (name, run, options = {}) => {
  if (process.argv[2] && !name.toLowerCase().includes(process.argv[2].toLowerCase())) return;
  const context = await browser.newContext({ viewport: options.viewport || { width: 1440, height: 900 }, locale: 'fr-FR', timezoneId: 'Europe/Paris' });
  const page = await context.newPage(), errors = []; page.setDefaultTimeout(6000); page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', async route => {
   const url = new URL(route.request().url());
   if (url.origin !== 'https://tickets.example') return route.abort();
   const file = path.resolve(web, url.pathname === '/' ? 'index.html' : url.pathname.replace(/^\/(web\/)?/, ''));
   if (!file.startsWith(web + path.sep) || !fs.existsSync(file)) return route.fulfill({ status: 404, body: '' });
   let body = fs.readFileSync(file);
   if (url.pathname === '/') body = body.toString().replaceAll('href="css/', 'href="/web/css/').replaceAll('href="vendor/', 'href="/web/vendor/').replace('src="vendor/', 'src="/web/vendor/')
    .replace('<script type="module" src="js/app.js"></script>', '').replace(/<div id="app"[^>]*>[^<]*<\/div>/, '<main id="root"></main>');
   return route.fulfill({ body, contentType: types[path.extname(file)] || 'application/octet-stream' });
  });
  try {
   await page.goto('https://tickets.example/'); await page.evaluate(() => { window.importProduction = name => import(name); });
   await install(page, options);
   await run(page, name => page.screenshot({ path: path.join(output, name + '.png'), animations: 'disabled' }));
   assert.deepEqual(errors, [], 'no unhandled error'); assert.deepEqual(await page.evaluate(() => host.unexpected), [], 'no unexpected operation');
   passed++; console.log('PASS ' + name);
  } catch (error) { failed++; console.log('FAIL ' + name + ': ' + String(error.message).split('\n').slice(0, 3).join(' ')); await page.screenshot({ path: path.join(output, 'failure-' + failed + '.png') }).catch(() => {}); }
  finally { await context.close(); }
 };
 const steps = {
  list: async page => { await page.evaluate(() => host.emit('app.navigate', { page: 'records' })); await page.locator('.tickets-record-grid tbody tr').first().waitFor(); },
  open: async (page, number) => { await page.locator('tbody tr', { hasText: '#' + number }).getByRole('button', { name: 'Ouvrir', exact: true }).click(); },
  shown: page => page.locator('.work-ticket-heading h2').evaluateAll(nodes => nodes.filter(node => node.getClientRects().length).map(node => node.textContent)),
  notices: page => page.locator('#notifications').innerText(),
  notes: page => page.getByLabel('Notes personnelles', { exact: true })
 };
 for (const name of suites) await require('./' + name + '.cjs')({ check, steps, assert });
 await browser.close();
 console.log(`${passed}/${passed + failed} ticket work checks passed.`);
 if (failed) process.exitCode = 1;
})().catch(error => { console.error(error); process.exitCode = 1; });
