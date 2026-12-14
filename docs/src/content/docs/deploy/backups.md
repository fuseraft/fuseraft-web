---
title: What to back up
description: The data directory, the key-encryption certificate, fuseraft homes and API keys.
---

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

In the [container image](/fuseraft-web/deploy/container/) all of this is in the `/data` volume. [Upgrading](/fuseraft-web/deploy/container/#back-up-then-recreate) shows how to archive it and restore it.

Running sessions and open chats live in their relays, so they survive the service stopping, but not a reboot. Daemons, and the tasks you sent them, live on the daemons' machines: after a restart fuseraft-web reconnects and picks up the running task, its pending approval and any results it missed (see [Daemons](/fuseraft-web/guides/daemons/#restarts-on-either-side)). A daemon keeps its own queue in its fuseraft home (`state/<project>/serve-queue.json`), so back that up on the daemon's machine if a lost disk there shouldn't lose queued tasks.
