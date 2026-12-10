using System.Reflection;

using DotnetDebugger.Mcp.Configuration;

using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotnetDebugger.Mcp.Tests.Configuration;

[TestClass]
[DoNotParallelize]
public class ServerConfigurationTests
{
    [TestInitialize]
    public void Initialize()
    {
        // Clean up environment variables before each test
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_LOG_LEVEL", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MAX_SESSIONS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_OPERATION_TIMEOUT_SECONDS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_OTHER_USER_PROCESSES", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_EVAL_TIMEOUT_MS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BREAKPOINT_BIND_TIMEOUT_MS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ENABLE_DIAGNOSTICS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_JUST_MY_CODE", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REDACT_SECRETS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_FUNC_EVAL", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REMOTE_CORECLR_HOST", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REMOTE_CORECLR_TARGET", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MOBILE_START_TIMEOUT_SECONDS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BUILD_TIMEOUT_SECONDS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT", null);
    }

    [TestCleanup]
    public void Cleanup()
    {
        // Clean up environment variables after each test
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_LOG_LEVEL", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MAX_SESSIONS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_OPERATION_TIMEOUT_SECONDS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_OTHER_USER_PROCESSES", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_EVAL_TIMEOUT_MS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BREAKPOINT_BIND_TIMEOUT_MS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ENABLE_DIAGNOSTICS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_JUST_MY_CODE", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REDACT_SECRETS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_FUNC_EVAL", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REMOTE_CORECLR_HOST", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REMOTE_CORECLR_TARGET", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MOBILE_START_TIMEOUT_SECONDS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BUILD_TIMEOUT_SECONDS", null);
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT", null);
    }

    [TestMethod]
    public void LoadFromEnvironment_NoEnvironmentVariables_ReturnsDefaults()
    {
        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(LogLevel.Information, config.LogLevel);
        Assert.AreEqual(1, config.MaxConcurrentSessions);
        Assert.AreEqual(30, config.OperationTimeoutSeconds);
        Assert.IsFalse(config.AllowOtherUserProcesses);
        Assert.AreEqual(5000, config.ExpressionEvaluationTimeoutMs);
        Assert.AreEqual(2000, config.BreakpointBindTimeoutMs);
        Assert.IsFalse(config.EnableDiagnostics);
        Assert.IsTrue(config.JustMyCode);
        Assert.IsTrue(config.RedactSecrets);
        Assert.IsTrue(config.AllowFuncEval);
        Assert.IsNull(config.RemoteCoreclrHostDirectory);
        Assert.IsNull(config.RemoteCoreclrTargetDirectory);
        Assert.AreEqual(600, config.MobileStartTimeoutSeconds);
        Assert.AreEqual(900, config.BuildTimeoutSeconds);
        Assert.IsNull(config.PipeTransport);
    }

    /// <summary>
    /// Read as written and parsed only when a tool asks for the pipe, like the mobile overrides:
    /// a broken one must not take down a server that may never be asked for it
    /// </summary>
    [TestMethod]
    public void LoadFromEnvironment_PipeTransport_IsReadUnchecked()
    {
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT", "{ not json");

        var config = ServerConfiguration.LoadFromEnvironment();

        Assert.AreEqual("{ not json", config.PipeTransport);
        Assert.IsNull(config.Validate());
    }

    /// <summary>
    /// Kept as written rather than checked here. An unset one is the normal case on a machine that
    /// debugs no mobile apps, and a wrong one has to be reported to whoever asked for the app -
    /// failing at startup would take the whole server down over a setting most sessions never use.
    /// </summary>
    [TestMethod]
    public void LoadFromEnvironment_MobileLibraryPaths_AreReadUnchecked()
    {
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REMOTE_CORECLR_HOST", "/nowhere/Host");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REMOTE_CORECLR_TARGET", "/nowhere/Target");

        var config = ServerConfiguration.LoadFromEnvironment();

        Assert.AreEqual("/nowhere/Host", config.RemoteCoreclrHostDirectory);
        Assert.AreEqual("/nowhere/Target", config.RemoteCoreclrTargetDirectory);
        Assert.IsNull(config.Validate());
    }

    [TestMethod]
    public void LoadFromEnvironment_MobileTimeouts_AreRead()
    {
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MOBILE_START_TIMEOUT_SECONDS", "1200");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BUILD_TIMEOUT_SECONDS", "60");

        var config = ServerConfiguration.LoadFromEnvironment();

        Assert.AreEqual(1200, config.MobileStartTimeoutSeconds);
        Assert.AreEqual(60, config.BuildTimeoutSeconds);
    }

    [TestMethod]
    public void LoadFromEnvironment_NonsenseMobileTimeouts_KeepTheDefaults()
    {
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MOBILE_START_TIMEOUT_SECONDS", "0");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BUILD_TIMEOUT_SECONDS", "not-a-number");

        var config = ServerConfiguration.LoadFromEnvironment();

        Assert.AreEqual(600, config.MobileStartTimeoutSeconds);
        Assert.AreEqual(900, config.BuildTimeoutSeconds);
    }

    /// <summary>
    /// The version reported to the client over MCP was a constant "1.0.0", which would have stayed
    /// that way through every release. It now comes from the assembly, stamped from the release tag
    /// at pack time and defaulted to 0.0.0-dev by the project when no tag supplied one.
    /// </summary>
    [TestMethod]
    public void Version_TracksTheAssembly_RatherThanAConstant()
    {
        var stamped = typeof(ServerConfiguration).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        Assert.IsNotNull(stamped, "The build should stamp an informational version");

        // The SDK appends "+<sha>"; a client has no use for it
        var expected = stamped.Split('+')[0];

        Assert.AreEqual(expected, new ServerConfiguration().Version);
    }

    [TestMethod]
    public void LoadFromEnvironment_JustMyCode_False()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_JUST_MY_CODE", "false");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.IsFalse(config.JustMyCode);
    }

    [TestMethod]
    public void LoadFromEnvironment_RedactSecrets_False()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_REDACT_SECRETS", "false");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.IsFalse(config.RedactSecrets);
    }

    [TestMethod]
    public void LoadFromEnvironment_AllowFuncEval_False()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_FUNC_EVAL", "false");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.IsFalse(config.AllowFuncEval);
    }

    [TestMethod]
    public void LoadFromEnvironment_LogLevel_ParsesCorrectly()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_LOG_LEVEL", "Debug");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(LogLevel.Debug, config.LogLevel);
    }

    [TestMethod]
    public void LoadFromEnvironment_LogLevel_CaseInsensitive()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_LOG_LEVEL", "warning");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(LogLevel.Warning, config.LogLevel);
    }

    [TestMethod]
    public void LoadFromEnvironment_LogLevel_InvalidValue_UsesDefault()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_LOG_LEVEL", "InvalidLevel");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(LogLevel.Information, config.LogLevel);
    }

    [TestMethod]
    public void LoadFromEnvironment_MaxSessions_ParsesCorrectly()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MAX_SESSIONS", "5");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(5, config.MaxConcurrentSessions);
    }

    [TestMethod]
    public void LoadFromEnvironment_MaxSessions_Zero_UsesDefault()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MAX_SESSIONS", "0");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(1, config.MaxConcurrentSessions);
    }

    [TestMethod]
    public void LoadFromEnvironment_MaxSessions_Negative_UsesDefault()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MAX_SESSIONS", "-1");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(1, config.MaxConcurrentSessions);
    }

    [TestMethod]
    public void LoadFromEnvironment_OperationTimeout_ParsesCorrectly()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_OPERATION_TIMEOUT_SECONDS", "60");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(60, config.OperationTimeoutSeconds);
    }

    [TestMethod]
    public void LoadFromEnvironment_AllowOtherUserProcesses_True()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_OTHER_USER_PROCESSES", "true");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.IsTrue(config.AllowOtherUserProcesses);
    }

    [TestMethod]
    public void LoadFromEnvironment_AllowOtherUserProcesses_False()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_OTHER_USER_PROCESSES", "false");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.IsFalse(config.AllowOtherUserProcesses);
    }

    [TestMethod]
    public void LoadFromEnvironment_EvalTimeout_ParsesCorrectly()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_EVAL_TIMEOUT_MS", "10000");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(10000, config.ExpressionEvaluationTimeoutMs);
    }

    [TestMethod]
    public void LoadFromEnvironment_BreakpointBindTimeout_ParsesCorrectly()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BREAKPOINT_BIND_TIMEOUT_MS", "750");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(750, config.BreakpointBindTimeoutMs);
    }

    [TestMethod]
    public void LoadFromEnvironment_EnableDiagnostics_True()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ENABLE_DIAGNOSTICS", "true");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.IsTrue(config.EnableDiagnostics);
    }

    [TestMethod]
    public void LoadFromEnvironment_AllVariables_ParsesCorrectly()
    {
        // Arrange
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_LOG_LEVEL", "Trace");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_MAX_SESSIONS", "10");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_OPERATION_TIMEOUT_SECONDS", "120");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ALLOW_OTHER_USER_PROCESSES", "true");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_EVAL_TIMEOUT_MS", "15000");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_BREAKPOINT_BIND_TIMEOUT_MS", "900");
        Environment.SetEnvironmentVariable("DOTNET_DEBUGGER_MCP_ENABLE_DIAGNOSTICS", "true");

        // Act
        var config = ServerConfiguration.LoadFromEnvironment();

        // Assert
        Assert.AreEqual(LogLevel.Trace, config.LogLevel);
        Assert.AreEqual(10, config.MaxConcurrentSessions);
        Assert.AreEqual(120, config.OperationTimeoutSeconds);
        Assert.IsTrue(config.AllowOtherUserProcesses);
        Assert.AreEqual(15000, config.ExpressionEvaluationTimeoutMs);
        Assert.AreEqual(900, config.BreakpointBindTimeoutMs);
        Assert.IsTrue(config.EnableDiagnostics);
    }

    [TestMethod]
    public void Validate_ValidConfiguration_ReturnsNull()
    {
        // Arrange
        var config = new ServerConfiguration
        {
            MaxConcurrentSessions = 5,
            OperationTimeoutSeconds = 60,
            ExpressionEvaluationTimeoutMs = 10000
        };

        // Act
        var result = config.Validate();

        // Assert
        Assert.IsNull(result);
    }

    [TestMethod]
    public void Validate_MaxSessionsZero_ReturnsError()
    {
        // Arrange
        var config = new ServerConfiguration { MaxConcurrentSessions = 0 };

        // Act
        var result = config.Validate();

        // Assert
        Assert.IsNotNull(result);
        Assert.Contains("MaxConcurrentSessions", result);
    }

    [TestMethod]
    public void Validate_MaxSessionsNegative_ReturnsError()
    {
        // Arrange
        var config = new ServerConfiguration { MaxConcurrentSessions = -1 };

        // Act
        var result = config.Validate();

        // Assert
        Assert.IsNotNull(result);
        Assert.Contains("MaxConcurrentSessions", result);
    }

    [TestMethod]
    public void Validate_OperationTimeoutZero_ReturnsError()
    {
        // Arrange
        var config = new ServerConfiguration { OperationTimeoutSeconds = 0 };

        // Act
        var result = config.Validate();

        // Assert
        Assert.IsNotNull(result);
        Assert.Contains("OperationTimeoutSeconds", result);
    }

    [TestMethod]
    public void Validate_EvalTimeoutTooLow_ReturnsError()
    {
        // Arrange
        var config = new ServerConfiguration { ExpressionEvaluationTimeoutMs = 50 };

        // Act
        var result = config.Validate();

        // Assert
        Assert.IsNotNull(result);
        Assert.Contains("ExpressionEvaluationTimeoutMs", result);
    }

    [TestMethod]
    public void Validate_BreakpointBindTimeoutTooLow_ReturnsError()
    {
        // Arrange
        var config = new ServerConfiguration { BreakpointBindTimeoutMs = 50 };

        // Act
        var result = config.Validate();

        // Assert
        Assert.IsNotNull(result);
        Assert.Contains("BreakpointBindTimeoutMs", result);
    }

    [TestMethod]
    public void Validate_EvalTimeoutMinimum_ReturnsNull()
    {
        // Arrange
        var config = new ServerConfiguration { ExpressionEvaluationTimeoutMs = 100 };

        // Act
        var result = config.Validate();

        // Assert
        Assert.IsNull(result);
    }
}
