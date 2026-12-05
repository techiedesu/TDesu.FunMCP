from collections.abc import Awaitable, Callable, Mapping, Sequence
from typing import Any, Protocol
import re


Call = Callable[[str, Mapping[str, Any]], Awaitable[Any]]


class McpToolResult(Protocol):
    isError: bool | None
    structuredContent: Any
    content: Sequence[object]
    model_fields_set: set[str]


class McpSessionLike(Protocol):
    def call_tool(self, name: str, arguments: dict[str, Any]) -> Awaitable[McpToolResult]: ...


_TOOL_ID = re.compile(r"([A-Za-z0-9_-]{1,64})/([A-Za-z0-9_.-]{1,128})", re.ASCII)


def create_call(sessions: Mapping[str, McpSessionLike]) -> Call:
    async def call(name: str, args: Mapping[str, Any]) -> Any:
        match = _TOOL_ID.fullmatch(name) if isinstance(name, str) else None
        if match is None:
            raise ValueError("Use an exact alias/tool id.")

        alias, tool = match.groups()
        try:
            session = sessions[alias]
        except KeyError:
            raise ValueError(f"Unknown upstream alias '{alias}'.") from None

        result = await session.call_tool(tool, arguments=args if isinstance(args, dict) else dict(args))
        if result is None:
            raise RuntimeError(f"Upstream tool '{name}' returned no JSON or text.")
        if result.isError is True:
            raise RuntimeError(f"Upstream tool '{name}' reported an error.")

        if "structuredContent" in result.model_fields_set:
            return result.structuredContent

        text = [block.text for block in result.content if getattr(block, "type", None) == "text" and isinstance(getattr(block, "text", None), str)]
        if not text:
            raise RuntimeError(f"Upstream tool '{name}' returned no JSON or text.")
        return text

    return call
