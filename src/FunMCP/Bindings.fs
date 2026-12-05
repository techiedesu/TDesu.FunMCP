namespace TDesu.FunMCP

open System
open System.Collections.Generic
open System.Text
open System.Text.Json
open ModelContextProtocol.Protocol

module internal Bindings =
    type private Shape =
        | Unknown
        | Null
        | Boolean
        | Number
        | Integer
        | String
        | Array of Shape
        | Map of Shape
        | Object of (string * bool * Shape) list
        | Union of Shape list

    let private property (name: string) (schema: JsonElement) =
        let mutable value = Unchecked.defaultof<JsonElement>

        if schema.ValueKind = JsonValueKind.Object && schema.TryGetProperty(name, &value) then
            Some value
        else
            None

    let private requiredNames (schema: JsonElement) =
        let names = HashSet<string>(StringComparer.Ordinal)

        match property "required" schema with
        | Some required when required.ValueKind = JsonValueKind.Array ->
            for name in required.EnumerateArray() do
                if name.ValueKind = JsonValueKind.String then
                    names.Add(name.GetString()) |> ignore
        | _ -> ()

        names

    let rec private shape depth (schema: JsonElement) =
        if
            depth = 0
            || schema.ValueKind <> JsonValueKind.Object
            || Option.isSome (property "$ref" schema)
        then
            Unknown
        else
            let shapeForType kind =
                match kind with
                | "null" -> Null
                | "boolean" -> Boolean
                | "number" -> Number
                | "integer" -> Integer
                | "string" -> String
                | "array" ->
                    let item =
                        match property "prefixItems" schema, property "items" schema with
                        | None, Some items when items.ValueKind = JsonValueKind.Object -> shape (depth - 1) items
                        | _ -> Unknown

                    Array item
                | "object" ->
                    let fields =
                        match property "properties" schema with
                        | Some properties when properties.ValueKind = JsonValueKind.Object ->
                            let required = requiredNames schema

                            [
                                for field in properties.EnumerateObject() do
                                    yield field.Name, required.Contains(field.Name), shape (depth - 1) field.Value
                            ]
                        | _ -> []

                    if not (List.isEmpty fields) then
                        Object fields
                    else
                        match property "additionalProperties" schema, property "patternProperties" schema with
                        | Some additional, None when additional.ValueKind = JsonValueKind.Object ->
                            Map(shape (depth - 1) additional)
                        | _ -> Map Unknown
                | _ -> Unknown

            match property "type" schema with
            | Some kind when kind.ValueKind = JsonValueKind.String -> shapeForType (kind.GetString())
            | Some kinds when kinds.ValueKind = JsonValueKind.Array ->
                let choices =
                    [
                        for kind in kinds.EnumerateArray() do
                            if kind.ValueKind = JsonValueKind.String then
                                yield shapeForType (kind.GetString())
                            else
                                yield Unknown
                    ]
                    |> List.distinct

                if List.contains Unknown choices || List.isEmpty choices then
                    Unknown
                elif List.length choices = 1 then
                    List.head choices
                else
                    Union choices
            | _ -> Unknown

    let private tsLiteral (text: string) = JsonSerializer.Serialize(text)

    let private pyLiteral (text: string) =
        let output = StringBuilder("\"")

        for c in text do
            match c with
            | '"' -> output.Append("\\\"") |> ignore
            | '\\' -> output.Append("\\\\") |> ignore
            | '\n' -> output.Append("\\n") |> ignore
            | '\r' -> output.Append("\\r") |> ignore
            | '\t' -> output.Append("\\t") |> ignore
            | c when c < ' ' -> output.Append("\\u").Append((int c).ToString("x4")) |> ignore
            | _ -> output.Append(c) |> ignore

        output.Append('"').ToString()

    let rec private tsType value =
        match value with
        | Unknown -> "unknown"
        | Null -> "null"
        | Boolean -> "boolean"
        | Number
        | Integer -> "number"
        | String -> "string"
        | Array item -> "Array<" + tsType item + ">"
        | Map item -> "Record<string, " + tsType item + ">"
        | Object fields ->
            "{ "
            + (fields
               |> List.map (fun (name, required, field) ->
                   tsLiteral name + (if required then ": " else "?: ") + tsType field)
               |> String.concat "; ")
            + " }"
        | Union choices -> "(" + (choices |> List.map tsType |> String.concat " | ") + ")"

    let private append (output: StringBuilder) (text: string) = output.AppendLine(text) |> ignore

    let private renderTypeScript (tools: (string * Tool) array) =
        let output = StringBuilder()
        append output "// call(name, args) must resolve to the structured result, not the MCP result envelope."
        append output "export type Call = (name: string, args: Record<string, unknown>) => Promise<unknown>;"
        append output ""
        append output "export function createTools(call: Call) {"
        append output "  return {"

        for name, tool in tools do
            let argument =
                match shape 8 tool.InputSchema with
                | Unknown -> "Record<string, unknown>"
                | known -> tsType known

            let result =
                tool.OutputSchema
                |> Option.ofNullable
                |> Option.map (shape 8 >> tsType)
                |> Option.defaultValue "unknown"

            let id = tsLiteral name

            append
                output
                ("    "
                 + id
                 + ": (args: "
                 + argument
                 + "): Promise<"
                 + result
                 + "> => call("
                 + id
                 + ", args) as Promise<"
                 + result
                 + ">,")

        append output "  } as const;"
        append output "}"
        output.ToString()

    let private renderPython (tools: (string * Tool) array) =
        let definitions = ResizeArray<string>()
        let mutable nextName = 0

        let rec pyType value =
            match value with
            | Unknown -> "Any"
            | Null -> "None"
            | Boolean -> "bool"
            | Number -> "float | int"
            | Integer -> "int"
            | String -> "str"
            | Array item -> "list[" + pyType item + "]"
            | Map item -> "dict[str, " + pyType item + "]"
            | Union choices -> "(" + (choices |> List.map pyType |> String.concat " | ") + ")"
            | Object fields ->
                let members = [
                    for name, required, field in fields do
                        let annotation = pyType field

                        yield
                            pyLiteral name
                            + ": "
                            + (if required then
                                   annotation
                               else
                                   "NotRequired[" + annotation + "]")
                ]

                let typeName = "_Shape" + string nextName
                nextName <- nextName + 1

                definitions.Add(
                    typeName
                    + " = TypedDict("
                    + pyLiteral typeName
                    + ", {"
                    + String.concat ", " members
                    + "})"
                )

                typeName

        let signatures = [
            for name, tool in tools do
                let argument = pyType (shape 8 tool.InputSchema)

                let result =
                    tool.OutputSchema
                    |> Option.ofNullable
                    |> Option.map (shape 8 >> pyType)
                    |> Option.defaultValue "Any"

                yield name, argument, result
        ]

        let output = StringBuilder()
        append output "from typing import Any, Awaitable, Callable, Literal, Mapping, NotRequired, TypedDict, overload"
        append output ""
        append output "# call(name, args) must resolve to the structured result, not the MCP result envelope."
        append output "Call = Callable[[str, Mapping[str, Any]], Awaitable[Any]]"

        for definition in definitions do
            append output ""
            append output definition

        append output ""
        append output "class Bindings:"
        append output "    def __init__(self, call: Call) -> None:"
        append output "        self._call = call"
        append output ""

        for name, argument, result in signatures do
            append output "    @overload"

            append
                output
                ("    async def execute(self, name: Literal["
                 + pyLiteral name
                 + "], args: "
                 + argument
                 + ") -> "
                 + result
                 + ": ...")

            append output ""

        if not (List.isEmpty signatures) then
            append output "    @overload"
            append output "    async def execute(self, name: str, args: Mapping[str, Any]) -> Any: ..."
            append output ""

        append output "    async def execute(self, name: str, args: Mapping[str, Any]) -> Any:"
        append output "        return await self._call(name, args)"
        output.ToString()

    let private fsharpIdentifier (prefix: string) (name: string) =
        let identifier = StringBuilder(prefix)

        for character in name do
            if
                (character >= 'a' && character <= 'z')
                || (character >= 'A' && character <= 'Z')
                || (character >= '0' && character <= '9')
            then
                identifier.Append(character) |> ignore
            else
                identifier.Append("_u").Append((int character).ToString("X4")).Append('_')
                |> ignore

        identifier.ToString()

    let rec private fsharpType value =
        match value with
        | Boolean -> "bool"
        | Number -> "float"
        | Integer -> "int64"
        | String -> "string"
        | Array item -> fsharpType item + " array"
        | Map item -> "Dictionary<string, " + fsharpType item + ">"
        | Unknown
        | Null
        | Object _
        | Union _ -> "JsonElement"

    let private fsharpFields fields =
        let names = fields |> List.map (fun (name, _, _) -> name)
        List.length names = (names |> List.distinct |> List.length)

    let private renderFSharp (tools: (string * Tool) array) =
        let output = StringBuilder()
        append output "module TDesu.FunMCP.Generated.Tools"
        append output ""
        append output "open System"
        append output "open System.Collections.Generic"
        append output "open System.Text.Json"
        append output "open System.Text.Json.Serialization"
        append output "open System.Threading"
        append output "open System.Threading.Tasks"

        for name, tool in tools do
            let functionName = fsharpIdentifier "Tool_" name
            let input = shape 8 tool.InputSchema

            let inputFields =
                match input with
                | Object fields when fsharpFields fields -> Some fields
                | _ -> None

            let outputFields =
                match tool.OutputSchema |> Option.ofNullable |> Option.map (shape 8) with
                | Some(Object fields) when fsharpFields fields && List.forall (fun (_, required, _) -> required) fields ->
                    Some fields
                | _ -> None

            let inputType = functionName + "_Input"
            let resultType = functionName + "_Result"

            match inputFields with
            | Some fields ->
                append output ""
                append output ("type " + inputType + " =")
                append output "    {"

                for fieldName, required, field in fields do
                    append
                        output
                        ("        "
                         + fsharpIdentifier "Field_" fieldName
                         + ": "
                         + (if required then
                                fsharpType field
                            else
                                fsharpType field + " option"))

                append output "    }"
            | None -> ()

            match outputFields with
            | Some fields ->
                append output ""
                append output "[<CLIMutable>]"
                append output ("type " + resultType + " =")
                append output "    {"

                for fieldName, _, field in fields do
                    append output ("        [<JsonPropertyName(" + tsLiteral fieldName + ")>]")
                    append output ("        " + fsharpIdentifier "Field_" fieldName + ": " + fsharpType field)

                append output "    }"
            | None -> ()

            let argumentType =
                match inputFields, input with
                | Some _, _ -> inputType
                | None, Map item -> "IReadOnlyDictionary<string, " + fsharpType item + ">"
                | _ -> "IReadOnlyDictionary<string, JsonElement>"

            let result =
                match outputFields, tool.OutputSchema |> Option.ofNullable |> Option.map (shape 8) with
                | Some _, _ -> resultType
                | None, Some value -> fsharpType value
                | _ -> "JsonElement"

            append output ""

            append
                output
                ("let "
                 + functionName
                 + " (client: TDesu.FunMCP.Client.ToolClient) (args: "
                 + argumentType
                 + ") (ct: CancellationToken) : Task<"
                 + result
                 + "> =")

            match inputFields, input with
            | Some fields, _ ->
                append output "    let arguments = Dictionary<string, JsonElement>(StringComparer.Ordinal)"

                for fieldName, required, _ in fields do
                    let value = "args." + fsharpIdentifier "Field_" fieldName
                    let encodedName = tsLiteral fieldName

                    if required then
                        append
                            output
                            ("    arguments.Add("
                             + encodedName
                             + ", JsonSerializer.SerializeToElement("
                             + value
                             + "))")
                    else
                        append output ("    match " + value + " with")

                        append
                            output
                            ("    | Some value -> arguments.Add("
                             + encodedName
                             + ", JsonSerializer.SerializeToElement(value))")

                        append output "    | None -> ()"

                append output ("    client.CallAsync<" + result + ">(" + tsLiteral name + ", arguments, ct)")
            | None, Map item when item <> Unknown ->
                append output "    let arguments = Dictionary<string, JsonElement>(StringComparer.Ordinal)"
                append output "    for KeyValue(key, value) in args do"
                append output "        arguments.Add(key, JsonSerializer.SerializeToElement(value))"
                append output ("    client.CallAsync<" + result + ">(" + tsLiteral name + ", arguments, ct)")
            | _ -> append output ("    client.CallAsync<" + result + ">(" + tsLiteral name + ", args, ct)")

        output.ToString()

    let render (language: string) (tools: (string * Tool) array) : string =
        match language with
        | "typescript" -> renderTypeScript tools
        | "python" -> renderPython tools
        | "fsharp" -> renderFSharp tools
        | _ -> invalidArg (nameof language) "Expected 'typescript', 'python', or 'fsharp'."
