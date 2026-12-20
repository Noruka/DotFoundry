// An environment's symbol feed (with Acme Customers installed, see install-samples.mjs): the Symbol packages page and
// its feed address, the NuGet feed with an M2M client's id and secret (HTTP Basic, which NuGet sends), the DF0431 refusal
// for a client whose roles cannot open the page, and `dotnet dotfoundry symbols` followed by a real `dotnet restore` of a
// project that references the installed package. The development certificate is trusted for that restore only.
import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { signIn } from './signin.mjs';
import { createApiClient, createPermissionSet, createRole } from './platform.mjs';

const base = 'https://localhost:7501';
const environment = base + '/default/production';
const feed = environment + '/_feed';
const root = resolve(import.meta.dirname, '../..');
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const expect = (cond, message) => { if (!cond) throw new Error(message); };
const stamp = Date.now().toString(36);
const basic = (c) => ({ Authorization: 'Basic ' + Buffer.from(`${c.id}:${c.secret}`).toString('base64'), Cookie: '' });
const get = (path, headers, options = {}) => page.request.get(feed + path, { headers, ...options });

await signIn(page, base);
let developer, outsider;
await step('the Symbol packages page lists the installed packages and the platform ones', async () => {
  await page.goto(environment + '/symbol-packages');
  await page.getByText('acme.customers', { exact: true }).waitFor();
  await page.getByText('DotFoundry.Sdk', { exact: true }).first().waitFor();
  await page.getByRole('button', { name: 'Feed address' }).click();
  await page.getByText('/default/production/_feed/v3/index.json').waitFor();
  await shot('symbols-page');
});
await step('create a developer client and one whose role cannot open the page', async () => {
  developer = await createApiClient(page, base, `Symbols ${stamp}`, ['Administrator']);
  await createPermissionSet(page, base, `SYM-${stamp}`.toUpperCase(), 'Acme read', [{ type: 'Table', object: 'acme_customers.customer', caption: 'Customer', permissions: ['Read'] }]);
  await createRole(page, base, `No symbols ${stamp}`, [`SYM-${stamp}`.toUpperCase()]);
  outsider = await createApiClient(page, base, `Outsider ${stamp}`, [`No symbols ${stamp}`]);
});
await step('without credentials the feed asks for Basic', async () => {
  const r = await get('/v3/index.json', { Cookie: '' });
  expect(r.status() === 401, 'status ' + r.status());
  expect((r.headers()['www-authenticate'] ?? '').includes('Basic'), 'no Basic challenge: ' + r.headers()['www-authenticate']);
  const wrong = await get('/v3/index.json', basic({ id: developer.id, secret: 'wrong' }));
  expect(wrong.status() === 401, 'wrong secret ' + wrong.status());
});
await step('a client whose roles cannot open Symbol packages gets DF0431', async () => {
  const r = await get('/v3/index.json', basic(outsider));
  expect(r.status() === 403 && (await r.text()).includes('DF0431'), 'status ' + r.status());
});
await step('service index, versions, package and the SDK redirect to nuget.org', async () => {
  const index = await (await get('/v3/index.json', basic(developer))).json();
  expect(index.resources[0]['@type'] === 'PackageBaseAddress/3.0.0' && index.resources[0]['@id'].endsWith('/_feed/v3/flat/'), JSON.stringify(index));
  const versions = await (await get('/v3/flat/acme.customers/index.json', basic(developer))).json();
  expect(versions.versions.length === 1, JSON.stringify(versions));
  const v = versions.versions[0];
  const nupkg = await get(`/v3/flat/acme.customers/${v}/acme.customers.${v}.nupkg`, basic(developer));
  expect(nupkg.status() === 200 && (await nupkg.body()).subarray(0, 2).toString() === 'PK', 'nupkg ' + nupkg.status());
  const manifest = await (await get('/manifest.json', basic(developer))).json();
  const sdk = manifest.packages.find(p => p.id === 'DotFoundry.Sdk');
  const redirect = await get(`/v3/flat/dotfoundry.sdk/${sdk.version}/dotfoundry.sdk.${sdk.version}.nupkg`, basic(developer), { maxRedirects: 0 });
  expect(redirect.status() === 302 && redirect.headers().location.startsWith('https://api.nuget.org/v3-flatcontainer/dotfoundry.sdk/'), 'redirect ' + redirect.status());
  expect(manifest.packages.find(p => p.id === 'acme.customers').hasSymbols === true, 'acme.customers has no symbols');
  expect((await get('/v3/flat/nothing/index.json', basic(developer))).status() === 404, 'unknown package');
});
await step('dotnet dotfoundry symbols and dotnet restore against the feed', async () => {
  const project = mkdtempSync(join(tmpdir(), 'dotfoundry-symbols-'));
  writeFileSync(join(project, 'Contoso.Debug.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="acme.customers" Version="*" /></ItemGroup>
</Project>`);
  const cli = join(root, 'tools/DotFoundry.Cli/bin/Debug/net10.0/DotFoundry.Cli.dll');
  // The development certificate, trusted only by these two processes.
  const pem = join(project, 'dev.pem');
  execFileSync('dotnet', ['dev-certs', 'https', '--export-path', pem, '--format', 'Pem', '--no-password']);
  const bundle = join(project, 'ca.pem');
  writeFileSync(bundle, readFileSync('/etc/ssl/certs/ca-certificates.crt', 'utf8') + readFileSync(pem, 'utf8'));
  const env = { ...process.env, SSL_CERT_FILE: bundle, DOTFOUNDRY_CLIENT_ID: developer.id, DOTFOUNDRY_CLIENT_SECRET: developer.secret };
  const out = execFileSync('dotnet', [cli, 'symbols', environment, '--project', project], { env, encoding: 'utf8' });
  expect(out.includes('acme.customers'), out);
  const config = readFileSync(join(project, 'nuget.config'), 'utf8');
  expect(config.includes('%DOTFOUNDRY_CLIENT_SECRET%') && !config.includes(developer.secret), 'secret written to nuget.config');
  const restore = execFileSync('dotnet', ['restore', project, '--no-cache', '--force'], { env, encoding: 'utf8' });
  expect(/Restored|up-to-date/.test(restore), restore);
  const assets = readFileSync(join(project, 'obj/project.assets.json'), 'utf8');
  expect(assets.includes('"acme.customers/'), 'acme.customers not restored');
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
console.log('symbols: all good');
