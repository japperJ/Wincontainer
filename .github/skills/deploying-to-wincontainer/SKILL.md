---
name: deploying-to-wincontainer
description: Use when deploying websites, apps, or static sites as containers on Wincontainer through wslc or Wincontainer MCP, especially when containers are not visible, image tar files must be imported, or the volume limit is reached.
---

# Deploying to Wincontainer

## Overview

Wincontainer runs Windows Subsystem for Linux containers through `wslc`. The Wincontainer
UI, in-process service, MCP server, and a normal non-elevated shell share the
non-elevated default `wslc-cli-<user>` session.

**Core rule:** containers must run in the non-elevated default session to appear in the
Wincontainer UI. Deployments should not elevate.

## Sessions

Session names are generated from the local Windows user and runtime state. Do not
hard-code a name from another installation.

| Invocation | Session name | Visible in Wincontainer |
|---|---|---|
| Non-elevated shell, Wincontainer UI, or MCP | `wslc-cli-<user>` (non-elevated default) | Yes |
| Elevated shell | `wslc-cli-admin-<user>` (old administrator store) | No |

Check sessions:

```powershell
& 'C:\Program Files\WSL\wslc.exe' system session list
```

Use the session list from the current installation. The non-elevated `wslc-cli-<user>`
session is shared by Wincontainer and normal non-elevated shells, and its containers
appear in the UI.

### Why elevation decides the session

WSLC picks the session from the **elevation level of the calling process**. Each session
is an **Elevation-Derived Session** with its own VHD-backed store under
`%LOCALAPPDATA%\wslc\sessions\`:

| Calling process | Session directory |
|---|---|
| Non-elevated | `wslc-cli-<user>` |
| Elevated | `wslc-cli-admin-<user>` |

The two stores are independent and invisible to each other. A container created from an
elevated shell lands in the `wslc-cli-admin-<user>` store and does not exist as far as
the non-elevated Wincontainer UI is concerned — which is the root cause of "the site
works locally but Wincontainer is empty."

`wslc --session <name>` exists and validates session names, but from a non-elevated
process targeting the old administrator store `wslc-cli-admin-<user>` fails with
`ERROR_ELEVATION_REQUIRED`. To reach old administrator-store containers, use an elevated
shell with `wslc --session`:

```powershell
& 'C:\Program Files\WSL\wslc.exe' --session "wslc-cli-admin-$env:USERNAME" container list -a
```

Containers in the old administrator session store are not migrated and are not visible
in Wincontainer. Wincontainer never elevates for container operations; elevation is
needed only for install-time setup (enabling WSL2 and installing or updating the WSLC
MSI during onboarding, and a user-confirmed WSLC update from Settings).

### Diagnosing session problems

```powershell
# Which sessions exist on disk
Get-ChildItem "$env:LOCALAPPDATA\wslc\sessions"

# Which sessions are currently active
& 'C:\Program Files\WSL\wslc.exe' system session list --verbose
```

A session directory that holds a `swap.vhdx` but no `storage.vhdx` is a broken leftover
from an interrupted first run. `wslc` in that Elevation-Derived Session then fails with:

```text
Cannot use '...\wslc\sessions\wslc-cli-<user>' as session storage because the directory is not empty
Error code: E_INVALIDARG
```

Delete the stale directory so WSLC can recreate the session. Confirm the directory
contains no `storage.vhdx` before removing it — that file is the container store.

## Deployment workflow

1. Build the image from a normal non-elevated shell:

   ```powershell
   & 'C:\Program Files\WSL\wslc.exe' build -t my-site:latest 'C:\path\to\site'
   ```

2. Export it:

   ```powershell
   & 'C:\Program Files\WSL\wslc.exe' save my-site:latest -o "$env:TEMP\my-site.tar"
   ```

3. Load the tar and run the container in the same normal non-elevated shell:

   ```powershell
   & 'C:\Program Files\WSL\wslc.exe' load -i "$env:TEMP\my-site.tar"
   & 'C:\Program Files\WSL\wslc.exe' run --detach --name my-site -p 5230:80 my-site:latest
   ```

`wslc load` and `wslc run` do not count against the volume-mount limit. Because the
non-elevated shell, the Wincontainer UI, and the MCP server share the `wslc-cli-<user>`
session, the container appears in the UI without elevating.

After the image is loaded in the non-elevated session, the MCP `run_container` tool can
run it. Pass `network="my-network"` when the container must communicate with other
containers on a named WSLC network. Create or list the network first with the network MCP
tools.

## MCP image import

Use `load_image` for a tar file on the Wincontainer host, or for base64 tar data:

```text
load_image(tarPath="C:\\Users\\me\\AppData\\Local\\Temp\\my-site.tar")
```

```text
load_image(tarData="<base64 tar data>")
```

Exactly one input is required. The path is read by the Wincontainer host, not the MCP
client. It must exist and end with `.tar`. Base64 `tarData` is limited to 512 MB after
decoding.

For large archives, use the chunked workflow:

```text
1. start_image_upload()
   -> JSON metadata containing uploadId, maxChunkBytes, and maxUploadBytes
2. upload_image_chunk(uploadId, sequence, base64Chunk)
   -> ordered, zero-based chunks; each chunk decodes to 3 KB or less
3. finish_image_upload(uploadId)
   -> assemble the tar and load it into WSLC
```

Read the `uploadId` property from the JSON returned by `start_image_upload`. Do not use
the complete JSON response as the ID.

Limits and lifecycle:

- Maximum decoded chunk: 3 KB.
- Maximum decoded upload: 512 MB.
- Chunks must use increasing zero-based sequence numbers.
- Uploads are process-local and expire after 15 minutes of inactivity.
- State is removed after completion, failure, cancellation, or expiry.
- Empty uploads are rejected before WSLC.

## Verification

Check the non-elevated default session:

```text
Wincontainer-list_containers
```

or, from a normal non-elevated shell:

```powershell
& 'C:\Program Files\WSL\wslc.exe' container list
```

Then check the published port:

```powershell
Invoke-WebRequest -Uri 'http://localhost:5230' -UseBasicParsing
```

## Common mistakes

| Problem | Fix |
|---|---|
| Site works locally but Wincontainer is empty | The container is in a different Elevation-Derived Session. Run it from a normal non-elevated shell so it lands in `wslc-cli-<user>`. Containers in the old administrator store `wslc-cli-admin-<user>` are not migrated and are not shown; they can only be reached from an elevated shell with `wslc --session`. |
| `Cannot use ... as session storage because the directory is not empty` | A stale session directory is missing `storage.vhdx`. Remove it so WSLC recreates the session. |
| `Too many volumes have been mounted (limit: 15)` | Build in a normal non-elevated shell, then use `save`, `load`, and `run` in that non-elevated session. |
| MCP reports `Image not found` | Load the image into the non-elevated `wslc-cli-<user>` session first, or use `pull_image` for a public image. |
| Host bind mount consumes the limit | Bake site files into the image with a Dockerfile. |
| Upload ID is rejected | Extract the `uploadId` property from the start response. |
