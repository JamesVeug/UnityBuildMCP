#!/bin/bash
# Calls one of the bridge's tools without an MCP client, for a session that has no `ats` server
# (one opened in another repository) and for smoke tests.
# usage: scripts/mcp.sh <tool> [json-args]   -> prints the tool result's text
# another copy of the game: ATS_CONTROL_PORT=8776 scripts/mcp.sh game_status
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TOOL="$1"; ARGS="${2:-{\}}"
{
  echo '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}'
  echo "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"$TOOL\",\"arguments\":$ARGS}}"
} | dotnet "$ROOT/ATS_McpBridge/bin/Release/net9.0/ATS_McpBridge.dll" | python -c "
import sys,json
for line in sys.stdin:
    m=json.loads(line)
    if m.get('id')==2:
        r=m.get('result') or m
        for c in r.get('content',[]):
            if c.get('type')=='text': print(c['text'])
            else: print('['+c.get('type','?')+' '+str(len(c.get('data','')))+' b64 chars]')
        if r.get('isError'): print('(isError)')
        if 'error' in m: print(m['error'])
"
