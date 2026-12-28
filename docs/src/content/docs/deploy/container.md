---
title: Run it in a container
description: The container image, what it holds, where its data lives, what a container changes about restarts, workspaces and API keys, and how to upgrade it.
---

Each release is also published as a container image for linux/amd64 and linux/arm64:

```bash
docker run -d --name fuseraft-web --restart unless-stopped \
  -p 127.0.0.1:5000:5000 \
  -v fuseraft-data:/data \
  ghcr.io/fuseraft/fuseraft-web:latest
docker logs fuseraft-web 2>&1 | grep setup   # the first admin's setup link
```

Or create the first admin from a shell:

```bash
docker exec -it fuseraft-web fuseraft-web users add alice --admin
```

The repository has a [`compose.yaml`](https://github.com/fuseraft/fuseraft-web/blob/main/compose.yaml)
with the same settings and commented-out options. Publishing on `127.0.0.1` keeps the server
unreachable from other machines until a [TLS reverse proxy](/fuseraft-web/deploy/reverse-proxy/)
is in front of it. Inside the container it listens on port 5000 on every interface, so it logs a
plain-HTTP warning at startup.

:::caution
A container keeps agents away from the host, but not away from each other. Every account in one
container still runs as the same user (see the [trust model](/fuseraft-web/guides/accounts/#users-and-admins)).
For people who don't trust each other, run one container each, or run fuseraft-web as a
[service with the sandbox on](/fuseraft-web/deploy/public-server/), which can't work inside the container.
:::

## What's in the image

- `fuseraft-web`, in `/opt/fuseraft-web`.
- The `fuseraft` CLI that was latest when the image was built. Its version is in the image's
  `ai.fuseraft.cli.version` label.
- `git`, and `tini` as process 1, so processes agents leave behind are reaped.
- A `HEALTHCHECK` that runs `fuseraft-web healthcheck` against [`/readyz`](/fuseraft-web/deploy/monitoring/).
  Docker and Compose use it; Podman needs `--health-cmd 'fuseraft-web healthcheck'`.

From v0.23.1 each image is signed with Sigstore and carries its SBOM and build provenance; see
[Verifying a release](/fuseraft-web/security/#verifying-a-release).

It has no compilers, runtimes or test tools. Agents can read and edit code, but can't build or
test it until you add what your projects need:

```dockerfile
FROM ghcr.io/fuseraft/fuseraft-web:latest
USER root
RUN apt-get update && apt-get install -y --no-install-recommends nodejs npm python3 \
 && rm -rf /var/lib/apt/lists/*
USER $APP_UID
```

To build the image from source: `docker build -t fuseraft-web .` in a clone. Pass
`--build-arg FUSERAFT_CLI_VERSION=<version>` to bundle a different CLI release.

## Coding agents

To [govern Claude Code](/fuseraft-web/guides/outside-agents/) or another ACP agent, the image needs the agent, and
bubblewrap for the OS sandbox fuseraft runs it in. For Claude Code, that's Node.js 22 or later and its ACP adapter:

```dockerfile
FROM ghcr.io/fuseraft/fuseraft-web:latest
USER root
ARG NODE_MAJOR=22
RUN apt-get update && apt-get install -y --no-install-recommends bubblewrap curl xz-utils \
 && rm -rf /var/lib/apt/lists/* \
 && case "$(dpkg --print-architecture)" in amd64) arch=x64 ;; arm64) arch=arm64 ;; *) exit 1 ;; esac \
 && base="https://nodejs.org/dist/latest-v${NODE_MAJOR}.x" \
 && curl -fsSLO "$base/SHASUMS256.txt" \
 && file="$(grep -o "node-v[0-9.]*-linux-$arch.tar.xz" SHASUMS256.txt | head -1)" \
 && curl -fsSLO "$base/$file" && grep " $file\$" SHASUMS256.txt | sha256sum -c - \
 && tar -xJf "$file" -C /usr/local --strip-components=1 --no-same-owner \
 && rm -f "$file" SHASUMS256.txt \
 && npm install -g @agentclientprotocol/claude-agent-acp && npm cache clean --force
USER $APP_UID
```

Ubuntu's own `nodejs` package is too old for the adapter, hence the download from nodejs.org, checked against its
published checksums.

A container's default confinement stops bubblewrap from mounting `/proc`, so the agent won't start. With rootless
Podman, two options let it:

```bash
podman run -d --name fuseraft-web -p 5000:5000 -v fuseraft-data:/data \
  --security-opt label=disable --security-opt systempaths=unconfined \
  fuseraft-web-agents
```

`label=disable` turns off the container's SELinux label and `systempaths=unconfined` stops masking parts of `/proc` and
`/sys`. Both loosen the container a little to let the agent's own, tighter sandbox run inside it. If you'd rather not,
set `sandbox: none` on the agent in the team file: the agent then runs with only the container around it, which can
reach everything in `/data`, including every account's keys. Docker's defaults differ from Podman's (AppArmor, seccomp);
check `fuseraft validate` and a first run there.

## Data and workspaces

The image sets `HOME=/data`, so everything to keep is in one volume:

| Path | |
|---|---|
| `/data/.fuseraft-web` | The [data directory](/fuseraft-web/reference/config/): accounts, keys, saved daemons, later accounts' homes and default workspaces |
| `/data/.fuseraft` | The first account's fuseraft home |

Back that volume up as described in [Backups](/fuseraft-web/deploy/backups/#what-to-back-up-yourself).

Agents can only work on what's in the container. Bind-mount your repositories, for example
`-v /srv/repos:/workspace`, and add `/workspace` to people's workspace roots on the Users page.
The files must be writable by the container's user, UID 1654 by default. To run as the
repositories' owner instead, pass `--user 1000:1000` and bind-mount `/data` from a directory that
user owns too. A new named volume belongs to UID 1654.

## Restarts end running work

Outside a container, sessions and chats [outlive a server restart](/fuseraft-web/deploy/restarts/).
In a container, their relays run inside it. Stopping, restarting or upgrading the container ends
them all, just like a reboot. Their logs and snapshots are in `/data`, so you can resume a session
from the Sessions page and a chat from Recent Chats on the Chat page. Upgrade when nothing important
is running.

## Upgrading

The container keeps running the image it was created from. `docker restart`, a host reboot and
`restart: unless-stopped` don't fetch a newer one, and neither does pulling `:latest` on its own:
you upgrade by creating the container again from the new image. Each release's image bundles the
`fuseraft` CLI that was latest when it was built. A newer CLI can also be installed from the
[System page](/fuseraft-web/guides/more/#cli-versions) without a new image; it's kept in the `/data`
volume, so it survives recreating the container, until a newer image bundles a newer CLI. [Releases](https://github.com/fuseraft/fuseraft-web/releases) lists what each one changes.
Admins are told of new ones on the [System page](/fuseraft-web/guides/more/#new-releases), with
these steps; you can also watch the repository for releases on GitHub.

### Pin a version

In production, run a version tag rather than `:latest`, so you know what you're running, a
recreate never upgrades by surprise, and you have a known tag to go back to. Each release is tagged
three ways:

| Tag | Follows |
|---|---|
| `0.17.3` | That release, forever |
| `0.17` | The newest `0.17.x` release |
| `latest` | The newest release |

To see what a container runs, look at the bottom of the sidebar, which shows the fuseraft-web and
fuseraft CLI versions to everyone, or open **System** (admins only) for the commits, the CLI's path,
the data directory and the runtime (*added in v0.24.0*). From the host:

```bash
docker inspect fuseraft-web --format '{{.Config.Image}}'
docker exec fuseraft-web fuseraft-web --version
docker exec fuseraft-web fuseraft --version
```

### Back up, then recreate

1. Wait until nothing important is running ([see above](#restarts-end-running-work)).
2. Pull the new image first, so the server is down only for the swap:

   ```bash
   docker pull ghcr.io/fuseraft/fuseraft-web:0.17.3
   ```

3. Stop the container and back up the volume while nothing is writing to it. This uses the image
   itself, so you need no other image, and runs `tar` as root inside it to read every file and keep
   their owners. The archive comes out on standard output, so it needs no bind mount (which SELinux
   hosts would refuse to write to), and lands in the current directory readable only by you:

   ```bash
   docker stop fuseraft-web
   (umask 077; docker run --rm --user root --entrypoint tar \
     -v fuseraft-data:/data:ro ghcr.io/fuseraft/fuseraft-web:0.17.3 \
     czf - -C /data . > "fuseraft-data-$(date +%F).tar.gz")
   tar tzf "fuseraft-data-$(date +%F).tar.gz" > /dev/null && echo backup OK
   ```

   Don't go on until it says `backup OK`. The archive holds the accounts, the sign-in keys and
   everyone's API keys, so keep it as private as the volume (see
   [Backups](/fuseraft-web/deploy/backups/#what-to-back-up-yourself)).

4. Remove the old container and create the new one with the same options and the new tag. The
   volume, and everything in it, stays:

   ```bash
   docker rm fuseraft-web
   docker run -d --name fuseraft-web --restart unless-stopped \
     -p 127.0.0.1:5000:5000 \
     -v fuseraft-data:/data \
     ghcr.io/fuseraft/fuseraft-web:0.17.3
   ```

5. Check the log for startup errors and a wire-protocol mismatch, then sign in:

   ```bash
   docker logs --tail 50 fuseraft-web
   ```

With Compose, set the new tag in `compose.yaml`'s `image:`, then pull, stop, back up and recreate:

```bash
docker compose pull
docker compose stop
# back up as in step 3, with the volume's Compose name (see below)
docker compose up -d
```

Compose puts the project name in front of the volume's: in a clone named `fuseraft-web` it's
`fuseraft-web_fuseraft-data`. `docker volume ls` lists it.

If you extend the image with your own `Dockerfile`, change its `FROM` tag and rebuild with
`--pull` instead.

### Going back

Recreate the container from the previous tag, as in step 4. If the new release changed files in
`/data` in a way the old one can't read, restore the backup into an empty volume first:

```bash
docker volume create fuseraft-data-restored
docker run --rm -i --user root --entrypoint tar \
  -v fuseraft-data-restored:/data ghcr.io/fuseraft/fuseraft-web:0.17.2 \
  xzpf - -C /data < fuseraft-data-2026-12-12.tar.gz
```

Then create the container with `-v fuseraft-data-restored:/data`. Keep the old volume until you're
sure you don't need it.

## API keys

The image has no keychain, so the API keys in model profiles go in mode-600 files in each account's
fuseraft home (`profile-keys/`) under `/data`. Anyone who can read the volume can read them, so
keep its backups as private as the keys.

## The CodeExecution plugin

CodeExecution runs code in Docker containers, and the image has no Docker. Don't mount the host's
Docker socket to make it work: whoever controls that socket controls the host, and agents would too.
