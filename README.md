# TDesu.FunMCP

A local MCP gateway that lets agents discover tools on demand and compose read-only calls in an isolated JavaScript guest.

## Install in oh-my-pi

Requires the .NET 11 runtime, Node.js 22.13 or newer, and npm. Download `TDesu.FunMCP.zip` from [Releases](https://github.com/techiedesu/TDesu.FunMCP/releases), extract it, and run these commands inside the extracted `TDesu.FunMCP` directory:

```sh
npm ci
omp plugin link . --scope user
```

Start a new OMP session and run `/funmcp` to confirm that `search` and `execute` are available. To install from source instead, clone the repository, install the .NET 11 SDK, run `npm ci` and `npm run build`, then link the checkout with the same command.

## Connect an upstream

Set `FUNMCP_CONFIG` before starting the client to the absolute path of a trusted policy file. Use [`funmcp.example.json`](funmcp.example.json) as a template. Grant exact reviewed read-only tool names only. With no policy, `execute` can still run pure JavaScript.

```mermaid
flowchart LR
    Client -->|search / execute| FunMCP
    FunMCP -->|reviewed MCP calls| Upstream
    FunMCP <-->|script and JSON| QuickJS[QuickJS WASM guest]
```

Start with compact `search`; request a full schema only when needed. Pass selected tool revisions to `execute`, and return only the fields needed. `callJson` accepts structured content or exactly one JSON text block. Search can also export client bindings and OpenAPI 3.1 schema components.

For other MCP clients, use the stdio settings in [`.mcp.json`](.mcp.json); replace the plugin-root variable with your absolute installation directory. See the [integration skill](.agents/skills/funmcp-integration/SKILL.md) for examples and the trust boundary.

## Contribute

See the [development skill](.agents/skills/funmcp-development/SKILL.md) for formatting and tests, and the [release skill](.agents/skills/funmcp-release/SKILL.md) for packaging. MIT licensed.
