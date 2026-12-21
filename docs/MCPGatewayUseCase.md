# TP3 as an MCP Gateway

Connect TP3 servers on devices such as phones, computers, and TVs, then expose selected resources to MCP clients through user-configured namespaces.

## Minimal Missing Features

- **MCP adapter:** Expose TP3 nodes as MCP resources and tools.
- **Read-only namespaces:** Start namespaces with read access only.
  - block write to streams (and command type nodes)
- **Namespace permissions:** Gradually grant write and execute access.
  - enable/add Server features with meta info, so new MCP can ask for more rights
  - allow request mechnism via commands
- **Server configuration:** Add and manage connected TP3 servers.
- **Authentication:** Restrict access to trusted users and clients.
  - identify user (pgp signature)

## Next Ideas

- **GitHub plugin:** Expose repositories, issues, and pull requests through TP3.