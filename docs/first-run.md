# Run your first FunMCP script with a small model

We will install the released OMP plugin and get `42` back from its sandbox. No upstream server, API key, or tool policy is required for this first run. You do need an OMP model that can make native tool calls.

## 1. Check the prerequisites

Install the [.NET 11 runtime](https://dotnet.microsoft.com/download/dotnet/11.0), [Node.js](https://nodejs.org/en/download) 22.13 or newer, and [oh-my-pi](https://github.com/can1357/oh-my-pi). Open a fresh terminal and run:

```sh
dotnet --list-runtimes
node --version
npm --version
omp --version
```

Look for `Microsoft.NETCore.App 11.0` and `Microsoft.AspNetCore.App 11.0` in the first output. If either is missing, install the .NET 11 ASP.NET Core Runtime. The other three commands should print versions, not a command-not-found error.

## 2. Install the plugin

Download `TDesu.FunMCP.zip` from [the latest release](https://github.com/techiedesu/TDesu.FunMCP/releases/latest). Extract it to a directory you will keep, open a terminal in the extracted `TDesu.FunMCP` directory, and run:

```sh
npm ci
omp plugin link . --scope user
```

The second command reports `Linked funmcp`. A link points to the extracted directory, so do not delete or move it after installation.

## 3. Start with only FunMCP's MCP tools

In the same terminal run:

```sh
omp --only-mcp funmcp
```

Select your small model in OMP, then enter `/funmcp`. Expect `mcp__funmcp_search` and `mcp__funmcp_execute`. If either is missing, verify that `npm ci` succeeded in the extracted directory and restart OMP. `--only-mcp` limits MCP servers; it does not disable OMP's built-in tools.

## 4. Make a deterministic first call

Paste this prompt:

> Call `mcp__funmcp_execute` exactly once with `{"code":"return 6 * 7;","maxBytes":256}`. Do not use the shell. Report only the tool's result.

The tool response should be `42`. Check the tool call in the transcript: a model can answer this arithmetic question without using the tool, but that does not verify the installation. If it does not call the tool even with its exact name, check native tool calling on that model before debugging FunMCP.

## Next: add one real tool

Follow [the integration skill](../.agents/skills/funmcp-integration/SKILL.md) with one trusted upstream and a short exact allowlist. For a small model, ask it to use compact `search` with `limit: 1`, fetch the full schema only if the arguments are unclear, and return one or two fields with `maxBytes: 512`. Do not ask it to load the whole catalog at once.
