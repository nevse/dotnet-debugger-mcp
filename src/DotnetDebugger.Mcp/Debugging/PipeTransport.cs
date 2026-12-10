using System.Text.Json;

using Newtonsoft.Json.Linq;

namespace DotnetDebugger.Mcp.Debugging;

/// <summary>
/// A second debugger that this one relays the whole session to, over the standard input and output
/// of a program it starts: clrdbg starts <see cref="Program"/> with <see cref="Arguments"/> and
/// <see cref="Environment"/>, and from then on forwards every request to whatever answers on the
/// other end. That is how a process this machine cannot debug directly is debugged - a Windows app
/// under Wine, where the program is wine and the argument the win-x64 clrdbg.exe, which runs in the
/// same Wine prefix as the app and debugs it as the Windows process it is.
///
/// The shape is the <c>pipeTransport</c> of a VS Code launch configuration, property names included,
/// so one written for DotRush can be copied here unchanged. clrdbg reads these three and nothing
/// else, which is why anything else is refused rather than quietly dropped: a <c>debuggerPath</c>
/// that was ignored would look like a debugger that started the wrong thing.
///
/// Set by the person running the server and never by the agent, since it names a program to run:
/// an agent that could choose it would have a shell.
/// </summary>
public sealed record PipeTransport(
    string Program,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment)
{
    public const string SettingName = "DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT";

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        // A launch.json is JSON with comments, and the point is to be able to paste from one
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Reads the setting, which is either the JSON object itself or the path of a file holding it.
    /// The inline form is what an MCP client's "env" block can carry; the file is for anyone who
    /// would rather not escape JSON inside JSON.
    /// </summary>
    public static PipeTransport FromSetting(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting))
            throw new InvalidOperationException(
                $"No pipe transport is configured. The person running this server sets {SettingName} to "
                + "the pipeTransport of a VS Code launch configuration - "
                + "{\"pipeProgram\": ..., \"pipeArgs\": [...], \"pipeEnv\": {...}} - or to the path of a "
                + "file holding it.");

        var trimmed = setting.Trim();

        if (trimmed.StartsWith('{'))
            return Parse(trimmed, "it");

        if (!File.Exists(trimmed))
            throw new InvalidOperationException(
                $"{SettingName} is {trimmed}, which is neither a JSON object nor a file that exists.");

        return Parse(File.ReadAllText(trimmed), trimmed);
    }

    private static PipeTransport Parse(string json, string source)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json, ReadOptions);
        }
        catch (JsonException ex)
        {
            throw Invalid(source, $"it is not valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                throw Invalid(source, "it has to be a JSON object");

            string? program = null;
            var arguments = new List<string>();
            var environment = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "pipeProgram":
                        program = property.Value.ValueKind == JsonValueKind.String
                            ? property.Value.GetString()
                            : throw Invalid(source, "pipeProgram has to be a string");
                        break;

                    case "pipeArgs":
                        if (property.Value.ValueKind != JsonValueKind.Array)
                            throw Invalid(source, "pipeArgs has to be an array of strings");

                        foreach (var argument in property.Value.EnumerateArray())
                        {
                            arguments.Add(argument.ValueKind == JsonValueKind.String
                                ? argument.GetString()!
                                : throw Invalid(source, "pipeArgs has to be an array of strings"));
                        }
                        break;

                    case "pipeEnv":
                        if (property.Value.ValueKind != JsonValueKind.Object)
                            throw Invalid(source, "pipeEnv has to be an object of strings");

                        foreach (var variable in property.Value.EnumerateObject())
                        {
                            environment[variable.Name] = variable.Value.ValueKind == JsonValueKind.String
                                ? variable.Value.GetString()!
                                : throw Invalid(source, $"pipeEnv.{variable.Name} has to be a string");
                        }
                        break;

                    default:
                        throw Invalid(source,
                            $"{property.Name} is not read by the debugger, which takes pipeProgram, pipeArgs "
                            + "and pipeEnv only. The path to the debugger behind the pipe goes in pipeArgs.");
                }
            }

            if (string.IsNullOrWhiteSpace(program))
                throw Invalid(source, "pipeProgram, the program to start, is missing");

            return new PipeTransport(program, arguments, environment);
        }
    }

    private static InvalidOperationException Invalid(string source, string problem) =>
        new($"The pipe transport in {SettingName} cannot be used: {(source == "it" ? "" : source + ": ")}{problem}.");

    /// <summary>The configuration property clrdbg reads, spelled as launch.json spells it</summary>
    internal JObject ToConfiguration() => new()
    {
        ["pipeProgram"] = Program,
        ["pipeArgs"] = new JArray(Arguments),
        ["pipeEnv"] = JObject.FromObject(Environment)
    };
}
