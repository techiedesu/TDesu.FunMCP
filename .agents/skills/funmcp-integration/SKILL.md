---
name: funmcp-integration
description: Connect trusted MCP upstreams to FunMCP, discover schemas, generate client bindings, and run scoped Code Mode requests. Use when changing transport, authorization, catalog revisions, or MCP client setup.
---

# How to connect and use FunMCP

For operators and contributors connecting an MCP client to the published gateway. Build it with [funmcp-development](../funmcp-development/SKILL.md) before launching it.

```mermaid
sequenceDiagram
    participant Client as MCP client
    participant Gateway as FunMCP
    participant Upstream as Trusted MCP server
    participant Worker as QuickJS WASM worker
    Client->>Gateway: search
    Gateway->>Upstream: tools/list
    Gateway-->>Client: Schemas and tool revisions
    Client->>Gateway: execute with code and selected revisions
    Gateway->>Upstream: tools/list and revision check
    Gateway->>Worker: Start approved script
    Worker->>Gateway: call with exact tool ID and JSON arguments
    Gateway->>Upstream: tools/call
    Upstream-->>Gateway: Tool result
    Gateway-->>Worker: JSON or text blocks
    Worker-->>Gateway: Final JSON
    Gateway-->>Client: Final JSON
```

## Launch with an explicit policy

1. Start the server from the project root with `dotnet src/FunMCP/bin/Release/net11.0/publish/FunMCP.dll` as a stdio MCP server. For other working directories, set `FUNMCP_ROOT` to the absolute project directory and launch the DLL by absolute path.
2. Set `FUNMCP_CONFIG` in the server environment to the absolute path of a trusted policy outside the agent's writable workspace when possible. Start from `funmcp.example.json` for HTTP. For stdio, replace `url` with `command` and optional `args` and `cwd`. Use `headersFromEnv` for HTTP headers or `envFromEnv` for stdio variables: map the destination key to an environment variable name, never a secret value.
3. Grant exact reviewed read-only tool names in `allow`. The upstream must also set `readOnlyHint: true`; treat the hint as a declaration, not proof. Do not expose shell, arbitrary execution, or tools that can change permissions through this policy.

In OMP, load the package with `-e .`. Use `/mcp reload` to reload MCP configuration, `/mcp list` to inspect configured servers, and `/funmcp` to confirm that both FunMCP tools are registered. In RPC mode, `/mcp list` can omit a package loaded with `-e`; use `/funmcp` for that package. Policy edits themselves apply to subsequent requests without a plugin reload.

## Discover, execute, and refresh

- Start `search` with a focused query and the default `compact` format. It omits upstream prose and shows up to eight top-level arguments; `!` marks required fields, `?` means the type needs the exact schema. Use `schema` for one exact tool ID when the hints are insufficient, or `summary` to include upstream descriptions.
- Pass each selected tool's `id` and `revision` as an entry in `execute.tools`. `execute.code` is an async JavaScript function body: use `call(id, args)` and return the filtered JSON value. Omit `tools` for pure computation.
- Keep `execute.maxBytes` at its default 4096 for small models, or lower it for a narrow answer. The limit measures UTF-8 bytes of final JSON, not tokens. On a budget error, reduce the tool's page size or project the necessary fields in JS; do not request the same oversized output again.
- Reuse the response's top-level `revision` only as `search.ifRevision` for the same query, offset, page size, and format. On `CATALOG_CHANGED`, search again and recheck the selected shapes before retrying. Do not copy individual tool revisions to another MCP connection.
- Keep runtime inputs in the pipes. Do not add host objects, arbitrary paths, general network access, or credentials to the guest. The trust boundary protects the guest execution, not a separate shell running as the same OS user. Test changes with the local fixtures rather than production credentials.

## Keep tool scripts small

Use the advertised schema directly. Request only as many records as you need and return only the fields the user asked for. Do not recursively scan a response with a known shape. Prefer a direct tool call for a single lookup when you do not need local filtering or composition.

With FLib configured, pass the `flib/flib_find` revision from `search` in `execute.tools` and use this as `execute.code`:

```js
const { items } = await call("flib/flib_find", { query: "Дюна Фрэнк Герберт", limit: 1 });
return items.map(({ title, authors }) => ({ title, authors }));
```

## Generate proxies for trusted application code

- Search by exact tool ID with `format: "typescript"`, `"python"`, or `"fsharp"`. Save the `bindings` text as source and regenerate it when the schema changes.
- Keep your own connected SDK sessions. Pass aliases to `createCall` in `clients/typescript/funmcp-client.ts` or `create_call` in `clients/python/funmcp_client.py`, then pass the returned callable to the generated bindings. For F#, reference `src/FunMCP.Client/FunMCP.Client.fsproj` and pass a `ToolClient` constructed from alias/session pairs to the generated functions.
- These clients call the upstream directly. Use `execute` instead for agent-authored code that must stay behind FunMCP policy.
- Select `format: "openapi"` for an OpenAPI 3.1 component document. Use `x-mcp-tools` to map tool IDs to their schema pointers. The export does not create REST routes.
