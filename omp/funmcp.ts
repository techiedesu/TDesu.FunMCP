import type { ExtensionAPI } from "@oh-my-pi/pi-coding-agent";

export default function funmcp(pi: ExtensionAPI) {
  pi.setLabel("FunMCP");
  pi.registerCommand("funmcp", {
    description: "Show the FunMCP tools registered in this session",
    handler: async (_args, ctx) => {
      const registered = pi.getAllTools().map(tool => tool.name).filter(name => /^mcp__funmcp_(search|execute)$/.test(name));
      const active = new Set(pi.getActiveTools());
      if (registered.length === 2) {
        ctx.ui.notify(registered.map(name => active.has(name) ? name : `${name} (inactive)`).join(", "), "info");
      } else {
        ctx.ui.notify("FunMCP tools are not ready. Run npm ci and npm run build in the plugin directory; see /mcp list.", "warning");
      }
    },
  });
}
