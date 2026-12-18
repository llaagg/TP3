# TP3 Project Summary

[Visit the TP3 website](https://llaagg.github.io/TP3/)

TP3 is a conceptual, tree-oriented protocol runtime inspired by 9P-style interactions.

The main idea is simple: expose a virtual tree of nodes and interact with those nodes using a small set of stateful commands (`ATTACH`, `WALK`, `OPEN`, `READ`, `WRITE`, `CLUNK`).

## TP3 across your devices

```mermaid
flowchart LR
    subgraph laptop["Linux / Windows computer"]
        CLI["TP3 CLI<br/>list · read · run"]
        VPN1["Tailscale app"]
        CLI --- VPN1
    end

    subgraph tailnet["Your Tailscale network"]
        NET(("Private<br/>tailnet"))
    end

    subgraph phone["Android phone"]
        VPN2["Tailscale app"]
        MOBILE["MAUI app<br/>GUI + TP3 server"]
        VPN2 -->|"TCP :5000"| MOBILE
        MOBILE --> TREE1["Phone's<br/>service tree"]
    end

    subgraph machine["Another computer"]
        EMBED["Embedded Tailscale node<br/>opt-in"]
        SERVER["TP3 server"]
        EMBED -->|"TP3"| SERVER
        SERVER --> TREE2["Server's<br/>service tree"]
    end

    VPN1 <-->|"encrypted connection"| NET
    NET <-->|"encrypted connection"| VPN2
    NET <-->|"encrypted connection"| EMBED

    classDef client fill:#213f36,stroke:#83d7af,color:#fff
    classDef network fill:#29435c,stroke:#8ecbff,color:#fff
    classDef server fill:#423860,stroke:#d4adff,color:#fff
    classDef tree fill:#473c25,stroke:#efcf88,color:#fff
    class CLI client
    class VPN1,VPN2,NET,EMBED network
    class MOBILE,SERVER server
    class TREE1,TREE2 tree
```

### What you can run

| Component | Purpose |
| --- | --- |
| **CLI** | Browse nodes, read data, and run command nodes on a local or remote TP3 server. |
| **Server** | Host a TP3 tree with services such as filesystem and LLM; optionally join a tailnet with an embedded Tailscale node. |
| **MAUI app** | Use the GUI and host a TP3 server on Android or Windows. Android uses the installed Tailscale app for tailnet access. |

For example, with Tailscale connected on both devices and the MAUI app open on
Android, browse the phone's tree from a Linux computer:

```sh
dotnet run --project src/TP3.CLI -- list --host PHONE_TAILSCALE_NAME_OR_IP --port 5000
```

The MAUI server's TCP listener binds **all IPv4 interfaces**, not only
Tailscale. TP3 authentication is not yet implemented, so other devices that
can reach the listener may access its services. Use only on trusted networks
and restrict tailnet access with Tailscale policies.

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

## Release builds

To publish the MAUI Android app, install the .NET MAUI Android workload, Android
SDK, and JDK, then run `bin/publish-android.sh`. The APK is written to
`publish/android`. The script uses `~/.local/share/TP3/android-sdk` and
`~/.local/share/TP3/jdk` when present unless SDK and JDK paths are already set
in the environment. Without release signing configured, the APK is
signed with the Android debug key and is not suitable for distribution.

Android TV requires a newly built and installed APK to show TP3 in its launcher.
The TV launcher entry does not guarantee that all screens work with a TV remote;
SMS functionality also requires a device that supports sending SMS messages.

On Android, the app starts a foreground service and holds a partial wake lock
while hosting, increasing battery usage. Allow notifications to see its status;
stop the app through Android's active-apps controls to stop background hosting.
Android or Tailscale battery restrictions and Doze can still interrupt network
access; adjust battery settings for both apps if needed.

Pushing a version tag such as `v1.2.3` publishes server and CLI archives to
the corresponding GitHub Release. Each is built self-contained, trimmed, and
single-file for `linux-x64`, `win-x64`, and `linux-arm`. Windows builds are
packaged as `.zip` files; Linux builds use `.tar.gz` to preserve executable
permissions. Archives also include any accompanying files. The release also
includes `tp3-android.apk`, linked from the website. It uses a newly generated
debug signing key for each release, so installing an update requires uninstalling
the previous version and losing its app data. Android release publishing disables
ahead-of-time compilation due to a Windows dependency compilation failure.

## Tailscale transport

The server's `run --tailscale-port <port>` option listens for TP3 connections on an embedded
Tailscale node named `tp3-<machine-name>` (lowercase). Set `TS_AUTHKEY` for initial registration, or follow the login URL
in the server logs. The node's persistent state (including its private key) is stored under
the current user's local application data directory in `lyrascale/<node-name>`; protect this directory.
On a machine connected to the same tailnet, use the CLI with the server's tailnet address or
MagicDNS name and the port supplied to `--tailscale-port`:

```sh
dotnet run --project src/TP3.Server -- run --tailscale-port 5000
dotnet run --project src/TP3.CLI -- list --host tp3-MACHINE_NAME --port 5000
dotnet run --project src/TP3.CLI -- read /path/to/file --host tp3-MACHINE_NAME --port 5000
dotnet run --project src/TP3.CLI -- run /path/to/command --host tp3-MACHINE_NAME --port 5000
```

The CLI uses the machine's existing Tailscale connection; it does not join the tailnet itself.
Without `--host`, it continues to connect to local IPC on port 5001. `--ipc-port` and `-i`
remain aliases for `--port`. Access is subject to the tailnet's access policies.

## Additional Docs

- `Architecture.md`: layered architecture and command lifecycle.
- `ClientFlows.md`: concrete client interaction patterns.
