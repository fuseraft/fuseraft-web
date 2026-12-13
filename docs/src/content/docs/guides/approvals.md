---
title: Approvals
description: The HITL page collects every approval your sessions, chats and daemon tasks are waiting on.
---

Agents ask before they act. The **HITL** (human-in-the-loop) page collects every approval your
sessions, chats and daemon tasks are waiting on, with a badge count in the nav. Each one links
back to where it came from.

| Kind | What it shows |
|---|---|
| Shell | the command to run |
| File write | the path, and a diff of the change |
| Tool | the plugin and action, with its details |
| Handoff | which agent hands off to which, and the route it took (a flow edge with `approve: true`) |

**Approve** lets it go ahead; **Deny** refuses it, and the agent is told so.

## Always and Never

A chat's approvals can also offer **Always** and **Never**, when the CLI can say what each would
cover; the card lists it ("commands using git (saved for this directory)"). **Always** approves this
call and every later one it covers, without asking. **Never** denies it, and blocks every later one
without asking, even with approvals off. The CLI keeps both answers per folder; `/approvals` in the
chat lists them and `/approvals clear` forgets them. Sessions and daemon tasks offer only
Approve and Deny.

## Approval policy

In a chat, `/hitl smart` (or `/hitl policy <rule>`, with a rule in your own words) has a small model
judge each call before you're asked: calls the rule allows run without a card, and the rest ask, with
the model's reason shown on the card as **Policy:**. See the CLI's
[Approval policy](https://fuseraft.ai/fuseraft-cli/reference/cli/#approval-policy-hitl-smart-hitl-policy).

## Who sees which approvals

- Everyone sees the approvals for their own sessions, chats and daemon tasks.
- Admins also see, and can answer, other people's session approvals.
- Chat approvals are only ever their owner's.
- On a shared daemon, a non-admin sees only the approvals for the tasks they sent. See
  [Daemons](/fuseraft-web/guides/daemons/#who-can-use-a-daemon).

## Who answered

Every answer is recorded in the server's [audit log](/fuseraft-web/guides/audit/): who gave it, from
which address, whether it was Always or Never, and what the request was, such as the command to run (the first 500
characters). An answer tried by someone who may not give it is recorded too, and so is a request that was still
waiting when its session ended.

## Approvals survive restarts

An approval that's waiting when fuseraft-web restarts is asked again when the server comes back,
for sessions and chats (see [Restarts](/fuseraft-web/deploy/restarts/)) and for daemon tasks (see
[Daemons](/fuseraft-web/guides/daemons/#restarts-on-either-side)). A session that needs an approval
just waits until someone answers it.
