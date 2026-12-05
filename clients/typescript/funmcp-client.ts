export type Call = (name: string, args: Record<string, unknown>) => Promise<unknown>;

export interface McpClientLike {
  callTool(params: { name: string; arguments: Record<string, unknown> }): Promise<{
    isError?: boolean;
    structuredContent?: unknown;
    content: readonly unknown[];
  }>;
}

const toolId = /^([A-Za-z0-9_-]{1,64})\/([A-Za-z0-9_.-]{1,128})$/;

export function createCall(clients: ReadonlyMap<string, McpClientLike>): Call {
  return async (id, args) => {
    const match = typeof id === "string" ? toolId.exec(id) : null;
    if (!match) throw new Error("Use an exact alias/tool id.");

    const client = clients.get(match[1]);
    if (!client) throw new Error(`Unknown upstream alias '${match[1]}'.`);

    const result = await client.callTool({ name: match[2], arguments: args });
    if (result?.isError === true) throw new Error(`Upstream tool '${id}' reported an error.`);

    if (result && Object.prototype.hasOwnProperty.call(result, "structuredContent") && result.structuredContent !== undefined) {
      return result.structuredContent;
    }

    const text: string[] = [];
    for (const block of result?.content ?? []) {
      if (typeof block === "object" && block !== null && "type" in block && block.type === "text" && "text" in block && typeof block.text === "string") {
        text.push(block.text);
      }
    }
    if (text.length === 0) throw new Error(`Upstream tool '${id}' returned no JSON or text.`);
    return text;
  };
}
