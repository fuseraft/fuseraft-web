using fuseraft.Web.Services.Audit;

namespace FuseraftWeb.Tests;

public sealed class AuditEndpointsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-export").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string Row(string? target, string? detail)
    {
        var audit = new ServerAudit(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl"));
        audit.Record(AuditEvents.Auth, AuditEvents.SignInFailed, AuditActor.Visitor("password", "198.51.100.1"), target, detail, "failed");
        return AuditEndpoints.CsvRow(AuditRow.Of(audit.Read().Single()));
    }

    [Fact]
    public void A_row_has_every_column_in_the_headers_order()
    {
        var cells = Row("bob", "wrong password").TrimEnd('\r', '\n').Split(',');

        Assert.Equal(AuditEndpoints.CsvHeader.TrimEnd('\r', '\n').Split(',').Length, cells.Length);
        Assert.Equal(["1", "this server", "auth", "signInFailed", "failed", "anonymous", "password", "198.51.100.1", "bob", "wrong password", ""],
            cells.Where((_, i) => i != 1 && i != 12));
        Assert.EndsWith("Z", cells[1]);
        Assert.Equal(64, cells[12].Length);
    }

    [Fact]
    public void Commas_quotes_and_line_breaks_are_quoted()
    {
        Assert.Contains("\"a, \"\"b\"\"\nc\"", Row("bob", "a, \"b\"\nc"));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://x\")")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("@SUM(A1)")]
    public void A_cell_a_spreadsheet_would_run_is_opened_with_a_quote(string typed)
    {
        var row = Row(typed, null);

        Assert.DoesNotContain("," + typed, row);
        Assert.True(row.Contains(",'" + typed, StringComparison.Ordinal) || row.Contains(",\"'" + typed.Replace("\"", "\"\""), StringComparison.Ordinal), row);
    }
}

public sealed class AuditZipTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-zip").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task The_zip_holds_each_log_as_written_a_readme_and_the_script()
    {
        var audit = new ServerAudit(Path.Combine(_dir, "audit.jsonl"));
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System, "root");
        var botLog = Path.Combine(_dir, "ops.jsonl");
        File.WriteAllLines(botLog, BotLogs.Cli);
        var witness = new fuseraft.Web.Services.AuditWitness(Path.Combine(_dir, "heads.json"));
        IAuditSource[] sources =
        [
            new ServerAuditSource(audit),
            new BotFileAuditSource("bot:user:alice:proj/ops", "ops · alice", "ops", botLog, witness, _ => false),
            new BotFileAuditSource("bot:user:bob:proj/ops", "ops · bob", "ops", botLog, witness, _ => false),
        ];

        using var output = new MemoryStream();
        await AuditEndpoints.WriteZipAsync(output, sources, CancellationToken.None);
        output.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(output);
        string Read(string name) => new StreamReader(zip.GetEntry(name)!.Open()).ReadToEnd();

        Assert.Equal(File.ReadAllText(audit.Path), Read("server.jsonl"));
        Assert.Equal(File.ReadAllText(botLog), Read("bots/user_alice_proj_ops.jsonl"));
        Assert.Equal(File.ReadAllText(botLog), Read("bots/user_bob_proj_ops.jsonl"));
        Assert.Equal(AuditEndpoints.VerifyScript, Read("verify.py"));
        Assert.Contains("ops · alice; 3 lines, intact, head " + BotLogs.CliHead, Read("README.txt"));
    }

    [Fact]
    public async Task The_zip_joins_a_rotated_server_log_into_one_file()
    {
        var audit = new ServerAudit(Path.Combine(_dir, "rot", "audit.jsonl"), rotateBytes: 1);
        for (var i = 0; i < 4; i++) audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System);
        Assert.True(audit.Files().Count > 1);

        using var output = new MemoryStream();
        await AuditEndpoints.WriteZipAsync(output, [new ServerAuditSource(audit)], CancellationToken.None);
        output.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(output);
        var server = new StreamReader(zip.GetEntry("server.jsonl")!.Open()).ReadToEnd();

        Assert.Equal(string.Concat(audit.Files().Select(File.ReadAllText)), server);
        Assert.True(AuditChain.Verify(server.Split('\n', StringSplitOptions.RemoveEmptyEntries)).Intact);
    }

    [Fact]
    public void The_guide_prints_the_same_script_the_zip_ships()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "FuseraftWeb.csproj"))) dir = Path.GetDirectoryName(dir)!;
        var guide = File.ReadAllText(Path.Combine(dir, "docs", "src", "content", "docs", "guides", "audit.md"));

        Assert.Contains("```python\n" + AuditEndpoints.VerifyScript + "```", guide.Replace("\r\n", "\n"));
    }

    [Fact]
    public void The_script_finds_a_head_taken_earlier_and_misses_it_once_the_log_is_cut_short()
    {
        var audit = new ServerAudit(Path.Combine(_dir, "server.jsonl"));
        for (var i = 0; i < 3; i++) audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System);
        var head = audit.Verify().Head!;
        var script = Path.Combine(_dir, "verify.py");
        File.WriteAllText(script, AuditEndpoints.VerifyScript);

        var (found, foundOut) = Python(script, $"--expect={head[..12].ToUpperInvariant()}", audit.Path);
        File.WriteAllLines(audit.Path, File.ReadAllLines(audit.Path)[..2]);
        var (missed, missedOut) = Python(script, $"--expect={head}", audit.Path);

        Assert.Equal(0, found);
        Assert.Contains($"head {head[..12]}: found", foundOut);
        Assert.Equal(1, missed);
        Assert.Contains("not found", missedOut);
        Assert.Contains("to line 2, intact", missedOut);
    }

    [Fact]
    public void The_script_checks_a_rotated_log_as_one_chain_and_accepts_only_a_recorded_prune()
    {
        var audit = new ServerAudit(Path.Combine(_dir, "rot", "audit.jsonl"), rotateBytes: 1);
        for (var i = 0; i < 5; i++) audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System);
        Assert.Null(audit.Prune(audit.Segments()[0].Name, AuditActor.System));
        var script = Path.Combine(_dir, "verify.py");
        File.WriteAllText(script, AuditEndpoints.VerifyScript);

        var (whole, wholeOut) = Python([script, .. audit.Files()]);
        File.Delete(audit.Segments()[0].Path);
        var (gap, gapOut) = Python([script, .. audit.Files()]);

        Assert.Equal(0, whole);
        Assert.Contains("audit.jsonl: to line 6, intact", wholeOut);
        Assert.Equal(1, gap);
        Assert.Contains("starts at line 3", gapOut);
    }

    private static (int Exit, string Output) Python(params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-I");
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(start)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }
}
