# Architecture

TP3 is a tree-oriented resource protocol with a small command surface and stateful session handles.

It is best understood as a conceptual 9P-inspired runtime over a virtual tree namespace, not as a strict Plan 9 wire clone.

## Layer View

1. Application clients (`TP3.CLI`, `TP3.Server`, GUI frontends)
2. TP3 logic (routing, sessions, agent host, transports)
3. Metadata layer (identity, ownership, capabilities, versioning)
4. Service layer (filesystem and remote nodes)
5. Protocol layer (message contracts, serialization, read stream helpers)
6. OS/runtime resources (filesystem and process environment)

## Metadata Layer

The metadata layer is a logical control plane that describes nodes independently from their raw byte content.

It should provide:

- Stable identity and hierarchy metadata (`nodeId`, parent relation, canonical path).
- Ownership and visibility metadata (user/device/service ownership, sharing mode).
- Capability metadata (allowed operations such as read/write/execute/attach).
- Version and sync metadata (`etag`/revision, timestamps, conflict hints).

This layer enables consistent behavior across heterogeneous endpoints (PC, Android/Android TV, iOS), even when node data is backed by different local systems.

## PGP code

`TP3.Security.PgpCrypt` contains PGP and plaintext mnemonic recovery code used
by the PGP service. Its encryption/decryption helpers do not verify message
integrity or sender signatures. Do not rely on them for secure messaging.

The Tailscale listener authenticates PGP identities before `ATTACH`. The client
verifies a signed challenge echoing its fresh nonce and identity and checks the
server's full fingerprint against a pin. The CLI can ask the user to verify and
save a new hostname's fingerprint; other clients require an explicit pin.
The client's signed proof binds the server
fingerprint and nonce to the fresh server-generated session ID. An unknown
client gets no namespace unless its verified fingerprint is in a peer file.
Tailscale supplies connection confidentiality; TP3 signatures alone do not.

The signature contains the exact serialized `TP3SigningContext` and a binary
detached OpenPGP signature. The version 1 signature input is, in order:

1. UTF-8 `TP3-SIGNED-MESSAGE-v1` followed by a zero byte.
2. The context length as an unsigned 64-bit big-endian integer, then the exact
   context bytes.
3. The length, in the same format, of the original serialized `TP3Message`
   with its entire `signature` field removed, then those exact message bytes.

The last part includes the tag, payload type and contents, and any unknown
fields. Verification must use the original wire bytes, not a reserialized
message, and reject malformed input or multiple signature fields.

Version 1 includes the full OpenPGP fingerprint, session ID, direction and
per-direction sequence number. The signed-session implementation accepts
RSA keys of at least 2048 bits and SHA-256 detached signatures; it rejects
unsigned, invalid, out-of-order and replayed messages.

An approved connection receives an isolated root built from a named template.
The generated `min` and `ro` templates expose PGP status and, for `ro`, the
public key. Administrators may create other templates with explicit exports.
Agent-local service calls remain trusted and use the shared tree.

The Incoming service reads files in `config/incoming/peers/` at initialization.
Each file contains one verified full fingerprint and template name. File names
are administrative labels, not authenticated hostnames; use a unique name such
as `client01` for localhost or an unknown hostname. The
corresponding `config/incoming/templates/<name>` contains `bind <source>
<destination> ro|rw` lines. Each source is resolved in the shared tree after
the init script, and bindings populate an initially empty peer root. `ro`
blocks writes and opening commands; `rw` permits both. Reads can still have
side effects, and writable commands can affect resources beyond their path.
Invalid entries, missing templates or invalid bindings prevent startup.
Restart to apply changes,
including removal or reassignment; existing sessions remain active until then.
After a valid client proof, an unapproved client is denied and a request is saved
under `config/incoming/requests/` with a generated `clientNN` name and `min`
template. The administrator must independently verify its fingerprint and review
the template before moving it to `peers/` and restarting. Repeated requests do
not overwrite files; the pending directory is limited to 1024 entries. Hostnames
are not part of the authentication protocol. Protect these files from unauthorized modification,
including through the filesystem and WebDAV services. The server fingerprint is
available in the trusted local tree at `/services/pgp/state/fingerprint`.

## Resource Model

- Node is the core abstraction.
- Node types: `Directory`, `File`, and command-like nodes.
- Services expose node trees under a unified namespace.
- Nodes may be backed by real files or pure runtime/service state.

## Server startup

Both the MAUI host and standalone server generate a `boot.tp3` service
configuration if it does not exist. Each uncommented `service <name>` line
enables that service; comment out a line with `#` to disable it, then restart.
Each host supplies its enabled service instances through the shared
`Tp3ServiceProvider`, so hosts can provide different services.
Existing files are never overwritten. The standalone server comments out IPC and
the attached TCP service by default in newly generated boot files.
MAUI uses `config` in its app data directory. The standalone server uses
`config` beside the executable, or the parent of `--boot-file <path>`.
The init script is always named `init` in that directory; `--init-file` is no
longer supported. Files from the previous locations are not moved automatically.

When filesystem is enabled, the host binds its config directory at `/config`
before initializing services. `/config/boot.tp3` and `/config/init` are writable
through TP3 (a custom boot filename is preserved), as are other files exposed by
the filesystem service, subject to host permissions. Writing at offset zero
replaces the contents, and subsequent writes can append at their offsets.
Filesystem links can be followed, including under config.
With filesystem disabled, the binding is skipped.

Services can use `me.Files` during initialization or later to read, write, list
and execute existing TP3 nodes. This client uses an in-process session with the
same attach, walk, open, read/write and clunk handling as network clients; it
does not require a TCP listener. Paths are absolute namespace paths. Create and
remove operations are not yet supported by TP3. Writes start at offset zero;
whether an existing tail is truncated depends on the target node.

Services can optionally implement `IServiceConfigDefaults` to declare UTF-8
default files and call `await this.EnsureDefaultsAsync(me)` from their `Init`
before reading configuration. The agent provides an `IServiceConfiguration`
abstraction; its filesystem implementation creates missing files under
`/config/<service-name>/` without overwriting existing files. File names may
include `/`-separated subdirectories within the service directory; traversal
and symbolic links are rejected. As with other service initialization failures, default
creation failures are logged when a logger is available and initialization continues.
Creation currently uses the host filesystem because TP3 has no create operation;
services can read and write existing files through TP3 when filesystem is enabled.
When filesystem is disabled, defaults can still be created on disk, but `/config`
is not available through TP3. The configuration abstraction also supports reading
service configuration directly from disk when filesystem is disabled.

The `pgp` service is enabled by default in newly generated boot files. To enable
it in an existing boot file, add `service pgp` and restart. On startup it creates
an identity if none exists, using the local username and hostname as
`username@hostname`. Existing identities are preserved.
The `/services/pgp/control/init` command also preserves an existing identity.
`/services/pgp/state/status` reports initialization and `state/public-key`
exposes the armored public key. The user ID, public key and plaintext recovery
mnemonic are stored in `config/pgp/identity.json`; the private key is regenerated
from the mnemonic on startup and no passphrase is used. Anyone who can read the
mnemonic can recreate the private key. Existing identities in the previous
format must be manually replaced; doing so creates a different key.
On Unix the identity file is created owner-readable and owner-writable only;
on Windows it inherits the directory ACL. In particular,
the filesystem and WebDAV services can expose the config directory to local
users and processes. Protect both paths: exposure of the mnemonic permits
impersonation and modification of the peer registry permits unauthorized access.

The standalone server enables Tailscale by default on port 5000; set `port`
in `config/tail-scale-service/settings.conf` to change it or comment out
`service tailscale` to disable it. The PGP and Incoming services must also be
enabled. New boot files enable Incoming by default; existing installations must
add `service incoming` if missing and split entries from the old `peers.conf`
into individual files in `config/incoming/peers/`. Move and rename `template-<name>.conf` files
from either directory to `config/incoming/templates/<name>` before restarting.
Old policy paths are not loaded automatically.
`localhost` must be `false`. The old attached and IPC listeners are disabled;
remove those entries from existing boot files. The MAUI host does not currently
provide a Tailscale-only listener, so its network listener remains disabled,
even though Incoming is available in its boot configuration.
Network clients currently require Linux: their sockets bind to a Tailscale
interface and verify that binding before transmitting TP3 data. Other client
platforms fail closed until their interface binding is implemented.

Both hosts initialize enabled services and then execute the config directory's
`init` script before starting them. If missing, an empty example script is created.
The init service currently reads the host file directly.

Boot is server startup code, not a TP3 command. The init command remains
available at `/services/init-service/control/init` and reruns the selected
script. The standalone server does not register the database service.
Use `/services/init-service/control/meta-get` with `Description control init`
to inspect command documentation; `Arguments` and `SampleOutput` are also available.

Namespace management is a service at `/services/name-spaces`. It is enabled in
new boot files; add `service name-spaces` to existing boot files to enable it.
The former `/name-spaces` path is no longer provided.

The init file is UTF-8. Each nonempty line is a TP3 command path followed by
optional whitespace and its text input; lines starting with `#` are comments.
`bind` is a shorthand for `/services/name-spaces/control/bind`. For example:

```text
bind /services/filesystem/state /fs
```

Enabled services remain available in the agent's shared `/services` tree; the
bind gives the same node another path. Startup bindings live only for the current
agent. Agent-local calls and the init script modify that shared view. Authenticated
network clients instead receive their configured template tree. They cannot see
shared startup bindings or invoke `bind` unless explicitly exported.
The bind command accepts absolute source and destination paths, followed by
optional `ro` or `rw` (default `rw`). A read-only binding denies writes and
opening commands, including beneath a bound directory; it cannot guarantee that
reading an arbitrary service node has no side effects. An independent writable
alias to the same underlying node remains writable. Use double-quoted
paths when they contain spaces, for example `bind "/source with spaces" /target`.
Inside quotes, use `\"` and `\\` for quotes and backslashes, `\n`, `\r`, `\t`,
`\b`, `\f`, or `\uXXXX` for control characters. The protocol's
`TP3PathArguments.Escape` helper formats a path for use as one argument; it does
not validate the path or restrict filesystem access. TP3 paths cannot contain
backslashes or `.` and `..` path segments, even when escaped.
Missing destination directories are created; an existing destination is replaced
only by a node of the same directory/non-directory kind. File and command
bindings preserve the source node's behavior, subject to the binding's mode. Directory unions
are not implemented. Namespace isolation does not copy data or enforce access
permissions on shared underlying nodes.
On Unix, the host filesystem root is `/services/filesystem/state/root`; on
Windows, drive roots use names such as `/services/filesystem/state/C:`.

Commands run sequentially, and an error stops init. Only commands available
after `Init` can be used: commands created during a service's `Start` are not
yet available. Running the `init` command repeats the script, so its actions
should be safe to repeat. Service selection is controlled by `boot.tp3`, not
this script. If filesystem is disabled, `/config` is not bound; init still runs,
and its commands must not depend on disabled services.

To attach a remote server at startup, add for example:

```text
/services/remotes/control/attach tcp REMOTE_TAILSCALE_NAME 5000
```

The connection appears under `/services/remotes/state/<host>:<port>/root`.
The attach command reports connection failures as `NOK` and init continues;
connection and handshake share a 10-second timeout. There is no automatic retry,
and subsequent commands that depend on a failed attachment can still stop init.
Replaying init attaches again. Set `TP3_SERVER_FINGERPRINT` and optionally
`TP3_IDENTITY_DIR` in the server process environment for outbound remote
connections. The fingerprint must match that remote server.

Anyone able to access the filesystem service can modify host files writable by the
server process, and anyone able to write config or invoke init can cause TP3
commands to execute, including on restart. WebDAV is separately unauthenticated
and is not restricted by TP3 peer templates. Protect host files and local
access. Shared startup bindings may expose host or remote resources to trusted
in-process services. If the executable directory is
not writable, provide a writable `--boot-file` path.

## Mobile SMS

On Android, the MAUI app exposes `/services/mobile/control/send-sms`. Write
UTF-8 text such as `+1234567890 Hello world` to the command and read its
response to submit the SMS. The recipient is the first whitespace-delimited
token; the remaining text is the message. Leading whitespace before the
recipient and message is ignored, while message content thereafter is preserved,
including newlines. Use `/services/mobile/control/meta-get` with
`Description control send-sms` to inspect command metadata. Android may request SMS
permission on the first attempt; open the app to grant it. Submission does not
confirm sending or delivery, and carrier charges may apply.

To select an active SIM, write for example `2 +1234567890 Hello world` to
`/services/mobile/control/send-sms-on-sim` and read the response. SIM slots are
1-based and correspond to Android's logical slot indexes; an empty or inactive
slot returns an error. This command additionally requires phone-state permission,
which Android may prompt for in the app. The original `send-sms` command continues
to use Android's default SMS subscription without requesting that permission.

Read `/services/mobile/state/permissions` to check SMS, phone-state and
phone-number permissions without triggering a permission prompt. SMS permission
is required to send; phone-state permission is additionally required to select
a SIM. Phone-number permission is only needed to read SIM numbers. Grant missing
permissions in the Android app or its system settings.

`/services/mobile/state/sim-cards` lists active SIMs by the same 1-based logical
slot numbers. Each slot contains read-only `number`, `network` (currently
registered operator), and `alias` (Android's subscription display name) files.
Values can be empty when Android or the carrier does not provide them; the
display name may be automatically generated. The `status` file reports whether
phone-state permission is available. To request phone-state and phone-number
permissions, read `/services/mobile/control/authorize-sim-cards` while the app
is open. Without phone-number permission, reading `number` fails. SIMs without
an assigned logical slot cannot be listed or selected.

The MAUI network listener is currently disabled; these commands remain
available to trusted in-process services and may be exposed by WebDAV. The
The generated network templates do not expose SMS or SIM information;
custom templates can explicitly expose them.

## Protocol Concepts

| Concept | Meaning | Scope |
| --- | --- | --- |
| `tag` | Session handle for a bound pointer | Per client connection |
| `node/qid-like identity` | Resolved node identity in responses | Server namespace |
| `path segments` | Navigation input for `WALK` | Request payload |
| `CRUD`+ `SEARCH` | by convention we will have crud operations on nodes | Commands in control plane |

## Paths

`/` is the only path separator in TP3, in the CLI, GUI, metadata commands and
CRUD commands. `\` is never a separator.

- On the wire a path is a list of segments (`WALK` payload); as text it is the
  segments joined with `/`, e.g. `database/control/select`.
- Segments must not be empty, `.` or `..`, and node names must not contain `/`
  or `\`.
- Native paths (e.g. `c:\`) are data inside a service, not TP3 paths; a service
  such as the file system maps `/` to its own native form.

## CRUD Convention

A service exposes `create`, `read`, `update`, `delete` and `search` in its
`control` directory (`AddCrudNodes` in `TP3.Protocol.Crud`, implemented per
service through `ICrudHandler`). The input is the node id as a `/` path on the
first line, followed by an optional body. Each command carries `Description`,
`Arguments` and `SampleOutput` metadata.

```
create
databaseName/tableName/key
columnName=value
```

Bodies and responses are plain text, not JSON: `column=value` lines for rows,
`name TYPE [primaryKey] [notNull]` lines for columns, one name per line for
names, tab separated rows (first line is the header) for `search`, and
`affected: N` for changes.

For the database service the CRUD commands work on rows:
`databaseName/tableName/key` is a row by its single-column primary key
(`search` takes `databaseName/tableName`). Databases and tables are managed
with `create-database`, `create-table`, `drop-table` and similar commands.

## Command Lifecycle

1. `ATTACH` -> bind handle to root.
2. `WALK` -> move/rebind to target path.
3. `OPEN` -> prepare node for read access.
4. `READ` / `WRITE` -> stream directory entries, file bytes, or command I/O.
5. `CLUNK` -> release handle.

## Behavior Notes

- Directory reads return serialized stat payloads.
- File reads return raw bytes.
- Chunked reads use `offset + maxBytes` until EOF.
