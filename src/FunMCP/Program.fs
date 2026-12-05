namespace TDesu.FunMCP

open System
open System.Collections.Generic
open System.ComponentModel
open System.Runtime.InteropServices
open System.Security.Cryptography
open System.Text
open System.Text.Encodings.Web
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open ModelContextProtocol.Protocol
open ModelContextProtocol.Server
open TDesu.FSharp.ActivePatterns

module private Result =
    let private options =
        JsonSerializerOptions(Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping)

    let text value =
        CallToolResult(Content = [| TextContentBlock(Text = value) :> ContentBlock |])

    let error message =
        CallToolResult(IsError = Nullable true, Content = [| TextContentBlock(Text = message) :> ContentBlock |])

    let json value =
        let bytes = JsonSerializer.SerializeToUtf8Bytes(value, options)

        if bytes.Length > 48 * 1024 then
            Errors.fail "This search page exceeds 48 KiB. Reduce limit or use compact."

        text (Encoding.UTF8.GetString(bytes))

module private Compact =
    let private property (name: string) (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.Object then
            ValueNone
        else
            match value.TryGetProperty(name) with
            | true, found -> ValueSome found
            | _ -> ValueNone

    let private kind schema =
        match property "type" schema with
        | ValueSome value when value.ValueKind = JsonValueKind.String ->
            match value.GetString() with
            | ("string" | "integer" | "number" | "boolean" | "object" | "array" | "null") as known -> known
            | _ -> "?"
        | _ -> "?"

    let args schema =
        let required = HashSet<string>(StringComparer.Ordinal)

        match property "required" schema with
        | ValueSome values when values.ValueKind = JsonValueKind.Array ->
            for value in values.EnumerateArray() do
                if value.ValueKind = JsonValueKind.String then
                    required.Add(value.GetString()) |> ignore
        | _ -> ()

        match property "properties" schema with
        | ValueSome fields when fields.ValueKind = JsonValueKind.Object ->
            let args =
                fields.EnumerateObject()
                |> Seq.filter (fun field ->
                    field.Name.Length > 0
                    && field.Name.Length <= 64
                    && (field.Name
                        |> Seq.forall (fun c -> Char.IsAsciiLetterOrDigit(c) || c = '_' || c = '-' || c = '.')))
                |> Seq.sortBy (fun field -> not (required.Contains(field.Name)), field.Name)
                |> Seq.truncate 8
                |> Seq.map (fun field ->
                    field.Name
                    + ":"
                    + kind field.Value
                    + (if required.Contains(field.Name) then "!" else ""))
                |> Seq.toArray

            args, fields.GetPropertyCount() - args.Length
        | _ -> [||], 0

[<McpServerToolType>]
type CodeMode =
    [<McpServerTool(Name = "search", Title = "Search FunMCP catalog", ReadOnly = true);
      Description("Discover allowlisted MCP tools. Start with compact, then request schema for an exact tool id when needed. Returns tool revisions for execute; exports TypeScript, Python, F#, or OpenAPI.")>]
    static member Search
        (
            ct: CancellationToken,
            [<Optional;
              DefaultParameterValue("");
              Description("Space-separated terms matched against id, title or description (case-insensitive).")>] query:
                string,
            [<Optional; DefaultParameterValue(5); Description("Page size from 1 to 10.")>] limit: int,
            [<Optional; DefaultParameterValue(0); Description("Zero-based offset. Continue with nextOffset.")>] offset:
                int,
            [<Optional;
              DefaultParameterValue("compact");
              Description("compact (default; name:type! marks required), schema, summary, typescript, python, fsharp, or openapi.")>] format:
                string,
            [<Optional;
              DefaultParameterValue("");
              Description("Page revision from a previous search with the same parameters. Unchanged pages only return their revision.")>] ifRevision:
                string
        ) =
        task {
            try
                if isNull query || query.Length > 256 then
                    Errors.fail "Query must be at most 256 characters."

                match limit, offset with
                | Between 1 10, GtEq 0 -> ()
                | _ -> Errors.fail "Use limit 1–10 and a non-negative offset."

                match format with
                | "compact"
                | "schema"
                | "summary"
                | "typescript"
                | "python"
                | "fsharp"
                | "openapi" -> ()
                | _ -> Errors.fail "Use compact, schema, summary, typescript, python, fsharp, or openapi."

                let servers = Catalog.load ()
                let! all = servers.Values |> Seq.map (Catalog.discover ct) |> Task.WhenAll

                let warnings =
                    if servers.IsEmpty then
                        [|
                            "No upstreams configured. Start the plugin with FUNMCP_CONFIG set to a trusted configuration file."
                        |]
                    else
                        all
                        |> Array.choose (function
                            | Error error -> Some error
                            | Ok _ -> None)

                let terms = query.Split((null: char array), StringSplitOptions.RemoveEmptyEntries)

                let contains (term: string) (text: string) =
                    not (isNull text) && text.Contains(term, StringComparison.OrdinalIgnoreCase)

                let matched = [|
                    for result in all do
                        match result with
                        | Error _ -> ()
                        | Ok tools ->
                            for server, tool in tools do
                                let id = Catalog.id server tool

                                if
                                    terms
                                    |> Array.forall (fun term ->
                                        contains term id || contains term tool.Title || contains term tool.Description)
                                then
                                    yield id, server, tool
                |]

                Array.sortInPlaceBy
                    (fun (id, _, _) ->
                        let rank =
                            if String.Equals(id, query, StringComparison.OrdinalIgnoreCase) then
                                0
                            elif terms |> Array.forall (fun term -> contains term id) then
                                1
                            else
                                2

                        rank, id)
                    matched

                let start = min offset matched.Length
                let count = min limit (matched.Length - start)

                let nextOffset =
                    if start + count < matched.Length then
                        Nullable(start + count)
                    else
                        Nullable()

                let page = Array.sub matched start count

                let keys =
                    page |> Array.map (fun (id, server, tool) -> id, Catalog.revision server tool)

                let pageKey =
                    JsonSerializer.SerializeToUtf8Bytes(
                        {|
                            query = query
                            offset = offset
                            limit = limit
                            format = format
                            total = matched.Length
                            tools = keys |> Array.map (fun (id, revision) -> {| id = id; revision = revision |})
                            warnings = warnings
                        |}
                    )

                let revision = Convert.ToHexString(SHA256.HashData(pageKey))

                if revision = ifRevision then
                    return
                        Result.json {|
                            revision = revision
                            unchanged = true
                        |}
                else
                    match format with
                    | "compact" ->
                        let tools =
                            page
                            |> Array.mapi (fun index (_, _, tool) ->
                                let id, revision = keys[index]
                                let args, moreArgs = Compact.args tool.InputSchema

                                {|
                                    id = id
                                    revision = revision
                                    args = args
                                    moreArgs = moreArgs
                                |})

                        return
                            Result.json {|
                                revision = revision
                                total = matched.Length
                                nextOffset = nextOffset
                                tools = tools
                                warnings = warnings
                            |}
                    | other ->
                        let tools =
                            page
                            |> Array.mapi (fun index (_, _, tool) ->
                                let id, revision = keys[index]

                                {|
                                    id = id
                                    revision = revision
                                    title = tool.Title
                                    description = tool.Description
                                |})

                        let selected () =
                            page |> Array.map (fun (id, _, tool) -> id, tool)

                        match other with
                        | "schema" ->
                            let schemas =
                                page
                                |> Array.map (fun (id, _, tool) -> {|
                                    id = id
                                    inputSchema = tool.InputSchema
                                    outputSchema = tool.OutputSchema
                                |})

                            return
                                Result.json {|
                                    revision = revision
                                    total = matched.Length
                                    nextOffset = nextOffset
                                    tools = tools
                                    schemas = schemas
                                    warnings = warnings
                                |}
                        | "summary" ->
                            return
                                Result.json {|
                                    revision = revision
                                    total = matched.Length
                                    nextOffset = nextOffset
                                    tools = tools
                                    warnings = warnings
                                |}
                        | "openapi" ->
                            let openapi = OpenApi.export (selected ())

                            return
                                Result.json {|
                                    revision = revision
                                    total = matched.Length
                                    nextOffset = nextOffset
                                    openapi = openapi
                                    warnings = warnings
                                |}
                        | language ->
                            let bindings = Bindings.render language (selected ())

                            return
                                Result.json {|
                                    revision = revision
                                    total = matched.Length
                                    nextOffset = nextOffset
                                    tools = tools
                                    bindings = bindings
                                    warnings = warnings
                                |}
            with UserError message ->
                return Result.error message
        }

    [<McpServerTool(Name = "execute", Title = "Run isolated FunMCP code");
      Description("Run a JavaScript or Python function body in a fresh WASM guest. It can only call tools declared with current revisions from search. Only the returned JSON value is visible to the model. On CATALOG_CHANGED, search again before retrying.")>]
    static member Execute
        (
            [<Description("Function body with return. Both languages expose call; JavaScript exposes callJson and Python exposes call_json. These helpers return structured data or parse one JSON text block in JSON mode.")>] code:
                string,
            ct: CancellationToken,
            [<Optional;
              DefaultParameterValue(null: Dictionary<string, string>);
              Description("Map of exact server/tool ids to their individual revisions from search. Omit for pure JS.")>] tools:
                Dictionary<string, string>,
            [<Optional;
              DefaultParameterValue(4096);
              Description("Maximum UTF-8 bytes of final JSON, 256–16384. Oversized results are rejected, not truncated.")>] maxBytes:
                int,
            [<Optional;
              DefaultParameterValue("javascript");
              Description("javascript (default) or python. Python requires the optional WASI runtime.")>] language:
                string
        ) =
        task {
            try
                let guest =
                    match language with
                    | "javascript" -> JavaScript
                    | "python" -> Python
                    | _ -> Errors.fail "Choose language javascript or python."

                match maxBytes with
                | Between 256 16384 -> ()
                | _ -> Errors.fail "Use maxBytes 256–16384."

                let servers =
                    if isNull tools || tools.Count = 0 then
                        Map.empty
                    else
                        Catalog.load ()

                let! value = Runner.run guest servers tools code ct
                let text = value.GetRawText()

                if Encoding.UTF8.GetByteCount(text) > maxBytes then
                    Errors.fail
                        $"Result exceeds maxBytes ({maxBytes}). Return fewer records or project only the requested fields."

                return Result.text text
            with UserError message ->
                return Result.error message
        }

module Program =
    [<EntryPoint>]
    let main _ =
        let builder = Host.CreateApplicationBuilder()
        builder.Logging.ClearProviders() |> ignore

        builder.Logging
            .AddConsole(fun options -> options.LogToStandardErrorThreshold <- LogLevel.Trace)
            .SetMinimumLevel(LogLevel.Warning)
        |> ignore

        builder.Services
            .AddMcpServer(fun options ->
                options.ProtocolVersion <- "2025-11-25"
                options.ServerInfo <- Implementation(Name = "funmcp", Version = "0.1.0")

                options.ServerInstructions <-
                    "Use search to inspect tools and copy their individual revisions into execute.tools. Call only declared ids from JavaScript and return a small JSON result. Search again if the catalog changes.")
            .WithTools([| typeof<CodeMode> |])
            .WithStdioServerTransport()
        |> ignore

        builder.Build().Run()
        0
