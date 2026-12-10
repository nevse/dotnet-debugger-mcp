using DotnetDebugger.Mcp.Configuration;
using DotnetDebugger.Mcp.Debugging;

namespace DotnetDebugger.Mcp.Tests.Integration;

/// <summary>
/// Debugging through a pipe transport. What it is for is a Windows app under Wine, with wine as the
/// pipe program and the win-x64 clrdbg.exe behind it, which no runner here has. So the far side is
/// the same adapter the server already ships, started a second time as `dotnet clrdbg.dll`: the
/// relaying is identical, and it runs everywhere. The environment given to the pipe program reaches
/// only a program that the debugger behind the pipe started, which is how a test tells which of the
/// two debuggers launched it.
/// </summary>
[TestClass]
[DoNotParallelize]
[TestCategory("Integration")]
public sealed class PipeTransportIntegrationTests
{
    private const string Marker = "PIPE_TRANSPORT_MARKER";
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    private static DebugSession CreateSession() => new(1, new ServerConfiguration());

    private static PipeTransport BehindThePipe(string program = "dotnet") => new(
        program,
        [Path.Combine(AppContext.BaseDirectory, "clrdbg", "clrdbg.dll")],
        new Dictionary<string, string> { [Marker] = "behind the pipe" });

    private static ExecutionState WaitForStop(DebugSession session)
    {
        var stopped = DebuggeeProcess.SpinUntil(() => !session.GetExecutionState().IsRunning, StopTimeout);
        var state = session.GetExecutionState();

        Assert.IsTrue(stopped, $"Never stopped. State: running={state.IsRunning}, reason={state.StopReason}");
        return state;
    }

    [TestMethod]
    public async Task Launch_ThroughAPipe_IsStartedAndDebuggedByTheDebuggerBehindIt()
    {
        var line = TestPaths.FindMarkerLine("BREAKPOINT-TARGET");

        using var session = CreateSession();

        await session.Launch(TestPaths.TestAppAssembly, pipeTransport: BehindThePipe());
        Assert.IsTrue(session.GetExecutionState().ThroughPipe);

        session.SetBreakpoint(TestPaths.TestAppSource, line);
        session.Start();

        var stopped = WaitForStop(session);

        Assert.AreEqual("breakpoint", stopped.StopReason);
        Assert.AreEqual($"{TestPaths.TestAppSource}:{line}", stopped.CurrentLocation);
        Assert.IsNotNull(stopped.ProcessId, "The debugger behind the pipe names the process it started");

        var frame = session.GetStackTrace(stopped.StoppedThreadId!.Value)[0];
        var marker = await session.EvaluateExpression($"System.Environment.GetEnvironmentVariable(\"{Marker}\")", frame.Id);

        Assert.AreEqual("\"behind the pipe\"", marker.Result,
            "The program was started by this side's debugger rather than the one behind the pipe");

        var processId = stopped.ProcessId.Value;

        Assert.IsTrue(session.Detach(), "Detach reported the program as possibly still running");
        Assert.IsTrue(DebuggeeProcess.SpinUntil(() => !IsAlive(processId), TimeSpan.FromSeconds(15)),
            $"Process {processId} outlived the session that launched it through the pipe");
    }

    /// <summary>
    /// By pid, as the far side knows it. By name is what a Wine session does, but tests here run in
    /// parallel and every debuggee has the same name, so a name could match more than one.
    /// </summary>
    [TestMethod]
    public async Task Attach_ThroughAPipe_StopsAtTheBreakpointAndDetachLeavesItRunning()
    {
        var line = TestPaths.FindMarkerLine("BREAKPOINT-TARGET");

        using var debuggee = DebuggeeProcess.Start();
        using var session = CreateSession();

        await session.AttachThroughPipe(debuggee.ProcessId.ToString(), BehindThePipe());

        var breakpoint = session.SetBreakpoint(TestPaths.TestAppSource, line);
        Assert.IsTrue(breakpoint.Verified, $"Breakpoint was not verified: {breakpoint.Message}");

        var stopped = WaitForStop(session);

        Assert.AreEqual("breakpoint", stopped.StopReason);
        Assert.AreEqual(debuggee.ProcessId, stopped.ProcessId);
        Assert.IsTrue(stopped.ThroughPipe);

        Assert.IsTrue(session.Detach(), "Detach reported the process as possibly still suspended");
        Assert.IsTrue(debuggee.WaitForOutput(TimeSpan.FromSeconds(15)),
            "The process did not run on after the session through the pipe detached from it");
    }

    /// <summary>
    /// The pipe program is only started when the program is, so a wrong one is found out by
    /// start_program, which has to say what it could not start
    /// </summary>
    [TestMethod]
    public async Task Launch_ThroughAPipeProgramThatDoesNotExist_FailsToStartAndSaysWhich()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"missing-pipe-program-{Guid.NewGuid():N}");

        using var session = CreateSession();

        await session.Launch(TestPaths.TestAppAssembly, pipeTransport: BehindThePipe(missing));

        var error = Assert.Throws<Exception>(session.Start);

        StringAssert.Contains(error.ToString(), missing);
        Assert.IsFalse(session.IsAttached, "A start that failed must leave the session free");
    }

    /// <summary>
    /// The container case for sources: the program was built where its PDBs name one directory, and
    /// the breakpoint is set by another - the one the sources are in on this machine - which the
    /// debugger behind the pipe has no file at. Here that directory exists nowhere at all, which is
    /// exactly what the debugger inside a container sees of the host's sources. It cannot compare a
    /// file it does not have with the PDB's checksum, so the breakpoint binds by an exact path match
    /// only, and the source map is what makes the paths match.
    /// </summary>
    [TestMethod]
    public async Task Attach_ThroughAPipe_BindsBySourceFileMapWhenTheSourcesAreElsewhere()
    {
        var line = TestPaths.FindMarkerLine("BREAKPOINT-TARGET");
        var builtIn = Path.GetDirectoryName(TestPaths.TestAppSource)!;
        var here = Path.Combine(Path.GetTempPath(), $"sources-on-the-host-{Guid.NewGuid():N}");
        var source = Path.Combine(here, Path.GetFileName(TestPaths.TestAppSource));

        using var debuggee = DebuggeeProcess.Start();

        using (var unmapped = CreateSession())
        {
            await unmapped.AttachThroughPipe(debuggee.ProcessId.ToString(), BehindThePipe());

            Assert.IsFalse(unmapped.SetBreakpoint(source, line).Verified,
                "A breakpoint bound by file name alone, so the source map below proves nothing");
            Assert.IsTrue(unmapped.Detach());
        }

        using var session = CreateSession();

        await session.AttachThroughPipe(
            debuggee.ProcessId.ToString(), BehindThePipe(), new Dictionary<string, string> { [builtIn] = here });

        var breakpoint = session.SetBreakpoint(source, line);
        Assert.IsTrue(breakpoint.Verified, $"Breakpoint was not verified: {breakpoint.Message}");

        var stopped = WaitForStop(session);

        Assert.AreEqual("breakpoint", stopped.StopReason);
        Assert.AreEqual($"{source}:{line}", stopped.CurrentLocation,
            "A stop has to come back by this machine's path, or it matches no breakpoint set here");
        Assert.AreEqual(breakpoint.Id, stopped.LastBreakpoint?.BreakpointId);

        Assert.IsTrue(session.Detach());
    }

    /// <summary>
    /// The container case for the program: launch_program is given a path this machine does not have,
    /// as a program inside an image would be. Through the pipe that is accepted for a .dll, passed on
    /// as written, and only needed by the far side, at start - which is when the program is put there.
    /// </summary>
    [TestMethod]
    public void LaunchProgram_ThroughAPipe_TakesAProgramOnlyTheFarSideHas()
    {
        var line = TestPaths.FindMarkerLine("STARTUP-TARGET");
        var transport = BehindThePipe();
        var configuration = new ServerConfiguration
        {
            PipeTransport = System.Text.Json.JsonSerializer.Serialize(new
            {
                pipeProgram = transport.Program,
                pipeArgs = transport.Arguments,
                pipeEnv = transport.Environment
            })
        };

        var manager = new DebugSessionManager(configuration);
        var tools = new DotnetDebugger.Mcp.Tools.DebuggingTools(configuration, manager, new ProcessDiscovery());
        var image = Path.Combine(Path.GetTempPath(), $"image-{Guid.NewGuid():N}");
        var program = Path.Combine(image, Path.GetFileName(TestPaths.TestAppAssembly));

        try
        {
            StringAssert.Contains(tools.LaunchProgram(program), "There is no file",
                "Without the pipe, a program this machine lacks must still be refused");

            var launched = tools.LaunchProgram(program, pipe_transport: true);
            StringAssert.Contains(launched, "\"through_pipe\": true");

            // Put in place only now, where the far side will look for it
            CopyDirectory(Path.GetDirectoryName(TestPaths.TestAppAssembly)!, image);

            var session = manager.Resolve(null);
            session.SetBreakpoint(TestPaths.TestAppSource, line);
            session.Start();

            var stopped = WaitForStop(session);

            Assert.AreEqual($"{TestPaths.TestAppSource}:{line}", stopped.CurrentLocation);
            Assert.AreEqual(program, stopped.LaunchedProgram);
        }
        finally
        {
            manager.Dispose();

            if (Directory.Exists(image))
                Directory.Delete(image, recursive: true);
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static bool IsAlive(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
