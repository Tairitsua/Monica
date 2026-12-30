using System.Text;
using System.Text.Json;
using Monica.AI.Skills.AgentCapabilities.Services;
using Monica.AI.Mcp.Internal;
using Monica.AI.Skills;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Services;

/// <summary>
/// Renders and writes deterministic agent skill packs that expose one Monica-hosted HTTP MCP server
/// through plain HTTP helper scripts instead of a registered MCP client.
/// </summary>
/// <remarks>
/// A pack contains a <c>SKILL.md</c> invocation contract, a full tool reference with input schemas, and
/// environment-agnostic helper scripts (bash and PowerShell) that call the server's stateless Streamable
/// HTTP endpoint. Rendering is deterministic for one server version and tool catalog, so callers can pin
/// releases by the embedded <see cref="McpToolSchemaDigest"/> value.
/// </remarks>
internal sealed class McpSkillPackExporter
{
    private const string SKILL_FILE = "SKILL.md";
    private const string TOOL_REFERENCE_DIRECTORY = "references/tools";
    private const string BASH_SCRIPT_FILE = "scripts/mcp-call.sh";
    private const string POWERSHELL_SCRIPT_FILE = "scripts/mcp-call.ps1";

    private readonly MonicaMcpCatalog catalog;

    /// <summary>
    /// Creates the skill pack exporter bound to the local MCP server catalog.
    /// </summary>
    public McpSkillPackExporter(MonicaMcpCatalog catalog)
    {
        this.catalog = catalog;
    }

    /// <summary>
    /// Renders the skill pack for one local HTTP MCP server.
    /// </summary>
    /// <remarks>
    /// The endpoint is formatted once as an ASCII URI, with internationalized DNS host names converted to Punycode.
    /// Pack metadata, documentation, and both helper scripts share that endpoint; each script embeds it as a
    /// quoted literal of its shell language.
    /// </remarks>
    /// <param name="serverName">Logical MCP server name in the local catalog.</param>
    /// <param name="endpointUrl">Absolute HTTP endpoint the helper scripts call by default.</param>
    /// <returns>The rendered pack with deterministic file contents.</returns>
    /// <exception cref="ArgumentException">The endpoint is not an absolute HTTP or HTTPS URL or cannot be represented as ASCII.</exception>
    /// <exception cref="KeyNotFoundException">No local MCP server with that name exists.</exception>
    /// <exception cref="InvalidOperationException">The server does not use HTTP transport.</exception>
    public McpSkillPack Render(string serverName, Uri endpointUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverName);
        ArgumentNullException.ThrowIfNull(endpointUrl);
        if (!endpointUrl.IsAbsoluteUri || endpointUrl.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException($"Endpoint URL '{endpointUrl}' must be an absolute HTTP or HTTPS URL.");
        }

        var entry = catalog.FindLocalServer(serverName)
            ?? throw new KeyNotFoundException($"MCP server '{serverName}' was not found in the local catalog.");
        if (entry.TransportKind != McpServerTransportKind.Http)
        {
            throw new InvalidOperationException(
                $"MCP server '{serverName}' does not use HTTP transport and cannot be exported as an agent skill pack.");
        }

        var tools = entry.Tools
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .ToList();
        var digest = McpToolSchemaDigest.Compute(
            tools.Select(tool => JsonSerializer.SerializeToElement(
                    tool.SdkTool.ProtocolTool,
                    ModelContextProtocol.McpJsonUtilities.DefaultOptions))
                .ToList());

        var exportEndpoint = FormatExportEndpoint(endpointUrl);
        var skillName = DeriveSkillName(entry.Definition.Name);
        return new McpSkillPack(
            skillName,
            entry.Definition.Name,
            string.IsNullOrWhiteSpace(entry.Definition.Title) ? entry.Definition.Name : entry.Definition.Title,
            entry.Definition.Version,
            exportEndpoint,
            DeriveEndpointEnvironmentVariable(entry.Definition.Name),
            digest,
            tools.Count,
        [
            new McpSkillPackFile(SKILL_FILE, RenderSkillMarkdown(entry, tools, exportEndpoint, digest)),
            new McpSkillPackFile("references/tools.json", JsonSerializer.Serialize(
                entry.Manifest with { Entries = entry.Manifest.Entries.Where(row =>
                    row.Disposition == ToolDisposition.Published).ToArray() }, JsonSerializerOptions.Web)),
            .. tools.Select(tool => new McpSkillPackFile(
                $"{TOOL_REFERENCE_DIRECTORY}/{tool.Name}.md",
                RenderToolFile(tool))),
            new McpSkillPackFile(BASH_SCRIPT_FILE, RenderBashScript(entry, exportEndpoint)),
            new McpSkillPackFile(POWERSHELL_SCRIPT_FILE, RenderPowerShellScript(entry, exportEndpoint))
        ]);
    }

    /// <summary>
    /// Writes a rendered pack below one target skills directory, refusing to overwrite existing content.
    /// </summary>
    /// <param name="pack">The rendered pack.</param>
    /// <param name="targetRoot">Absolute directory that receives <c>targetRoot/skillName</c>.</param>
    /// <returns>The export result with absolute written paths.</returns>
    /// <exception cref="InvalidOperationException">The target skill directory already exists.</exception>
    public McpSkillPackExportResult WriteToDirectory(McpSkillPack pack, string targetRoot)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);

        var skillDirectoryPath = Path.Combine(Path.GetFullPath(targetRoot), pack.SkillName);
        if (Directory.Exists(skillDirectoryPath))
        {
            throw new InvalidOperationException(
                $"Skill directory '{skillDirectoryPath}' already exists. Remove it and export again.");
        }

        if (File.Exists(skillDirectoryPath))
        {
            throw new InvalidOperationException(
                $"Skill target '{skillDirectoryPath}' exists and is a file.");
        }

        var writtenFiles = new List<string>();
        try
        {
            foreach (var file in pack.Files)
            {
                var path = Path.Combine(skillDirectoryPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Skill packs are byte-deterministic artifacts; force canonical LF regardless
                // of any platform-newline text embedded by the render pipeline.
                File.WriteAllText(path, file.Content.Replace("\r\n", "\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (!OperatingSystem.IsWindows() && file.RelativePath.EndsWith(".sh", StringComparison.Ordinal))
                {
                    File.SetUnixFileMode(
                        path,
                        File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                }

                writtenFiles.Add(path);
            }
        }
        catch
        {
            try
            {
                Directory.Delete(skillDirectoryPath, recursive: true);
            }
            catch
            {
                // Best-effort cleanup; the original failure is the actionable error.
            }

            throw;
        }

        return new McpSkillPackExportResult(pack, skillDirectoryPath, writtenFiles);
    }

    /// <summary>
    /// Formats the validated endpoint as an ASCII URI shared by every skill pack export surface.
    /// </summary>
    /// <param name="endpointUrl">An absolute HTTP or HTTPS URL.</param>
    /// <returns>The escaped ASCII endpoint, with any internationalized DNS host converted to Punycode.</returns>
    /// <remarks>
    /// For a non-ASCII DNS host, replaces only the host while preserving the escaped scheme, user info,
    /// non-default port, path, query, and fragment. Otherwise uses <see cref="Uri.AbsoluteUri"/>, including IPv6 brackets.
    /// </remarks>
    /// <exception cref="ArgumentException">The formatted endpoint contains a non-ASCII character.</exception>
    internal static string FormatExportEndpoint(Uri endpointUrl)
    {
        string formatted;
        if (endpointUrl.HostNameType == UriHostNameType.Dns && !Ascii.IsValid(endpointUrl.Host))
        {
            var prefix = endpointUrl.GetComponents(UriComponents.Scheme | UriComponents.UserInfo, UriFormat.UriEscaped);
            var suffix = endpointUrl.GetComponents(
                UriComponents.Port | UriComponents.PathAndQuery | UriComponents.Fragment,
                UriFormat.UriEscaped);
            formatted = prefix + endpointUrl.IdnHost + suffix;
        }
        else
        {
            formatted = endpointUrl.AbsoluteUri;
        }

        if (!Ascii.IsValid(formatted))
        {
            throw new ArgumentException("The endpoint URL must be representable as an ASCII URI.", nameof(endpointUrl));
        }

        return formatted;
    }

    /// <summary>
    /// Derives the skill directory name for one MCP server name.
    /// </summary>
    internal static string DeriveSkillName(string serverName)
    {
        return $"{serverName.Trim()}-operations";
    }

    /// <summary>
    /// Derives the endpoint override environment variable for one MCP server name, for example
    /// <c>monica-workflow</c> becomes <c>MONICA_WORKFLOW_MCP_URL</c>.
    /// </summary>
    internal static string DeriveEndpointEnvironmentVariable(string serverName)
    {
        var builder = new StringBuilder(serverName.Trim().ToUpperInvariant())
            .Replace('-', '_')
            .Replace(' ', '_');
        return builder.Append("_MCP_URL").ToString();
    }

    private static string RenderSkillMarkdown(
        LocalMcpServerEntry entry,
        IReadOnlyList<McpServerToolDescriptor> tools,
        string exportEndpoint,
        string digest)
    {
        var envVar = DeriveEndpointEnvironmentVariable(entry.Definition.Name);
        var serverName = entry.Definition.Name;
        var serverTitle = string.IsNullOrWhiteSpace(entry.Definition.Title) ? serverName : entry.Definition.Title;
        var digestShort = digest["sha256:".Length..("sha256:".Length + 12)];

        var builder = new StringBuilder()
            .Append("---\n")
            .Append("name: ").Append(DeriveSkillName(serverName)).Append('\n')
            .Append("description: Invoke the ").Append(serverName)
            .Append(" MCP machine API (").Append(tools.Count).Append(" tools, schema digest ")
            .Append(digestShort).Append(") over plain HTTP through bundled helper scripts, without registering an MCP client.\n")
            .Append("---\n\n")
            .Append("# ").Append(serverTitle).Append(" operations\n\n")
            .Append("Generated invocation surface for the `").Append(serverName).Append("` MCP server, version ")
            .Append(entry.Definition.Version)
            .Append(". It lets an agent host call every advertised tool over plain HTTP instead of holding a registered MCP client connection.\n\n")
            .Append("## Invocation\n\n")
            .Append("- Endpoint: `").Append(exportEndpoint).Append("`. Override with the `")
            .Append(envVar).Append("` environment variable when the server moves.\n")
            .Append("- Bash (Linux, macOS, WSL, Git Bash), from this skill's directory: `")
            .Append(BASH_SCRIPT_FILE).Append(" <tool-name> '<json-arguments>'`.\n")
            .Append("- PowerShell (Windows), from this skill's directory: `pwsh -File ")
            .Append(POWERSHELL_SCRIPT_FILE).Append(" <tool-name> '<json-arguments>'` (`powershell -File` on Windows PowerShell 5.1).\n")
            .Append("- `<json-arguments>` is the tool's input object, for example `{\"projectPath\":\"D:\\\\Code\\\\Demo\"}`; use `{}` for tools without parameters.\n")
            .Append("- The helper prints the raw JSON-RPC response. A top-level `error` object means the call failed; read `error.message` before retrying.\n")
            .Append("- The server speaks stateless Streamable HTTP; the helper sets the required headers and strips the SSE framing.\n")
            .Append("- On Linux and macOS, make the bash helper executable once with `chmod +x ").Append(BASH_SCRIPT_FILE).Append("`.\n")
            .Append("- Large payloads or shell-hostile quoting: pass the input object from a UTF-8 file — `")
            .Append(BASH_SCRIPT_FILE).Append(" <tool-name> --payload-file <path>` or `pwsh -File ")
            .Append(POWERSHELL_SCRIPT_FILE).Append(" <tool-name> -PayloadFile <path>`.\n\n")
            .Append("## Invocation discipline\n\n")
            .Append("- Invoke a helper in a single hop with the JSON argument single-quoted; that is safe in Git Bash and PowerShell alike. Never pass the JSON payload through an extra process layer such as `python subprocess` argv or a nested `bash -c`; Windows command-line re-parsing corrupts quotes and backticks.\n")
            .Append("- On Windows prefer the PowerShell helper; it rebuilds the payload through `ConvertFrom-Json` and sends explicit UTF-8 bytes.\n")
            .Append("- The file modes above exist for payloads near the ~32KB Windows command-line limit and for programmatic batches; programmatic callers may also POST the JSON-RPC `tools/call` request to the endpoint directly.\n")
            .Append("- Copy each tool's exact input object from `").Append(TOOL_REFERENCE_DIRECTORY).Append("/<tool-name>.md` instead of guessing parameter shapes.\n\n");

        if (!string.IsNullOrWhiteSpace(entry.Definition.Instructions))
        {
            builder
                .Append("## Server instructions\n\n> ")
                .Append(entry.Definition.Instructions.Trim().Replace("\n", "\n> "))
                .Append("\n\n");
        }

        builder
            .Append("## Tool catalog\n\n")
            .Append(tools.Count).Append(" tools, sorted by name. One-line index below; each tool's full description and input schema in `")
            .Append(TOOL_REFERENCE_DIRECTORY).Append("/<tool-name>.md`.\n\n");
        foreach (var tool in tools)
        {
            builder
                .Append("- `").Append(tool.Name).Append("` — ")
                .Append(ToSingleLine(tool.Description))
                .Append('\n');
        }

        builder
            .Append('\n')
            .Append("## Drift\n\n")
            .Append("This pack was rendered from server version ").Append(entry.Definition.Version)
            .Append(" with tool schema digest `").Append(digest)
            .Append("`. After a server upgrade, re-export the pack; calls to renamed or reshaped tools return JSON-RPC errors.\n");
        return builder.ToString();
    }

    private static string RenderToolFile(McpServerToolDescriptor tool)
    {
        var builder = new StringBuilder()
            .Append("# ").Append(tool.Name).Append("\n\n")
            .Append(ToSingleLine(tool.Description))
            .Append('\n');

        var schema = AgentCapabilitySchemaParser.FormatSchema(tool.SdkTool.ProtocolTool.InputSchema);
        if (!string.IsNullOrWhiteSpace(schema))
        {
            builder
                .Append("\nInput schema:\n\n```json\n")
                .Append(schema.Trim())
                .Append("\n```\n");
        }

        if (tool.SdkTool.ProtocolTool.OutputSchema is { } output)
            builder.Append("\nOutput schema\n\n```json\n")
                .Append(AgentCapabilitySchemaParser.FormatSchema(output)).Append("\n```\n");

        return builder.ToString();
    }

    private static string RenderBashScript(LocalMcpServerEntry entry, string exportEndpoint)
    {
        return BASH_SCRIPT_TEMPLATE
            .Replace("__SERVER_NAME__", entry.Definition.Name)
            .Replace("__ENVVAR__", DeriveEndpointEnvironmentVariable(entry.Definition.Name))
            .Replace("__ENDPOINT__", ToBashSingleQuotedLiteral(exportEndpoint));
    }

    private static string RenderPowerShellScript(LocalMcpServerEntry entry, string exportEndpoint)
    {
        return POWERSHELL_SCRIPT_TEMPLATE
            .Replace("__SERVER_NAME__", entry.Definition.Name)
            .Replace("__ENVVAR__", DeriveEndpointEnvironmentVariable(entry.Definition.Name))
            .Replace("__ENDPOINT__", ToPowerShellSingleQuotedLiteral(exportEndpoint));
    }

    /// <summary>
    /// Quotes a value as one literal Bash word, escaping each ASCII apostrophe by closing the single-quoted
    /// segment, emitting an escaped apostrophe, and reopening the single quotes.
    /// </summary>
    internal static string ToBashSingleQuotedLiteral(string value)
    {
        return "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>
    /// Quotes a value as one non-interpolated PowerShell string literal by doubling every single-quote character
    /// recognized by the PowerShell lexer: U+0027, U+2018, U+2019, U+201A, and U+201B.
    /// </summary>
    internal static string ToPowerShellSingleQuotedLiteral(string value)
    {
        var builder = new StringBuilder(value.Length + 2).Append('\'');
        foreach (var character in value)
        {
            builder.Append(character);
            if (character is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                builder.Append(character);
            }
        }

        return builder.Append('\'').ToString();
    }

    private static string ToSingleLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(no description)";
        }

        return string.Join(
            ' ',
            text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private const string BASH_SCRIPT_TEMPLATE = """
        #!/usr/bin/env bash
        # Calls one tool on the __SERVER_NAME__ MCP machine API.
        # Usage: mcp-call.sh <tool-name> ['{"parameter":"value"}']
        #        mcp-call.sh <tool-name> --payload-file <path-to-json>
        set -euo pipefail

        # The default endpoint is assigned as a single-quoted literal: inside the default word of a
        # parameter expansion it would be parsed as shell syntax.
        endpoint="${__ENVVAR__:-}"
        if [ -z "$endpoint" ]; then
          endpoint=__ENDPOINT__
        fi
        tool="${1:-}"
        arguments=""
        if [ "${2:-}" = "--payload-file" ]; then
          if [ $# -lt 3 ]; then
            echo "usage: mcp-call.sh <tool-name> [--payload-file <path> | json-arguments]" >&2
            exit 2
          fi
          arguments="$(cat -- "$3")"
        else
          arguments="${2:-}"
        fi
        if [ -z "$arguments" ]; then
          arguments='{}'
        fi

        if [ -z "$tool" ]; then
          echo "usage: mcp-call.sh <tool-name> [--payload-file <path> | json-arguments]" >&2
          exit 2
        fi

        request='{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"'"$tool"'","arguments":'"$arguments"'}}'

        # Pass the payload through a temp file: on Windows the native curl re-encodes
        # command-line arguments in the local codepage, which corrupts non-ASCII JSON.
        payload_file="$(mktemp)"
        cleanup_payload_file() { rm -f "$payload_file"; }
        trap cleanup_payload_file EXIT
        printf '%s' "$request" > "$payload_file"
        raw="$(curl -sS --globoff -X POST \
          -H 'Content-Type: application/json' \
          -H 'Accept: application/json, text/event-stream' \
          -H 'User-Agent: monica-mcp-skill/1.0' \
          --data-binary "@$payload_file" \
          -w '\n%{http_code}' \
          -- "$endpoint")"

        http_code="${raw##*$'\n'}"
        payload="${raw%$'\n'*}"

        if [ "$http_code" != "200" ]; then
          echo "HTTP $http_code from $endpoint" >&2
          printf '%s\n' "$payload" >&2
          exit 1
        fi

        # The endpoint answers with SSE framing; keep only the JSON message lines.
        printf '%s\n' "$payload" | tr -d '\r' | sed -n 's/^data://p' | sed 's/^ //'
        """;

    private const string POWERSHELL_SCRIPT_TEMPLATE = """
        # Calls one tool on the __SERVER_NAME__ MCP machine API.
        # Usage: mcp-call.ps1 <tool-name> ['{"parameter":"value"}']
        #        mcp-call.ps1 <tool-name> -PayloadFile <path-to-json>
        param(
            [Parameter(Position = 0)][string]$Tool,
            [Parameter(Position = 1)][string]$Arguments,
            [string]$PayloadFile
        )

        if ([string]::IsNullOrWhiteSpace($Tool)) {
            Write-Error 'usage: mcp-call.ps1 <tool-name> [json-arguments] [-PayloadFile <path>]'
            exit 2
        }
        if (-not [string]::IsNullOrWhiteSpace($PayloadFile)) {
            if (-not [System.IO.File]::Exists([System.IO.Path]::GetFullPath($PayloadFile))) {
                Write-Error "Payload file not found: $PayloadFile"
                exit 2
            }
            $Arguments = [System.IO.File]::ReadAllText(
                [System.IO.Path]::GetFullPath($PayloadFile),
                [System.Text.Encoding]::UTF8)
        }
        if ([string]::IsNullOrWhiteSpace($Arguments)) {
            $Arguments = '{}'
        }

        $endpoint = if ($env:__ENVVAR__) { $env:__ENVVAR__ } else { __ENDPOINT__ }

        try {
            $argumentsJson = $Arguments | ConvertFrom-Json
        } catch {
            Write-Error "Arguments are not valid JSON: $Arguments"
            exit 2
        }

        $request = @{
            jsonrpc = '2.0'
            id = 1
            method = 'tools/call'
            params = @{
                name = $Tool
                arguments = $argumentsJson
            }
        } | ConvertTo-Json -Depth 64 -Compress

        try {
            # A string body without an explicit charset is sent as ISO-8859-1 and
            # corrupts non-ASCII JSON; send explicit UTF-8 bytes instead.
            $response = Invoke-WebRequest -Uri $endpoint -Method Post `
                -Body ([System.Text.Encoding]::UTF8.GetBytes($request)) `
                -ContentType 'application/json; charset=utf-8' `
                -Headers @{ Accept = 'application/json, text/event-stream' } `
                -UserAgent 'monica-mcp-skill/1.0' `
                -UseBasicParsing -TimeoutSec 300
        } catch {
            Write-Error "HTTP request to $endpoint failed: $($_.Exception.Message)"
            exit 1
        }

        # The endpoint answers with SSE framing; keep only the JSON message lines.
        $lines = ([string]$response.Content) -split "`r?`n" | Where-Object { $_ -like 'data:*' }
        ($lines | ForEach-Object { $_.Substring(5).TrimStart(' ') }) -join "`n"
        """;
}
