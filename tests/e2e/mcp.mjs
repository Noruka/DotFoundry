// The environment's MCP server (Northwind.Crm API pages) with an M2M client token: handshake, tools generated from the
// API pages, list with filters and paging, create, update with an etag, a bound action, a validation error as a tool
// result, an unknown tool as a protocol error, a read-only client that sees no write tools, and the HTTP answers for a
// missing token, an unknown environment and GET.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { createApiClient, clientToken, createRole } from './platform.mjs';
const base = 'https://localhost:7501';
const mcp = base + '/default/production/mcp';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const stamp = Date.now().toString(36);
const expect = (cond, message) => { if (!cond) throw new Error(message); };

let id = 0;
// One JSON-RPC request; the answer comes as JSON or as one server-sent event.
const rpc = async (token, method, params, url = mcp) => {
  const response = await page.request.post(url, {
    data: { jsonrpc: '2.0', id: ++id, method, params },
    headers: { Authorization: 'Bearer ' + token, Accept: 'application/json, text/event-stream', 'MCP-Protocol-Version': '2025-11-25' },
  });
  const text = await response.text();
  if (response.status() !== 200) return { status: response.status(), text };
  const json = (response.headers()['content-type'] ?? '').includes('text/event-stream')
    ? JSON.parse(text.split('\n').filter(l => l.startsWith('data:')).map(l => l.slice(5)).join(''))
    : JSON.parse(text);
  return { status: 200, ...json };
};
const tool = async (token, name, args) => {
  const answer = await rpc(token, 'tools/call', { name, arguments: args });
  if (answer.error) return { protocolError: answer.error };
  return { isError: answer.result.isError === true, json: JSON.parse(answer.result.content[0].text) };
};

await signIn(page, base);
let writer, reader;
await step('create a full and a read-only M2M client', async () => {
  writer = await clientToken(page, base, await createApiClient(page, base, `MCP ${stamp}`, ['Administrator']));
  await createRole(page, base, `MCP readers ${stamp}`, ['NW-CRM-READ']);
  reader = await clientToken(page, base, await createApiClient(page, base, `MCP reader ${stamp}`, [`MCP readers ${stamp}`]));
});
await step('HTTP answers: 401 without a token, 404 for an unknown environment, 405 for GET', async () => {
  const anonymous = await page.request.post(mcp, { data: { jsonrpc: '2.0', id: 1, method: 'tools/list' }, headers: { Cookie: '', Accept: 'application/json, text/event-stream' }, maxRedirects: 0 });
  expect(anonymous.status() === 401, 'anonymous ' + anonymous.status());
  const unknown = await rpc(writer, 'tools/list', {}, base + '/default/nowhere/mcp');
  expect(unknown.status === 404, 'unknown environment ' + unknown.status);
  const get = await page.request.get(mcp, { headers: { Authorization: 'Bearer ' + writer, Accept: 'text/event-stream' } });
  expect(get.status() === 405, 'GET ' + get.status());
});
await step('initialize names the server and its instructions', async () => {
  const answer = await rpc(writer, 'initialize', { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'e2e', version: '1.0' } });
  expect(answer.result?.serverInfo?.name === 'dotfoundry', JSON.stringify(answer));
  expect(answer.result.instructions.includes('companies_list'), 'instructions');
  expect(answer.result.capabilities.tools, 'tools capability');
});
let tools;
await step('tools/list has the tools of every API page and action', async () => {
  tools = (await rpc(writer, 'tools/list', {})).result.tools;
  const names = tools.map(t => t.name);
  for (const name of ['companies_list', 'accounts_list', 'accounts_get', 'accounts_create', 'accounts_update', 'accounts_delete', 'accounts_embedLink', 'opportunities_markWon'])
    expect(names.includes(name), name + ' missing: ' + names.join());
  const markWon = tools.find(t => t.name === 'opportunities_markWon');
  expect(markWon.annotations.destructiveHint === true, 'markWon destructive');
  const list = tools.find(t => t.name === 'accounts_list');
  expect(list.annotations.readOnlyHint === true && list.inputSchema.properties.filter, 'list schema');
  expect(tools.find(t => t.name === 'accounts_create').inputSchema.properties.record.properties.displayName, 'create record schema');
});
await step('the scope of one API route serves the same tools', async () => {
  const scoped = (await rpc(writer, 'tools/list', {}, mcp + '/northwind/crm/v1.0')).result.tools.map(t => t.name);
  expect(scoped.includes('accounts_list') && scoped.length < tools.length, `scoped ${scoped.length} of ${tools.length}`);
  const missing = await rpc(writer, 'tools/list', {}, mcp + '/northwind/nothing/v1.0');
  expect(missing.status === 404, 'unknown route ' + missing.status);
});
await step('companies and a filtered, paged list', async () => {
  const companies = await tool(writer, 'companies_list', {});
  expect(companies.json.value.some(c => c.name === 'Main'), JSON.stringify(companies.json));
  const first = await tool(writer, 'accounts_list', { company: 'Main', filter: "startswith(number,'NW-10')", orderby: 'number', select: 'number,displayName', top: 2, count: true });
  expect(!first.isError && first.json.count === 3 && first.json.value.length === 2, JSON.stringify(first.json));
  expect(first.json.next?.skip === 2, 'next ' + JSON.stringify(first.json.next));
  const second = await tool(writer, 'accounts_list', { company: 'Main', filter: "startswith(number,'NW-10')", orderby: 'number', select: 'number,displayName', ...first.json.next });
  expect(second.json.value.length === 1 && !second.json.next, JSON.stringify(second.json));
});
let opportunity;
await step('create, update with an etag and run a bound action', async () => {
  const created = await tool(writer, 'opportunities_create', { company: 'Main', record: { title: `MCP deal ${stamp}`, accountNumber: 'FB-3000', amount: 5000 } });
  expect(!created.isError && created.json.id, JSON.stringify(created.json));
  opportunity = created.json;
  const stale = await tool(writer, 'opportunities_update', { company: 'Main', id: opportunity.id, etag: 'W/"1"', record: { amount: 6000 } });
  expect(stale.isError && stale.json.status === 412, 'stale ' + JSON.stringify(stale.json));
  const changed = await tool(writer, 'opportunities_update', { company: 'Main', id: opportunity.id, etag: opportunity['@odata.etag'], record: { amount: 6000 } });
  expect(!changed.isError && changed.json.amount === 6000, JSON.stringify(changed.json));
  const won = await tool(writer, 'opportunities_markWon', { company: 'Main', id: opportunity.id });
  expect(!won.isError && won.json.done === true, JSON.stringify(won.json));
  const read = await tool(writer, 'opportunities_get', { company: 'Main', id: opportunity.id, select: 'stage' });
  expect(read.json.stage === 'Won', JSON.stringify(read.json));
});
await step('errors: validation and arguments as tool results, an unknown tool as a protocol error', async () => {
  const invalid = await tool(writer, 'opportunities_create', { company: 'Main', record: { title: `Bad ${stamp}`, accountNumber: 'NOPE-0', amount: 1 } });
  expect(invalid.isError && invalid.json.status === 400 && invalid.json.error.message, JSON.stringify(invalid.json));
  const argument = await tool(writer, 'accounts_get', { company: 'Main', id: 'not-an-id' });
  expect(argument.isError && argument.json.error.code === 'DF0621', JSON.stringify(argument.json));
  const company = await tool(writer, 'accounts_list', { company: 'Nowhere' });
  expect(company.isError && company.json.error.code === 'DF0623', JSON.stringify(company.json));
  const unknown = await tool(writer, 'accounts_fly', {});
  expect(unknown.protocolError?.message.includes('DF0620'), JSON.stringify(unknown));
});
await step('a read-only client lists no write tools and cannot write', async () => {
  const names = (await rpc(reader, 'tools/list', {})).result.tools.map(t => t.name);
  expect(names.includes('accounts_list') && names.includes('accounts_embedLink'), 'reader list: ' + names.join());
  expect(!names.some(n => /_(create|update|delete|markWon)$/.test(n)), 'reader write tools: ' + names.join());
  // Calling a tool that is not listed for it still reaches the API, which refuses.
  const denied = await tool(reader, 'opportunities_update', { company: 'Main', id: opportunity.id, record: { amount: 1 } });
  expect(denied.isError && denied.json.status === 403, JSON.stringify(denied.json));
});
await step('create and delete an account', async () => {
  const created = await tool(writer, 'accounts_create', { company: 'Main', record: { displayName: `MCP account ${stamp}`, type: 'Prospect' } });
  expect(!created.isError, JSON.stringify(created.json));
  const deleted = await tool(writer, 'accounts_delete', { company: 'Main', id: created.json.id, etag: created.json['@odata.etag'] });
  expect(!deleted.isError && deleted.json.deleted === true, JSON.stringify(deleted.json));
  const gone = await tool(writer, 'accounts_get', { company: 'Main', id: created.json.id });
  expect(gone.isError && gone.json.status === 404, JSON.stringify(gone.json));
});
await step('a list without orderby continues with skiptoken', async () => {
  const first = await tool(writer, 'accounts_list', { company: 'Main', top: 2, select: 'displayName' });
  expect(!first.isError && first.json.value.length === 2 && first.json.next?.skiptoken, JSON.stringify(first.json));
  const second = await tool(writer, 'accounts_list', { company: 'Main', top: 2, select: 'displayName', ...first.json.next });
  expect(second.json.value[0].id !== first.json.value[1].id && second.json.value[0].id > first.json.value[1].id, JSON.stringify(second.json));
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
console.log('mcp: all ok');
