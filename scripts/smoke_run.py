"""Plays through runs with the test aids, to check the harness: every node on the way, each battle and boss tipped to a win.

usage: python scripts/smoke_run.py [--steps 60] [--seed 1] [--lose] [--start] [--speed 6]
  --start  starts a new run first (gives up the one in progress); otherwise it goes on with the run in progress
  --lose   loses the battles, to reach the end of a lost run
Stops at the run's end, after --steps moves, or at the first answer that is not as it should be (exit code 1).
"""
import argparse, json, pathlib, random, subprocess, sys, time

sys.stdout.reconfigure(encoding="utf-8")
ap = argparse.ArgumentParser()
ap.add_argument("--steps", type=int, default=60)
ap.add_argument("--seed", type=int, default=1)
ap.add_argument("--speed", type=float, default=6)
ap.add_argument("--lose", action="store_true")
ap.add_argument("--start", action="store_true")
a = ap.parse_args()
pick = random.Random(a.seed)
bridge = pathlib.Path(__file__).resolve().parent.parent / "Inscryption_McpBridge/bin/Release/net9.0/Inscryption_McpBridge.dll"
proc = subprocess.Popen(["dotnet", str(bridge)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8")
calls = 0


def rpc(method, params):
    global calls
    calls += 1
    proc.stdin.write(json.dumps({"jsonrpc": "2.0", "id": calls, "method": method, "params": params}) + "\n")
    proc.stdin.flush()
    while True:
        message = json.loads(proc.stdout.readline())
        if message.get("id") == calls:
            return message


def fail(why, answer=None):
    print("FAIL", why, json.dumps(answer, ensure_ascii=False)[:3000] if answer else "")
    sys.exit(1)


def tool(name, **args):
    began = time.time()
    result = rpc("tools/call", {"name": name, "arguments": args}).get("result", {})
    text = "".join(c.get("text", "") for c in result.get("content", []))
    if result.get("isError"):
        fail(f"{name} {args}", text)
    answer = json.loads(text)
    if "done" in answer:
        print(f"{time.time() - began:5.1f}s {answer['done']}" + (f"  deck {json.dumps(answer['deckChange'], ensure_ascii=False)}" if "deckChange" in answer else ""), flush=True)
    if answer.get("notReady"):
        fail("not ready", answer)
    for sign in ("[define:", "[creature]", "an object of this event"):
        if sign in text:
            fail(f"'{sign}' in the answer", answer)
    return answer.get("state", answer)


def choose_event(event):
    choices = event["choices"]
    fail("an event with no choices", event) if not choices else None
    for c in choices:
        if not c["label"].strip() or c["kind"] == "other":
            fail("a choice without a meaning", event)
    confirm = [c for c in choices if c["kind"] == "confirm"]
    leave = [c for c in choices if c["kind"] == "leave"]
    if confirm and pick.random() < 0.8:
        return confirm[0]
    if leave and pick.random() < 0.5:
        return leave[0]
    return pick.choice([c for c in choices if c["kind"] != "back"] or choices)


rpc("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "smoke", "version": "0"}})
tool("game_speed", speed=a.speed)
state = tool("game_status", rules=True)
if a.start:
    if state["phase"] != "Menu":
        tool("menu_open")
    state = tool("run_start", on_existing="abandon", deck_thought="The first deck.", challenges_thought="No challenges.")
    panel = tool("commentary")
    if panel["thoughts"] != ["The first deck.", "No challenges."] or panel["pause"] != 0:
        fail("the commentary panel of a new run", panel)
elif state["phase"] == "Menu":
    state = tool("run_continue")

panel = tool("commentary", plan="Smoke run: every node on the way,\neach battle tipped with the test aids.", thought="Odd letters are shown as they are: 2 < 3 <b>é</b> →")
if len(panel["thoughts"]) == 0 or panel["note"] or not panel["plan"].startswith("Smoke run"):
    fail("the commentary panel", panel)

for step in range(a.steps):
    phase, awaiting = state["phase"], state.get("awaiting")
    if phase == "Menu":
        print("RUN OVER", json.dumps(state["menu"], ensure_ascii=False)[:2000])
        break
    if awaiting == "path":
        choices = state["map"]["choices"]
        fail("a map with no way on", state) if not choices else None
        path = pick.choice(choices)
        state = tool("map_go", choice=str(path["choice"]), thought=f"Move {step + 1}: on to the {path['kind']}, one of {len(choices)} paths.", rules=True)
        if state["phase"] == "Battle":
            battle = state["battle"]
            print("      ", json.dumps(battle.get("opponent"), ensure_ascii=False), "hand", [c["name"] for c in battle["hand"]], flush=True)
    elif awaiting == "choice":
        state = tool("event_choose", choice=str(choose_event(state["event"])["choice"]), rules=True)
    elif awaiting == "draw":
        state = tool("battle_draw", **{"from": "deck" if state["battle"]["piles"].get("deck") else "squirrels"})
    elif awaiting == "main":
        if state["battle"].get("opponent", {}).get("offersSurrender") and not a.lose:
            state = tool("battle_accept_surrender")
        else:
            state = tool("test_end_battle", win=not a.lose)
    else:
        choices = state["battle"].get("choices") or fail("nothing to choose", state)
        state = tool("battle_choose", choice=str(choices[0]["choice"]))
else:
    print(f"stopped after {a.steps} moves:", state["phase"], state.get("awaiting"), json.dumps(state.get("run"), ensure_ascii=False))
proc.stdin.close()
