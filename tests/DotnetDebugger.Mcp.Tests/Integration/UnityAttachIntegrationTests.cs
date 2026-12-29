using System.Text.Json;

using DotnetDebugger.Mcp.Configuration;
using DotnetDebugger.Mcp.Debugging;
using DotnetDebugger.Mcp.Tools;

namespace DotnetDebugger.Mcp.Tests.Integration;

/// <summary>
/// Attaching to a Unity editor. No runner here has one, so the debuggee stands in for it and a
/// temporary directory for its project. The debuggee is a copy without its PDB, which is where Unity
/// leaves a script assembly restored from its build cache: the symbols are only in the project's
/// Library/ScriptAssemblies, and a breakpoint binds only if the debugger was told to look there.
/// </summary>
[TestClass]
[DoNotParallelize]
[TestCategory("Integration")]
public sealed class UnityAttachIntegrationTests
{
    [TestMethod]
    public void AttachToUnity_FindsTheEditorAndTheSymbolsOfItsScripts()
    {
        var project = Directory.CreateTempSubdirectory("unity-").FullName;

        try
        {
            var program = Path.Combine(project, "Editor", Path.GetFileName(TestPaths.TestAppAssembly));
            var symbols = Path.Combine(project, "Library", "ScriptAssemblies");
            CopyDebuggee(Path.GetDirectoryName(program)!, symbols);

            using var editor = DebuggeeProcess.StartAssembly(program);

            // clrdbg ignores case and would take the second id, so this attaches only if the debugger
            // was given the process that was checked rather than the file
            File.WriteAllText(
                Path.Combine(project, "Library", "EditorInstance.json"),
                $$"""{ "process_id" : {{editor.ProcessId}}, "Process_Id" : 2147483647, "version" : "7000.0.0b2" }""");

            var configuration = new ServerConfiguration();
            using var sessions = new DebugSessionManager(configuration);
            var tools = new DebuggingTools(configuration, sessions, new ProcessDiscovery());

            var json = tools.AttachToUnity(project);
            var response = JsonDocument.Parse(json).RootElement;

            Assert.IsTrue(response.GetProperty("success").GetBoolean(), json);
            Assert.AreEqual(editor.ProcessId, response.GetProperty("process_id").GetInt32());
            Assert.AreEqual("7000.0.0b2", response.GetProperty("unity_version").GetString());

            var session = sessions.Resolve(null);
            var breakpoint = session.SetBreakpoint(
                TestPaths.TestAppSource, TestPaths.FindMarkerLine("BREAKPOINT-TARGET"));
            Assert.IsTrue(breakpoint.Verified, $"Breakpoint was not verified: {breakpoint.Message}");

            Assert.IsTrue(session.Detach(), "Detach reported the editor as possibly still suspended");
            Assert.IsTrue(editor.WaitForOutput(TimeSpan.FromSeconds(15)), "The editor did not run on after the detach");
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    /// <summary>
    /// A clock set forward makes a running editor look younger than its file on Linux, and it has to be
    /// found all the same. Dating the file back has the same effect on every platform.
    /// </summary>
    [TestMethod]
    public void Find_AnEditorThatLooksYoungerThanItsFile_IsStillFound()
    {
        var project = Directory.CreateTempSubdirectory("unity-").FullName;

        try
        {
            var directory = Path.Combine(project, "Editor");
            CopyDebuggee(directory, Path.Combine(project, "Library", "ScriptAssemblies"));

            var executable = Path.Combine(directory, "Unity" + Path.GetExtension(TestPaths.TestAppExecutable));
            File.Move(Path.Combine(directory, Path.GetFileName(TestPaths.TestAppExecutable)), executable);

            using var editor = DebuggeeProcess.StartExecutable(executable);
            var instance = Path.Combine(project, "Library", "EditorInstance.json");
            File.WriteAllText(instance, $$"""{ "process_id" : {{editor.ProcessId}} }""");
            File.SetLastWriteTimeUtc(instance, DateTime.UtcNow.AddHours(-1));

            Assert.AreEqual(editor.ProcessId, UnityEditor.Find(project).ProcessId);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    private static void CopyDebuggee(string programDirectory, string symbolsDirectory)
    {
        Directory.CreateDirectory(programDirectory);
        Directory.CreateDirectory(symbolsDirectory);

        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(TestPaths.TestAppAssembly)!))
        {
            var directory = Path.GetExtension(file) == ".pdb" ? symbolsDirectory : programDirectory;
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }
    }
}
