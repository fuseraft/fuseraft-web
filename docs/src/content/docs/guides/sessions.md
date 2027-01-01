---
title: Sessions
description: Start, watch, cancel and resume team runs, and generate team files with the Team Builder.
---

A session is one team run: a team of agents working a task under a team file.
Each one is its own `fuseraft run --bridge` process, so several can run at once.

## Start a session

On **Sessions** (or the Dashboard), click **New Session** and fill in:

- **Task**: what the team should do.
- **Workspace**: the directory the agents work in. Non-admins can only pick one under their
  [workspace roots](/fuseraft-web/guides/accounts/#users-and-admins).
- **Team File**: the team file, relative to the workspace or absolute. Left blank, it's the workspace's
  `.fuseraft/config/team.yaml`, or the `orchestration.yaml` a project made before fuseraft 1.62.0 has.
  **Browse…** lists the team files in the workspace.

The session opens on its own page.

## Watch it

Agent turns and tool calls stream in as they happen. Each turn shows its tokens, the share of its prompt the provider's
cache served, and its cost, and the header shows the session's total cost. Costs are at list prices, from the CLI's
built-in prices or the `prices` in its settings; an [outside agent](/fuseraft-web/guides/outside-agents/)'s is the cost
it reports. Commands, file writes and agent handoffs wait
for your approval, on the session's page and on the [HITL](/fuseraft-web/guides/approvals/) page.

The Sessions list filters by status: running, succeeded, failed or cancelled. It includes past
sessions in your fuseraft home, including ones started from the terminal, with their full message
history.

## Cancel and resume

**Cancel Session** stops a running session. **Resume Session** picks up a cancelled, failed or
interrupted one from its last checkpoint.

Sessions run in [relay processes](/fuseraft-web/deploy/restarts/) that outlive the server, so
restarting fuseraft-web doesn't interrupt them.

## Team Builder

The **Team Builder** generates a team file from one of `fuseraft init`'s templates and
launches it:

1. Pick a template. Teams you've run before are listed at the top.
2. Pick a workspace and an output path for the team file, and optionally a model (your
   [model profiles](/fuseraft-web/guides/more/#model-profiles) are suggested) and an endpoint.
3. **Generate** writes the team file and opens it in the
   [team file editor](/fuseraft-web/guides/more/#team-files) with its validation result, so you can change
   the team and its agents' instructions before running it.
4. **Start Session** opens the New Session dialog with the workspace and team file filled in. Add the
   task and start it.

Edit the generated file like any other team file. See the fuseraft
[configuration docs](/fuseraft-cli/configuration/). A config in the old `Orchestration:` format must be
rewritten as a team file; see [Team files](/fuseraft-web/guides/more/#team-files).
