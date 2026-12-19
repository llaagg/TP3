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

## Resource Model

- Node is the core abstraction.
- Node types: `Directory`, `File`, and command-like nodes.
- Services expose node trees under a unified namespace.
- Nodes may be backed by real files or pure runtime/service state.

## Server startup

Both the MAUI host and standalone server generate a `boot.tp3` service
configuration if it does not exist. Each uncommented `service <name>` line
enables that service; comment out a line with `#` to disable it, then restart.
Existing files are never overwritten. IPC is commented out by default.
MAUI stores the file in its app data directory. The standalone server uses the
executable directory, or `--boot-file <path>` to choose another location.
When filesystem is enabled, the config is also bound at `/config/boot` after
service initialization. That filesystem view is read-only: edit the host file
to change it. With filesystem disabled, the binding is skipped.

The standalone server enables Tailscale by default on port 5000; use
`--tailscale-port` to change it or comment out `service tailscale` to disable it.
To enable IPC, uncomment `service ipc`; its default port is 5001 and
`--ipc-port` overrides it. Port flags do not enable a commented-out service.
Tailscale may require authentication and exposes a listener to the tailnet.

The standalone server then initializes enabled services and executes init
before starting them:

1. `boot` selects an init file on the host. It defaults to `init` beside the
   executable; override it with `--init-file <path>`. If absent, boot creates a
   script that binds the file at
   `/config/init`. Existing files are untouched.
2. `init` reads the selected host file directly and executes its commands.
   The initial bind makes the same file accessible at `/config/init`.

Boot is server startup code, not a TP3 command. The init command remains
available at `/services/init-service/control/init` and reruns the selected
script. The standalone server does not register the database service.
Use `/services/init-service/control/meta-get` with `Description control init`
to inspect command documentation; `Arguments` and `SampleOutput` are also available.

The init file is UTF-8. Each nonempty line is a TP3 command path followed by
optional whitespace and its text input; lines starting with `#` are comments.
`bind` is a shorthand for `/name-spaces/control/bind`. For example:

```text
bind /services/filesystem/state /fs
```

Enabled services remain available at `/services`; the bind gives the same node another
path. Bindings are shared by all sessions and live only for the current agent.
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
and per-session namespaces are not implemented.
On Unix, the host filesystem root is `/services/filesystem/state/root`; on
Windows, drive roots use names such as `/services/filesystem/state/C:`.

Commands run sequentially, and an error stops init. Only commands available
after `Init` can be used: commands created during a service's `Start` are not
yet available. Running the `init` command repeats the script, so its actions
should be safe to repeat. Service selection is controlled by `boot.tp3`, not
this script. If filesystem is disabled, the generated `/config/init` bind is
skipped; other init commands still run and must not depend on disabled services.

To attach a remote server at startup, add for example:

```text
/services/remotes/control/attach tcp 127.0.0.1 5000
```

The connection appears under `/services/remotes/state/<host>:<port>/root`.
The attach command reports connection failures as `NOK` and init continues;
there is currently no automatic retry or guaranteed connection/handshake timeout,
so an unresponsive remote can delay startup. Replaying init attaches again.

Anyone able to edit an init file or invoke init can cause TP3 commands
to execute. Bindings are shared and may expose host or remote resources. Restrict
access to the server and its init files. If the executable directory is not
writable, provide a writable `--init-file` path.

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
