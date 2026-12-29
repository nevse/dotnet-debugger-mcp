using System.Diagnostics;
using System.Text.Json;

namespace DotnetDebugger.Mcp.Debugging;

/// <summary>
/// The Unity editor that has a project open. The editor describes itself in the project's
/// Library/EditorInstance.json, and that file is also what the debugger is given: it finds the
/// process through it, and the symbols of the project's scripts next to it. The process is read here
/// as well, because whether it may be attached to is decided before the debugger is asked.
/// </summary>
public sealed record UnityEditor(string InstancePath, int ProcessId, string? Version)
{
    /// <summary>
    /// Finds the editor that has the project in <paramref name="projectPath"/> open, or says why
    /// there is none. An editor that crashed leaves its file behind, so the process is looked up too.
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

        if (!IsRunning(editor.ProcessId))
            throw new InvalidOperationException(
                $"{instancePath} names process {editor.ProcessId}, which is not running. The editor did not " +
                "close cleanly; open the project in it again.");

        return editor;
    }

    private static UnityEditor Read(string instancePath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(instancePath));

            var version = document.RootElement.TryGetProperty("version", out var value) ? value.GetString() : null;

            return new UnityEditor(instancePath, document.RootElement.GetProperty("process_id").GetInt32(), version);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException)
        {
            throw new InvalidOperationException(
                $"{instancePath} does not name the editor's process. Reopen the project in the Unity editor " +
                "to have it written again.", ex);
        }
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
