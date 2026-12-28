---
title: Profiles, schedule and more
description: Model profiles, defaults, scheduled jobs, plugins, context, configs, memory and the System page.
---

## Model profiles

A model profile stores a provider, a model ID, an endpoint, a reasoning effort and an API key once,
for every chat and session to use. The key is optional for a server on this machine or your local
network, such as Ollama at `http://192.168.1.5:11434` or `http://gpu-box.lan:8000/v1`.

Leave **API Endpoint** blank to use the provider's public endpoint. With fuseraft v1.34.0 or later,
**List models** asks the provider which models the profile's key can use, so you can pick the model
ID instead of typing it. On an existing profile it uses the saved key unless you've typed a new one.

API keys go in the OS keychain: GNOME Keyring via `secret-tool`, the macOS Keychain or the Windows
Credential Manager. Without one, they go in a mode-600 file in your fuseraft home. A profile's key
reaches only the processes you start:

- as `FUSERAFT_PROFILE_{id}_KEY` for sessions, so `apiKeyEnvVar:` in a config resolves it;
- for sessions, the first profile for each provider's own API also under the provider's usual name (`ANTHROPIC_API_KEY`,
  `OPENAI_API_KEY`, `XAI_API_KEY`, `GOOGLE_AI_API_KEY`, `MISTRAL_API_KEY`), so a team that names no key, and an outside
  agent such as [Claude Code](/fuseraft-web/guides/outside-agents/), find it. A profile with another endpoint, such as a
  gateway, doesn't lend its key a vendor's name;
- as `FUSERAFT_API_KEY` for chats.

## Defaults

The **Defaults** page edits your `fuseraft settings`: temperature and the other sampling defaults,
the memory and sub-agent models, chat limits, timeouts, telemetry and the rest, grouped and
searchable. Each one shows its description, its default and the range it takes. A change is saved,
and checked by fuseraft, when you leave the field; one fuseraft rejects shows why under it. Your next
chat uses it, while a running one keeps what it started with.

The model, provider and endpoint aren't here, because each chat takes them from its model profile,
and neither are the settings that only shape fuseraft in a terminal (theme, dock, bell and banner).
It needs fuseraft 1.23.0 or later.

With fuseraft 1.27.0 or later, a **Tools** section turns tool categories and single tools on or off
for new chats. It saves `repl.disabledTools`, or `repl.plugins` for the optional categories, which
start off. To change the chat you're in, use its **Tools** button.

## Schedule

The **Schedule** page adds, enables, disables and removes `fuseraft schedule` jobs: a name, a cron
expression, the task, and optionally a config path, a working directory and a description.

fuseraft-web runs every account's due jobs once a minute, so no cron entry is needed. Turn that off
with [`Fuseraft:RunSchedules`](/fuseraft-web/reference/config/). **Run** starts a job now as a live
session, with approvals, and leaves its next scheduled run as it is.

Each job's **Notify me of** choice says which of its runs you're [told about](/fuseraft-web/guides/notifications/#scheduled-jobs).

## Plugins

Every plugin fuseraft's agents can use, with its functions.

## Context

Reference documents attached to a workspace for agents to read: a file or directory, with a name and
a description. See the fuseraft [context store docs](/fuseraft-cli/context-store/).

## Configs

Scan a directory for team files and validate them with `fuseraft validate`. A file that doesn't load
shows as **doesn't load**; validate it to see why. A config in the old `Orchestration:` format is no
longer supported and must be rewritten as a team file. See the fuseraft
[configuration docs](/fuseraft-cli/configuration/).

**Edit** opens a team file in an editor, with a tab for each markdown agent file it names. A file the
team names that doesn't exist yet opens empty, and saving creates it.

- **Save** writes the file, then validates the team and shows any issues. A file that doesn't load is
  still saved, so you can fix it in the next save.
- **Revert** throws away the changes you haven't saved. Leaving the page with unsaved changes asks
  first.
- If a file changed on disk after you opened it, Save stops and offers to load the disk version or
  overwrite it.
- Tab indents with two spaces; press Esc first to move focus on instead. Ctrl+S (⌘S) saves.

Only `.yaml`, `.yml`, `.json` and `.md` files open here. A non-admin can only edit files inside their
workspaces. Agent file tabs need fuseraft 1.35.0 or later; with an older CLI, only the team file opens.

## Memory

Browse and delete the memories your chats and agents keep. See the fuseraft
[memory docs](/fuseraft-cli/repl/#memory).

## System

The bottom of the sidebar shows which fuseraft-web and fuseraft CLI this server runs, as
`web 0.24.0 · cli 1.55.2`. Admins can click it, or **System** under Settings, to see each one's
commit, the CLI's path and the protocol version this server speaks, how the server was installed (a
container, a systemd service or something else), its data directory and its runtime. The CLI's
version is checked every five minutes; **Check again** checks now. *Added in v0.24.0.*

### New releases

The server looks for a newer fuseraft Command release a minute after it starts and then twice a
day, from GitHub's releases API. When there is one, admins see a dot beside the version line in the
sidebar, and the System page names the release, links to what's new, and shows the steps to
upgrade for the way this server was installed: a container, a systemd service or an archive. It
never downloads or replaces itself. It sends nothing about the server but an ordinary request for
the list. To turn the check off, set
[`Fuseraft:Updates:Check`](/fuseraft-web/reference/config/#new-releases) to `false`. *Added in v0.24.0.*

### CLI versions

Admins can install another fuseraft CLI release from the System page, and every new chat, session
and bot uses it. Chats and sessions already running keep the CLI they started with. Each release is
checked before it runs, and isn't installed if any check fails:

1. Its `SHA256SUMS` is signed with [Sigstore](https://www.sigstore.dev/) by fuseraft-cli's release
   workflow, run for that release's tag, and the signature is in Sigstore's transparency log. This is
   the check `cosign verify-blob` makes; see [Verifying a release](/fuseraft-web/security/#verifying-a-release).
2. The archive for this platform matches its line in that file.
3. The `fuseraft` in it reports that version, and answers in the protocol this server speaks.

Only `fuseraft` is unpacked from the archive. Versions are kept in `cli/<version>/` in the data
directory, and which one is in use in `cli/active.json`, so a choice survives restarts and, in the
[container image](/fuseraft-web/deploy/container/), recreating the container.

The CLI the server was installed with (`Fuseraft:Binary`; in the container image, the one it bundles)
is the floor. Older releases aren't offered, and releases before 1.55.1 aren't either, since they
weren't signed. If the bundled CLI becomes newer than the one in use, as after upgrading to a newer
image, the server switches back to the bundled one at startup and records why. **Use** switches to any
installed version or back to the bundled one, and **Remove** deletes a version that isn't in use.

For a server that can't reach GitHub, **Install from files** takes the release's archive for this
platform, `SHA256SUMS` and `SHA256SUMS.sigstore.json`, downloaded from its release page, and checks
them the same way. `Fuseraft:Cli:ReleasesUrl` points the list at a mirror instead.

Installs, refusals, switches and removals go to the [audit log](/fuseraft-web/guides/audit/) under
`system`. To keep admins from changing the CLI, set `Fuseraft:Cli:Updates` to `false`: the server
then runs `Fuseraft:Binary` only. *Added in v0.24.0.*
