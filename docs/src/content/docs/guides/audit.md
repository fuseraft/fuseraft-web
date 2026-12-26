---
title: Audit log
description: What the server records, the Audit page, log files, checking and exporting the logs, keeping a copy off the server, and sending the log to Splunk.
---

The server records sign-ins and what people change in `audit.jsonl`, in the data directory unless
[`Fuseraft:Audit:Directory`](#sending-the-log-to-splunk-or-another-collector) says otherwise. That covers:

- sign-ins (password or single sign-on), failed sign-ins and sign-ups with the reason, and sign-outs
- accounts added, removed, promoted, demoted, disabled or enabled
- password changes (and wrong current passwords), linked sign-on identities, email addresses and workspace roots
- [two-step sign-in](/fuseraft-web/guides/accounts/#two-step-sign-in) turned on or off (or reset by an admin), new recovery codes, wrong codes, and which sign-ins used a code or a recovery code
- invite codes made, used or revoked
- every [approval](/fuseraft-web/guides/approvals/#who-answered) answered, and those left waiting when a session ended
- settings on the Defaults page, model profiles, scheduled jobs, MCP servers and webhooks
- [daemons](/fuseraft-web/guides/daemons/) added, removed, connected or disconnected, and who may use them
- changes to [shared crews](/fuseraft-web/guides/crews/#who-changed-what)
- [fuseraft CLI versions](/fuseraft-web/guides/more/#cli-versions) installed, refused, switched to or removed, [configuration](/fuseraft-web/deploy/backups/#exporting-the-configuration) exported or imported, [backups](/fuseraft-web/deploy/backups/#backups-from-the-backups-page) made, deleted, downloaded or uploaded, schedule changes, restores and restarts, under `system`

Each line names who did it, how (`web`, `password`, `oidc`, or `cli` for the `users` and `invites`
commands, which record the OS account that ran them), and the address it came from. Turn addresses off
with [`Fuseraft:Audit:RecordAddresses`](/fuseraft-web/reference/config/).

Passwords, invite codes, keys, tokens and webhook secrets are never written to the log. For a setting
whose value is free text, the log says that it changed but not what to; for an MCP server, daemon or
webhook, it gives only the host of its address, since a URL can carry a token. A failed sign-in names
the account only when what was typed could be a username, so a password typed in the wrong box isn't
recorded.

The log is chained the same way as a [bot's audit log](/fuseraft-web/guides/bots/): each line
carries the SHA-256 hash of the line before it, so an edited, removed or reordered line breaks the
chain from there on. Anyone who can write to the log's directory could still rewrite the whole file,
so keep it private to the service user, and keep a copy of the heads off the server (see
[Keeping a copy off the server](#keeping-a-copy-off-the-server)).

## The Audit page

Admins read the log on the **Audit** page, newest first, 100 lines at a time. Each bot's own audit log
is merged in: every person's bots on this server, every crew's, and the bots on each connected
[daemon](/fuseraft-web/guides/daemons/) (the last 500 lines of each, which is what a daemon serves).
A bot's line shows what its rules allowed, asked about or refused, and who answered.

![The Audit page: an admin's webhook and settings changes, two failed sign-ins from an unknown address, and people signing in, each with the address it came from](../../../assets/audit/audit-page.png)

Search it, or narrow it to one log, one person (who did something or had it done to them), a kind of
event, a range of days (UTC), or only what failed or was denied. Click a name, an event or a log to
filter by it. The filters are in the page's address, so a view can be linked. The server's new lines
appear as they're written; a bot's show when the page is opened again.

Above the filters, each log is checked: its chain, and for a bot's log, that the line this server
last saw is still there. A red warning names a log that was edited, cut short or rewritten. For a
bot that was removed and made again, **Trust this log from now on** accepts the new log; a broken
chain can't be accepted, because it fails again until the file is put right.

Everyone sees their own sign-ins, sign-ins tried in their name, and changes to their account under
**Recent activity** on the Account page.

![Recent activity on the Account page: a sign-in, a failed sign-in with the wrong password, and the account being created](../../../assets/audit/account-activity.png)

## Log files

The log is one chain, but not one file forever. Once `audit.jsonl` reaches 50 MB
(`Fuseraft:Audit:RotateMb`; `0` keeps one file), it's renamed `audit-<date>-<first line>.jsonl`,
for example `audit-20261213-0000000001.jsonl`, and a new `audit.jsonl` starts. Its first line
carries the hash of the last line before it, so the chain runs on across files. The Audit page,
exports and checkpoints read them all as one log.

If the log can't be written, because the disk is full, say, what people do isn't stopped. The server
keeps the events in memory, up to 10,000, and tries again every few seconds. They're then written in
order, with the times they happened. The Audit page says how many are waiting; they're lost if the
server stops before it can write them.

To check the files themselves, give them to `verify.py` oldest first:

```sh
python3 verify.py audit-*.jsonl audit.jsonl
```

### Deleting old files

Nothing is deleted on its own. When the log has more than one file, the Audit page lists them under
**This server's log is in N files**. **Delete this and older** removes a finished file and every
file before it; the current one can't be deleted. Export the logs first if you need to keep them.

Deleting first writes an `Old log files deleted` line saying which lines went and the hash of the
last one. The log then checks from the first line kept, which must carry that hash. If old files
disappear any other way, nothing records it, so the check fails: "The log starts at line N, and no
line in it says the ones before were deleted".

## Exporting the log

The page exports what it shows, and each export is itself recorded:

- **CSV**, for a spreadsheet, with a column naming each line's log. A cell that a spreadsheet would
  run as a formula starts with a `'`.
- **JSONL**: with one log chosen, its lines as written; across several, one line per row in the CSV's
  terms, naming its log.
- **The logs as written (zip)**: each log on this server, whole, with a `README.txt` giving each one's
  head and a `verify.py` that checks them. Only the Log filter applies. Logs on daemons aren't in it;
  export them there with `fuseraft bot audit`.

A log as written can be checked without fuseraft, with the zip's `verify.py`:

```python
import hashlib, json, sys

# python3 verify.py [--expect=HEAD ...] LOG.jsonl ...
# Give a server log's files oldest first (audit-*.jsonl, then audit.jsonl): they're checked as one chain.
args = sys.argv[1:]
expect = [a[9:].lower() for a in args if a.startswith("--expect=")]
logs = {p: [l.rstrip("\n") for l in open(p, encoding="utf-8") if l.strip()] for p in args if not p.startswith("--expect=")}
pruned = set()
for lines in logs.values():
    for line in lines:
        if '"event":"pruned"' in line:
            e = json.loads(line)
            pruned.add((e["prunedTo"], e["prunedHead"]))
failed, seen, last = False, [], None
for path, lines in logs.items():
    first = json.loads(lines[0]) if lines else {"seq": 1}
    start = (first["seq"] - 1, first.get("prev"))
    if first["seq"] == 1:
        seq, prev = 0, "0" * 64
    elif start == last or start in pruned:
        seq, prev = start
    else:
        print(f"{path}: starts at line {first['seq']} and nothing says the lines before were deleted: it was cut short")
        failed = True
        continue
    for n, line in enumerate(lines, 1):
        at = line.rindex(',"hash":"')
        entry, stated = json.loads(line), line[at + 9:-2]
        ok = (hashlib.sha256((line[:at] + "}").encode()).hexdigest() == stated == entry["hash"]
              and entry["prev"] == prev and entry["seq"] == seq + 1)
        if not ok:
            print(f"{path}: line {n}: the log was edited here")
            failed = True
            break
        prev, seq = stated, entry["seq"]
        seen.append(stated)
    else:
        print(f"{path}: to line {seq}, intact; head {prev[:12]}")
        last = (seq, prev)
for head in expect:
    if len(head) >= 12 and any(h.startswith(head) for h in seen):
        print(f"head {head[:12]}: found")
    else:
        print(f"head {head[:12]}: not found, so the log was cut short or rewritten since it was taken")
        failed = True
sys.exit(1 if failed else 0)
```

Run it as `python3 verify.py *.jsonl bots/*.jsonl`. It works on any fuseraft audit log, the CLI's
included. A filtered export leaves lines out, so its chain can't be followed. Add `--expect=HEAD`
for each head you kept from a [checkpoint](#keeping-a-copy-off-the-server) to check the logs still
contain it.

## Keeping a copy off the server

The chain shows that a line was edited, but someone who controls the server could rewrite a whole
log and its chain. What they can't change is a copy held somewhere else. A log's *head* is the hash
of its last line, and every later version of the log must still contain it. So a head kept off the
server shows whether the log was cut short or rewritten since.

fuseraft-web sends the heads out in three ways. Use at least one:

- **Webhooks.** An admin turns on **audit checkpoints** for a webhook on the Webhooks page. Once
  an hour, if any log changed, it's sent an `audit.head` notification with the head of the server's
  log and of each bot's log on this server. A last one is sent as the server stops. Set the interval
  with `Fuseraft:Audit:CheckpointMinutes`, or `0` to turn checkpoints off.
- **Email.** List addresses in `Fuseraft:Audit:CheckpointEmail`, ideally someone who can't change
  the server, such as an auditor or a mailbox outside your team. They get the full heads once a day
  (`Fuseraft:Audit:CheckpointEmailMinutes`), when a log changed, and as the server stops. This needs
  [email](/fuseraft-web/guides/notifications/#email) set up.
- **Standard output.** With `Fuseraft:Audit:Forward` set to `stdout`, every line of the server's
  log is also printed to standard output exactly as written. The container's logs, journald or
  whatever collects them then keep their own copy. Each printed line is identical to the line in
  the file, so comparing the two shows any line that was changed or removed since. That includes
  lines from the `users` and `invites` commands, picked up within 30 seconds, and lines written
  while the server was stopped, printed when it starts. Lines from before forwarding was turned on
  aren't printed. Keep a copy of `audit.jsonl` from that moment too, and the two together pass
  `verify.py`.

The Audit page says which of these are on, and when the heads were last sent. A checkpoint is sent
only when a log changed since the last one, so a quiet server sends nothing. If a log isn't intact
when a checkpoint is taken, the checkpoint says so and goes out at the `err` level.

To check a log against a head you kept, export the logs as written and run
`python3 verify.py --expect=HEAD server.jsonl`. The head isn't found if the log was cut short or
rewritten after it was taken.

This detects tampering only by someone who doesn't also control where the heads went. Send them
somewhere the server's admins can't edit.

## Sending the log to Splunk or another collector

There are three ways to get every line into Splunk, an SIEM or anything else that collects logs.

### A webhook

Best when the collector takes HTTP, such as Splunk's HTTP Event Collector (HEC).

1. On the **Webhooks** page, add a webhook with the format **JSON lines**. For Splunk, use the
   raw endpoint, for example `https://splunk.example.com:8088/services/collector/raw?sourcetype=_json`.
2. Under it, **Add a header**: `Authorization` with the value `Splunk <your HEC token>`.
   A header's value is stored encrypted, never shown again, and never written to the audit log;
   only its name is. Up to 10 headers, for an API key or anything else the collector wants.
   Headers the request itself depends on (`Host`, `Content-*`, `User-Agent`, the `webhook-*`
   signature headers and a few others) can't be set.
3. Tick **every line of the audit log**. Only admins have this option, and not for the Slack format.

![A JSON lines webhook for Splunk with audit checkpoints and every line of the audit log ticked, and an Authorization header whose value is hidden](../../../assets/audit/webhook-audit.png)

The webhook then gets every line of the server's log, exactly as written, in order, from the oldest
line kept. Lines go out as they're written, up to 500 in a request, one JSON object per line. When
the collector is down or refuses them, they're sent again after 5 seconds, 30 seconds, 2 minutes,
then every 5 minutes, and nothing is skipped: the webhook remembers the last line it took, also
across restarts. The checkbox shows how far it has got, and the delivery list shows each request.
Every request carries the `webhook-id` `audit-<first>-<last>`, the same on a retry, so a collector
can drop a repeat.

With the **JSON, signed** format, the lines come wrapped in a message instead:
`{"type": "audit.lines", "data": {"first": 1, "last": 500, "lines": ["…", "…"]}}`.

A collector on your own network has a private address, which webhooks refuse until its host is in
[`Fuseraft:Webhooks:AllowedHosts`](/fuseraft-web/reference/config/#webhooks).

### Reading the files

Splunk's Universal Forwarder, Fluent Bit, Vector and the like can read the files directly. Point
them at `audit*.jsonl`; they follow `audit.jsonl` as it grows and as it's renamed.

The data directory is readable only by the server's account. To let a forwarder that runs as
another user read the log, keep it somewhere else and let the server's group read it:

```json
{
  "Fuseraft": {
    "Audit": {
      "Directory": "/var/log/fuseraft-web",
      "GroupReadable": true
    }
  }
}
```

The files are then mode 640. Make the directory readable by that group too, and add the
forwarder's user to the group. `GroupReadable` needs `Directory`, since the data directory holds
the server's keys and stays private.

### Standard output

`Fuseraft:Audit:Forward = stdout`, above, prints each line as written; with Docker's `splunk`
logging driver or journald the lines reach the collector too. The server's own log messages are
in the same stream, so filter on the lines' fields, such as `hash`.

## Settings

An admin can change most of these on the Audit page, under **Settings**, and the change applies at
once, with no restart. It's saved in `audit-settings.json` in the data directory, and each change is
recorded in the log with what it was and what it became, so it reaches a webhook taking every line
and the next checkpoint like any other line.

A setting given in the server's configuration (`appsettings.json` or an environment variable such as
`Fuseraft__Audit__CheckpointMinutes`) wins: the page shows it as **set by the server** and won't
change it. Pin the ones an admin account mustn't be able to turn off, such as checkpoints, so a
stolen admin password can't quietly stop the copies kept off the server.

`Directory` and `GroupReadable` are set only in the configuration.

![The audit settings panel: address recording on, checkpoints to webhooks every 60 minutes, heads emailed to security@example.com daily, and a new file every 50 MB](../../../assets/audit/audit-settings.png)

| Setting | Default | |
|---|---|---|
| `Fuseraft:Audit:RecordAddresses` | `true` | Record the address each sign-in and change came from |
| `Fuseraft:Audit:RotateMb` | `50` | Start a new file at this size; `0` keeps one file |
| `Fuseraft:Audit:Directory` | the data directory | Where the server's log is kept |
| `Fuseraft:Audit:GroupReadable` | `false` | Make the log's files mode 640, for a forwarder; needs `Directory` |
| `Fuseraft:Audit:CheckpointMinutes` | `60` | How often heads go to webhooks with audit checkpoints on; `0` never |
| `Fuseraft:Audit:CheckpointEmail` | | Addresses emailed the heads |
| `Fuseraft:Audit:CheckpointEmailMinutes` | `1440` | How often they're emailed |
| `Fuseraft:Audit:Forward` | | `stdout` to print every line there |

Back up the log's files with the data directory; see [Backups](/fuseraft-web/deploy/backups/#what-to-back-up-yourself).
