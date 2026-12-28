---
title: Govern Claude Code
description: Run Claude Code, or another ACP coding agent, as a member of a fuseraft team, under fuseraft's policy, gates and audit log, from Command.
---

A team can include an outside coding agent, such as Claude Code, as one of its members. fuseraft starts it over the Agent
Client Protocol (ACP) and governs it: the agent works inside an OS sandbox, fuseraft's policy checks each of its tool calls,
its permission requests come to you as approvals, and a check step and a reviewer stand between its work and the end of
the run. How it works in depth is in the CLI's
[Governing outside agents](https://github.com/fuseraft/fuseraft-cli/blob/main/docs/external-agents.md) guide. *Needs
fuseraft CLI v1.56.0.*

## Set it up

1. On **Profiles**, add a profile for the provider your fuseraft agents use, with its key. An Anthropic key also serves
   Claude Code.
2. On **Builder**, pick **Governed Coding Agent**, choose the workspace, and click **Generate**. The model comes from your
   first profile. The team is a fuseraft Planner that writes a brief, Claude Code as the Coder, a check that runs the
   tests, and a fuseraft Reviewer.
3. On **Sessions**, click **New Session**, give the task, and pick the team file with **Browse…** next to **Config File**.

![The Orchestration Builder after generating the Governed Coding Agent team: it is valid, Planner → Coder → Tests → Reviewer, and its model is claude-sonnet-5-5 from the profile](../../../assets/outside-agents/generated-team.png)

![The New Session dialog with the team-file list open under Config File: the workspace's orchestration.yaml, the Governed Coding Agent team](../../../assets/outside-agents/new-session-browse.png)

No edits to the team file are needed. Command gives each run your profile's key under its usual name
(`ANTHROPIC_API_KEY` for an Anthropic profile), which is where both fuseraft's agents and Claude Code look for it. A
profile for a gateway or another server keeps its key to its own variable, `FUSERAFT_PROFILE_{id}_KEY`, so it never reaches
the vendor's API.

To change how the agent runs, edit the team file on **Configs**: `acpAgent.command`, `sandbox`, `writable`, `env`, `mode`
and `timeoutSeconds` are described in the CLI's
[configuration reference](https://github.com/fuseraft/fuseraft-cli/blob/main/docs/configuration.md#acpagent).

## What the server needs

The agent runs on the server Command runs on, as the account Command runs as:

- **The agent.** For Claude Code, Node.js and its ACP adapter:
  `npm install -g @agentclientprotocol/claude-agent-acp`. Install it where the service finds it: a service doesn't read
  your shell's PATH, so an npm prefix in your home (`~/.npm-global/bin`) isn't on it. Install it system-wide
  (`sudo npm install -g --prefix /usr/local @agentclientprotocol/claude-agent-acp`), add its folder to the service's PATH,
  or give the full path in `acpAgent.command`. **Validate** on Configs says when it can't find it.
- **bubblewrap** (`bwrap`) on Linux, for the OS sandbox the agent works in. macOS has its sandbox built in. Without one,
  the run stops and says so, rather than run the agent unsandboxed; `sandbox: none` in the team file opts out.
- **A key**, from a profile as above, or a Claude Code sign-in for the server's account.

In the container image, add the agent and bubblewrap as in [Coding agents](/fuseraft-web/deploy/container/#coding-agents).

With the [public sandbox](/fuseraft-web/deploy/public-server/) on, a sandboxed account's runs see only the system folders
and their own home and workspaces, so the agent must be installed system-wide, such as under `/usr/local`. The agent's
own sandbox runs inside Command's.

## While it runs

The session page shows the agent's turns like any other agent's. Its tool calls appear as `agent_read`, `agent_edit`,
`agent_execute` and so on, and its permission requests (file edits with their diff, commands) wait for you on the
session page and on [HITL](/fuseraft-web/guides/approvals/). A [bot](/fuseraft-web/guides/bots/) running the team answers
them with its rules instead.

![Claude Code's edit to src/cart.js waiting for approval, shown as a diff: price times quantity, and the discount applied as a fraction](../../../assets/outside-agents/approve-edit.png)

Each turn shows its tokens, how much of the prompt the provider's cache served, and what it cost; the header shows the
session's total. A fuseraft agent's cost is at the model's list price. Claude Code's is the cost it reports, marked
**reported**.

![A completed session costing $0.095: the Planner's turn 83% cached at $0.020, Claude Code's turn 87% cached at $0.056 reported, and the check passing npm test](../../../assets/outside-agents/run-complete.png)

## What's checked

- Before the agent starts, fuseraft runs its policy hook once in the agent's sandbox. If the hook can't run there, the
  agent doesn't start, and the session's error says why: Claude Code would otherwise run calls the hook never saw.
- If the agent exits while starting, the error includes what it last wrote to stderr.
- Files the agent changes count as evidence for the team's gates; commands it runs with its own tools don't. The check
  step runs the tests itself.
