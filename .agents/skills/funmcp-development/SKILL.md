---
name: funmcp-development
description: Build, format, test, and change FunMCP. Use when editing its F# gateway, QuickJS worker, schema bindings, MCP integration tests, or client plugin.
compatibility: Requires the .NET 11 SDK, Node.js 22 or later, and Python 3.11 or later for the Python binding test.
---

# How to change FunMCP

For contributors working in the FunMCP project root.

## Prepare the workspace

```sh
npm ci
dotnet tool restore
npm run setup:python
```

Use the SDK in `global.json` and the local funtomatoes manifest in `.config/dotnet-tools.json`. Do not substitute upstream Fantomas or add a line-length policy. Prefer F# active patterns from `TDesu.FSharp.ActivePatterns` for numerical bounds at public inputs. Reuse TDesu.FSharp cancellation and lifetime helpers where they match the operation.

## Find the owner of the change

| Concern | Source |
| --- | --- |
| Operator policy, MCP discovery, transport, tool revision calculation | `src/FunMCP/Catalog.fs` |
| Public `search` and `execute` contracts | `src/FunMCP/Program.fs` |
| Execution authorization, upstream lifetime, worker IPC | `src/FunMCP/Runner.fs` |
| Guest JavaScript and message framing | `sandbox/run.mjs` |
| TypeScript and Python projections | `src/FunMCP/Bindings.fs` |
| Cross-process regression tests | `tests/integration.test.mjs` |
| OMP registration and status | `.mcp.json`, `omp/funmcp.ts` |

When changing the worker exchange, update both peers and exercise an actual MCP call in the integration test. When changing a schema projection, preserve exact schemas in `search` and test the generated caller, not just its source text. For changes to authorization or upstream configuration, use [funmcp-integration](../funmcp-integration/SKILL.md).

## Verify the change

```sh
npm run format
npm run format:check
npm run build
npm test
```

Run the formatter for F# edits. Build before the integration test: it runs `src/FunMCP/bin/Release/net11.0/publish/FunMCP.dll`. Scope a single integration scenario with Node's name filter where useful. The fixture starts local stdio and HTTP servers; it does not need a model account, a production upstream, or an OMP session. Report only checks you ran.
