---
title: Command line
description: Running the server, checking its version, and managing accounts and invite codes from a shell.
---

## The server

```bash
fuseraft-web
```

With no arguments, `fuseraft-web` runs the server, configured by `appsettings.json` and the
environment (see [Configuration](/fuseraft-web/reference/config/)). On a fresh install it logs a
one-time link to create the first admin.

## `--version` and `--help`

```bash
fuseraft-web --version     # or -v: prints the version and commit (0.3.0+<commit hash>)
fuseraft-web --help        # or -h: usage
```

Both print and exit without starting the server or creating its data directory, wherever they
appear among the server's arguments.

## `fuseraft-web users`

Manage accounts from a shell. It reads the same `appsettings.json` and environment as the server, so
it works on the same data directory, and works while the server runs. Run it as the service's OS user
(`sudo -u fuseraft-web …`) when fuseraft-web [runs as a service](/fuseraft-web/deploy/service/).

```bash
fuseraft-web users list
fuseraft-web users add <name> [--admin]     # prompts for a password
fuseraft-web users passwd <name>            # prompts for a new password
fuseraft-web users admin <name> on|off
fuseraft-web users disable <name>
fuseraft-web users enable <name>
fuseraft-web users remove <name>
fuseraft-web users reset-two-step <name>    # turns off two-step sign-in, for a lost phone
```

| Command | |
|---|---|
| `list` | Every account, its role, whether it has two-step sign-in, and whether it's disabled |
| `add` | Create an account; `--admin` makes it an admin |
| `passwd` | Set a new password, and end the account's sign-ins |
| `admin` | Promote or demote |
| `disable` | Block sign-in and end the account's sign-ins at once |
| `enable` | Allow sign-in again |
| `remove` | Delete the account. Its fuseraft home stays on disk |
| `reset-two-step` | Turn off the account's [two-step sign-in](/fuseraft-web/guides/accounts/#two-step-sign-in) and end its sign-ins, for someone who lost their phone and recovery codes |

Set `FUSERAFT_WEB_PASSWORD` to skip the password prompt. Passwords are at least 10 characters. The
last admin can't be demoted, disabled or removed.

This is also how to recover a locked-out admin: `passwd` them, `reset-two-step` them, or `add` a new admin.

## `fuseraft-web invites`

Make and revoke [invite codes](/fuseraft-web/deploy/public-server/#invite-codes), which let someone
create a non-admin account at `/signup`. Like `users`, it works on the server's data directory, also
while the server runs.

```bash
fuseraft-web invites list
fuseraft-web invites add [--uses <n>] [--days <n>] [--note <text>]
fuseraft-web invites revoke <id>
```

| Command | |
|---|---|
| `list` | Every code's ID, uses, expiry and note. Codes themselves aren't kept |
| `add` | Make a code, printed once. `--uses` defaults to 1; without `--days` it never expires |
| `revoke` | Delete a code, by the ID `list` shows |

## `fuseraft-web relay`

Used internally: fuseraft-web starts one relay per session and chat, so they outlive the
server. You don't run it yourself. See [Restarts don't end work](/fuseraft-web/deploy/restarts/).
