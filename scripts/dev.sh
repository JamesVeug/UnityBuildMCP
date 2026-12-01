#!/bin/bash
# Helpers for developing and checking the harness, in Git Bash: `source scripts/dev.sh`.
# They work on instance 2 (the copy of the game that can leave plugins out) and on the harness's own test profiles,
# never on the player's profile. See CLAUDE.md, "Testing a change".
#
#   ats <tool> ['<json-args>']   call a bridge tool on instance 2, e.g. ats ui_status, ats time_run '{"until":"order_new"}'
#   ats_restart [profile] [menu] quit instance 2 cleanly, build and deploy the plugin, start it again on the test profile
#                                (default 'MCP Test') and press Continue; 'menu' as the second word stops at the main menu
#   ats_quit                     quit instance 2 cleanly (the player's profile stays the one the game opens next)
#   ats_save_backup <name>       with the game running: copy the test profile in use's save folder to .dev/saves/<name>
#   ats_save_restore <name>      with the game quit: put that copy back, so a run can be repeated from the same save
#
# ATS_DEV_ONLY: the only plugins instance 2 runs, a JSON array of exact folder names (default the ATS API and this harness:
# the user's choice for the playthrough, 2026-11-29; every other mod of the profile is left out). Set it to [] to run every
# plugin but those in ATS_DEV_EXCLUDE (default ["UseAllRaces"], which breaks settlement loads on game 1.11.5R).
# Never set ATS_CONTROL_PORT yourself while using these: it shifts every instance's port.

ATS_DEV_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ATS_DEV_ONLY="${ATS_DEV_ONLY:-[\"ATS_API_Devs-API\", \"ATS_Control\"]}"
ATS_DEV_EXCLUDE="${ATS_DEV_EXCLUDE:-[\"UseAllRaces\"]}"

ats() {
  # Instance 2's control port; the tools then take no `instance` argument
  ATS_CONTROL_PORT=8776 "$ATS_DEV_ROOT/scripts/mcp.sh" "$@"
}

ats_quit() {
  (unset ATS_CONTROL_PORT; "$ATS_DEV_ROOT/scripts/mcp.sh" game_quit '{"instance": 2}')
}

ats_restart() {
  local profile="${1:-MCP Test}" menu="false"
  [ "$2" = "menu" ] && menu="true"
  (
    unset ATS_CONTROL_PORT
    cd "$ATS_DEV_ROOT" || exit 1
    scripts/mcp.sh game_quit '{"instance": 2}' >/dev/null 2>&1
    dotnet build ATS_Control/ATS_Control.csproj -c Release -p:DeployToGame=true 2>&1 | grep -E " error |Build succeeded"
    scripts/mcp.sh game_quickstart "{\"instance\": 2, \"only_plugins\": $ATS_DEV_ONLY, \"exclude_plugins\": $ATS_DEV_EXCLUDE, \"profile\": \"$profile\", \"stay_in_menu\": $menu, \"timeout\": 400}" \
      | grep -E "^(BepInEx_P2: plugins|launched|phase|switched|closed|pressed)|\"phase\"" | head -8
  )
}

# The save folder of the profile in use (the game must run)
_ats_profile_folder() {
  ats profile_list | python -c "import sys,json; d=json.load(sys.stdin); print(next(p['folder'] for p in d['profiles'] if p['current']))"
}

ats_save_backup() {
  local name="${1:?give a name}" folder
  folder="$(_ats_profile_folder)" || return 1
  case "$(ats profile_list | python -c "import sys,json; print(json.load(sys.stdin)['onTestProfile'])")" in
    True) ;;
    *) echo "the profile in use is not a test profile: nothing copied"; return 1 ;;
  esac
  mkdir -p "$ATS_DEV_ROOT/.dev/saves" && rm -rf "$ATS_DEV_ROOT/.dev/saves/$name"
  cp -r "$folder" "$ATS_DEV_ROOT/.dev/saves/$name" && echo "$folder" > "$ATS_DEV_ROOT/.dev/saves/$name.folder"
  echo "copied $folder to .dev/saves/$name (Save & Quit first, so the save is the moment you want)"
}

ats_save_restore() {
  local name="${1:?give a name}" folder
  folder="$(cat "$ATS_DEV_ROOT/.dev/saves/$name.folder" 2>/dev/null)" || { echo "no backup '$name'"; return 1; }
  if tasklist //FI "IMAGENAME eq Against the Storm.exe" 2>/dev/null | grep -q "Against the Storm"; then
    echo "quit the game first (ats_quit): it keeps the saves open"; return 1
  fi
  rm -rf "$folder" && cp -r "$ATS_DEV_ROOT/.dev/saves/$name" "$folder" && echo "restored $folder from .dev/saves/$name"
}
