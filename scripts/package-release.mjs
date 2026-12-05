import { cp, mkdir } from 'node:fs/promises';
import { dirname, resolve, join } from 'node:path';

const [publish, destination] = process.argv.slice(2).map(path => resolve(path));
if (!publish || !destination) throw new Error('Usage: node scripts/package-release.mjs <publish-dir> <empty-stage-dir>');
await mkdir(dirname(destination), { recursive: true });
await mkdir(destination, { recursive: false });
for (const path of ['.agents', '.claude-plugin', '.mcp.json', 'LICENSE', 'README.md', 'assets/logo.svg', 'assets/social-preview.png', 'clients', 'docs/first-run.md', 'funmcp.example.json', 'omp', 'package.json', 'package-lock.json', 'sandbox']) {
  await mkdir(dirname(join(destination, path)), { recursive: true });
  await cp(path, join(destination, path), { recursive: true });
}
const client = 'src/FunMCP.Client';
await mkdir(join(destination, client), { recursive: true });
for (const file of ['FunMCP.Client.fsproj', 'ToolClient.fs']) {
  await cp(join(client, file), join(destination, client, file));
}
const target = join(destination, 'src/FunMCP/bin/Release/net11.0/publish');
await mkdir(target, { recursive: true });
await cp(publish, target, { recursive: true });
