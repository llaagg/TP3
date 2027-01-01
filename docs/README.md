# TP3 Project Summary

[Visit the TP3 website](https://llaagg.github.io/TP3/)

TP3 is a conceptual, tree-oriented protocol runtime inspired by 9P-style interactions.

The main idea is simple: expose a virtual tree of nodes and interact with those nodes using a small set of stateful commands (`ATTACH`, `WALK`, `OPEN`, `READ`, `WRITE`, `CLUNK`).

## TP3 across your devices

```mermaid
flowchart LR
    subgraph laptop["Linux computer"]
        CLI["TP3 CLI<br/>list · read · run"]
        VPN1["Tailscale app"]
        CLI --- VPN1
    end

    subgraph tailnet["Your Tailscale network"]
        NET(("Private<br/>tailnet"))
    end

    subgraph machine["Another computer"]
        EMBED["Embedded Tailscale node<br/>opt-in"]
        SERVER["TP3 server"]
        EMBED -->|"TP3"| SERVER
        SERVER --> TREE2["Server's<br/>service tree"]
    end

    VPN1 <-->|"encrypted connection"| NET
    NET <-->|"encrypted connection"| EMBED

    classDef client fill:#213f36,stroke:#83d7af,color:#fff
    classDef network fill:#29435c,stroke:#8ecbff,color:#fff
    classDef server fill:#423860,stroke:#d4adff,color:#fff
    classDef tree fill:#473c25,stroke:#efcf88,color:#fff
    class CLI client
    class VPN1,NET,EMBED network
    class SERVER server
    class TREE2 tree
```

### What you can run

| Component | Purpose |
| --- | --- |
| **CLI** | Browse and read the namespace granted by a remote TP3 server. |
| **Server** | Host a TP3 tree with services such as filesystem and LLM; optionally join a tailnet with an embedded Tailscale node. |
| **MAUI app** | Host services in-process on Android or Windows. Its network listener is currently disabled. |

After approving a client as described below, browse its permitted namespace:

```sh
dotnet run --project src/TP3.CLI -- list --host SERVER_TAILSCALE_NAME_OR_IP --port 5000
```

### Bash completion

The CLI executable is named `tp3` (`tp3.exe` on Windows). Add its directory to
your `PATH` to run it by name. For example, after publishing from the repository
root on Linux x64:

```bash
export PATH="$PWD/publish/cli-linux-x64:$PATH"
```

With `tp3` on your `PATH`, run this in Bash (or add it to `~/.bashrc`):

```bash
if tp3_completion="$(tp3 completion --type bash)"; then
    source /dev/stdin <<< "$tp3_completion"
else
    printf '%s\n' 'tp3 completion unavailable; update the CLI.' >&2
fi
unset tp3_completion
```

`tp3 completion --type bash` also works. Tab completes CLI commands
and options, and TP3 paths for `ls`, `list`, `read`, and `run`. Path completion
queries the selected server using the supplied host, port, and profile, with a
one-second connection timeout. Paths containing spaces or colons can be
completed. Directory entries containing newlines cannot be completed. A
completed directory receives a trailing `/` so another Tab can browse inside.
Connect once interactively to approve the server fingerprint before using path
completion, which cannot prompt for approval.

The standalone listener requires an approved PGP identity and uses Tailscale
for encryption. The MAUI listener is disabled until a Tailscale-only Android
listener can be verified. Restrict tailnet access with Tailscale policies and
protect the server from untrusted local processes.

## What TP3 Is

- A protocol and runtime that treats resources as a navigable tree.
- A virtual namespace where nodes can represent filesystem entries, service state, commands, or remote resources.
- A tagged session model where `tag` identifies a client-side handle/pointer.
- A metadata-aware control plane so identity, ownership, and capabilities stay consistent across device types.

## What TP3 Is Not

- Not a strict wire-compatible implementation of Plan 9 9P.
- Not limited to a physical filesystem tree.
- Not just a transport format; the project also includes host/session/service runtime behavior.

## Core Concept

TP3 follows the conceptual 9P pattern: "everything is a node in a tree" and clients operate by walking to a node, opening it, then reading or writing bytes.

The tree is virtual:

- Structure is provided by services.
- Some branches map to real files.
- Other branches map to logical/runtime objects.
- The same client flow applies regardless of backing implementation.

## Practical Protocol Flow

Validated in tests (notably `src/TP3.Tests/FlowTest.cs`):

1. `ATTACH(tag)` binds a handle to the root namespace.
2. `WALK(tag, newTag, path...)` navigates and optionally rebinds to `newTag`.
3. `OPEN(tag)` prepares current node data stream semantics.
4. `READ(tag, offset, maxBytes)` or `WRITE(tag, offset, data)` performs data operations.
5. `CLUNK(tag)` releases the handle.

## Read/Write Semantics

- Directory reads return serialized node metadata payloads.
- File and command-like nodes return raw bytes.
- Offset-based chunking is expected; clients repeat reads until EOF.

## Solution Map

1. `src/TP3.Interfaces`: protocol contracts and abstractions.
2. `src/TP3.Protocol`: protobuf messages, serialization, and stream helpers.
3. `src/TP3.Logic`: agent/host/session/transport behavior.
4. `src/TP3.Service.*`: concrete tree providers (filesystem, IPC, remote, WebDav, attached, etc.).
5. Frontends and runtimes:
   - `src/TP3.Server`
   - `src/TP3.CLI`
   - `src/TP3.GUI.*`

## Build Entry Points

- Main solution: `src/TP3.slnx`
- MAUI GUI project: `src/TP3.GUI.Maui/TP3.GUI.Maui.csproj`

The MAUI app has Client and Server sections. Client provides the connection,
browser, commands, and client logs; Server provides local configuration, incoming
client approvals, and separate server logs. The latest 1,000 entries per log are
kept in memory for the current app session.
Restart the app to apply configuration changes.
The MAUI client connects directly to its embedded server with full local access;
it does not require IPC or Tailscale or create a local peer approval. Those
services remain available for remote connections when enabled; remote clients
still require peer approval.
When the server requests a Tailscale sign-in, its authorization link appears
above both sections until the listener starts or fails. The current Lyrascale
package does not include an Android native runtime, so the Android app cannot
start that listener or request a sign-in yet.

## Release builds

To publish the MAUI Android app, install the .NET MAUI Android workload, Android
SDK, and JDK. Set `ANDROID_KEYSTORE_PATH`, `ANDROID_KEYSTORE_PASSWORD`,
`ANDROID_KEY_ALIAS`, `ANDROID_KEY_PASSWORD`, and `ANDROID_VERSION_CODE` in the
environment, then run `bin/publish-android.sh`. `bin/publish.sh` publishes server and CLI
only by default; pass `--mobile` to publish Android, server, and CLI together. The APK is written to
`publish/android`. The script uses `~/.local/share/TP3/android-sdk` and
`~/.local/share/TP3/jdk` when present unless SDK and JDK paths are already set
in the environment. Use the same keystore as the GitHub release workflow and a
version code greater than the installed release's version code.

Android TV requires a newly built and installed APK to show TP3 in its launcher.
The TV launcher entry does not guarantee that all screens work with a TV remote;
SMS functionality also requires a device that supports sending SMS messages.
For local testing, create an Android TV emulator named `TP3_TV_API_36` and run
the VS Code task `run GUI maui android TV`. Set `ANDROID_TV_AVD` to use a
different TV emulator.

On Android, the app starts a foreground service and holds a partial wake lock
while hosting, increasing battery usage. Allow notifications to see its status;
stop the app through Android's active-apps controls to stop background hosting.
Android battery restrictions and Doze can still interrupt background hosting.

Pushing a version tag such as `v1.2.3` publishes server and CLI archives to
the corresponding GitHub Release. Each is built self-contained, trimmed, and
single-file for `linux-x64`, `win-x64`, and `linux-arm`. Windows builds are
packaged as `.zip` files; Linux builds use `.tar.gz` to preserve executable
permissions. Archives also include any accompanying files. The release also
includes `tp3-android.apk`, linked from the website. Android release publishing
requires these repository Actions secrets:

- `ANDROID_KEYSTORE_BASE64`: base64-encoded release keystore.
- `ANDROID_KEYSTORE_PASSWORD`: keystore password.
- `ANDROID_KEY_ALIAS`: signing key alias.
- `ANDROID_KEY_PASSWORD`: signing key password.

Create a release keystore with `keytool -genkeypair -v -keystore tp3-release.keystore
-alias tp3 -keyalg RSA -keysize 3072 -validity 10000`, and encode it with
`base64 -w 0 tp3-release.keystore` for the secret. Keep a secure backup of the
keystore and passwords outside the repository. Never commit them. All future
releases must use the same key and application ID; replacing the key prevents
in-place updates. The workflow uses its increasing run number for Android's
version code. Coordinate local version codes with release runs: a later APK
must have a version code at least as high as the installed APK's. If the
workflow is recreated, ensure its version code remains higher than the last
published release.

Previous releases used a newly generated debug key, so switching to the
release key requires uninstalling the old app once, which removes its app data.
Local APKs also need the same signing key and a suitable version code to update
the release APK. Android release publishing disables ahead-of-time compilation
due to a Windows dependency compilation failure.

## Tailscale transport

The standalone server enables Tailscale by default on port 5000. Comment out
`service tailscale` in its generated `boot.tp3` to disable it. Set `port` in
`config/tail-scale-service/settings.conf` and restart to change the port.
The PGP and Incoming services must be enabled. Configuration is generated beside
the server executable.
It listens for TP3 connections on an embedded
Tailscale node named `tp3-<machine-name>` (lowercase). Set `TS_AUTHKEY` for initial registration, or follow the login URL
in the server logs. The node's persistent state (including its private key) is stored under
the current user's local application data directory in `lyrascale/<node-name>`; protect this directory.
Listener startup runs in the background; check the logs for Tailscale readiness
or startup errors. Stop the standalone server with Ctrl+C or SIGTERM.
### Allow a client

The Incoming service creates `config/incoming/peers/`. Obtain the client's full
fingerprint with `tp3 identity` and verify it through a trusted channel. When an
unknown client completes authentication, the server denies access and writes a
request in `config/incoming/requests/`, such as `client01`. Verify the
fingerprint, review or change its template, then move the file to
`config/incoming/peers/` and restart the server. Requests default to `min`;
moving one grants the access defined by that template. You can instead create
a peer file manually, named for its hostname; for a localhost or unknown
hostname, use a unique name such as `client01`. For example,
`config/incoming/peers/client01` contains:

```text
0123456789ABCDEF0123456789ABCDEF01234567     ro
```

Names are administrator-chosen labels, not authenticated hostnames; access is
based on the verified fingerprint. Each file must contain exactly one entry.
Comment lines beginning with `#` are allowed. Duplicate fingerprints are rejected.
Request filenames are generated as `client01`, `client02`, and so on; hostnames
are not supplied by the authentication protocol. At most 1024 requests are kept;
remove or approve old requests when the limit is reached.

The second column names a file in `config/incoming/templates/`: for example,
`ro` uses `templates/ro`. The generated `min` and `ro` files expose PGP
status and, for `ro`, the public key. You can edit them or create a named
template such as `templates/main`:

```text
# Source path in the shared tree, destination path in the peer tree, mode
bind /services/pgp/state /identity ro
bind /services/example/state /data rw
```

Each template starts with an empty root. Lines must be `bind <source>
<destination> ro|rw`; quote paths containing spaces. Referenced sources must
exist when the server starts, after the init script has run. The template name
may contain ASCII letters, digits, `_` and `-`. `ro` blocks writes and opening
commands, including under directories; `rw` allows writes and commands. Reads
of arbitrary service nodes can still have side effects. An `rw` command can
have broad effects beyond its path, so grant it only to trusted peers.
Unknown clients are denied until approved. Restart the server to
apply additions, removals or template changes: existing connections remain
authorized until the restart. Missing templates, invalid entries, invalid binds
or missing source paths prevent the Tailscale service from starting.
The config directory is beside the server executable, or the directory
containing the selected `--boot-file`.

Existing installations must add `service incoming` to `boot.tp3` if needed.
Split existing `peers.conf` entries from `config/pgp/` or `config/incoming/`
into individual files under `config/incoming/peers/`. Old `peers.conf` files
are not read. Move and rename any existing `template-<name>.conf` files from either
directory to `config/incoming/templates/<name>` before restarting (for example,
`template-ro.conf` becomes `templates/ro`). Old template paths are not used.
The MAUI host also supports the Incoming service, but its network listener
remains disabled.

The server fingerprint is available locally at
`/services/pgp/state/fingerprint` to trusted in-process callers (and through
local WebDAV if enabled). On the CLI's first connection to a hostname, verify
the displayed fingerprint through a trusted channel, then confirm `[Y/n]`.
The CLI stores the approved fingerprint by hostname in `known-hosts.json`
under the client identity directory. Later connections check it without
prompting; a changed fingerprint is rejected. After verifying an intentional
server key change, remove the hostname's entry from that file and reconnect.
Keep the file protected against unauthorized changes.

For unattended CLI use, set `TP3_SERVER_FINGERPRINT` to a verified fingerprint.
It must also match any saved fingerprint. Without a saved fingerprint or this
environment variable, redirected input fails instead of accepting a prompt.
The confirmation is bounded by the connection timeout (`--wait-for-server`,
default 60 seconds) and the server's two-minute handshake limit.

Protect peer files from unauthorized modification. The shared `/config` tree
can also be exposed through unauthenticated local WebDAV; disable WebDAV if
other local users or processes must not be able to modify it.

The client uses its existing Tailscale connection and binds its socket to the
Tailscale interface before connecting, then checks the binding and both endpoint
addresses. Client connections currently require Linux; other platforms fail
closed because their Tailscale interface binding is not yet implemented.
Connections also fail closed if the interface cannot be identified or bound.
Client identity is stored under the local application data
directory in `TP3/client`; set `TP3_IDENTITY_DIR` to use another directory.
The GTK GUI and remote attachments still require `TP3_SERVER_FINGERPRINT` and
do not use the CLI's known-hosts file.
Older clients cannot connect. Attached and IPC listeners are disabled; comment
out `service attached` and `service ipc` in existing boot files, and keep
`localhost=false` in Tailscale settings. Tailnet access remains subject to
Tailscale policies.
The global `--host`, `--port` and `--wait-for-server` options can appear before
or after the CLI command; `--ipc-port` and `-i` are aliases for its `--port`.
Use `--` to pass option-like arguments to a `run` node.

### CLI connection profiles

Save and select named server connections:

```sh
tp3 profile set phone --host phone-tailnet-name --port 5000
tp3 profile use phone
tp3 list
tp3 --profile phone read /path/to/file
tp3 profile list
tp3 profile remove phone
```

Profiles are stored in `tp3-cli-profiles.json` beside the CLI executable; that
directory must be writable. With `dotnet run`, it is the CLI build output
directory. `profile set` creates or replaces a profile; omitted host and port
use `127.0.0.1` and `5000`. Names are case-sensitive. `profile use` persists the
current selection; removing it clears the selection. `--profile` selects a
profile for one invocation without changing the current one. Explicit `--host`
and `--port` override the corresponding profile values. With no selected
profile the CLI uses its original localhost defaults, which cannot connect
until changed to a Tailscale host.

In VS Code, launch `Server & GUI GTK` to connect the GTK client to
`tp3-flamingo:5000`. Change the GUI target's host and port to match the server
when necessary, and set `TP3_SERVER_FINGERPRINT` in its environment. If the GUI
starts before Tailscale is ready, use its Connect button.

## Local WebDAV access

The standalone server enables WebDAV at `http://localhost:19080/` by default
in newly generated boot files. To enable it in an existing `boot.tp3`, add
`service webdav` and restart the server; comment out that line to disable it.
WebDAV creates `config/webdav/settings.conf` on first start:

```ini
automount=true
linux-mount-path=~/tp3
windows-drive=T:
```

The same `automount` setting controls both platforms. On Linux, install `rclone`
and FUSE; the server mounts the tree at `~/tp3` as the current user, without
sudo. The mount directory must be empty and not already mounted. On Windows,
the WebClient service must be available and the configured drive letter free.
On Linux, a disconnected rclone WebDAV mount owned by the current user at the
configured path is unmounted before startup; live and unrelated mounts are left alone.
The server unmounts its own mount on normal shutdown. Changes to settings
require a restart. Set `automount=false` to serve WebDAV without mounting;
mount failures prevent startup and are reported in the server logs.

On Linux, Dolphin can also open `webdav://localhost:19080/` directly.
The listener only accepts loopback connections and is unauthenticated, so other
local users and processes can access the tree. It supports browsing, reading, and writing
existing nodes, but not creating or deleting files or directories.

## SQLite database service

The MAUI host provides `/services/database/control` to in-process services by default; the standalone
server does not. Databases are separate `.db` files in the MAUI app's data
directory under `databases`. The service can also be constructed with a different
directory. Database names use
letters, digits, `_` and `-`, start with a letter or digit, and omit `.db`.
Existing SQLite files in that directory can be used without creating them again.

Commands return JSON when read. `list-databases`, `create-database`,
`list-tables`, and `drop-table` accept plain text requests; the other database
commands accept JSON objects; `update-where` and `delete-where` are JSON commands
matched by `where` (the generic `update` and `delete` act on an id). The current
The generated default network templates do not expose these nodes; custom
templates can grant access explicitly.

| Command | Request fields | Response |
| --- | --- | --- |
| `list-databases` | Empty text | `databases`: names |
| `create-database` | Database name as text | `created` |
| `list-tables` | Database name as text | `tables`: objects with `name` |
| `describe-table` | `database`, `table` | `name`, `sql`, `columns`, `indexes`, `foreignKeys` |
| `create-table` | `database`, `table`, `columns` | `affected` |
| `drop-table` | Database name, whitespace, table name as text | `affected` |
| `insert` | `database`, `table`, `values` | `affected`, `lastInsertRowId` |
| `select` | `database`, `table`, optional `where`, `orderBy`, `limit`, `offset` | `rows` |
| `update-where` | `database`, `table`, `values`, `where` | `affected` |
| `delete-where` | `database`, `table`, `where` | `affected` |

Text requests are trimmed; `drop-table` treats everything after the first
whitespace separator as the table name, allowing spaces within the name.
Table names with leading or trailing whitespace cannot be dropped via this
text command. Commands execute on the first read, not on write.

Column definitions contain `name`, `type` (`INTEGER`, `REAL`, `TEXT`, `BLOB`,
or `NUMERIC`), and optional boolean `primaryKey` and `notNull`. `values` and
`where` are objects mapping column names to values; predicates are combined
with AND and compare for equality, with null matching SQL NULL. Update and
delete require a nonempty `where`. JSON booleans are stored as SQLite integers;
binary values use `{"$blob":"BASE64"}` in both requests and responses. Select
defaults to 100 rows, accepts limits from 1 to 10000 and a nonnegative offset;
`orderBy` names a column for ascending order. Without it row order is not
guaranteed; use a unique column for stable pagination. SQLite constraints and
foreign keys are enforced.
Command failures are returned as TP3 errors.

**Security:** Local WebDAV remains unauthenticated and is not constrained by
TP3 templates. Protect local access and the database directory.

## Additional Docs

- `Architecture.md`: layered architecture and command lifecycle.
- `ClientFlows.md`: concrete client interaction patterns.
