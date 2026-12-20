using fuseraft.Web.Services.Audit;

namespace FuseraftWeb.Tests;

public sealed class ServerAuditTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string LogPath => Path.Combine(_dir, "audit.jsonl");

    private static readonly AuditActor Alice = new("a1", "alice", "web", "203.0.113.7");

    [Fact]
    public void Events_are_chained_in_order_and_check_out()
    {
        var audit = new ServerAudit(LogPath);

        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        audit.Record(AuditEvents.User, AuditEvents.AdminGranted, Alice, "bob");
        var last = audit.Record(AuditEvents.Auth, AuditEvents.SignInFailed, AuditActor.Visitor("password", "198.51.100.1"), "eve", "no such account", "failed");

        var check = audit.Verify();
        Assert.True(check.Intact, check.Problem);
        Assert.Equal(3, check.Lines);
        Assert.Equal(last!.Hash, check.Head);
        var entries = audit.Read();
        Assert.Equal([1L, 2, 3], entries.Select(e => e.Seq));
        Assert.Equal(("a1", "alice", "web", "203.0.113.7"), (entries[0].ActorId, entries[0].Actor, entries[0].Via, entries[0].Address));
        Assert.Equal(("failed", "eve", "no such account"), (entries[2].Outcome, entries[2].Target, entries[2].Detail));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(LogPath));
    }

    [Fact]
    public void Two_writers_on_one_file_keep_one_chain()
    {
        var server = new ServerAudit(LogPath);
        var shell  = new ServerAudit(LogPath);

        Parallel.For(0, 200, i => (i % 2 == 0 ? server : shell).Record(AuditEvents.User, AuditEvents.UserCreated, Alice, $"u{i}"));
        // On a slow disk one may have given up waiting for the other; what it kept is written now.
        Assert.True(server.Flush() && shell.Flush());

        var check = server.Verify();
        Assert.True(check.Intact, check.Problem);
        Assert.Equal(200, check.Lines);
        Assert.Equal(200, server.Read().Select(e => e.Target).Distinct().Count());
    }

    [Fact]
    public void Addresses_are_left_out_when_turned_off()
    {
        var audit = new ServerAudit(LogPath, recordAddresses: false);

        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");

        Assert.Null(Assert.Single(audit.Read()).Address);
        Assert.DoesNotContain("203.0.113.7", File.ReadAllText(LogPath));
    }

    [Fact]
    public void An_edit_on_disk_is_found()
    {
        var audit = new ServerAudit(LogPath);
        audit.Record(AuditEvents.User, AuditEvents.AdminGranted, Alice, "mallory");
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");

        File.WriteAllText(LogPath, File.ReadAllText(LogPath).Replace("mallory", "nobody"));

        Assert.Contains("Line 1 is a line that was changed", audit.Verify().Problem);
    }

    [Fact]
    public void A_torn_last_line_is_reported_and_later_lines_still_append()
    {
        var audit = new ServerAudit(LogPath);
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        File.AppendAllText(LogPath, """{"seq":2,"at":"2026""" + "\n");

        Assert.NotNull(audit.Record(AuditEvents.Auth, AuditEvents.SignOut, Alice, "alice"));

        Assert.Contains("Line 2", audit.Verify().Problem);
        Assert.Equal(3, File.ReadAllLines(LogPath).Length);
    }

    [Fact]
    public void Entries_that_cant_be_written_are_kept_and_written_in_order_later()
    {
        using var audit = new ServerAudit(LogPath) { RetryEvery = TimeSpan.FromHours(1) };
        var heard = new List<string?>();
        audit.Recorded += e => heard.Add(e.Target);
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "before");
        File.Delete(LogPath + ".lock");
        Directory.CreateDirectory(LogPath + ".lock");

        Assert.Null(audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "one"));
        Assert.Null(audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "two"));
        Assert.Equal((2, 0), (audit.Waiting, audit.FailedWrites));
        Directory.Delete(LogPath + ".lock");
        Assert.NotNull(audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "three"));

        Assert.Equal(0, audit.Waiting);
        Assert.True(audit.Verify().Intact);
        Assert.Equal(["before", "one", "two", "three"], audit.Read().Select(e => e.Target));
        Assert.Equal(["before", "one", "two", "three"], heard);
    }

    [Fact]
    public async Task Kept_entries_are_written_without_another_event()
    {
        using var audit = new ServerAudit(LogPath) { RetryEvery = TimeSpan.FromMilliseconds(20) };
        Directory.CreateDirectory(LogPath + ".lock");
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        Directory.Delete(LogPath + ".lock");

        for (var i = 0; i < 1000 && audit.Waiting > 0; i++) await Task.Delay(10);

        Assert.Equal("alice", Assert.Single(audit.Read()).Target);
    }

    [Fact]
    public void Stopping_writes_what_is_kept()
    {
        var audit = new ServerAudit(LogPath) { RetryEvery = TimeSpan.FromHours(1) };
        Directory.CreateDirectory(LogPath + ".lock");
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        Directory.Delete(LogPath + ".lock");

        audit.Dispose();

        Assert.Single(audit.Read());
    }

    [Fact]
    public void A_deletion_that_cant_be_recorded_isnt_made_or_recorded_later()
    {
        using var audit = new ServerAudit(LogPath, rotateBytes: 1) { RetryEvery = TimeSpan.FromHours(1) };
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        var file = Assert.Single(audit.Segments());
        File.Delete(LogPath + ".lock");
        Directory.CreateDirectory(LogPath + ".lock");

        Assert.Contains("nothing was deleted", audit.Prune(file.Name, Alice));

        Assert.Equal(0, audit.Waiting);
        Assert.True(File.Exists(file.Path));
    }

    [Fact]
    public void A_log_that_cant_be_written_is_counted_not_thrown()
    {
        using var audit = new ServerAudit(Path.Combine(_dir, "audit.jsonl", "nested", "audit.jsonl")) { MaxWaiting = 1 };
        File.WriteAllText(Path.Combine(_dir, "audit.jsonl"), "");

        Assert.Null(audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice"));
        Assert.Equal((1, 0), (audit.Waiting, audit.FailedWrites));
        Assert.Null(audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice"));
        Assert.Equal((1, 1), (audit.Waiting, audit.FailedWrites));
    }

    [Fact]
    public void No_log_checks_out_unless_a_head_was_expected()
    {
        var audit = new ServerAudit(LogPath);

        Assert.True(audit.Verify().Intact);
        Assert.Empty(audit.Read());
        Assert.Contains("no audit log", audit.Verify("0123456789abcdef").Problem);
    }

    [Fact]
    public void Recent_reads_the_newest_first_and_filters()
    {
        var audit = new ServerAudit(LogPath);
        for (var i = 1; i <= 5; i++)
            audit.Record(AuditEvents.Crew, AuditEvents.MemberAdded, Alice, $"t{i}", scope: i % 2 == 0 ? "crew:a" : "crew:b");

        Assert.Equal(["t5", "t4", "t3"], audit.Recent(3).Select(e => e.Target));
        Assert.Equal(["t4", "t2"], audit.Recent(10, e => e.Scope == "crew:a").Select(e => e.Target));
        Assert.Empty(new ServerAudit(Path.Combine(_dir, "none.jsonl")).Recent(5));
    }

    [Fact]
    public void Recent_reads_across_its_read_buffer()
    {
        var audit = new ServerAudit(LogPath);
        for (var i = 0; i < 400; i++) audit.Record(AuditEvents.User, AuditEvents.UserCreated, Alice, $"u{i}", new string('x', 300));

        var all = audit.Recent(1000);

        Assert.Equal(400, all.Count);
        Assert.Equal(Enumerable.Range(1, 400).Reverse().Select(i => (long)i), all.Select(e => e.Seq));
        Assert.True(audit.Verify().Intact);
    }

    [Fact]
    public void A_long_detail_is_clipped()
    {
        var audit = new ServerAudit(LogPath);

        audit.Record(AuditEvents.Approval, AuditEvents.Approved, Alice, "s1", new string('a', 2000));

        Assert.Equal(500, Assert.Single(audit.Read()).Detail!.Length);
    }

    [Fact]
    public void Paging_back_continues_from_the_last_entry_shown()
    {
        var audit = new ServerAudit(LogPath);
        for (var i = 1; i <= 7; i++) audit.Record(AuditEvents.User, AuditEvents.UserCreated, Alice, $"u{i}");

        var first  = audit.Recent(3);
        var second = audit.Recent(3, before: first[^1].Seq);
        var last   = audit.Recent(3, before: second[^1].Seq);

        Assert.Equal([7L, 6, 5, 4, 3, 2, 1], first.Concat(second).Concat(last).Select(e => e.Seq));
    }

    [Fact]
    public void Lines_are_as_written_and_oldest_first()
    {
        var audit = new ServerAudit(LogPath);
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        audit.Record(AuditEvents.Auth, AuditEvents.SignInFailed, Alice, "bob", outcome: "failed");
        audit.Record(AuditEvents.Auth, AuditEvents.SignOut, Alice, "alice");

        Assert.Equal(File.ReadAllLines(LogPath), audit.Lines());
        Assert.Equal([File.ReadAllLines(LogPath)[1]], audit.Lines(e => e.Outcome == "failed"));
        Assert.True(AuditChain.Verify(audit.Lines()).Intact);
    }

    [Fact]
    public void The_cached_check_follows_an_edit_once_the_log_changes_size()
    {
        var audit = new ServerAudit(LogPath);
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        Assert.True(audit.VerifyCached().Intact);

        File.WriteAllText(LogPath, File.ReadAllText(LogPath).Replace("alice", "mallory"));

        Assert.False(audit.VerifyCached().Intact);
    }

    [Fact]
    public void Listeners_hear_each_entry_and_one_that_throws_doesnt_stop_the_write()
    {
        var audit = new ServerAudit(LogPath);
        var heard = new List<long>();
        audit.Recorded += e => heard.Add(e.Seq);
        audit.Recorded += _ => throw new InvalidOperationException("a page went away");

        Assert.NotNull(audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice"));
        audit.Record(AuditEvents.Auth, AuditEvents.SignOut, Alice, "alice");

        Assert.Equal([1L, 2], heard);
    }

    [Fact]
    public void An_accounts_activity_is_its_own_sign_ins_what_was_tried_in_its_name_and_changes_to_it()
    {
        var audit = new ServerAudit(LogPath);
        var root  = new AuditActor("r1", "root", "web");
        audit.Record(AuditEvents.Auth, AuditEvents.SignOut, Alice, "alice.old");
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
        audit.Record(AuditEvents.Auth, AuditEvents.SignInFailed, AuditActor.Visitor("password", "198.51.100.1"), "alice", outcome: "failed");
        audit.Record(AuditEvents.User, AuditEvents.AdminGranted, root, "alice");
        audit.Record(AuditEvents.User, AuditEvents.AdminGranted, Alice, "bob");
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, root, "root");
        audit.Record(AuditEvents.Settings, AuditEvents.SettingChanged, Alice, "repl.theme");

        Assert.Equal(["adminGranted", "signInFailed", "signIn", "signOut"], audit.ActivityOf("a1", "ALICE").Select(e => e.Event));
    }

    // Each line is a few hundred bytes, so a 1-byte limit starts a new file before every line after the first.
    private ServerAudit Rotating(long bytes = 1, bool groupReadable = false) => new(LogPath, rotateBytes: bytes, groupReadable: groupReadable);

    private static void Sign(ServerAudit audit, int times)
    {
        for (var i = 0; i < times; i++) audit.Record(AuditEvents.Auth, AuditEvents.SignIn, Alice, "alice");
    }

    [Fact]
    public void A_full_file_is_finished_and_the_next_line_chains_on_from_it()
    {
        var audit = Rotating(bytes: 600);
        Sign(audit, 6);

        var segments = audit.Segments();
        Assert.NotEmpty(segments);
        Assert.All(segments, s => Assert.Matches(@"^audit-\d{8}-\d{10}\.jsonl$", s.Name));
        Assert.Equal(1, segments[0].FirstSeq);
        Assert.Equal(segments.Count + 1, audit.Files().Count);
        var check = audit.Verify();
        Assert.True(check.Intact, check.Problem);
        Assert.Equal((6, 6L), (check.Lines, check.Seq));
        Assert.Equal([1L, 2, 3, 4, 5, 6], audit.Read().Select(e => e.Seq));
        Assert.Equal([6L, 5, 4], audit.Recent(3).Select(e => e.Seq));
        Assert.Equal(audit.Lines(), audit.LinesBackwards().Reverse());
    }

    [Fact]
    public void A_line_edited_in_a_finished_file_is_caught()
    {
        var audit = Rotating();
        Sign(audit, 4);
        var first = audit.Segments()[0].Path;
        File.WriteAllText(first, File.ReadAllText(first).Replace("alice", "mallory"));

        Assert.Contains("Line 1", audit.Verify().Problem);
    }

    [Fact]
    public void A_deleted_finished_file_is_caught_unless_it_was_pruned()
    {
        var audit = Rotating();
        Sign(audit, 4);
        File.Delete(audit.Segments()[0].Path);

        var check = audit.Verify();
        Assert.False(check.Intact);
        Assert.Contains("starts at line 2", check.Problem);
    }

    [Fact]
    public void Pruning_records_what_went_and_the_rest_still_checks()
    {
        var audit = Rotating();
        Sign(audit, 4);
        var segments = audit.Segments();
        var headOfSecond = audit.Read()[1].Hash;

        Assert.Null(audit.Prune(segments[1].Name, Alice));

        Assert.Equal(segments.Count - 2 + 1, audit.Segments().Count);
        var pruned = audit.Read().Last();
        Assert.Equal((AuditEvents.Pruned, 2L, headOfSecond, "lines 1–2"), (pruned.Event, pruned.PrunedTo, pruned.PrunedHead, pruned.Target));
        var check = audit.Verify();
        Assert.True(check.Intact, check.Problem);
        Assert.Equal(5L, check.Seq);
        Assert.Equal(3, check.Lines);
    }

    [Fact]
    public void A_pruned_record_for_other_lines_doesnt_excuse_a_missing_file()
    {
        var audit = Rotating();
        Sign(audit, 4);
        Assert.Null(audit.Prune(audit.Segments()[0].Name, Alice));
        File.Delete(audit.Segments()[0].Path);

        Assert.Contains("starts at line 3", audit.Verify().Problem);
    }

    [Fact]
    public void The_current_file_cant_be_pruned()
    {
        var audit = Rotating();
        Sign(audit, 2);

        Assert.Contains("no such", audit.Prune("audit.jsonl", Alice));
        Assert.Contains("no such", audit.Prune(LogPath, Alice));
        Assert.Equal(2, audit.Read().Count);
    }

    [Fact]
    public void Without_a_limit_everything_stays_in_one_file()
    {
        var audit = new ServerAudit(LogPath);
        Sign(audit, 5);

        Assert.Empty(audit.Segments());
        Assert.Equal([LogPath], audit.Files());
    }

    [Fact]
    public void Group_readable_files_are_mode_640()
    {
        if (OperatingSystem.IsWindows()) return;
        var audit = Rotating(groupReadable: true);
        Sign(audit, 2);

        Assert.All(audit.Files(), f =>
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(f)));
    }

    [Fact]
    public void Files_already_there_get_the_mode_asked_for()
    {
        if (OperatingSystem.IsWindows()) return;
        Sign(Rotating(), 3);

        Rotating(groupReadable: true).ApplyFileModes();
        Assert.All(new ServerAudit(LogPath, rotateBytes: 1).Files(), f =>
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(f)));

        Rotating().ApplyFileModes();
        Assert.All(new ServerAudit(LogPath, rotateBytes: 1).Files(), f =>
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f)));
    }
}
