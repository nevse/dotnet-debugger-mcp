using System.ComponentModel;
using System.Text.Json;

using DotnetDebugger.Mcp.Configuration;
using DotnetDebugger.Mcp.Debugging;

using ModelContextProtocol.Server;

namespace DotnetDebugger.Mcp.Tools;

/// <summary>
/// MCP tools for interactive debugging.
/// The SDK builds one of these per tool call, so everything it depends on is registered as a
/// singleton - a session manager that came and went with the call would lose every session.
/// </summary>
[McpServerToolType]
public sealed class DebuggingTools
{
    private readonly ServerConfiguration _configuration;
    private readonly DebugSessionManager _sessionManager;
    private readonly ProcessDiscovery _processDiscovery;

    public DebuggingTools(
        ServerConfiguration configuration,
        DebugSessionManager sessionManager,
        ProcessDiscovery processDiscovery)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(sessionManager);
        ArgumentNullException.ThrowIfNull(processDiscovery);

        _configuration = configuration;
        _sessionManager = sessionManager;
        _processDiscovery = processDiscovery;
    }

    // Name pinned: the SDK would turn ListDotNetProcesses into list_dot_net_processes
    [McpServerTool(Name = "list_dotnet_processes", ReadOnly = true, OpenWorld = false), Description(
        "List all .NET processes currently running on the system. owner tells you whether a process " +
        "belongs to the user running this server: attaching is refused for 'other_user' and " +
        "'unknown' unless DOTNET_DEBUGGER_MCP_ALLOW_OTHER_USER_PROCESSES is set.")]
    public string ListDotNetProcesses()
    {
        var processes = _processDiscovery.ListDotNetProcesses();

        var response = new
        {
            count = processes.Count,
            attachable_owners_only = !_configuration.AllowOtherUserProcesses,
            processes = processes.Select(p => new
            {
                process_id = p.ProcessId,
                process_name = p.ProcessName,
                main_module = p.MainModule,
                owner = OwnerName(p.Owner)
            }).ToList()
        };

        return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// " (pid 1234)", or nothing when the debugger never said which process it started. Only used in
    /// the warnings, where the reader may have to go and find the process by hand.
    /// </summary>
    private static string Pid(int? processId) => processId is { } value ? $" (pid {value})" : string.Empty;

    private static string OwnerName(ProcessOwnership.Ownership owner) => owner switch
    {
        ProcessOwnership.Ownership.CurrentUser => "current_user",
        ProcessOwnership.Ownership.OtherUser => "other_user",
        _ => "unknown"
    };

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Attach the debugger to a .NET process by process ID. Attaching while another process is " +
        "already being debugged opens a second session instead of failing, up to " +
        "DOTNET_DEBUGGER_MCP_MAX_SESSIONS (one by default). The session_id in the response is what the other " +
        "tools take to say which process they mean; it can be omitted while only one session is open. " +
        "A Windows app running under Wine is not attached to here but with attach_through_pipe, and the " +
        "Unity editor with attach_to_unity.")]
    public string AttachToProcess(int process_id, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateProcessId(process_id);

            if (OwnershipRefusal(process_id) is { } refusal)
                return refusal;

            // Verify it's a .NET process
            if (!_processDiscovery.IsDotNetProcess(process_id))
            {
                var errorResponse = new
                {
                    success = false,
                    error = $"Process {process_id} is not a .NET process or cannot be accessed"
                };
                return JsonSerializer.Serialize(errorResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            // A second attach opens a second session rather than failing, up to
            // DOTNET_DEBUGGER_MCP_MAX_SESSIONS
            var session = _sessionManager.AcquireForDebuggee(session_id);
            session.Attach(process_id).GetAwaiter().GetResult();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                process_id = process_id,
                message = $"Successfully attached to process {process_id}"
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    /// <summary>
    /// A debugger can read and change everything in the process it attaches to, so by default only
    /// the user's own processes are allowed. Checked before anything else looks at the process, so a
    /// refusal does not depend on what the target turns out to be. Null when the attach is allowed.
    /// </summary>
    private string? OwnershipRefusal(int processId)
    {
        var denyReason = ProcessOwnership.DenyReason(
            ProcessOwnership.Of(processId),
            _configuration.AllowOtherUserProcesses);

        if (denyReason == null)
            return null;

        var response = new
        {
            success = false,
            error = denyReason
        };

        return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
    }

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Attach to the Unity editor that has a project open, to debug the project's scripts in Play mode " +
        "and its editor extensions. project_path is the root directory of the project, the one holding " +
        "Assets; the editor's process is found through it. Unity 7 and later only: earlier versions run " +
        "on Mono, which this debugger cannot attach to. The editor has to be in Debug mode, the bug " +
        "icon in its status bar - in Release mode breakpoints are hit, but steps do not stop and locals " +
        "can be missing. Unity throws UnityEngine.ExitGUIException as ordinary control flow, so before " +
        "attaching call set_exception_break_mode with mode 'user_unhandled', that type in " +
        "exception_types and types_are_excluded: true. If another process is already being debugged, " +
        "that call would change its session instead: make it right after attaching, with the session_id " +
        "returned here, then continue_execution if the editor has already stopped on an exception. " +
        "Scripts recompiled while attached are picked up, " +
        "with no need to attach again. Built players and mobile ones are not supported. Everything after " +
        "the attach works as it does for attach_to_process, and detaching leaves the editor running.")]
    public string AttachToUnity(string project_path, int? session_id = null)
    {
        try
        {
            var editor = UnityEditor.Find(project_path);

            if (OwnershipRefusal(editor.ProcessId) is { } refusal)
                return refusal;

            if (!_processDiscovery.IsDotNetProcess(editor.ProcessId))
                throw new InvalidOperationException(
                    $"The Unity {editor.Version} editor, process {editor.ProcessId}, does not run on CoreCLR or " +
                    "cannot be accessed. Unity runs on CoreCLR from version 7; earlier ones run on Mono, which " +
                    "this debugger cannot attach to.");

            var session = _sessionManager.AcquireForDebuggee(session_id);
            session.AttachToUnity(editor).GetAwaiter().GetResult();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                process_id = editor.ProcessId,
                unity_version = editor.Version,
                message = $"Successfully attached to the Unity {editor.Version} editor, process {editor.ProcessId}"
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Attach to a .NET process through the server's pipe transport: the debugger it starts at the " +
        "other end of the pipe attaches to one of its own processes, and this session drives it from " +
        "here. That is how a Windows app running under Wine is debugged, with the win-x64 debugger " +
        "inside the same Wine prefix, and an app in a Docker container, with the Linux debugger " +
        "inside the container. Refused unless the person running the server configured " +
        "DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT. process is a process name - the executable's without .exe, " +
        "or 'dotnet' for an app started as 'dotnet App.dll' - or a pid as the far side sees it: a " +
        "Windows pid under Wine, the container's own (often 1) in Docker, and not one " +
        "list_dotnet_processes shows. A name has to match exactly one process. The process has " +
        "to be running already. When the program was built somewhere its sources are not at the " +
        "same path - in a container image, say - pass source_file_map, the directory its PDBs name " +
        "mapped to the one the sources are in here ({\"/src\": \"/Users/me/app\"}); without it no " +
        "breakpoint binds. Everything after the attach works as it does for attach_to_process, " +
        "and detaching leaves the process running. Keep the session until you detach: under Wine, " +
        "if the debugger behind the pipe is killed instead, Windows kills the process it was attached to.")]
    public string AttachThroughPipe(
        string process,
        int? session_id = null,
        Dictionary<string, string>? source_file_map = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(process))
                throw new ArgumentException("process cannot be empty: pass the process name or its pid", nameof(process));

            InputValidation.ValidateSourceFileMap(source_file_map);

            var pipe = PipeTransport.FromSetting(_configuration.PipeTransport);

            var session = _sessionManager.AcquireForDebuggee(session_id);
            session.AttachThroughPipe(process, pipe, source_file_map).GetAwaiter().GetResult();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                process_id = session.ProcessId,
                process_name = session.ProcessName,
                through_pipe = true,
                message = $"Successfully attached to process {process.Trim()} through {Path.GetFileName(pipe.Program)}"
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Launch a .NET program under the debugger without running it yet. This is the only way to " +
        "debug what happens at startup: breakpoints set now are in place before the first line " +
        "executes. Pass the built program - the .dll or the executable next to it - not a project " +
        "file. Only .NET apps are launched - a .dll with its .runtimeconfig.json, or the apphost " +
        "beside them - and environment variables that load other code into the program " +
        "(DOTNET_STARTUP_HOOKS, profilers, hosting startup assemblies, DOTNET_ROOT, LD_PRELOAD, DYLD_*) " +
        "are refused. " +
        "Then set breakpoints and call start_program to run it. The program's output is " +
        "captured rather than printed, and read with get_program_output. A program launched this " +
        "way is killed when the session is detached or closed, though the debugger does not always " +
        "confirm it - both report program_may_be_running when it did not. " +
        "To run it the way a launchSettings.json profile would, pass project_path - the project " +
        "file or its directory - and optionally launch_profile; without a name the 'https' profile " +
        "is used, else the first with commandName 'Project'. The profile supplies arguments, working " +
        "directory and environment, applicationUrl becoming ASPNETCORE_URLS; args and " +
        "working_directory given here replace the profile's, and environment is added over it. " +
        "Values are used literally - $(...) and %VAR% are not expanded - executablePath is ignored, " +
        "and only 'Project' profiles are accepted. " +
        "pipe_transport: true runs the program behind the debugger the server's pipe transport starts " +
        "instead of on this machine, and is refused unless the person running the server configured " +
        "DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT. Under Wine, pass the Windows apphost, App.exe, built for " +
        "win-x64, by this machine's path. In a container, pass the path the container sees: a " +
        "program this machine does not have is accepted only as the app's .dll. " +
        "source_file_map maps the directory the program's PDBs name to the one its sources are in " +
        "here ({\"/src\": \"/Users/me/app\"}) when it was built elsewhere - in a container image, say - " +
        "and no breakpoint binds without it then. Everything after the launch works as usual, but " +
        "process_id is the far side's pid.")]
    public string LaunchProgram(
        string program_path,
        string[]? args = null,
        string? working_directory = null,
        Dictionary<string, string>? environment = null,
        int? session_id = null,
        string? project_path = null,
        string? launch_profile = null,
        bool pipe_transport = false,
        Dictionary<string, string>? source_file_map = null)
    {
        try
        {
            // Read before anything is set up, so a server without one refuses before taking a session
            var pipe = pipe_transport ? PipeTransport.FromSetting(_configuration.PipeTransport) : null;

            var program = InputValidation.ValidateProgramPath(program_path, throughPipe: pipe is not null);
            InputValidation.ValidateSourceFileMap(source_file_map);

            if (launch_profile is not null && project_path is null)
                throw new ArgumentException(
                    "launch_profile needs project_path, the project whose launchSettings.json holds it",
                    nameof(launch_profile));

            var profile = project_path is null ? null : LaunchSettings.Read(project_path, launch_profile);

            InputValidation.ValidateLaunchEnvironment(environment);
            // The profile's variables are checked as well as the caller's: it comes with the
            // repository, so it is no more trusted than the agent's own input
            InputValidation.ValidateLaunchEnvironment(profile?.Environment, $"launch profile '{profile?.Name}'");

            IReadOnlyList<string>? arguments = args;
            var workingDirectory = working_directory;
            IReadOnlyDictionary<string, string>? launchEnvironment = environment;

            if (profile is not null)
                (arguments, workingDirectory, launchEnvironment) = profile.Apply(args, working_directory, environment);

            InputValidation.ValidateWorkingDirectory(workingDirectory, throughPipe: pipe is not null);

            var session = _sessionManager.AcquireForDebuggee(session_id);
            session.Launch(
                    program, arguments, workingDirectory, launchEnvironment,
                    pipeTransport: pipe, sourceFileMap: source_file_map)
                .GetAwaiter().GetResult();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                program,
                launch_profile = profile?.Name,
                through_pipe = pipe is not null,
                started = false,
                message = "Launched but not started. Set breakpoints now - they will be in place " +
                    "before the program runs - then call start_program."
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Run the program prepared by launch_program. Returns as soon as it is running, which can be " +
        "after it has already hit a breakpoint; use wait_for_stop to catch that. process_id is the " +
        "program the debugger started, reported from the moment it exists; it is null if the debugger " +
        "has not said so yet, and get_process_status has it once it does.")]
    public string StartProgram(int? session_id = null)
    {
        try
        {
            var session = _sessionManager.Resolve(session_id);
            session.Start();

            var state = session.GetExecutionState();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                program = state.LaunchedProgram,
                started = true,
                process_id = state.ProcessId,
                is_running = state.IsRunning,
                current_location = state.CurrentLocation,
                stop_reason = state.StopReason
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(ReadOnly = true, OpenWorld = false), Description(
        "Read what the debuggee has written to stdout and stderr, oldest line first. Only a " +
        "launched program's output is captured - a process attached to with attach_to_process keeps " +
        "its own console, and nothing appears here. Returns at most max_lines (default 100) of the " +
        "most recent output; the last 1000 lines are kept. " +
        "What looks like a secret is shown as [redacted: N chars], and redacted counts them; " +
        "the person running the server can turn that off with DOTNET_DEBUGGER_MCP_REDACT_SECRETS.")]
    public string GetProgramOutput(int max_lines = 100, int? session_id = null)
    {
        try
        {
            InputValidation.ValidateOutputLineCount(max_lines);

            var session = _sessionManager.Resolve(session_id);
            // The whole buffer is masked, not only the lines asked for: a key whose first line is
            // older than the window is still recognised by it. Masked a run of one stream at a time,
            // so a secret printed over several lines is seen whole and the two streams never join.
            var lines = session.ReadOutput(int.MaxValue);
            var redactor = new SecretRedactor(_configuration.RedactSecrets);

            var output = new List<object>(lines.Count);

            for (var start = 0; start < lines.Count;)
            {
                var end = start + 1;
                while (end < lines.Count && lines[end].IsError == lines[start].IsError)
                    end++;

                var stream = lines[start].IsError ? "stderr" : "stdout";
                var run = lines.Skip(start).Take(end - start).Select(l => l.Text).ToList();

                output.AddRange(redactor.Lines(run).Select(text => new { text, stream }));
                start = end;
            }

            output = output.Skip(Math.Max(0, output.Count - max_lines)).ToList();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                count = output.Count,
                output,
                redacted = redactor.Count
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(ReadOnly = true, OpenWorld = false), Description(
        "Wait for the debuggee to stop and return the same fields as get_process_status. Blocks " +
        "until a breakpoint is hit, a step completes, the process is paused or throws, or the " +
        "process exits, and gives up after timeout_ms (default 10000, maximum 300000). " +
        "Use this after continue_execution or a step instead of polling get_process_status in a " +
        "loop. stopped=false means the process was still running when the wait expired, which is " +
        "not an error - call again to keep waiting. stop_reason 'exited' means the process is gone " +
        "and cannot be stepped or continued; exit_code is what it returned, and is null for a " +
        "process attached to rather than launched, whose code the debugger cannot read.")]
    public string WaitForStop(int timeout_ms = 10000, int? session_id = null)
    {
        try
        {
            InputValidation.ValidateWaitTimeout(timeout_ms);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var state = session.WaitForStop(TimeSpan.FromMilliseconds(timeout_ms));

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                stopped = state != null,
                timeout_ms,
                current_location = state?.CurrentLocation,
                stop_reason = state?.StopReason,
                exit_code = state?.ExitCode,
                // The thread to pass to get_stack_trace/step_over/step_into/step_out while stopped
                stopped_thread_id = state?.StoppedThreadId,
                last_breakpoint = state?.LastBreakpoint == null ? null : new
                {
                    id = state.LastBreakpoint.BreakpointId,
                    file_path = state.LastBreakpoint.FilePath,
                    line = state.LastBreakpoint.Line,
                    thread_id = state.LastBreakpoint.ThreadId
                }
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description(
        "Control which exceptions suspend the debuggee. " +
        "mode 'always' (the default) stops on every throw, including ones the program catches itself, " +
        "so a program that uses exceptions routinely suspends constantly. " +
        "mode 'user_unhandled' stops only on exceptions that escape your own code, which is what a " +
        "debugger normally defaults to and usually what you want. " +
        "mode 'unhandled' stops only on exceptions that go on to kill the program - the cheapest quiet " +
        "mode, since a crash cannot be hidden and nothing else is reported or resumed. " +
        "mode 'never' reports nothing at all and resumes every stop, which costs a round trip per " +
        "exception and is worth it only for exceptions_seen and exceptions_ignored: they are the sole " +
        "sign that a program is throwing steadily behind a mode that shows nothing. " +
        "Narrow 'always' or 'user_unhandled' to particular exception types with exception_types, one " +
        "fully-qualified name per entry - 'System.IO.IOException', matched exactly, not by suffix. Set " +
        "types_are_excluded to stop on everything except those instead. The list is one way or the " +
        "other, never both at once, which is the debugger's rule. " +
        "The two quiet modes take no types, because they report nothing to filter. " +
        "Changing mode takes effect at once, and releases an exception stop already in progress if the " +
        "new mode hides it.")]
    public string SetExceptionBreakMode(
        string mode,
        string[]? exception_types = null,
        bool types_are_excluded = false,
        int? session_id = null)
    {
        try
        {
            var parsed = InputValidation.ParseExceptionBreakMode(mode);
            InputValidation.ValidateExceptionTypes(exception_types, parsed);

            var session = _sessionManager.Resolve(session_id);
            session.SetExceptionBreakMode(parsed, exception_types, types_are_excluded);

            var state = session.GetExecutionState();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                mode = parsed.ToString().ToLowerInvariant() switch
                {
                    "userunhandled" => "user_unhandled",
                    var other => other
                },
                exception_types = session.ExceptionTypes,
                types_are_excluded = session.ExceptionTypesAreExcluded,
                exceptions_seen = state.ExceptionsSeen,
                exceptions_ignored = state.ExceptionsIgnored
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description(
        "Read the exception the debuggee is stopped on: its type, message, the stack trace it " +
        "carries and the exception it wraps. Nothing else reports these - a stop with stop_reason " +
        "'exception' names neither the type nor the message - so this is what turns one into " +
        "something you can act on. " +
        "Only works while stopped on an exception; omit thread_id to read the thread the stop was " +
        "reported on. Note that set_exception_break_mode 'never' resumes exception stops before a " +
        "caller can see them, so there is nothing to read in that mode. " +
        "This runs code inside the target - two property getters, three when " +
        "the exception wraps another - so it is much slower than a stack trace or a variable read, " +
        "and it gives up after DOTNET_DEBUGGER_MCP_EVAL_TIMEOUT_MS. " +
        "inner_exception goes one level deep, and whether the program is going to handle this one is " +
        "not reported at all: the debugger does not pass that on. For anything beyond these fields - " +
        "a second level of inner exception, HResult, Source, Data, a property of your own exception " +
        "type - the exception object itself is in scope as $exception, so evaluate_expression with " +
        "'$exception.HResult' or '$exception.InnerException.InnerException' reads it, and " +
        "get_variables on the frame lists it among the locals to expand. " +
        "What looks like a secret is shown as [redacted: N chars], and redacted counts them; " +
        "the person running the server can turn that off with DOTNET_DEBUGGER_MCP_REDACT_SECRETS.")]
    public string GetExceptionInfo(int? thread_id = null, int? session_id = null)
    {
        try
        {
            if (thread_id is { } requested)
                InputValidation.ValidateThreadId(requested);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var state = session.GetExecutionState();

            // Checked here rather than left to fail inside the debugger, which answers a running
            // process with an opaque COM error. The thread also has to come from somewhere when the
            // caller does not name one, and a running process has no stopped thread to offer.
            if (state.IsRunning)
            {
                var runningResponse = new
                {
                    success = false,
                    session_id = session.SessionId,
                    error = "The program is running, so it is not stopped on anything.",
                    explanation = "Wait for a stop with wait_for_stop and check that stop_reason is "
                        + "'exception' before reading it."
                };
                return JsonSerializer.Serialize(runningResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            // A launched program that has not been started reaches here too - it is not running, and
            // it has no threads either - so it gets told what it actually needs rather than to name
            // a thread that does not exist yet.
            if ((thread_id ?? state.StoppedThreadId) is not { } threadId)
            {
                var noThreadResponse = new
                {
                    success = false,
                    session_id = session.SessionId,
                    error = state.Started
                        ? "The session has no stopped thread to read, so pass thread_id."
                        : $"{state.LaunchedProgram} has been launched but not started. "
                            + "Call start_program to run it.",
                    stop_reason = state.StopReason
                };
                return JsonSerializer.Serialize(noThreadResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var thrown = session.GetExceptionInfo(threadId).GetAwaiter().GetResult();
            var redactor = new SecretRedactor(_configuration.RedactSecrets);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                thread_id = threadId,
                type = thrown.TypeName,
                message = Redact(redactor, thrown.Message),
                // The exception's own stack trace as text, which is where it was thrown rather than
                // where the program is now. get_stack_trace on this thread gives the same place in
                // a form that can be walked into with get_variables.
                stack_trace = Redact(redactor, thrown.StackTrace),
                // The direct inner exception, null without one. Its trace is the one it recorded when
                // it was thrown, so an inner that was only constructed to be wrapped has none.
                inner_exception = thrown.InnerException is null
                    ? null
                    : new
                    {
                        type = thrown.InnerException.TypeName,
                        message = Redact(redactor, thrown.InnerException.Message),
                        stack_trace = Redact(redactor, thrown.InnerException.StackTrace)
                    },
                redacted = redactor.Count
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(ReadOnly = true, OpenWorld = false), Description(
        "Get the status of a debug session. Omit session_id unless more than one session is open, in " +
        "which case list_sessions shows which is which.")]
    public string GetProcessStatus(int? session_id = null)
    {
        try
        {
            var session = _sessionManager.Resolve(session_id);
            var state = session.GetExecutionState();

            var response = new
            {
                session_id = session.SessionId,
                is_attached = state.IsAttached,
                process_id = state.ProcessId,
                // Set only for an attach through a pipe made by name
                process_name = state.ProcessName,
                // The pid is then the far side's - a Windows pid under Wine - not one of this machine
                through_pipe = state.ThroughPipe,
                program = state.LaunchedProgram,
                started = state.Started,
                is_running = state.IsRunning,
                is_stopped = state.IsAttached && state.Started && !state.IsRunning,
                current_location = state.CurrentLocation,
                stop_reason = state.StopReason,
                // Null unless a program this session launched has exited. The debugger reads the code
                // off the process it started and has none for one it merely attached to.
                exit_code = state.ExitCode,
                // The debugger is a separate process behind this server. Reported because a caller
                // that sees it stop answering has no other way to find out which process to inspect.
                debug_adapter_process_id = session.AdapterProcessId,
                exception_break_mode = session.ExceptionBreakMode.ToString().ToLowerInvariant() switch
                {
                    "userunhandled" => "user_unhandled",
                    var other => other
                },
                exception_types = session.ExceptionTypes,
                exception_types_are_excluded = session.ExceptionTypesAreExcluded,
                exceptions_seen = state.ExceptionsSeen,
                exceptions_ignored = state.ExceptionsIgnored,
                // The thread to pass to get_stack_trace/step_over/step_into/step_out while stopped
                stopped_thread_id = state.StoppedThreadId,
                last_breakpoint = state.LastBreakpoint == null ? null : new
                {
                    id = state.LastBreakpoint.BreakpointId,
                    file_path = state.LastBreakpoint.FilePath,
                    line = state.LastBreakpoint.Line,
                    thread_id = state.LastBreakpoint.ThreadId
                }
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(ReadOnly = true, OpenWorld = false), Description(
        "List the open debug sessions, which is how you find the session_id to pass to the other " +
        "tools. A session is created by attach_to_process or launch_program and lives until " +
        "close_session or detach. started=false means the program is launched and waiting to run.")]
    public string ListSessions()
    {
        try
        {
            var sessions = _sessionManager.GetAllSessions();

            var response = new
            {
                success = true,
                count = sessions.Count,
                max_sessions = _configuration.MaxConcurrentSessions,
                sessions = sessions.Select(s =>
                {
                    var state = s.GetExecutionState();

                    return new
                    {
                        session_id = s.SessionId,
                        process_id = state.ProcessId,
                        process_name = state.ProcessName,
                        through_pipe = state.ThroughPipe,
                        program = state.LaunchedProgram,
                        started = state.Started,
                        is_attached = state.IsAttached,
                        is_running = state.IsRunning,
                        stop_reason = state.StopReason,
                        current_location = state.CurrentLocation
                    };
                }).OrderBy(s => s.session_id).ToList()
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = false), Description(
        "Close a debug session, detaching from its process if it is still attached. A program this " +
        "session launched is killed, but the debugger does not always confirm it: program_may_be_running " +
        "is true when it did not, and the program may have survived, so check it. An attached process " +
        "the debugger never confirmed releasing stays suspended, and only the message says so. " +
        "Use this to free a " +
        "slot when DOTNET_DEBUGGER_MCP_MAX_SESSIONS has been " +
        "reached.")]
    public string CloseSession(int session_id)
    {
        try
        {
            // Resolve first so closing an id that does not exist says so, rather than quietly doing
            // nothing
            var session = _sessionManager.Resolve(session_id);
            var processId = session.ProcessId;
            // An attach through a pipe made by name has no pid until the debugger reports one
            var process = processId?.ToString() ?? session.ProcessName;
            var launchedProgram = session.LaunchedProgram;
            // Read before the close, which resets the phase. A launched program that was never
            // started has no process, so nothing is killed and saying so would be wrong.
            var hasStarted = session.HasStarted;

            var released = _sessionManager.CloseSession(session_id);

            var response = new
            {
                success = true,
                session_id,
                // A launched program the teardown could not account for may have survived it, and
                // nothing downstream can tell from the message alone
                program_may_be_running = launchedProgram != null && hasStarted && !released,
                // A launched program is matched before the pid, and that order matters: since SharpDbg
                // started reporting what it launched, such a session has a pid too, and testing the
                // pid first would describe a program we killed as a process we detached from. The pid
                // is named in the two warnings, because a program that may have survived is one the
                // caller now has to go and look for.
                message = (launchedProgram, hasStarted, process, released) switch
                {
                    (not null, true, _, true) => $"Session {session_id} closed and {launchedProgram} killed",
                    (not null, true, _, false) =>
                        $"Session {session_id} closed, but the debugger never confirmed terminating "
                        + $"{launchedProgram}{Pid(processId)}, which may still be running",
                    (not null, false, _, _) => $"Session {session_id} closed, {launchedProgram} was never started",
                    (null, _, not null, true) =>
                        $"Session {session_id} closed and detached from process {process}",
                    (null, _, not null, false) =>
                        $"Session {session_id} closed, but the debugger never confirmed releasing process "
                        + $"{process}, which may still be suspended",
                    _ => $"Session {session_id} closed"
                }
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = false), Description(
        "Detach the debugger from a session's process, leaving that process running. A program the " +
        "session launched is killed instead: it exists only for this session. " +
        "program_may_be_running is true when the debugger never confirmed the terminate, meaning the " +
        "program may have survived - check it rather than assuming. The " +
        "flag covers launched programs only: an attached process the debugger never confirmed " +
        "releasing is left suspended rather than running, and only the message says so. The session stays " +
        "open and free, so the next attach_to_process or launch_program reuses it rather than " +
        "taking another slot; close_session removes it.")]
    public string DetachFromProcess(int? session_id = null)
    {
        try
        {
            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    message = "No process is currently attached"
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var processId = session.ProcessId;
            var process = processId?.ToString() ?? session.ProcessName;
            var launchedProgram = session.LaunchedProgram;
            // Read before the detach, which resets the phase. A launched program that was never
            // started has no process, so nothing is killed and saying so would be wrong.
            var hasStarted = session.HasStarted;
            var released = session.Detach();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                // A launched program the teardown could not account for may have survived it, and
                // nothing downstream can tell from the message alone
                program_may_be_running = launchedProgram != null && hasStarted && !released,
                message = (launchedProgram, hasStarted, released) switch
                {
                    (not null, true, true) => $"Killed {launchedProgram}",
                    (not null, true, false) =>
                        $"The debugger never confirmed terminating {launchedProgram}{Pid(processId)}, "
                        + "which may still be running",
                    (not null, false, _) => $"Discarded {launchedProgram}, which was never started",
                    (null, _, true) => $"Successfully detached from process {process}",
                    _ => $"The debugger never confirmed releasing process {process}, which may still be suspended"
                }
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Set a breakpoint at a specific file and line number. " +
        "Optionally pass condition, a C# expression evaluated in the frame that must be true to " +
        "stop, and/or hit_condition, a hit count in the form '5', '==5', '>5', '>=5', '<5', '<=5' " +
        "or '%5' (every 5th hit). Hit counts include hits where condition was false, and are reset " +
        "whenever any breakpoint in the same file is added, changed or removed. " +
        "Calling this again for the same file and line replaces both conditions, so omitting one " +
        "clears it. " +
        "With DOTNET_DEBUGGER_MCP_ALLOW_FUNC_EVAL=false a condition that calls a getter or method " +
        "cannot be evaluated, and the breakpoint then stops at every hit as if it had no condition; " +
        "compare fields instead. " +
        "verified=false means the breakpoint is not bound: usually the path or line does not exist " +
        "in the target, but a breakpoint in an assembly that has not been loaded yet binds by " +
        "itself once it loads, so check list_breakpoints again rather than setting it repeatedly.")]
    public string SetBreakpoint(string file_path, int line, string? condition = null, string? hit_condition = null, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateFilePath(file_path);
            InputValidation.ValidateLineNumber(line);
            InputValidation.ValidateHitCondition(hit_condition);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var result = session.SetBreakpoint(file_path, line, condition, hit_condition);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                breakpoint = new
                {
                    id = result.Id,
                    file_path = result.FilePath,
                    line = result.Line,
                    verified = result.Verified,
                    condition = result.Condition,
                    hit_condition = result.HitCondition,
                    message = result.Message
                }
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Set a breakpoint on a method by name, for when the method is known but the file and line " +
        "are not. " +
        "function_name accepts 'Method', 'Type.Method' or 'Namespace.Type.Method'; the type part " +
        "matches by suffix, so 'Program.Work' matches 'MyApp.Program.Work'. Every method matching " +
        "the name binds, which includes overloads and same-named methods in several assemblies - " +
        "bound_locations reports each place it bound, so check it to see what was actually caught. " +
        "Narrow it with a parameter list, 'Work(int, string)', where C# keywords, nullables and " +
        "generics are understood ('int', 'string?', 'List<int>'), or by generic arity, 'Work<T>'. " +
        "condition and hit_condition work as they do for set_breakpoint, and re-sending resets the " +
        "hit counts of all function breakpoints. " +
        "Like line breakpoints this needs portable PDBs for the target; verified=false with 'No " +
        "functions matching' means the name matched nothing in the modules loaded so far, and it " +
        "will bind by itself if a later assembly contains it. " +
        "Remove it with remove_breakpoint, the same as a line breakpoint.")]
    public string SetFunctionBreakpoint(string function_name, string? condition = null, string? hit_condition = null, int? session_id = null)
    {
        try
        {
            InputValidation.ValidateFunctionName(function_name);
            InputValidation.ValidateHitCondition(hit_condition);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var result = session.SetFunctionBreakpoint(function_name, condition, hit_condition);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                breakpoint = new
                {
                    id = result.Id,
                    function_name = result.FunctionName,
                    verified = result.Verified,
                    bound_locations = result.BoundLocations
                        .Select(l => new { file_path = l.FilePath, line = l.Line })
                        .ToList(),
                    condition = result.Condition,
                    hit_condition = result.HitCondition,
                    message = result.Message
                }
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Remove a previously set breakpoint by its ID, whether it was set with set_breakpoint or " +
        "set_function_breakpoint")]
    public string RemoveBreakpoint(int breakpoint_id, int? session_id = null)
    {
        try
        {
            InputValidation.ValidateBreakpointId(breakpoint_id);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var removed = session.RemoveBreakpoint(breakpoint_id);

            var response = new
            {
                success = removed,
                breakpoint_id,
                message = removed
                    ? $"Breakpoint {breakpoint_id} removed"
                    : $"No breakpoint with ID {breakpoint_id} is set. Use list_breakpoints to see the current ones."
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(ReadOnly = true, OpenWorld = false), Description("List all breakpoints currently set in the debug session")]
    public string ListBreakpoints(int? session_id = null)
    {
        try
        {
            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var breakpoints = session.ListBreakpoints();
            var functionBreakpoints = session.ListFunctionBreakpoints();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                count = breakpoints.Count + functionBreakpoints.Count,
                breakpoints = breakpoints.Select(b => new
                {
                    id = b.Id,
                    file_path = b.FilePath,
                    line = b.Line,
                    verified = b.Verified,
                    condition = b.Condition,
                    hit_condition = b.HitCondition,
                    message = b.Message
                }).ToList(),
                function_breakpoints = functionBreakpoints.Select(b => new
                {
                    id = b.Id,
                    function_name = b.FunctionName,
                    verified = b.Verified,
                    bound_locations = b.BoundLocations.Select(l => new { file_path = l.FilePath, line = l.Line }).ToList(),
                    condition = b.Condition,
                    hit_condition = b.HitCondition,
                    message = b.Message
                }).ToList()
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(ReadOnly = true, OpenWorld = false), Description("Get the call stack for a specific thread ID")]
    public string GetStackTrace(int thread_id, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateThreadId(thread_id);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var stackFrames = session.GetStackTrace(thread_id);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                thread_id,
                frame_count = stackFrames.Count,
                frames = stackFrames.Select(f => new
                {
                    id = f.Id,
                    name = f.Name,
                    source = f.Source,
                    line = f.Line,
                    column = f.Column,
                    end_line = f.EndLine,
                    end_column = f.EndColumn
                }).ToList()
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(ReadOnly = true, OpenWorld = false), Description("Get all threads in the attached process")]
    public string GetThreads(int? session_id = null)
    {
        try
        {
            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var threads = session.GetThreads();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                thread_count = threads.Count,
                threads = threads.Select(t => new
                {
                    id = t.Id,
                    name = t.Name
                }).ToList()
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description(
        "Get local variables for a specific stack frame ID. " +
        "With DOTNET_DEBUGGER_MCP_ALLOW_FUNC_EVAL=false a property shows as [not evaluated: function evaluation is off]. " +
        "What looks like a secret is shown as [redacted: N chars], and redacted counts them; " +
        "the person running the server can turn that off with DOTNET_DEBUGGER_MCP_REDACT_SECRETS.")]
    public string GetVariables(int frame_id, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateFrameId(frame_id);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            // Call async method synchronously for MCP tool
            var variables = session.GetVariables(frame_id).GetAwaiter().GetResult();
            var redactor = new SecretRedactor(_configuration.RedactSecrets);

            var shown = variables.Select(v => new
            {
                name = v.Name,
                value = redactor.Value(v.Name, v.Type, v.Value, v.VariablesReference),
                type = v.Type,
                variables_reference = v.VariablesReference
            }).ToList();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                frame_id,
                variable_count = variables.Count,
                variables = shown,
                redacted = redactor.Count
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description(
        "Expand a variables_reference into its members, which may themselves carry references to " +
        "expand further. References come from get_variables, from evaluate_expression and from this " +
        "tool. Expand while still stopped - a reference only applies to the stop it was taken in. " +
        "With DOTNET_DEBUGGER_MCP_ALLOW_FUNC_EVAL=false a property shows as [not evaluated: function evaluation is off]. " +
        "What looks like a secret is shown as [redacted: N chars], and redacted counts them; " +
        "the person running the server can turn that off with DOTNET_DEBUGGER_MCP_REDACT_SECRETS.")]
    public string ExpandVariable(int variables_reference, int? session_id = null)
    {
        try
        {
            InputValidation.ValidateVariablesReference(variables_reference);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            // Call async method synchronously for MCP tool
            var members = session.ExpandVariable(variables_reference).GetAwaiter().GetResult();
            var redactor = new SecretRedactor(_configuration.RedactSecrets);

            var shown = members.Select(v => new
            {
                name = v.Name,
                value = redactor.Value(v.Name, v.Type, v.Value, v.VariablesReference),
                type = v.Type,
                variables_reference = v.VariablesReference
            }).ToList();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                variables_reference,
                member_count = members.Count,
                members = shown,
                redacted = redactor.Count
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description("Continue execution until the next breakpoint or process exit")]
    public string ContinueExecution(int? session_id = null)
    {
        try
        {
            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var resumed = session.Continue();

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                resumed,
                message = resumed
                    ? "Process execution resumed. It will run until a breakpoint is hit or the process exits."
                    : "Process was already running; nothing to resume. Use get_process_status to check whether it has stopped."
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description("Pause execution (break into debugger at current location)")]
    public string PauseExecution(int? session_id = null)
    {
        try
        {
            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            // Reported rather than sent: the debugger refuses a pause it cannot act on, so asking
            // for one here would spend the operation timeout on retries and end in an error over a
            // program that is in the state the caller wanted it in.
            if (!session.GetExecutionState().IsRunning)
            {
                var alreadyStoppedResponse = new
                {
                    success = true,
                    session_id = session.SessionId,
                    already_stopped = true,
                    message = "The program was already stopped, so nothing was sent. Use "
                        + "get_process_status to see where it is."
                };
                return JsonSerializer.Serialize(alreadyStoppedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            // False is not a failure: the adapter has not answered yet, and the pause may still
            // land. Saying so beats both waiting forever and claiming a stop that has not happened.
            if (!session.Pause())
            {
                var pendingResponse = new
                {
                    success = false,
                    session_id = session.SessionId,
                    error = "The debug adapter has not confirmed the pause yet.",
                    explanation = "The request was sent and may still take effect. Call "
                        + "get_process_status to see whether the program stopped."
                };
                return JsonSerializer.Serialize(pendingResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                message = "Process execution paused. Use get_process_status to check current location."
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description("Step over the current line (execute and stop at next line in same method)")]
    public string StepOver(int thread_id, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateThreadId(thread_id);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            session.StepOver(thread_id);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                message = $"Stepping over on thread {thread_id}. Execution will stop at the next line."
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description("Step into the current line (enter called methods)")]
    public string StepInto(int thread_id, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateThreadId(thread_id);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            session.StepInto(thread_id);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                message = $"Stepping into on thread {thread_id}. Execution will stop at the first line of any called method."
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = false, OpenWorld = false), Description("Step out of the current method (execute until return)")]
    public string StepOut(int thread_id, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateThreadId(thread_id);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            session.StepOut(thread_id);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                message = $"Stepping out on thread {thread_id}. Execution will stop after returning from the current method."
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return DebuggerErrors.ErrorResponse(ex);
        }
    }

    [McpServerTool(Destructive = true, OpenWorld = true), Description(
        "Evaluate a C# expression in the context of a stack frame. An expression that runs code in " +
        "the target - a property getter, ToString(), any method call - is allowed and does not cost " +
        "the session, unless the person running the server set DOTNET_DEBUGGER_MCP_ALLOW_FUNC_EVAL=false: " +
        "then such an expression fails and only fields, locals and arguments can be read (reading a " +
        "static field of a type not yet initialized still runs its static constructor). " +
        "When the result is an object, variables_reference is non-zero and can be " +
        "walked with expand_variable. " +
        "What looks like a secret is shown as [redacted: N chars], and redacted counts them; " +
        "the person running the server can turn that off with DOTNET_DEBUGGER_MCP_REDACT_SECRETS.")]
    public string EvaluateExpression(string expression, int frame_id, int? session_id = null)
    {
        try
        {
            // Validate input
            InputValidation.ValidateExpression(expression);
            InputValidation.ValidateFrameId(frame_id);

            var session = _sessionManager.Resolve(session_id);

            if (!session.IsAttached)
            {
                var notAttachedResponse = new
                {
                    success = false,
                    error = "Not attached to a process. Use attach_to_process first."
                };
                return JsonSerializer.Serialize(notAttachedResponse, new JsonSerializerOptions { WriteIndented = true });
            }

            // Call async method synchronously for MCP tool
            var result = session.EvaluateExpression(expression, frame_id).GetAwaiter().GetResult();
            var redactor = new SecretRedactor(_configuration.RedactSecrets);

            var response = new
            {
                success = true,
                session_id = session.SessionId,
                expression,
                result = redactor.Value(SecretRedactor.LastIdentifier(expression), result.Type, result.Result, result.VariablesReference),
                type = result.Type,
                variables_reference = result.VariablesReference,
                redacted = redactor.Count
            };

            return JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            // The debugger's message can quote the value it failed on
            return DebuggerErrors.ErrorResponse(ex, new SecretRedactor(_configuration.RedactSecrets));
        }
    }

    private static string? Redact(SecretRedactor redactor, string? text) =>
        text is null ? null : redactor.Text(text);
}
