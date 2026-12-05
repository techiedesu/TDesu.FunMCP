---
name: funmcp-release
description: Verify, package, and publish TDesu.FunMCP releases. Use when preparing a version tag, inspecting release archives, or changing the GitHub Actions release workflow.
---

# How to release TDesu.FunMCP

Run from the repository root. Follow [funmcp-development](../funmcp-development/SKILL.md) for build and test commands.

```mermaid
flowchart LR
    Tag[v* tag on verified commit] --> Build[Build and test]
    Build --> Package[Package release ZIP]
    Package --> Release[GitHub Release]
```

1. Verify formatting, the build, and the integration tests. Do not tag an unverified revision.
2. If checking packaging locally, run `node scripts/package-release.mjs src/FunMCP/bin/Release/net11.0/publish artifacts/TDesu.FunMCP` with a destination that does not exist. Check that the archive contains its plugin manifests, published DLL, worker, dependencies manifest and lock, and MIT license. It must not include `.env` or `funmcp.local.json`.
3. Push a version tag matching `v*`. `.github/workflows/build.yml` publishes `TDesu.FunMCP.zip` only after the tagged build passes. Verify the GitHub Release has that asset and that the [installation instructions](../../../README.md) match its layout.
