# TDesu.FunMCP

<img src="assets/social-preview.png" width="960" alt="TDesu.FunMCP: two tools at the surface, only the result you need">

[Install](#install-in-oh-my-pi) · [First run with a small model](docs/first-run.md) · [Example](#try-a-two-tool-chain) · [Releases](https://github.com/techiedesu/TDesu.FunMCP/releases)

A local MCP gateway for developers who want their agent to use several MCP servers without handing the model every tool schema and every intermediate result.

Inspired by [Cloudflare's server-side Code Mode](https://blog.cloudflare.com/code-mode-mcp/). FunMCP keeps MCP as the transport and applies the same two-tool pattern to your own read-only upstreams. It does not need a Cloudflare account or Workers deployment.

## What this buys you

```mermaid
sequenceDiagram
    participant Agent
    participant FunMCP
    participant Guest as WASM guest
    participant Upstreams as Approved MCP upstreams
    Agent->>FunMCP: search for relevant tools
    FunMCP-->>Agent: Compact signatures and revisions
    Agent->>FunMCP: execute a script with selected revisions
    FunMCP->>Guest: Start isolated execution
    Guest->>FunMCP: call / callJson
    FunMCP->>Upstreams: Invoke an approved tool
    Upstreams-->>FunMCP: Tool result
    FunMCP-->>Guest: Result stays inside the run
    Guest-->>FunMCP: Filtered JSON
    FunMCP-->>Agent: Only the returned JSON
```

- **Less upfront context.** The client loads the `search` and `execute` schemas. Compact search omits upstream prose; fetch the full schema only for a tool you need.
- **Fewer round trips for dependent calls.** A script can find a record, use its ID in a second call, and return a few fields. The intermediate records never enter the conversation.
- **Explicit access.** The operator allowlists tool IDs. A script can call only the tools declared for that run, using current catalog revisions. Output has a byte budget.

For one small lookup, a direct MCP call is usually simpler. The savings depend on your tools and the fields you return; FunMCP does not promise a fixed percentage. The guest is not a sandbox for the entire agent: another tool that runs a shell under your account is outside this boundary.

## Install in oh-my-pi

Requires the .NET 11 runtime, Node.js 22.13 or newer, and npm. Download `TDesu.FunMCP.zip` from [Releases](https://github.com/techiedesu/TDesu.FunMCP/releases), extract it, and run these commands inside the extracted `TDesu.FunMCP` directory:

```sh
npm ci
omp plugin link . --scope user
```

Start a new OMP session and run `/funmcp` to confirm that `search` and `execute` are available. To install from source instead, clone the repository, install the .NET 11 SDK, run `npm ci` and `npm run build`, then link the checkout with the same command.

## Connect an upstream

Set `FUNMCP_CONFIG` before starting the client to the absolute path of a trusted policy file. Use [`funmcp.example.json`](funmcp.example.json) as a template. Grant exact reviewed read-only tool names only. With no policy, `execute` can still run pure JavaScript.

## Try a two-tool chain

With the FLib example policy pointing to a reachable server, use `search` to discover `flib/flib_find` and `flib/flib_toc`. Pass both returned revisions in `execute.tools`, then use this script as `execute.code`:

```js
const { items: [book] } = callJson("flib/flib_find", { query: "Дюна", limit: 1 });
if (!book) return null;
const { entries } = callJson("flib/flib_toc", { libId: book.libId, limit: 3 });
return { title: book.title, headings: entries.map(entry => entry.title) };
```

The default language is JavaScript. With FunMCP 0.2.0 or later, install the optional CPython WASI runtime with `npm run setup:python` from the plugin directory (requires host Python 3.11+ with `venv`). Set `execute.language` to `python` and use `call_json` instead of `callJson`:

```python
books = call_json("flib/flib_find", {"query": "Дюна", "limit": 1})
return [{"title": book["title"]} for book in books["items"]]
```

The same declared revisions and execution limits apply. Host Python starts Wasmtime; model code runs only in the WASI guest. The guest has a read-only standard library, no workspace mount, and no host environment or network.

`callJson` accepts structured content or exactly one JSON text block. Use `call` if you want to keep plain text as text. For trusted application code, `search` can export typed F#, TypeScript, and Python bindings or OpenAPI 3.1 schema components; those exports do not create an HTTP API.

For other MCP clients, use the stdio settings in [`.mcp.json`](.mcp.json); replace the plugin-root variable with your absolute installation directory. See the [integration skill](.agents/skills/funmcp-integration/SKILL.md) for examples and the trust boundary.

## Contribute

See the [development skill](.agents/skills/funmcp-development/SKILL.md) for formatting and tests, and the [release skill](.agents/skills/funmcp-release/SKILL.md) for packaging. MIT licensed.
