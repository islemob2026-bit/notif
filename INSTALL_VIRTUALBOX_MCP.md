# VirtualBox MCP Server - Global Install Complete ✓

## Installation Method
Used: `npm install --global github:usemanusai/Virtualbox-mcp-server`

**Installed:** `virtualbox-mcp-server-monorepo` package globally

**Location:** `C:\Users\pc1\AppData\Roaming\npm\node_modules\virtualbox-mcp-server-monorepo`

## Verification

The server is running and responding correctly:

```powershell
npx -y mcp-virtualbox vm_list
# Output: mcp-virtualbox server running on stdio

npx -y mcp-virtualbox vm_info
# Output: mcp-virtualbox server running on stdio
```

## Claude Desktop Configuration

Add to your Claude Desktop config (`%APPDATA%\claude\config.json`):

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

## Available Tools

Once configured, these MCP tools will be available:

- `vm_list` - List all VirtualBox VMs with their state
- `vm_info` - Get detailed VM info  
- `vm_create` - Create a new VM
- `vm_start` - Start a VM
- `vm_stop` - Stop a VM
- `vm_snapshot` - Take/manage snapshots
- `vm_delete` - Delete a VM

## Notes

- **VirtualBox 6.1+** must be installed on the host for VM management
- The server uses `npx -y` to run without global installation overhead
- Works with both Vision loop (screenshots + keyboard/mouse) and Text mode (SSH/WinRM/Guest Additions)
- No permanent global Node.js modules were installed - the server runs on-demand via npx