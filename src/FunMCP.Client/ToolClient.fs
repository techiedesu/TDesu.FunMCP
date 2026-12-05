namespace TDesu.FunMCP.Client

open System
open System.Collections.Generic
open System.Text.Json
open System.Threading
open ModelContextProtocol.Client
open ModelContextProtocol.Protocol

type ToolClient(sessions: seq<string * McpClient>) =
    static let json = JsonSerializerOptions(JsonSerializerDefaults.Web)
    let configured = Dictionary<string, McpClient>(StringComparer.Ordinal)

    do
        for alias, client in sessions do
            if String.IsNullOrWhiteSpace(alias) || alias.Contains('/') then
                invalidArg (nameof sessions) "MCP aliases must be non-empty and cannot contain '/'."

            configured.Add(alias, client)

    member _.CallAsync<'Result>
        (id: string, arguments: IReadOnlyDictionary<string, JsonElement>, ct: CancellationToken)
        =
        task {
            let slash = id.IndexOf('/')

            if slash <= 0 || slash = id.Length - 1 || id.IndexOf('/', slash + 1) >= 0 then
                invalidArg (nameof id) "Use an exact MCP alias/tool id."

            let parameters =
                match arguments with
                | :? IDictionary<string, JsonElement> as dictionary -> dictionary
                | _ ->
                    Dictionary<string, JsonElement>(arguments, StringComparer.Ordinal)
                    :> IDictionary<string, JsonElement>

            let alias = id.Substring(0, slash)

            let client =
                match configured.TryGetValue(alias) with
                | true, client -> client
                | _ -> invalidArg (nameof id) $"Unknown MCP alias '{alias}'."

            let! result =
                client.CallToolAsync(CallToolRequestParams(Name = id.Substring(slash + 1), Arguments = parameters), ct)

            if result.IsError = Nullable true then
                invalidOp $"MCP tool '{id}' reported an error."

            let value =
                match Option.ofNullable result.StructuredContent with
                | Some structured -> structured
                | None ->
                    let text = [|
                        for block in result.Content do
                            match block with
                            | :? TextContentBlock as content -> yield content.Text
                            | _ -> ()
                    |]

                    if text.Length = 0 then
                        invalidOp $"MCP tool '{id}' returned no JSON or text."

                    JsonSerializer.SerializeToElement(text)

            return value.Deserialize<'Result>(json)
        }
