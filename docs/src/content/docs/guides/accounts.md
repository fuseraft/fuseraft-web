---
title: Accounts
description: Who can see what, each account's own fuseraft home, workspace roots, and managing accounts from the Users page or a shell.
---

Every page needs a signed-in account. People sign in with a username and password, with
[single sign-on](/fuseraft-web/guides/single-sign-on/), or with either.

## Each account has its own fuseraft home

Each account has its own `FUSERAFT_HOME`, so its sessions, chats, memory, schedule and model
profiles are its own. Every fuseraft process an account starts runs against its home and gets only
that account's profile keys.

The first account gets fuseraft's default home, `~/.fuseraft`, so a machine that used fuseraft
before keeps its history. Later accounts get one under the
[data directory](/fuseraft-web/reference/config/).

## Users and admins

| | Users | Admins |
|---|---|---|
| Their own sessions, chats, memory, schedule, profiles | ✓ | ✓ |
| Other people's sessions and approvals | | see and act on them |
| Other people's chats | | |
| Workspaces | only under their workspace roots | anywhere |
| Daemons | the ones an admin shares with them | all, and adds and connects them |
| Users page | | ✓ |

A non-admin's **workspace roots** bound the directories they can pick, run sessions and chats in,
and point configs at. By default that's `<data>/workspaces/<name>`
([`Auth:DefaultWorkspaceRoot`](/fuseraft-web/reference/config/)), and admins change each account's
roots on the Users page.

:::caution[Trust model]
Without the sandbox, accounts separate people who trust each other, not strangers. Every agent runs
as the server's OS user, so an agent's shell or file tools can reach whatever that user can,
including other accounts' homes. Workspace roots bound what the UI lets someone pick, not what an
agent can do once it runs. To take accounts from people you don't know, turn on the
[sandbox](/fuseraft-web/deploy/public-server/): non-admins' agents then see only their own home and
workspaces, and reach only allowed hosts.
:::

## Invite codes

Admins can hand out invite codes instead of making accounts themselves: someone with a code
creates a non-admin account at `/signup`. See [Invite codes](/fuseraft-web/deploy/public-server/#invite-codes).

## Managing accounts

Admins manage accounts on the **Users** page: add them, reset passwords, promote or demote, disable,
remove, and edit workspace roots. Everyone can change their own password and link single sign-on on
the **Account** page.

The same works from a shell, including while the server runs. It's also how to recover a locked-out
admin. See [Command line](/fuseraft-web/reference/cli/).

```bash
fuseraft-web users add alice --admin     # prompts for a password (or set FUSERAFT_WEB_PASSWORD)
fuseraft-web users passwd alice
fuseraft-web users disable bob           # ends bob's sign-ins at once
```

## Colour scheme

Each account picks **System**, **Light** or **Dark**: from the button beside its name at the bottom
of the sidebar, which steps through them, or under **Appearance** on the Account page. System follows
the device's setting. The choice is saved to the account, so every browser it signs in from uses it,
and other open tabs switch along. The sign-in page uses the scheme the browser last showed.
*Added in v0.24.0.*

## Themes

A theme is a set of colours for fuseraft Command: the page, surfaces, borders, text, the accent and
the status colours, built on light or dark. **Themes** under Settings lists the ones you can use:
your own and the ones shared on this server. **Use** switches to one; **Use the built-in look** goes
back to the light and dark schemes, and **Use the default** follows the server's default theme.

Making themes is a permission: admins always have it, and an admin gives it to other accounts with
**Allow themes** on the Users page. With it, **New theme** opens an editor with a colour for each
part, previewed on the page as you change it. It warns when text or an accent is hard to read on the
colour behind it (below WCAG AA's 4.5:1 for text, 3:1 for accents). A theme sets those colours and
nothing else: each is a `#rrggbb` value, never CSS, so a theme can't change what a page does.

- **Share** makes a theme usable by everyone on the server; only its maker and admins change it.
- **Make default** (admins) picks the shared theme accounts that haven't picked one see, and the
  sign-in pages.
- **Export** downloads the theme as a `.theme.json` file; **Import a theme file** opens one in the
  editor to look over and save. Shared themes and the default are also in the
  [configuration export](/fuseraft-web/deploy/backups/#exporting-the-configuration).

Saving, sharing, deleting and setting the default go to the [audit log](/fuseraft-web/guides/audit/)
under `settings`; giving and taking the permission, under `user`. *Added in v0.24.0.*

## Two-step sign-in

A password sign-in can also ask for a 6-digit code from an authenticator app (TOTP, RFC 6238), such
as 1Password, Google Authenticator, Microsoft Authenticator or Authy, so a stolen password isn't
enough to sign in.

- **Turn it on for yourself** on the **Account** page: enter your password, scan the QR code, and
  enter the code the app shows. Turning it on ends your other sign-ins.
- **Recovery codes.** You get 10, shown once. Each signs you in once without your phone. Make a new set
  on the Account page with a current code; the old set stops working.
- **Require it** with [`Auth:RequireTwoStep`](/fuseraft-web/reference/config/#accounts): `Admins` or
  `Everyone`. Someone who hasn't set it up is shown the QR code at their next sign-in and can't go
  further without it. A sign-in made with a password alone ends at its next request once the account
  requires a code, for example when someone is made an admin.
- **Lost phone and recovery codes.** An admin clicks **Reset two-step** on the **Users** page, or runs
  `fuseraft-web users reset-two-step <name>`. That turns it off and ends the account's sign-ins; if
  it's required, they set it up again at their next sign-in.

Each code works once: a code already used (seen over a shoulder, say) is refused. After 5 wrong codes
in a row the account takes no codes for 15 minutes. The authenticator's secret is encrypted with the
server's data-protection keys, and only hashes of the recovery codes are kept. Setting it up, turning
it off, resets, new recovery codes, and every sign-in with a code or a recovery code are in the
[audit log](/fuseraft-web/guides/audit/).

[Single sign-on](/fuseraft-web/guides/single-sign-on/) doesn't ask for a code here: require
multi-factor sign-in at your provider instead.

## Passwords and sign-ins

- Passwords are at least 10 characters and stored as PBKDF2-SHA256 hashes.
- Sign-in is rate limited to 10 attempts a minute per address.
- Changing a password or disabling an account ends that account's sign-ins on its next request, and
  a role change applies from its next request.
- A sign-in lasts 12 hours without activity ([`Auth:SessionHours`](/fuseraft-web/reference/config/)).
- The last admin can't be demoted, disabled or removed.

## The audit log

Sign-ins and every change to accounts, invites and settings are recorded in the server's audit log.
Admins read it on the **Audit** page; see [Audit log](/fuseraft-web/guides/audit/). Everyone sees
their own sign-ins and changes to their account under **Recent activity** on the Account page.
