using System.Text.Json;

using DotnetDebugger.Mcp.Configuration;
using DotnetDebugger.Mcp.Debugging;
using DotnetDebugger.Mcp.Documentation;
using DotnetDebugger.Mcp.Tools;

namespace DotnetDebugger.Mcp.Tests.Tools;

/// <summary>
/// The tool layer used to be static singletons, which meant everything here could only be reached by
/// running the real server. These cover what a caller gets back before any process is involved:
/// rejected input, unknown session ids, and the not-attached answers.
/// </summary>
[TestClass]
public class DebuggingToolsTests
{
    private static DebuggingTools Tools(ServerConfiguration? configuration = null)
    {
        var config = configuration ?? new ServerConfiguration();

        return new DebuggingTools(config, new DebugSessionManager(config), new ProcessDiscovery());
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Error(string json)
    {
        var root = Parse(json);

        Assert.IsFalse(root.GetProperty("success").GetBoolean(), $"Expected a failure, got: {json}");
        return root.GetProperty("error").GetString()!;
    }

    [TestMethod]
    public void Constructor_WithoutItsDependencies_Throws()
    {
        var config = new ServerConfiguration();

        Assert.ThrowsExactly<ArgumentNullException>(() => new DebuggingTools(null!, new DebugSessionManager(config), new ProcessDiscovery()));
        Assert.ThrowsExactly<ArgumentNullException>(() => new DebuggingTools(config, null!, new ProcessDiscovery()));
        Assert.ThrowsExactly<ArgumentNullException>(() => new DebuggingTools(config, new DebugSessionManager(config), null!));
    }

    [TestMethod]
    public void GetProcessStatus_WithNoSessionYet_CreatesOneAndReportsNotAttached()
    {
        var root = Parse(Tools().GetProcessStatus());

        Assert.AreEqual(1, root.GetProperty("session_id").GetInt32());
        Assert.IsFalse(root.GetProperty("is_attached").GetBoolean());
        Assert.IsFalse(root.GetProperty("is_running").GetBoolean());
    }

    [TestMethod]
    public void GetProcessStatus_WithAnUnknownSessionId_SaysWhereToLook()
    {
        var error = Error(Tools().GetProcessStatus(session_id: 7));

        Assert.Contains("no debug session with id 7", error);
        Assert.Contains("list_sessions", error);
    }

    [TestMethod]
    public void ListSessions_BeforeAnythingHappens_IsEmptyAndReportsTheLimit()
    {
        var root = Parse(Tools(new ServerConfiguration { MaxConcurrentSessions = 3 }).ListSessions());

        Assert.IsTrue(root.GetProperty("success").GetBoolean());
        Assert.AreEqual(0, root.GetProperty("count").GetInt32());
        Assert.AreEqual(3, root.GetProperty("max_sessions").GetInt32());
    }

    /// <summary>
    /// Listing must not be what creates a session, or the count would answer a different question
    /// than the one asked.
    /// </summary>
    [TestMethod]
    public void ListSessions_AfterAToolThatResolvesASession_ShowsIt()
    {
        var tools = Tools();

        tools.GetProcessStatus();

        var root = Parse(tools.ListSessions());
        Assert.AreEqual(1, root.GetProperty("count").GetInt32());
        Assert.AreEqual(1, root.GetProperty("sessions")[0].GetProperty("session_id").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, root.GetProperty("sessions")[0].GetProperty("process_id").ValueKind);
    }

    [TestMethod]
    public void CloseSession_WithAnUnknownId_SaysSo()
    {
        Assert.Contains("no debug session with id 4", Error(Tools().CloseSession(4)));
    }

    [TestMethod]
    public void WaitForStop_WithoutAttaching_SaysToAttachFirst()
    {
        Assert.Contains("attach_to_process", Error(Tools().WaitForStop()));
    }

    [TestMethod]
    public void WaitForStop_WithATimeoutPastTheMaximum_IsRejectedBeforeWaiting()
    {
        Assert.Contains("at most 300000ms", Error(Tools().WaitForStop(timeout_ms: 400_000)));
    }

    [TestMethod]
    public void SetBreakpoint_WithAnImpossibleLine_IsRejected()
    {
        Assert.Contains("Line number must be positive", Error(Tools().SetBreakpoint("/tmp/Program.cs", 0)));
    }

    [TestMethod]
    public void SetBreakpoint_WithAnUnparseableHitCondition_IsRejected()
    {
        var error = Error(Tools().SetBreakpoint("/tmp/Program.cs", 12, hit_condition: "every other"));

        Assert.Contains("Hit condition must be a count", error);
    }

    [TestMethod]
    public void SetFunctionBreakpoint_WithAnEmptyName_IsRejected()
    {
        Assert.Contains("Function name cannot be empty", Error(Tools().SetFunctionBreakpoint("  ")));
    }

    [TestMethod]
    public void SetExceptionBreakMode_WithAnUnknownMode_NamesTheValidOnes()
    {
        var error = Error(Tools().SetExceptionBreakMode("sometimes"));

        Assert.Contains("'always', 'user_unhandled', 'unhandled' or 'never'", error);
    }

    /// <summary>
    /// The two quiet modes report no exception, so a type list for them would silently do nothing.
    /// </summary>
    [TestMethod]
    public void SetExceptionBreakMode_WithTypesForAQuietMode_IsRejected()
    {
        var error = Error(Tools().SetExceptionBreakMode("unhandled", ["System.FormatException"]));

        Assert.Contains("cannot be used with mode 'unhandled'", error);
    }

    /// <summary>
    /// The debugger's filter is a comma-separated list with a leading '!' for exclusions, so a name
    /// carrying either would change what the list means rather than be matched.
    /// </summary>
    [TestMethod]
    public void SetExceptionBreakMode_WithACommaInAType_IsRejected()
    {
        var error = Error(Tools().SetExceptionBreakMode("always", ["System.IOException,System.FormatException"]));

        Assert.Contains("one per entry", error);
    }

    [TestMethod]
    public void SetExceptionBreakMode_WithALeadingBangInAType_PointsAtTheFlag()
    {
        var error = Error(Tools().SetExceptionBreakMode("always", ["!System.FormatException"]));

        Assert.Contains("types_are_excluded", error);
    }

    [TestMethod]
    public void SetExceptionBreakMode_WithAnEmptyType_IsRejected()
    {
        Assert.Contains("cannot be empty", Error(Tools().SetExceptionBreakMode("always", ["  "])));
    }

    [TestMethod]
    public void GetExceptionInfo_WithoutAttaching_SaysToAttachFirst()
    {
        Assert.Contains("attach_to_process", Error(Tools().GetExceptionInfo()));
    }

    [TestMethod]
    public void GetExceptionInfo_WithAnImpossibleThreadId_IsRejected()
    {
        Assert.Contains("Thread ID must be non-negative", Error(Tools().GetExceptionInfo(thread_id: -1)));
    }

    [TestMethod]
    public void ExpandVariable_WithAnImpossibleReference_IsRejected()
    {
        Assert.Contains("must be positive", Error(Tools().ExpandVariable(0)));
    }

    [TestMethod]
    public void AttachToProcess_WithAnImpossibleProcessId_IsRejected()
    {
        Assert.Contains("Process ID must be positive", Error(Tools().AttachToProcess(0)));
    }

    /// <summary>
    /// The ownership check runs before anything looks at the process, so it answers even for a pid
    /// that is not a .NET process at all - on Unix pid 1 belongs to root, and on Windows its owner
    /// cannot be read, both of which are refused.
    /// </summary>
    [TestMethod]
    public void AttachToProcess_ToAProcessThatIsNotOurs_IsRefused()
    {
        if (!OperatingSystem.IsWindows() && Environment.UserName == "root")
            Assert.Inconclusive("Running as root, so pid 1 really is ours");

        Assert.Contains("Refusing to attach", Error(Tools().AttachToProcess(1)));
    }

    [TestMethod]
    public void AttachToProcess_WithTheOwnerCheckOff_GetsPastItToTheDotNetCheck()
    {
        var tools = Tools(new ServerConfiguration { AllowOtherUserProcesses = true });

        // Which proves the setting is what the refusal depends on: the next check speaks instead
        Assert.Contains("not a .NET process", Error(tools.AttachToProcess(1)));
    }

    [TestMethod]
    public void ListDotNetProcesses_ReportsWhetherOnlyOwnedProcessesAreAttachable()
    {
        var restricted = Parse(Tools().ListDotNetProcesses());
        var open = Parse(Tools(new ServerConfiguration { AllowOtherUserProcesses = true }).ListDotNetProcesses());

        Assert.IsTrue(restricted.GetProperty("attachable_owners_only").GetBoolean());
        Assert.IsFalse(open.GetProperty("attachable_owners_only").GetBoolean());
    }

    /// <summary>
    /// The documentation tools have the same shape, and being constructible outside the host is the
    /// point of the change.
    /// </summary>
    [TestMethod]
    public void DocumentationTools_AnswerWithoutTheHost()
    {
        var loader = new DocumentationLoader();
        var tools = new McpTools(loader, new ConceptIndex(loader), new FlowDiagramProvider(loader));

        var root = Parse(tools.ExplainICorDebugInterface("ICorDebugEval"));

        Assert.AreEqual("ICorDebugEval", root.GetProperty("interface_name").GetString());
    }

    /// <summary>
    /// The refusals happen before a session is taken, so neither a shell nor a startup hook gets as
    /// far as the debugger, and no slot is left behind by the attempt
    /// </summary>
    [TestMethod]
    public void LaunchProgram_ShellOrInjectingEnvironment_IsRefusedWithoutOpeningASession()
    {
        var tools = Tools();
        var directory = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"launch-{Guid.NewGuid():N}")).FullName;

        try
        {
            File.WriteAllText(Path.Combine(directory, "App.dll"), string.Empty);
            File.WriteAllText(Path.Combine(directory, "App.runtimeconfig.json"), string.Empty);

            var shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.SystemDirectory, "cmd.exe")
                : "/bin/sh";

            StringAssert.Contains(Error(tools.LaunchProgram(shell, ["-c", "true"])), "only .NET programs");
            StringAssert.Contains(
                Error(tools.LaunchProgram(
                    Path.Combine(directory, "App.dll"),
                    environment: new Dictionary<string, string> { ["DOTNET_STARTUP_HOOKS"] = "/tmp/hook.dll" })),
                "DOTNET_STARTUP_HOOKS");

            Assert.AreEqual(0, Parse(tools.ListSessions()).GetProperty("count").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// A launch profile comes with the repository, so a startup hook in it is refused the same way
    /// one passed by the caller is, rather than handed to the debugger to apply after the check
    /// </summary>
    [TestMethod]
    public void LaunchProgram_ProfileWithInjectingEnvironment_IsRefusedWithoutOpeningASession()
    {
        var tools = Tools();
        var directory = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"launch-{Guid.NewGuid():N}")).FullName;

        try
        {
            File.WriteAllText(Path.Combine(directory, "App.dll"), string.Empty);
            File.WriteAllText(Path.Combine(directory, "App.runtimeconfig.json"), string.Empty);
            Directory.CreateDirectory(Path.Combine(directory, "Properties"));
            File.WriteAllText(Path.Combine(directory, "Properties", "launchSettings.json"), """
                { "profiles": { "http": {
                    "commandName": "Project",
                    "environmentVariables": { "DOTNET_STARTUP_HOOKS": "/tmp/hook.dll" } } } }
                """);

            StringAssert.Contains(
                Error(tools.LaunchProgram(Path.Combine(directory, "App.dll"), project_path: directory)),
                "set by launch profile 'http'");
            StringAssert.Contains(
                Error(tools.LaunchProgram(Path.Combine(directory, "App.dll"), launch_profile: "http")),
                "needs project_path");

            Assert.AreEqual(0, Parse(tools.ListSessions()).GetProperty("count").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// The pipe transport names a program to run, so only the person running the server can set it.
    /// Without it, asking for the pipe is refused before a session is taken, and the refusal says
    /// what would have to be set.
    /// </summary>
    [TestMethod]
    public void PipeTransport_NotConfigured_IsRefusedWithoutOpeningASession()
    {
        var tools = Tools();
        var directory = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"launch-{Guid.NewGuid():N}")).FullName;

        try
        {
            File.WriteAllText(Path.Combine(directory, "App.exe"), string.Empty);
            File.WriteAllText(Path.Combine(directory, "App.dll"), string.Empty);
            File.WriteAllText(Path.Combine(directory, "App.runtimeconfig.json"), string.Empty);

            StringAssert.Contains(
                Error(tools.LaunchProgram(Path.Combine(directory, "App.exe"), pipe_transport: true)),
                "DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT");
            StringAssert.Contains(Error(tools.AttachThroughPipe("App")), "DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT");

            Assert.AreEqual(0, Parse(tools.ListSessions()).GetProperty("count").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void AttachThroughPipe_Misconfigured_NamesTheProblem()
    {
        var tools = Tools(new ServerConfiguration { PipeTransport = """{ "debuggerPath": "/dbg/clrdbg.exe" }""" });

        StringAssert.Contains(Error(tools.AttachThroughPipe("App")), "debuggerPath");
        StringAssert.Contains(Error(tools.AttachThroughPipe(" ")), "process cannot be empty");
    }

    /// <summary>
    /// Each way of having no editor to attach to says what to do about it, and takes no session
    /// </summary>
    [TestMethod]
    [DataRow(null, "make sure the project is open")]
    [DataRow("{ \"version\": \"7000.0.0b2\" }", "Reopen the project")]
    [DataRow("not json", "Reopen the project")]
    [DataRow("{ \"process_id\": 2147483647 }", "is not running")]
    public void AttachToUnity_WithoutAnEditor_SaysWhyWithoutOpeningASession(string? instance, string expected)
    {
        var tools = Tools();
        var project = Directory.CreateTempSubdirectory("unity-").FullName;

        try
        {
            if (instance != null)
            {
                Directory.CreateDirectory(Path.Combine(project, "Library"));
                File.WriteAllText(Path.Combine(project, "Library", "EditorInstance.json"), instance);
            }

            StringAssert.Contains(Error(tools.AttachToUnity(project)), expected);
            Assert.AreEqual(0, Parse(tools.ListSessions()).GetProperty("count").GetInt32());
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    /// <summary>
    /// The id of an editor that crashed can be given to another process, which is then younger than
    /// the file. This process stands in for either one.
    /// </summary>
    [TestMethod]
    public void UnityEditorFind_TellsTheEditorFromALaterProcessWithItsId()
    {
        var project = Directory.CreateTempSubdirectory("unity-").FullName;

        try
        {
            var instance = Path.Combine(project, "Library", "EditorInstance.json");
            Directory.CreateDirectory(Path.GetDirectoryName(instance)!);
            File.WriteAllText(instance, $$"""{ "process_id": {{Environment.ProcessId}} }""");

            Assert.AreEqual(Environment.ProcessId, UnityEditor.Find(project).ProcessId);

            using var process = System.Diagnostics.Process.GetCurrentProcess();
            File.SetLastWriteTimeUtc(instance, process.StartTime.ToUniversalTime().AddMinutes(-1));

            var error = Assert.ThrowsExactly<InvalidOperationException>(() => UnityEditor.Find(project));
            StringAssert.Contains(error.Message, "is not the editor that wrote it");
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }
}
