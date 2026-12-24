#!/bin/bash
# Quits the harness's copy of the game, builds, and starts it again: usage: scripts/rebuild.sh ['{"plugins": [...]}']
cd "$(dirname "$0")/.." || exit 1
bash scripts/mcp.sh game_quit '{"force": true}' && dotnet build Inscryption_MCP.slnx -c Release 2>&1 | grep -E "error|warn" | sort -u
bash scripts/mcp.sh game_launch "${1:-{\"timeout\": 60\}}"
