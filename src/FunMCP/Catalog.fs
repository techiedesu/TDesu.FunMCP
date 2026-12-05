namespace TDesu.FunMCP

open System
open System.Collections.Generic
open System.IO
open System.Net.Http
open System.Security.Cryptography
open System.Text.Json
open System.Text.Json.Serialization
open System.Text.RegularExpressions
open System.Threading
open ModelContextProtocol
open ModelContextProtocol.Client
open ModelContextProtocol.Protocol

exception UserError of string

module internal Errors =
    let fail message = raise (UserError message)

    let isTransport (error: exn) =
        match error with
        | :? McpException
        | :? IOException
        | :? HttpRequestException
        | :? ComponentModel.Win32Exception
        | :? InvalidOperationException
        | :? TimeoutException
        | :? OperationCanceledException -> true
        | _ -> false

type internal Endpoint =
    | Stdio of command: string * args: string array * cwd: string * envFromEnv: Dictionary<string, string>
    | Http of uri: Uri * headersFromEnv: Dictionary<string, string>

type internal Server = {
    Name: string
    Endpoint: Endpoint
    Route: string
    Allow: Set<string>
}

[<CLIMutable>]
type RawServer = {
    Name: string
    Url: string
    Command: string
    Args: string array
    Cwd: string
    HeadersFromEnv: Dictionary<string, string>
    EnvFromEnv: Dictionary<string, string>
    Allow: string array
}

[<CLIMutable>]
type RawConfig = { Servers: RawServer array }

module internal Catalog =

    let private options =
        JsonSerializerOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)

    let private sessionKey = RandomNumberGenerator.GetBytes(32)

    let private httpClient =
        new HttpClient(new SocketsHttpHandler(AllowAutoRedirect = false, UseCookies = false))

    let private serverName =
        Regex(@"\A[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant)

    let private toolName =
        Regex(@"\A[A-Za-z0-9_.-]{1,128}\z", RegexOptions.CultureInvariant)

    let root =
        match Environment.GetEnvironmentVariable("FUNMCP_ROOT") with
        | value when String.IsNullOrWhiteSpace(value) -> Directory.GetCurrentDirectory()
        | value -> Path.GetFullPath(value)

    let private parseServer directory (raw: RawServer) =
        if isNull (box raw) || isNull raw.Name || not (serverName.IsMatch(raw.Name)) then
            Errors.fail "Each upstream requires a name of 1–64 ASCII letters, digits, underscores, or hyphens."

        let invalid message =
            Errors.fail $"Upstream '{raw.Name}': {message}"

        if
            isNull raw.Allow
            || raw.Allow.Length = 0
            || raw.Allow
               |> Array.exists (fun name -> isNull name || not (toolName.IsMatch(name)))
        then
            invalid "allow must contain exact MCP tool names, not patterns."

        let endpoint =
            match raw.Url, raw.Command with
            | null, command when not (String.IsNullOrWhiteSpace(command)) ->
                if not (isNull raw.HeadersFromEnv) then
                    invalid "headersFromEnv is only supported with url."

                let args = if isNull raw.Args then [||] else raw.Args

                if args |> Array.exists isNull then
                    invalid "args must contain strings."

                let cwd =
                    if isNull raw.Cwd then
                        directory
                    else
                        Path.GetFullPath(raw.Cwd, directory)

                let executable =
                    if command.Contains('/') || command.Contains('\\') then
                        Path.GetFullPath(command, cwd)
                    else
                        command

                Stdio(executable, args, cwd, raw.EnvFromEnv)
            | url, null when not (String.IsNullOrWhiteSpace(url)) ->
                if not (isNull raw.Args && isNull raw.Cwd && isNull raw.EnvFromEnv) then
                    invalid "args, cwd and envFromEnv are only supported with command."

                match Uri.TryCreate(url, UriKind.Absolute) with
                | true, uri when
                    (uri.Scheme = Uri.UriSchemeHttps
                     || (uri.Scheme = Uri.UriSchemeHttp && uri.IsLoopback))
                    && uri.UserInfo = ""
                    && uri.Fragment = ""
                    ->
                    Http(uri, raw.HeadersFromEnv)
                | _ -> invalid "url must use HTTPS or loopback HTTP, without credentials or a fragment."
            | _ -> invalid "set exactly one of command or url."

        let envRefs (items: Dictionary<string, string>) =
            if isNull items then
                [||]
            else
                items
                |> Seq.sortBy _.Key
                |> Seq.map (fun entry -> {|
                    name = entry.Key
                    source = entry.Value
                |})
                |> Seq.toArray

        let route =
            match endpoint with
            | Stdio(command, args, cwd, refs) ->
                JsonSerializer.Serialize(
                    {|
                        command = command
                        args = args
                        cwd = cwd
                        env = envRefs refs
                    |}
                )
            | Http(uri, refs) ->
                JsonSerializer.Serialize(
                    {|
                        url = uri.AbsoluteUri
                        headers = envRefs refs
                    |}
                )

        {
            Name = raw.Name
            Endpoint = endpoint
            Route = route
            Allow = Set.ofArray raw.Allow
        }

    let load () =
        let explicitPath = Environment.GetEnvironmentVariable("FUNMCP_CONFIG")

        if String.IsNullOrWhiteSpace(explicitPath) then
            Map.empty
        else
            try
                let path = Path.GetFullPath(explicitPath)
                use file = File.OpenRead(path)
                let raw = JsonSerializer.Deserialize<RawConfig>(file, options)

                if isNull (box raw) || isNull raw.Servers then
                    Errors.fail "Configuration must contain a servers array."

                let directory = Path.GetDirectoryName(path)

                (Map.empty, raw.Servers)
                ||> Array.fold (fun servers item ->
                    let server = parseServer directory item

                    if Map.containsKey server.Name servers then
                        Errors.fail $"Duplicate upstream name '{server.Name}'."

                    Map.add server.Name server servers)
            with
            | :? IOException -> Errors.fail "Cannot open the upstream configuration. Check FUNMCP_CONFIG."
            | :? UnauthorizedAccessException -> Errors.fail "Upstream configuration is not readable."
            | :? JsonException as error -> Errors.fail $"Invalid upstream configuration at {error.Path}."
            | :? ArgumentException -> Errors.fail "Invalid path in upstream configuration."

    let id (server: Server) (tool: Tool) = $"{server.Name}/{tool.Name}"

    let revision (server: Server) (tool: Tool) =
        let data =
            JsonSerializer.SerializeToUtf8Bytes(
                {|
                    server = server.Name
                    route = server.Route
                    name = tool.Name
                    title = tool.Title
                    description = tool.Description
                    input = tool.InputSchema
                    output = tool.OutputSchema
                |}
            )

        let hash = HMACSHA256.HashData(sessionKey, data)
        Convert.ToHexString(hash.AsSpan(0, 16))

    let permitted (server: Server) (tool: Tool) =
        server.Allow.Contains(tool.Name)
        && not (isNull tool.Annotations)
        && tool.Annotations.ReadOnlyHint = Nullable true

    let resolve (servers: Map<string, Server>) (id: string) =
        let slash = id.IndexOf('/')

        if slash <= 0 then
            Errors.fail "Use the exact server/tool id from search."

        let name = id.Substring(slash + 1)

        match Map.tryFind (id.Substring(0, slash)) servers with
        | Some server when server.Allow.Contains(name) -> server, name
        | _ -> Errors.fail $"CATALOG_CHANGED: '{id}' is no longer available. Run search again."

    let private environmentVariable (server: Server) (name: string) =
        if String.IsNullOrWhiteSpace(name) || name.Contains('=') || name.Contains('\u0000') then
            Errors.fail $"Upstream '{server.Name}' has an invalid environment reference."

        let value = Environment.GetEnvironmentVariable(name)

        if String.IsNullOrEmpty(value) then
            Errors.fail $"Upstream '{server.Name}' is missing an environment variable."

        value

    let connect (server: Server) (ct: CancellationToken) =
        let transport: IClientTransport =
            match server.Endpoint with
            | Stdio(command, args, cwd, fromEnv) ->
                let env = StdioClientTransportOptions.GetDefaultEnvironmentVariables()

                if not (isNull fromEnv) then
                    for KeyValue(variable, source) in fromEnv do
                        env[variable] <- environmentVariable server source

                StdioClientTransport(
                    StdioClientTransportOptions(
                        Name = server.Name,
                        Command = command,
                        Arguments = args,
                        WorkingDirectory = cwd,
                        ShutdownTimeout = TimeSpan.FromSeconds(1.0),
                        InheritEnvironmentVariables = false,
                        EnvironmentVariables = env
                    )
                )
            | Http(uri, fromEnv) ->
                let headers = Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)

                if not (isNull fromEnv) then
                    for KeyValue(header, source) in fromEnv do
                        headers.Add(header, environmentVariable server source)

                HttpClientTransport(
                    HttpClientTransportOptions(
                        Name = server.Name,
                        Endpoint = uri,
                        TransportMode = HttpTransportMode.StreamableHttp,
                        AdditionalHeaders = headers
                    ),
                    httpClient
                )

        McpClient.CreateAsync(transport, cancellationToken = ct)

    let list (server: Server) (client: McpClient) (ct: CancellationToken) =
        task {
            let! listed = client.ListToolsAsync(cancellationToken = ct)

            return [|
                for item in listed do
                    if permitted server item.ProtocolTool then
                        yield item.ProtocolTool
            |]
        }

    let discover (ct: CancellationToken) (server: Server) =
        task {
            use timeout =
                TDesu.FSharp.Concurrency.CancellationToken.linked (TimeSpan.FromSeconds(5.0)) ct

            try
                use! client = connect server timeout.Token
                let! tools = list server client timeout.Token
                return Ok(tools |> Array.map (fun tool -> server, tool))
            with
            | UserError message -> return Error message
            | error when Errors.isTransport error && not ct.IsCancellationRequested ->
                let message =
                    if timeout.IsCancellationRequested then
                        "catalog deadline exceeded"
                    else
                        "catalog unavailable"

                return Error $"Upstream '{server.Name}': {message}."
        }
