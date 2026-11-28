# Adding VirtualBox MCP to Your MCP Client

## Problem
You installed `virtualbox-mcp-server` globally, but it doesn't appear in your MCP client's server list because MCP clients require explicit server configuration.

## Solution
You need to add the server configuration to your MCP client's config file.

### Step 1: Locate Your MCP Client Config

**Claude Desktop** (most common):
- Windows: `%APPDATA%\claude\config.json`
- macOS: `~/.config/claude/config.json`

**Other MCP clients** may have different locations. Check your client's documentation.

### Step 2: Add the Server Configuration

If using **Claude Desktop**, create or edit `\%APPDATA%\claude\config.json`:

```json
{
  "mcpServers": {
    "mcp-virtualbox": {
      "command": "npx",
      "args": ["-y", "mcp-virtualbox"]
    }
  }
}
```

### Step 3: Restart Your MCP Client

After saving the config file, restart your MCP client (Claude Desktop, etc.) to pick up the new server.

### Step 4: Verify It's Working

In Claude Desktop or your MCP client, you should now see `mcp-virtualbox` in your server list, and you can use tools like:
- `vm_list` - List your VirtualBox VMs
- `vm_info` - Get VM details
- `vm_create` - Create new VMs
- `vm_start` / `vm_start` - Start/stop VMs
- `vm_snapshot` - Manage snapshots

### Alternative: Manual npx Usage

If you don't want to configure a client, you can always run the server manually:

```powershell
npx -y mcp-virtualbox vm_list
# Output: mcp-virtualbox server running on stdio
```

### MCP Server Details

- **Package:** `virtualbox-mcp-server-monorepo`
- **Installed:** `C:\Users\pc1\AppData\Roaming\npm\node_modules\`
- **Entry point:** `apps/mcp-server/dist/index.js`
- **Requires:** Oracle VirtualBox 6.1+ on the host

### Troubleshooting

- **Server not starting**: Ensure VirtualBox is installed and `VBoxManage` is in your PATH
- **Command not found**: Make sure `npx` is available (comes with Node.js v24.16.0)
- **Permission errors**: Run your MCP client as Administrator if VM operations fail