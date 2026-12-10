using DotnetDebugger.Mcp.Debugging;

namespace DotnetDebugger.Mcp.Tests.Debugging;

/// <summary>
/// Reading DOTNET_DEBUGGER_MCP_PIPE_TRANSPORT. It is the pipeTransport of a VS Code launch
/// configuration, so what matters is that one copied from there is read as it is, and that anything
/// the debugger would quietly ignore is refused instead.
/// </summary>
[TestClass]
public sealed class PipeTransportTests
{
    private const string Wine = "/Applications/Wine Staging.app/Contents/Resources/wine/bin/wine";

    [TestMethod]
    public void FromSetting_InlineObject_ReadsAllThreeProperties()
    {
        var transport = PipeTransport.FromSetting($$"""
            { "pipeProgram": "{{Wine}}",
              "pipeArgs": [ "/dbg/win-x64/clrdbg.exe" ],
              "pipeEnv": { "WINEPREFIX": "/Users/me/.wine", "WINEDEBUG": "-all" } }
            """);

        Assert.AreEqual(Wine, transport.Program);
        CollectionAssert.AreEqual(new[] { "/dbg/win-x64/clrdbg.exe" }, transport.Arguments.ToArray());
        Assert.AreEqual("/Users/me/.wine", transport.Environment["WINEPREFIX"]);
        Assert.AreEqual("-all", transport.Environment["WINEDEBUG"]);
    }

    [TestMethod]
    public void FromSetting_ProgramAlone_HasNoArgumentsOrEnvironment()
    {
        var transport = PipeTransport.FromSetting("""{ "pipeProgram": "ssh" }""");

        Assert.AreEqual("ssh", transport.Program);
        Assert.IsEmpty(transport.Arguments);
        Assert.IsEmpty(transport.Environment);
    }

    /// <summary>
    /// A file holds it as launch.json does, comments and trailing commas included, so a block can be
    /// pasted from there without editing
    /// </summary>
    [TestMethod]
    public void FromSetting_PathToAFile_ReadsItWithCommentsAndTrailingCommas()
    {
        var file = Path.Combine(Path.GetTempPath(), $"pipe-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, $$"""
            {
                // Wine Staging, from winehq
                "pipeProgram": "{{Wine}}",
                "pipeArgs": [ "/dbg/win-x64/clrdbg.exe", ],
            }
            """);

        try
        {
            var transport = PipeTransport.FromSetting(file);

            Assert.AreEqual(Wine, transport.Program);
            CollectionAssert.AreEqual(new[] { "/dbg/win-x64/clrdbg.exe" }, transport.Arguments.ToArray());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void FromSetting_Unset_SaysWhatToSet(string? setting)
    {
        var error = Assert.Throws<InvalidOperationException>(() => PipeTransport.FromSetting(setting));

        StringAssert.Contains(error.Message, PipeTransport.SettingName);
        StringAssert.Contains(error.Message, "pipeProgram");
    }

    [TestMethod]
    public void FromSetting_AFileThatDoesNotExist_IsNamed()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => PipeTransport.FromSetting("/nowhere/pipe.json"));

        StringAssert.Contains(error.Message, "/nowhere/pipe.json");
    }

    /// <summary>
    /// VS Code's own pipeTransport has properties clrdbg does not read. debuggerPath above all would
    /// look like it chose the debugger while the one in pipeArgs ran instead.
    /// </summary>
    [TestMethod]
    [DataRow("debuggerPath")]
    [DataRow("pipeCwd")]
    [DataRow("quoteArgs")]
    public void FromSetting_APropertyTheDebuggerIgnores_IsRefused(string property)
    {
        var error = Assert.Throws<InvalidOperationException>(() => PipeTransport.FromSetting(
            $$"""{ "pipeProgram": "wine", "{{property}}": "x" }"""));

        StringAssert.Contains(error.Message, property);
        StringAssert.Contains(error.Message, "pipeArgs");
    }

    [TestMethod]
    [DataRow("""{ "pipeArgs": [ "clrdbg.exe" ] }""", "pipeProgram")]
    [DataRow("""{ "pipeProgram": "" }""", "pipeProgram")]
    [DataRow("""{ "pipeProgram": 1 }""", "pipeProgram")]
    [DataRow("""{ "pipeProgram": "wine", "pipeArgs": "clrdbg.exe" }""", "pipeArgs")]
    [DataRow("""{ "pipeProgram": "wine", "pipeArgs": [ 1 ] }""", "pipeArgs")]
    [DataRow("""{ "pipeProgram": "wine", "pipeEnv": { "WINEDEBUG": 0 } }""", "pipeEnv.WINEDEBUG")]
    [DataRow("""{ "pipeProgram": "wine", """, "not valid JSON")]
    public void FromSetting_Malformed_NamesWhatIsWrong(string setting, string named)
    {
        var error = Assert.Throws<InvalidOperationException>(() => PipeTransport.FromSetting(setting));

        StringAssert.Contains(error.Message, named);
        StringAssert.Contains(error.Message, PipeTransport.SettingName);
    }
}
