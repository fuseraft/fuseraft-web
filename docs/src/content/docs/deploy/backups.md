---
title: Backups
description: Encrypted backups from the Backups page, by hand or on a schedule; restoring one; and what a backup of the files must hold.
---

## Backups from the Backups page

The **Backups** page (admins only) makes a full backup of this server in one file: accounts and their
sign-in keys, the audit log, daemons, crews, and every account's fuseraft home with its sessions,
chats, memory and model profiles, the first account's home included. Turn on **Include workspaces** to
add accounts' default project folders too; they can be large, and a project in git is better kept
there. Installed CLI versions, running chats' relays and keys kept in an OS keychain aren't included.

A backup is encrypted (AES-256-GCM, with a key made from your passphrase by PBKDF2) with a passphrase
of at least 12 characters. Without it the backup can't be restored, and nobody can read it without
it. The file, `fuseraft-command-<date>.fcbak`, goes into `backups` in the data directory, or into
[`Fuseraft:Backups:Directory`](/fuseraft-web/reference/config/#backups): another disk or a mounted
share keeps your backups when this disk fails. Download each one from the list to keep a copy
elsewhere. *Added in v0.24.0.*

**Scheduled backups** run every day or every week at an hour you pick (UTC), and keep the newest few
you choose; older scheduled backups are deleted, and backups made by hand are kept until you delete
them. The passphrase for them is saved encrypted with the server's keys, so it can make them
unattended; to keep it off the server, set `FUSERAFT_WEB_BACKUP_PASSPHRASE` in its environment
instead. When a scheduled backup fails, the page says why.

### Restoring

1. Pick a backup in the list, or upload one under **Restore a backup from another server**.
2. Click **Restore**, type its passphrase and click **Check and get ready to restore**. The backup is
   decrypted and checked, then unpacked beside the data. Nothing changes yet. A backup from a newer
   fuseraft Command is refused; upgrade first.
3. Restart the server, with **Restart now** on the page or as you normally do. At startup, before
   anything reads the data, the backup's files replace this server's. The data they replace is moved
   to `.before-restore-<time>/` in the data directory; delete it once you're sure. Paths in accounts
   that named the old server's data directory or first home are changed to this server's, so a
   backup restores onto a server with other paths.

**Restart now** stops the server; a container's restart policy, or a systemd unit with `Restart=`,
starts it again. A server started by hand has to be started again by hand. Running chats and sessions
keep going in their relays, but everyone signs in again, and anything changed since the backup is
lost. **Cancel the restore** throws the unpacked backup away.

Backups made, deleted, downloaded and uploaded, schedule changes, and restores go to the
[audit log](/fuseraft-web/guides/audit/) under `system`. A restored server's log is the backup's, so
its last lines are those from before the backup; the log it replaced is in `.before-restore-<time>/`.

## What to back up yourself

To back up the files with your own tools instead, these are what matter:

- **The data directory** (`~/.fuseraft-web`, or `Fuseraft:DataDirectory`): `users.json`, the [audit log](/fuseraft-web/guides/audit/) `audit.jsonl`, the data-protection `keys/`, `daemons.json`, the [shared crews](/fuseraft-web/guides/crews/) (`crews.json` and `crews/`, with each crew's notes, audit logs and changes; its model key is in the keychain), and later accounts' fuseraft homes and default workspaces. Losing `keys/` signs everyone out and makes the daemon tokens in `daemons.json` unreadable (re-add those daemons) and the [two-step sign-in](/fuseraft-web/guides/accounts/#two-step-sign-in) secrets in `users.json` too (reset each account's with `fuseraft-web users reset-two-step`); losing `users.json` loses the accounts; losing `crews.json` loses who is in which crew. The tokens in `daemons.json` are encrypted with `keys/`, and by default `keys/` itself is stored unencrypted (except on Windows, where DPAPI encrypts it), so keep the directory private to the service user, as fuseraft-web does (mode 700).
- **The audit log**, `audit.jsonl` and its finished files `audit-*.jsonl`: in the data directory, or in
  [`Fuseraft:Audit:Directory`](/fuseraft-web/guides/audit/#reading-the-files) if that's set. Back up all
  of them; the chain runs across the files, and a missing file breaks the check from the next one on
  unless it was [deleted from the Audit page](/fuseraft-web/guides/audit/#deleting-old-files). The heads
  the server last saw of each bot's log are in `audit-heads.json`, and where checkpoints and lines last
  went are in `audit-checkpoints.json`, `audit-webhook-lines.json` and `audit-forwarded`, and the
  settings admins changed on the Audit page in `audit-settings.json`. Restoring an
  older copy of the log makes the heads sent off the server since go missing from it, which is the
  point: keep the backups' dates, so a gap can be explained.
- **To encrypt `keys/` too,** give fuseraft-web a certificate kept somewhere else, such as a systemd credential or a mounted secret, so a copy of the data directory alone can't forge sign-ins or decrypt daemon tokens:

  ```bash
  openssl req -x509 -newkey rsa:3072 -nodes -days 3650 -subj /CN=fuseraft-web-keys -keyout k.key -out k.crt
  openssl pkcs12 -export -inkey k.key -in k.crt -out /etc/fuseraft-web/keys.pfx && rm k.key
  ```

  ```ini
  Environment=Fuseraft__KeyCertificate=/etc/fuseraft-web/keys.pfx
  Environment=FUSERAFT_WEB_KEY_CERT_PASSWORD=…   (or an EnvironmentFile= with mode 600)
  ```

  Keys made from then on are encrypted with it; ones made before stay readable as they are until they expire (90 days). Back the certificate up separately: without it, `keys/` can't be read.
- **The first account's fuseraft home** (`~/.fuseraft` of the service user, or `FUSERAFT_HOME`).
- **API keys** held in the OS keychain, if one is in use. Otherwise they're already in each home's `profile-keys/`.

## Exporting the configuration

The **Backups** page (admins only) exports this server's configuration as a JSON file: its MCP
servers, the audit settings an admin can change on the Audit page, the CLI version in use, and the
[themes](/fuseraft-web/guides/accounts/#themes) shared on it with the default one. Use it
to set up another server the same way, or to keep the setup in version control. It holds no accounts
and no secrets: an MCP server's token stays on the server, and the file says only that it had one.

Importing a file shows every change before it's made, then adds and changes things by name. It never
deletes. An MCP server the file moves to another address loses its token, since the token was for the
old address; add it again on the MCP page. An audit setting set in this server's own configuration
(`Fuseraft:Audit:*`) stays as it is, and a CLI version that isn't installed here is reported, to
install from the [System page](/fuseraft-web/guides/more/#cli-versions). A file from a newer fuseraft
Command is refused. Exports and imports go to the [audit log](/fuseraft-web/guides/audit/) under
`system`. *Added in v0.24.0.*

In the [container image](/fuseraft-web/deploy/container/) all of this is in the `/data` volume. [Upgrading](/fuseraft-web/deploy/container/#back-up-then-recreate) shows how to archive it and restore it.

Running sessions and open chats live in their relays, so they survive the service stopping, but not a reboot. Daemons, and the tasks you sent them, live on the daemons' machines: after a restart fuseraft-web reconnects and picks up the running task, its pending approval and any results it missed (see [Daemons](/fuseraft-web/guides/daemons/#restarts-on-either-side)). A daemon keeps its own queue in its fuseraft home (`state/<project>/serve-queue.json`), so back that up on the daemon's machine if a lost disk there shouldn't lose queued tasks.
