using fuseraft.Web.Services.Audit;

namespace FuseraftWeb.Tests;

public sealed class AuditQueryTests
{
    private static ServerAuditEntry Entry(string evt = "signIn", string outcome = "ok", string? actor = "alice", string? target = "alice",
        string? detail = null, DateTimeOffset? at = null, string category = "auth") => new()
    {
        At = at ?? new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero), Category = category, Event = evt, Outcome = outcome,
        Actor = actor, Target = target, Detail = detail, Address = "203.0.113.9",
    };

    [Fact]
    public void An_empty_query_matches_everything()
    {
        Assert.True(new AuditQuery().IsEmpty);
        Assert.True(new AuditQuery().Matches(Entry()));
    }

    [Fact]
    public void Days_are_UTC_and_both_ends_are_included()
    {
        var day = new AuditQuery { From = new DateOnly(2026, 12, 13), To = new DateOnly(2026, 12, 13) };

        Assert.True(day.Matches(Entry(at: new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero))));
        Assert.True(day.Matches(Entry(at: new DateTimeOffset(2026, 12, 13, 23, 59, 59, TimeSpan.Zero))));
        Assert.False(day.Matches(Entry(at: new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero))));
        Assert.False(day.Matches(Entry(at: new DateTimeOffset(2026, 12, 12, 23, 59, 59, TimeSpan.Zero))));
        Assert.True(day.Matches(Entry(at: new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.FromHours(-5)).AddHours(-16))));
    }

    [Fact]
    public void A_person_matches_who_did_it_or_whom_it_was_done_to()
    {
        var bob = new AuditQuery { Person = "BOB" };

        Assert.True(bob.Matches(Entry(actor: "bob", target: "carol")));
        Assert.True(bob.Matches(Entry(actor: "root", target: "bob")));
        Assert.False(bob.Matches(Entry(actor: "root", target: "carol")));
    }

    [Fact]
    public void Problems_category_event_and_text_narrow_it()
    {
        Assert.False(new AuditQuery { Problems = true }.Matches(Entry()));
        Assert.True(new AuditQuery { Problems = true }.Matches(Entry("signInFailed", "failed")));
        Assert.True(new AuditQuery { Problems = true }.Matches(Entry("approved", "denied", category: "approval")));
        Assert.False(new AuditQuery { Category = "user" }.Matches(Entry()));
        Assert.False(new AuditQuery { Event = "signOut" }.Matches(Entry()));
        Assert.True(new AuditQuery { Text = "WRONG pass" }.Matches(Entry(detail: "wrong password")));
        Assert.True(new AuditQuery { Text = "203.0.113" }.Matches(Entry()));
        Assert.False(new AuditQuery { Text = "nothing like it" }.Matches(Entry()));
    }

    [Fact]
    public void The_query_string_round_trips_and_bad_values_are_left_out()
    {
        var query = new AuditQuery
        {
            From = new DateOnly(2026, 12, 1), To = new DateOnly(2026, 12, 13), Person = "bob", Category = "auth",
            Event = "signInFailed", Problems = true, Text = "a&b=c",
        };
        var values = query.ToQueryString().Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

        Assert.Equal(query, AuditQuery.Parse(values.GetValueOrDefault));
        Assert.Equal("", new AuditQuery().ToQueryString());
        var bad = AuditQuery.Parse(k => k switch { "from" => "13/12/2026", "person" => "  ", "problems" => "yes", _ => null });
        Assert.True(bad.IsEmpty);
    }
}
