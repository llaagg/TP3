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

Every `TP3Message` can carry a `signature`, regardless of its payload type.
This is preparation for signing every network message: TP3 does **not** yet sign
or verify messages, and rejects messages with a signature. Existing unsigned
traffic remains unchanged and is not authenticated by this schema.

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

Before signed messages can be accepted, the implementation must define and
enforce trusted signer keys, session establishment and signature algorithm
policy. Version 1 context must identify the signer by its full OpenPGP key
fingerprint, a securely established session, message direction and a per-direction
sequence number. Receivers must verify the signature against the trusted key,
match the session and direction, and reject replayed sequence numbers before
processing a message. Signature enforcement and any transition
away from unsigned clients require explicit configuration or negotiation to
prevent downgrade.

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
`/config/<service-name>/` without overwriting existing files. Names must be simple
file names, not paths. As with other service initialization failures, default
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
the filesystem service exposes the config directory to TP3 clients: only enable
this service where access to the config directory is trusted. The signing
interface does not establish trust in public keys, and signed TP3 messages
are not yet supported.

The standalone server enables Tailscale by default on port 5000; set `port`
in `config/tail-scale-service/settings.conf` to change it or comment out
`service tailscale` to disable it. To enable IPC, uncomment `service ipc`;
its default port is 5001 and can be changed in `config/ipc-service/settings.conf`.
Restart after changing service settings.
Tailscale may require authentication and exposes a listener to the tailnet.
Its `/config/tail-scale-service/settings.conf` file defaults to `localhost=false`.
Set `localhost=true` and restart to also listen on `127.0.0.1` using the Tailscale port. This
local TCP listener is not Tailscale-authenticated; local processes can connect.
Existing boot files are unchanged: if `service attached` is enabled, it remains
a separate listener and may conflict with the localhost listener on the same port.
Disable it in the boot file when using the Tailscale-managed localhost listener.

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

Enabled services remain available at `/services`; the bind gives the same node another
path. Startup bindings form a shared base view for connections and live only for
the current agent. Each network connection has its own in-memory binding overlay;
the bind command changes that connection's overlay, shared by its handles but not
other connections. The overlay is discarded on disconnect and is not restored on
reconnect. Agent-local calls and the init script modify the shared base view.
The bind command accepts absolute source and destination paths. Use double-quoted
paths when they contain spaces, for example `bind "/source with spaces" /target`.
Inside quotes, use `\"` and `\\` for quotes and backslashes, `\n`, `\r`, `\t`,
`\b`, `\f`, or `\uXXXX` for control characters. The protocol's
`TP3PathArguments.Escape` helper formats a path for use as one argument; it does
not validate the path or restrict filesystem access. TP3 paths cannot contain
backslashes or `.` and `..` path segments, even when escaped.
Missing destination directories are created; an existing destination is replaced
only by a node of the same directory/non-directory kind. File and command
bindings preserve the source node's behavior and permissions. Directory unions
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
/services/remotes/control/attach tcp 127.0.0.1 5000
```

The connection appears under `/services/remotes/state/<host>:<port>/root`.
The attach command reports connection failures as `NOK` and init continues;
connection and handshake share a 10-second timeout. There is no automatic retry,
and subsequent commands that depend on a failed attachment can still stop init.
Replaying init attaches again.

Anyone able to access the filesystem service can modify host files writable by the
server process, and anyone able to write config or invoke init can cause TP3
commands to execute, including on restart. The TCP server has no authentication;
restrict access to a trusted, protected network and protect host files. Shared
startup bindings and connection-local bindings may expose host or remote resources. If the executable directory is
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

The TCP server
listens on all interfaces without authentication: after permission is granted,
network clients can send SMS without further approval. Only run it on a
trusted, protected network. Once SIM permissions are granted, those clients can
also read the exposed SIM information, including phone numbers.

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
