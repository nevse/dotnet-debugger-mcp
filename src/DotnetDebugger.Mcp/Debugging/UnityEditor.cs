using System.Diagnostics;
using System.Text.Json;

namespace DotnetDebugger.Mcp.Debugging;

/// <summary>
/// The Unity editor that has a project open. The editor describes itself in the project's
/// Library/EditorInstance.json. Only what was read from it here reaches the debugger, never the file:
/// clrdbg would read it again and could attach to a process other than the one that was checked.
/// </summary>
/// <param name="ScriptSymbolsPath">
/// Where the symbols of the project's scripts are. An assembly restored from Unity's build cache has
/// none beside it.
/// </param>
public sealed record UnityEditor(int ProcessId, string? Version, string ScriptSymbolsPath)
{
    /// <summary>
    /// How much later than its file a process may seem to have started, for the rounding of either time
    /// </summary>
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Finds the editor that has the project in <paramref name="projectPath"/> open, or says why
    /// there is none. An editor that crashed leaves its file behind, so the process is looked up too,
    /// and one that is younger than the file and not called Unity was only given the same id. The age
    /// alone is not enough: on Linux a start time is worked out from the current wall clock, so setting
    /// the clock forward makes a running editor look younger than its file.
    /// </summary>
    public static UnityEditor Find(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            throw new ArgumentException(
                "project_path cannot be empty: pass the directory of the Unity project", nameof(projectPath));

        var instancePath = Path.Combine(Path.GetFullPath(projectPath), "Library", "EditorInstance.json");

        if (!File.Exists(instancePath))
            throw new ArgumentException(
                $"There is no Unity editor to attach to: {instancePath} does not exist. Pass the project's " +
                "root directory, the one holding Assets, and make sure the project is open in the editor.",
                nameof(projectPath));

        var editor = Read(instancePath);

        try
        {
            using var process = Process.GetProcessById(editor.ProcessId);

            if (StartedAfter(process, File.GetLastWriteTimeUtc(instancePath))
                && !process.ProcessName.StartsWith("Unity", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"{instancePath} is older than process {editor.ProcessId}, which it names, so that process " +
                    "is not the editor that wrote it. The editor did not close cleanly; open the project in it again.");
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException(
                $"{instancePath} names process {editor.ProcessId}, which is not running. The editor did not " +
                "close cleanly; open the project in it again.");
        }

        return editor;
    }

    private static UnityEditor Read(string instancePath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(instancePath));

            var version = document.RootElement.TryGetProperty("version", out var value) ? value.GetString() : null;

            return new UnityEditor(
                document.RootElement.GetProperty("process_id").GetInt32(),
                version,
                Path.Combine(Path.GetDirectoryName(instancePath)!, "ScriptAssemblies"));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException)
        {
            throw new InvalidOperationException(
                $"{instancePath} does not name the editor's process. Reopen the project in the Unity editor " +
                "to have it written again.", ex);
        }
    }

    private static bool StartedAfter(Process process, DateTime writtenUtc)
    {
        try
        {
            return process.StartTime.ToUniversalTime() - StartTimeTolerance > writtenUtc;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                      or NotSupportedException)
        {
            // Not readable for a process we cannot open, which the ownership check decides about
            return false;
        }
    }
}
