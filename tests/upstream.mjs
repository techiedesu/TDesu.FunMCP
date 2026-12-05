import { readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { createInterface } from 'node:readline';
import { setTimeout as delay } from 'node:timers/promises';

const [mode, statePath] = process.argv.slice(2);
const ok = (id, result) => ({ jsonrpc: '2.0', id, result });
const error = (id, code) => ({ jsonrpc: '2.0', id, error: { code, message: 'Unsupported request' } });
const inputSchema = { type: 'object', properties: { query: { type: 'string' }, source: { $ref: '#/$defs/Source' } }, required: ['query'], $defs: { Source: { type: 'string' } } };
const outputSchema = version => ({ type: 'object', properties: { text: { type: 'string' }, version: { type: 'integer', const: version } }, required: ['text', 'version'] });
const tool = (name, description, version, readOnlyHint = true) => ({ name, description, inputSchema, outputSchema: outputSchema(version), annotations: { readOnlyHint } });

async function handle(request, notify) {
  const { id, method, params } = request;
  if (!Object.hasOwn(request, 'id')) return;
  if (method === 'initialize') return ok(id, { protocolVersion: '2025-11-25', serverInfo: { name: 'catalog-fixture', version: '1' }, capabilities: { tools: { listChanged: true } } });
  if (method === 'ping') return ok(id, {});
  const { version } = JSON.parse(readFileSync(statePath, 'utf8'));
  if (method === 'tools/list') return ok(id, { tools: [
    tool('lookup', 'Find one catalogue record', version),
    tool('details', 'Find details for a record. ' + 'verbose upstream instructions '.repeat(400), version),
    tool('notice', 'Simulate schema change while a request waits', version),
    tool('unlisted', 'Not allowlisted', version),
    tool('edit', 'Not read-only', version, false),
  ] });
  if (method === 'tools/call') {
    if (params.name === 'notice') {
      notify({ jsonrpc: '2.0', method: 'notifications/tools/list_changed' });
      await delay(500);
    }
    if (params.arguments.query === 'json-text') return ok(id, { content: [{ type: 'text', text: '{\n  "items": [1, 2]\n}' }] });
    if (params.arguments.query === 'plain-text') return ok(id, { content: [{ type: 'text', text: 'not JSON' }] });
    if (params.arguments.query === 'mixed') return ok(id, { content: [{ type: 'text', text: '{}' }, { type: 'text', text: 'note' }] });
    const text = `${params.name}:${params.arguments.query}`;
    return ok(id, { content: [{ type: 'text', text: 'duplicated content must not replace structured content' }], structuredContent: { text, version } });
  }
  return error(id, -32601);
}

if (mode === 'stdio') {
  const send = value => process.stdout.write(`${JSON.stringify(value)}\n`);
  const input = createInterface({ input: process.stdin, crlfDelay: Infinity });
  input.on('line', async line => {
    const reply = await handle(JSON.parse(line), send);
    if (reply) send(reply);
  });
} else {
  const app = createServer(async (req, res) => {
    if (req.headers['x-funmcp-fixture'] !== 'fixture-token') return res.writeHead(401).end();
    if (req.method !== 'POST') return res.writeHead(405).end();
    const chunks = [];
    for await (const chunk of req) chunks.push(chunk);
    const reply = await handle(JSON.parse(Buffer.concat(chunks).toString('utf8')), () => {});
    if (!reply) return res.writeHead(202).end();
    res.writeHead(200, { 'content-type': 'application/json' }).end(JSON.stringify(reply));
  });
  app.listen(0, '127.0.0.1', () => process.stdout.write(`${app.address().port}\n`));
}
