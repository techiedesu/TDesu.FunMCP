namespace TDesu.FunMCP

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open TDesu.FSharp.Collections
open TDesu.FSharp.IO
open ModelContextProtocol.Client
open ModelContextProtocol.Protocol

type internal GuestLanguage =
    | JavaScript
    | Python

module internal Runner =
    let private utf8 = UTF8Encoding(false)
    let private maxCalls = 16
    let private maxBridgeBytes = 256 * 1024
    let private maxScriptBytes = 16 * 1024
    let private available = new SemaphoreSlim(4)

    let private write (writer: StreamWriter) (line: string) (ct: CancellationToken) =
        task {
            do! writer.WriteLineAsync(line.AsMemory(), ct)
            do! writer.FlushAsync(ct)
        }

    let private openWorker language =
        let executable, arguments =
            match language with
            | JavaScript -> "node", [| Path.Combine(Catalog.root, "sandbox", "run.mjs") |]
            | Python ->
                let host = Path.Combine(Catalog.root, "artifacts", "python", "host")

                let interpreter =
                    if OperatingSystem.IsWindows() then
                        Path.Combine(host, "Scripts", "python.exe")
                    else
                        Path.Combine(host, "bin", "python")

                if not (File.Exists(interpreter)) then
                    Errors.fail "Python WASI is not installed. Run npm run setup:python in the plugin directory."

                interpreter, [| "-I"; Path.Combine(Catalog.root, "sandbox", "run-python.py") |]

        let start =
            ProcessStartInfo(
                executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = utf8,
                StandardOutputEncoding = utf8
            )

        for argument in arguments do
            start.ArgumentList.Add(argument)

        start.Environment.Clear()

        for name in [ "PATH"; "SystemRoot"; "WINDIR" ] do
            let value = Environment.GetEnvironmentVariable(name)

            if not (isNull value) then
                start.Environment[name] <- value

        try
            Process.Start(start)
        with :? ComponentModel.Win32Exception ->
            match language with
            | JavaScript -> Errors.fail "Cannot launch Node.js. Install Node.js 22+ and make node available on PATH."
            | Python -> Errors.fail "Cannot launch the Python WASI host. Run npm run setup:python."

    let private prepare
        servers
        (revisions: Dictionary<string, string>)
        (sessions: ResizeArray<McpClient * IAsyncDisposable>)
        (changed: CancellationTokenSource)
        (ct: CancellationToken)
        =
        task {
            let allowed = Dictionary<string, McpClient * string>(StringComparer.Ordinal)

            if not (isNull revisions) then
                if revisions.Count > maxCalls then
                    Errors.fail $"Declare at most {maxCalls} tools per execution."

                let groups =
                    revisions
                    |> Seq.map (fun entry ->
                        if isNull entry.Value || entry.Value.Length <> 32 then
                            Errors.fail "Copy tool revisions exactly as returned by search."

                        let server, name = Catalog.resolve servers entry.Key
                        server, (entry.Key, name, entry.Value))
                    |> Seq.groupBy (fun (server, _) -> server.Name)

                for _, requests in groups do
                    let server = fst (Seq.head requests)

                    try
                        let! client = Catalog.connect server ct

                        let subscription =
                            client.RegisterNotificationHandler(
                                "notifications/tools/list_changed",
                                fun _ _ ->
                                    changed.Cancel()
                                    ValueTask()
                            )

                        sessions.Add(client, subscription)
                        let! listed = Catalog.list server client ct
                        let byName = listed |> Seq.map (fun tool -> tool.Name, tool) |> Map.ofSeq

                        for _, (id, name, revision) in requests do
                            let matches =
                                match Map.tryFind name byName with
                                | Some tool ->
                                    let current = Catalog.revision server tool

                                    CryptographicOperations.FixedTimeEquals(
                                        Encoding.ASCII.GetBytes(revision),
                                        Encoding.ASCII.GetBytes(current)
                                    )
                                | None -> false

                            if not matches then
                                Errors.fail
                                    $"CATALOG_CHANGED: '{id}' has a different revision or is unavailable. Run search again."

                            allowed.Add(id, (client, name))
                    with error when Errors.isTransport error && not ct.IsCancellationRequested ->
                        Errors.fail $"Cannot validate the catalog for upstream '{server.Name}'."

            return allowed
        }

    let private call
        (allowed: Dictionary<string, McpClient * string>)
        (name: string)
        (args: JsonElement)
        json
        (ct: CancellationToken)
        =
        task {
            if args.ValueKind <> JsonValueKind.Object then
                Errors.fail "Tool arguments must be a JSON object."

            let client, toolName =
                match Dictionary.tryGetValueV name allowed with
                | ValueSome target -> target
                | ValueNone ->
                    Errors.fail "Tool was not declared in execute.tools. Use its id and revision from search."

            ct.ThrowIfCancellationRequested()

            let arguments = args.Deserialize<Dictionary<string, JsonElement>>()

            let! result =
                client.CallToolAsync(CallToolRequestParams(Name = toolName, Arguments = arguments), ct)

            if result.IsError = Nullable true then
                Errors.fail $"Upstream tool '{name}' reported an error."

            if result.StructuredContent.HasValue then
                return result.StructuredContent.Value
            elif json then
                match result.Content.Count with
                | 1 ->
                    match result.Content[0] with
                    | :? TextContentBlock as block ->
                        try
                            use document = JsonDocument.Parse(block.Text)
                            return document.RootElement.Clone()
                        with :? JsonException ->
                            return Errors.fail $"Tool '{name}' returned text that is not valid JSON."
                    | _ -> return Errors.fail $"Tool '{name}' did not return a single JSON text block."
                | _ -> return Errors.fail $"Tool '{name}' did not return a single JSON text block."
            else
                let text = [|
                    for block in result.Content do
                        match block with
                        | :? TextContentBlock as content -> yield content.Text
                        | _ -> ()
                |]

                if text.Length = 0 then
                    Errors.fail $"Upstream tool '{name}' returned no JSON or text."

                return JsonSerializer.SerializeToElement(text)
        }

    let private serve (worker: Process) language allowed (ct: CancellationToken) =
        task {
            let mutable calls = 0
            let mutable completed = ValueNone

            while ValueOption.isNone completed do
                let! line = worker.StandardOutput.ReadLineAsync(ct)

                if isNull line then
                    match language with
                    | JavaScript ->
                        Errors.fail "JS worker exited before returning a result. Run npm ci in the plugin directory."
                    | Python -> Errors.fail "Python WASI worker exited before returning a result."

                if utf8.GetByteCount(line) > maxBridgeBytes then
                    Errors.fail "Worker returned an oversized protocol message."

                use doc = JsonDocument.Parse(line)
                let message = doc.RootElement

                match message.GetProperty("type").GetString() with
                | "call" ->
                    calls <- calls + 1

                    if calls > maxCalls then
                        Errors.fail $"The script exceeded its {maxCalls}-call budget."

                    let name = message.GetProperty("name").GetString()
                    let args = message.GetProperty("args")
                    let json = message.GetProperty("json").GetBoolean()

                    let failure error =
                        JsonSerializer.Serialize({| ok = false; error = error |})

                    let! reply =
                        task {
                            try
                                if language = Python && utf8.GetByteCount(args.GetRawText()) > 16 * 1024 then
                                    Errors.fail "Tool arguments exceed 16 KiB."

                                let! value = call allowed name args json ct
                                let encoded = JsonSerializer.Serialize({| ok = true; value = value |})

                                return
                                    if utf8.GetByteCount(encoded) <= maxBridgeBytes then
                                        encoded
                                    else
                                        failure
                                            "Upstream result exceeded the 256 KiB bridge limit. Request a smaller page."
                            with
                            | UserError message -> return failure message
                            | error when Errors.isTransport error && not ct.IsCancellationRequested ->
                                return failure "Upstream connection or call failed."
                        }

                    do! write worker.StandardInput reply ct
                | "result" -> completed <- ValueSome(message.GetProperty("value").Clone())
                | "error" ->
                    let detail = message.GetProperty("error").GetString()

                    if String.IsNullOrEmpty(detail) || utf8.GetByteCount(detail) > 1024 then
                        Errors.fail "Execution worker returned an invalid or oversized diagnostic."

                    Errors.fail detail
                | _ -> Errors.fail "Invalid response from the execution worker."

            return completed.Value
        }

    let private stop (worker: Process) =
        try
            if not worker.HasExited then
                worker.Kill(entireProcessTree = true)
        with :? InvalidOperationException ->
            ()

    let run language servers revisions (code: string) (ct: CancellationToken) =
        task {
            if String.IsNullOrWhiteSpace(code) || utf8.GetByteCount(code) > maxScriptBytes then
                Errors.fail "Code must be a non-empty function body of at most 16 KiB."

            if not (available.Wait(0)) then
                Errors.fail "All four execution workers are busy."

            try
                use changed = new CancellationTokenSource()
                use deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, changed.Token)
                deadline.CancelAfter(TimeSpan.FromSeconds(15.0))
                let token = deadline.Token
                let sessions = ResizeArray<McpClient * IAsyncDisposable>()

                use _cleanup =
                    { new IAsyncDisposable with
                        member _.DisposeAsync() =
                            ValueTask(
                                task {
                                    let dispose (client: McpClient, subscription: IAsyncDisposable) =
                                        task {
                                            use _client = client
                                            use _subscription = subscription
                                            return ()
                                        }

                                    let! _ = sessions |> Seq.map dispose |> Task.WhenAll
                                    return ()
                                }
                            )
                    }

                try
                    let! allowed = prepare servers revisions sessions changed token
                    token.ThrowIfCancellationRequested()
                    use worker = openWorker language
                    use stopOnce = Disposable.createOnce (fun () -> stop worker)
                    use _stop = token.Register(fun () -> stopOnce.Dispose())
                    worker.BeginErrorReadLine()
                    do! write worker.StandardInput (JsonSerializer.Serialize({| code = code |})) token
                    let! result = serve worker language allowed token
                    token.ThrowIfCancellationRequested()
                    return result
                with
                | _ when ct.IsCancellationRequested -> return raise (OperationCanceledException(ct))
                | _ when changed.IsCancellationRequested ->
                    return
                        Errors.fail
                            "CATALOG_CHANGED: an upstream announced a change during execution. Run search again."
                | _ when deadline.IsCancellationRequested ->
                    return Errors.fail "Execution exceeded its 15-second deadline."
            finally
                available.Release() |> ignore
        }
