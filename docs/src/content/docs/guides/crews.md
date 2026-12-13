---
title: Shared crews
description: Run a project's bots on this server for a team, with each person's role deciding what they may do, the crew's own model key, and every action in the audit log under the person's name.
---

A **shared crew** is a project whose [bots](/fuseraft-web/guides/bots/) this server runs for several people. Without one,
a project's bots belong to whoever enabled them: they run in that person's fuseraft home, with that person's model key, and
only that person answers them. A shared crew separates the three:

- **The crew's own home and key.** Its bots run in a fuseraft home of the crew's own, on a model key set for the crew.
  No member's home, keys or sign-ins reach the crew's bots, and the crew's key never reaches a member's chats.
- **A role for each member.** What a person may do with the bots is checked on the server before every command, whatever
  the page shows.
- **Who approves what.** A bot file's [`approvals.approvers`](/fuseraft-cli/bots/#who-approves) names who may answer each
  `ask` rule, and the server refuses an answer from anyone else.
- **A record under each name.** Every answer, wake, message, pause and enable is written to the bot's
  [audit log](/fuseraft-cli/bots/#the-audit-log) under the name of the person who did it.

Shared crews need fuseraft CLI 1.41.0.

## Roles

| Role | May |
|------|-----|
| **Viewer** | See the bots, their inbox, notes, wakes and audit logs. |
| **Operator** | Also approve once, deny and answer the inbox, wake the bots and send them messages. |
| **Owner** | Also approve **Always** (which adds a rule to the bot file), enable, pause, resume, create and remove bots, move the crew between machines, and manage the crew's members and model. |

An `ask` rule's `approvers` narrows who answers it further. `owner` admits the crew's owners, `operator` its operators
and owners, and any other name is a person's user name:

```yaml
approvals:
  ask: ["shell: gh release", "shell: terraform apply"]
  approvers:
    "shell: terraform apply": [owner, sam]
```

Here any operator approves a release, and only an owner or sam approves `terraform apply`. A viewer never answers, even
when named. The approvers come from the bot file as it is at the moment someone answers, so a reviewed change to them
applies to items already waiting. Changing them turns the bot off until an owner enables it again.

Admins aren't members by default. An admin creates and removes crews, and can manage any crew's members to set one up
or recover it, but acts on a crew's bots only as a member, with a member's role.

## Making a crew

On the **Crews** page, an admin uses **+ New Crew**: a name, and a project directory on this server with its bots in
`.fuseraft/bots/`. The admin who makes it is its first owner. The project can't be a whole drive, or hold or sit in the
server's data directory, since the crew's bots may write anywhere in it.

Then an owner:

1. **Sets the model** with **Set model…**: a provider, model ID, endpoint and API key, or a copy of one of their own model
   profiles. A copied key is copied once: changing their own profile later doesn't change the crew's. Use a key issued
   to the crew, not to a person. A new endpoint or provider needs the key entered again, so a saved key is never sent
   somewhere it wasn't entered for. The crew's bots don't wake until it has a model.
2. **Adds members** by user name, each with a role. Removing someone, or disabling their account, stops them at their
   next action, even on a page they already have open. A crew always keeps at least one owner.
3. **Enables the bots** from the Bots page, where **Open bots** leads. Each bot file has to be enabled for the crew, as
   for a person: see [Enabling a bot](/fuseraft-cli/bots/#enabling-a-bot).

## Using a crew's bots

On the **Bots** page, **Whose bots** switches between your own project and each crew you're in. A crew's page shows your
role, and only what your role may do: an item you may not answer says who may. Chat with a crew's bot isn't available
yet: each member's chats will be their own, not shared with the crew.

The server runs each crew's triggers itself, once a minute, as `fuseraft bot tick` in the crew's home. The Crews page shows
when they last ran and any problem. The [crew lease](/fuseraft-cli/bots/#crews-across-machines) still holds: when the
project has a git remote and another machine runs its crew, this server's tick wakes nothing until an owner uses
**Take over**. Set [`Fuseraft:RunCrews`](/fuseraft-web/reference/config/) to `false` to run no crew's triggers here.

## Where a crew runs

A crew's bots run as the crew, an account of no one's, and only in the [sandbox](/fuseraft-web/deploy/public-server/):
they can write only the crew's home and its project, and reach only the allowed hosts over HTTPS. So a crew's model has
to be one of those hosts, not one on this machine or its network. With the sandbox off, the Crews and Bots pages say so
and the crew's bots don't run.

A server whose crews' members may all use the server's own account can set
[`Fuseraft:UnsandboxedCrews`](/fuseraft-web/reference/config/) instead. The crew's bots then run without the sandbox,
with none of the server's environment (no variables, MCP tokens, keychain, git credentials or SSH agent of its own), the
crew's home as `HOME`, and the crew's key. They can still read whatever the server's account can, so anyone who can wake
or message one can too.

One tick of a crew's triggers runs for at most [`Fuseraft:CrewTickMinutes`](/fuseraft-web/reference/config/) (two hours)
and is then stopped, with everything it started; a bot's own `limits` usually end a wake well before that. A tick still
running when the server stops is stopped too.

The crew's state (home, model profile, notes, audit logs, changes) is in `crews/<id>/` in the data directory: back it
up with the rest. Removing a crew deletes its model key and keeps the rest, the project and its bot files. Only one
server should use a data directory at a time.

## Who changed what

The audit log of each bot records its wakes, answers and file changes, naming the member who acted. An owner's
**Audit log** button on the crew card shows the crew's changes and every one of its bots' logs together, each
log checked, with the same filters as the admins' [Audit page](/fuseraft-web/guides/audit/#the-audit-page). Each crew card's
**Recent changes** lists what changed the crew itself: the crew created or removed, members added, removed or given a
new role, the model set (never its key), and bots removed, each with who did it and when. They're kept in the
server's [audit log](/fuseraft-web/guides/audit/), with the address each came from; members and admins
see them. A crew's older changes, from before there was an audit log, stay in `crews/<id>/changes.jsonl` and are listed
with the rest.

As on the Bots page, this server keeps the last head of each crew bot's audit log it has seen, so a log edited, cut short
or rewritten shows as a red warning.
