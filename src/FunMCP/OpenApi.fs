namespace TDesu.FunMCP

open System
open System.Collections.Generic
open System.Text.Json
open System.Text.Json.Nodes
open ModelContextProtocol.Protocol

module internal OpenApi =
    let private rebase (pointer: string) (schema: JsonElement) =
        let root = JsonNode.Parse(schema.GetRawText())

        let rec visit (node: JsonNode) =
            match node with
            | :? JsonObject as fields when not (fields.ContainsKey("$id")) ->
                for key in [ "$ref"; "$dynamicRef" ] do
                    match fields[key] with
                    | :? JsonValue as value ->
                        match value.TryGetValue<string>() with
                        | true, reference when reference = "#" || reference.StartsWith("#/", StringComparison.Ordinal) ->
                            fields[key] <- JsonValue.Create(pointer + reference.Substring(1))
                        | _ -> ()
                    | _ -> ()

                for key in
                    [
                        "$defs"
                        "definitions"
                        "properties"
                        "patternProperties"
                        "dependentSchemas"
                        "dependencies"
                    ] do
                    match fields[key] with
                    | :? JsonObject as children ->
                        for entry in children do
                            visit entry.Value
                    | _ -> ()

                for key in [ "allOf"; "anyOf"; "oneOf"; "prefixItems"; "items" ] do
                    match fields[key] with
                    | :? JsonArray as children ->
                        for child in children do
                            visit child
                    | child -> visit child

                for key in
                    [
                        "additionalItems"
                        "additionalProperties"
                        "contains"
                        "contentSchema"
                        "else"
                        "if"
                        "not"
                        "propertyNames"
                        "then"
                        "unevaluatedItems"
                        "unevaluatedProperties"
                    ] do
                    visit fields[key]
            | _ -> ()

        visit root
        root

    let export (tools: (string * Tool) array) =
        let schemas = Dictionary<string, JsonNode>(StringComparer.Ordinal)
        let names = Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)

        for id, tool in tools do
            let prefix = id.Replace('/', '.')
            let refs = Dictionary<string, string>()

            let add kind key schema =
                let pointer = "#/components/schemas/" + key
                schemas.Add(key, rebase pointer schema)
                refs.Add(kind, pointer)

            add "input" (prefix + ".Input") tool.InputSchema

            if tool.OutputSchema.HasValue then
                add "output" (prefix + ".Output") tool.OutputSchema.Value

            names.Add(id, refs)

        let document = JsonObject()
        document["openapi"] <- JsonValue.Create("3.1.0")

        document["info"] <-
            JsonSerializer.SerializeToNode(
                {|
                    title = "FunMCP tool schemas"
                    version = "1.0.0"
                |}
            )

        document["components"] <- JsonSerializer.SerializeToNode({| schemas = schemas |})
        document["x-mcp-tools"] <- JsonSerializer.SerializeToNode(names)
        document
