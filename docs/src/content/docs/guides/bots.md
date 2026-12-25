---
title: Bots
description: See a project's bots, answer what they're waiting on, wake them, and chat with them from the Bots page.
---

A bot is a long-lived agent with a goal. A schedule, a failed CI run, a new issue or a message
from another bot wakes it, and it does the next piece of work toward that goal. A bot only does
what its file allows. When it needs anything else, such as a command it isn't allowed to run or
a decision, it leaves a request in its inbox. Each card lists what the bot may do on its own
(**Allowed**), what a person approves every time (**Asks you**) and what it may never do
(**Refused**). See the fuseraft [bots docs](/fuseraft-cli/bots/) for the bot file, triggers and
approvals.

:::note
A bot only wakes once an account has enabled it, and its inbox, notes and runs are in that account's
fuseraft home. When the project has a git remote, its bots run on one machine (or account) at a time,
whoever runs [the crew](#where-the-crew-runs), so two accounts that both enable a bot don't both wake it
for the same failure. Read the bots [Security](/fuseraft-cli/bots/#security) section before giving a bot
tools that change things.
:::

The **Bots** page works on one project at a time. Pick it at the top, and the page lists the
project's bots (from `.fuseraft/bots/`) and their inboxes. When you're in a [shared crew](/fuseraft-web/guides/crews/),
**Whose bots** switches to its bots, which this server runs for the team, with what you may do set by your role. It refreshes every few seconds, so
wakes started elsewhere show up on their own.

## Waiting on you

Every request a bot left is listed here, with the bot it came from:

- **Approve once** lets that exact call through at the bot's next wake.
- **Always** adds the rule shown on the button to the bot file's `approvals.allow` for good, as a
  one-line change to commit, and the bot stays enabled. A command that chains or redirects, or one
  the bot's `ask` rules cover, has no **Always**.
- **Deny…** refuses it, with an optional reason that's passed to the bot.
- **Answer…** replies to a question.

The bot hears about each answer at its next wake.

## The crew

Each bot's card shows its goal, what wakes it, its tools, what it may do unattended, today's
wakes and tokens against its budget, and how its last wake went.

A **personal** bot is yours alone: its file is in your fuseraft home rather than the project, and it
runs where you defined it. See [Personal bots](/fuseraft-cli/bots/#personal-bots).

A bot you didn't create here, such as one that came with a pull, says **not enabled**, and one whose
model, tools, approvals, triggers, workspace or budget changed since says **changed: enable again**.
Nothing wakes either. **Enable…** shows what enabling allows, with a warning when the bot may run
any shell command or is woken by GitHub events, and enables it once you confirm. See
[Enabling a bot](/fuseraft-cli/bots/#enabling-a-bot).

- **Chat** opens the [Chat](/fuseraft-web/guides/chat/) page as the bot, in its own session. That's
  the conversation its wakes continue, so you can set the bot up, review its work or steer it. You
  approve what it does there. While the chat is open, no wake starts. A bot that names a model
  needs a [model profile](/fuseraft-web/guides/more/) for that model.
- **Wake…** runs one wake now, with an optional message, and shows the bot's report when the wake
  is done. You can leave the page while it runs. A wake runs inside the server, so a server restart
  stops it: its log then shows it as **interrupted**, and a trigger it was woken for wakes it again.
- **Message…** leaves the bot a message for its next wake.
- **Log & notes** shows its notes, its audit log and recent wakes, each with its report, denials
  and changed files. The audit log lists every call its rules allowed, asked about or refused, and
  who answered each request. This server keeps the last head of each log it has seen, so a log
  edited, cut short or rewritten since shows as a red warning.
- **Pause** and **Resume** stop and restart its triggers. **Remove…** deletes the bot.

**+ New Bot** creates one: a name, what it's for, its goal, whether it gets full tools or only
reads, what wakes it, and what it may do unattended. When the project has team files in `.fuseraft/config/`, it also
asks which teams the bot may run, and for how many minutes each team run may go (CLI 1.55.0).

## Team runs

A bot with teams runs them with `bot_run_team`, under its own approvals and token budget (see
[Running a team](/fuseraft-cli/bots/#running-a-team)). While a wake runs a team, the bot's card lists the team run as it
goes: turns so far, which agent just finished a turn, tokens and the session. A finished wake, and each wake under
**Log & notes**, shows every team run it started: how it ended, turns, tokens, time, session, what was denied, the
team's last message and its events file. A bot that builds several work items at once (`budget.maxParallel`) says
**building N items** on its card, and lists the items it holds under **Building**.

A team run that stopped before it completed (timed out, over budget, interrupted or failed) keeps its checkpoint.
**Resume…** on it opens the bot's Wake panel with a message asking the bot to continue that run from its checkpoint
instead of starting over, under the same approvals and budget. Edit the message if you like, then wake it. Live
progress and **Resume…** need CLI 1.55.0.

## Work

The **Work** page is the console for a crew's [work items](/fuseraft-cli/bots/#work-items): what each station is
building, the exception queue of items waiting on a person (answer them there), finished items with what they cost and
how often they were sent back, and the organization policy in force. **+ Queue work** puts an item at a station; a bot
with an `event: work` trigger wakes for it. It needs CLI 1.55.0.

To put bots and teams together into stations that take work in, build it and review it, see
[Build a software factory](/fuseraft-web/guides/software-factory/).

## Where the crew runs

When the project has a git remote, one machine runs its shared bots at a time, and the line under
**Crew** says which: this one, or another machine by name. On another, the shared bots don't wake
here, but personal ones do. **Take over** runs the crew here instead, and **Hand off** lets the
next machine take it at once. See [Crews across machines](/fuseraft-cli/bots/#crews-across-machines).

## On other machines

Bots running on other machines show up here too, under **On other machines**. On each machine, run
`fuseraft bot serve` in the project, which runs the bots there and serves them to this page. Then
add it on the [Daemons](/fuseraft-web/guides/daemons/) page at `ws://<host>:<port>/attach` (`wss://` with
TLS), with its token. It's marked **bots** there, and takes no tasks.

Each machine lists its bots, whether it runs the crew, and what its bots are waiting on you for.
Approve, deny, answer and wake them here, as for this server's own bots. **Audit** shows a bot's
audit log, checked against the head this server last saw: a record kept off that machine, where
the bot never runs. Who may use a machine is
the daemon's **Users** setting, and a read-only token lets you look but not answer.

## Triggers

The page doesn't check triggers. To have bots wake on their schedule and events, run
`fuseraft bot tick --watch` in the project, as the account the server runs bots for. Run it
with that account's `FUSERAFT_HOME`, so the wakes land in the same inbox and log.

Everything on the page runs the fuseraft `bot` commands in the project, against your fuseraft
home and in your sandbox if you have one. A project outside your workspaces is refused.
Bots need fuseraft CLI 1.40.0. Crews, personal bots, other machines and shared crews need 1.41.0.
