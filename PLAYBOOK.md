# Playing a run

How to play Kaycee's Mod with the tools, and what the runs so far taught. The tool list is in [README.md](README.md). What to build is in [STRATEGIES.md](STRATEGIES.md).

## The loop

1. `game_launch`, then `run_options` for the unlocked decks and challenges. Unless the user named some, choose them yourself.
2. `run_start`. With a run in progress it refuses: ask the user, or pass `on_existing` if they already said. Giving up a run in its first region is punished: the next one starts with an Opossum in place of one of its two Rabbit Pelts, and from the second in a row with a Ring Worm in place of the other.
3. Do what `state.next` says until `phase` is `Menu` with the screen `RunEnd`. Its text is the result.
4. `menu_click {"option": "back"}`, `game_quit`.

- Pass `rules: true` when an answer shows a sigil you do not know: the answer then explains every sigil in it. `rulebook` looks up a single one.
- Choices can be named by number or by a unique part of their label. **Prefer the label.** Lists get new numbers after every pick.
- An answer with `notReady` is not an error: call `game_wait`.
- An honest run uses no `test_...` tool and no `seed`. If one was used, say so with the result.
- `game_speed` 4 is comfortable; 8 works.

## Commentary

People may be watching. The panel in the game shows them your plan and your last thoughts.

- **Set the plan** with `commentary` right after `run_start` or `run_continue`, and again when it changes: what the deck is built around, what comes next, what the boss needs.
- **Give a `thought` at key decisions:** each path, each event pick, and the first move of each battle turn, for the whole turn. Routine moves stay silent.
- One or two plain sentences: what you do, why, and what worries you. No tool names, no numbers of choices.
- After a battle that was close or lost, and at the end of the run, say with `commentary` what decided it.
- Only what a player can see, as everywhere.

## The map

- `map.ahead` shows the nodes in sight and where each leads. Look two or three nodes ahead before choosing a side.
- A run has three regions with a boss each (Prospector, Angler, Trapper, in any order), then a last stop before Leshy.
- You have two candles. A lost battle costs one, and a won boss battle gives them back. Losing with one left ends the run.
- Lose no candle just before a boss: when you have two, the boss blows one out and gives you The Smoke (free, 4 bones when it dies).

| Event | What to know |
|---|---|
| Card choices | The clover replaces all the cards, once per choice. By cost or by tribe the card is unseen until taken. |
| Sigil transfer (stones) | First the card that gets the sigils, then the card that is destroyed for them, then confirm. A card that already got a sigil here cannot be used again, for either side. |
| Campfire | Warming again raises the gain and the risk: the card can be eaten. |
| Backpack | Fills every free slot, so there may be several picks. With a full pack you get the Pack Rat card. |
| Woodcarver | A head and a base make a totem, and it works on every card of the tribe. Spare parts are kept: at the next visit any head goes with any base. |
| Trapper, trader | Teeth buy pelts at the trapper, pelts buy cards at the trader. Pelts are dead cards until then. |
| Cave trial | Three cards of your deck are drawn for the trial you choose, and a pass offers cards with extra sigils. Choose the trial most of your deck passes. |
| Bone altar | Gives up a card for a boon. |
| Mycologists | Merge two of the same card. Without a pair there is nothing to merge. |
| Nameless card of static | Becomes a random card each time it is drawn. |

## Battles

- The scales decide: `damageToWin` and `damageToLose`. What you overshoot turns into teeth.
- **You strike first.** After the bell your cards attack from left to right, then the opponent's queued cards move down into empty slots *and attack at once*. Plan against the queue, not only against the board.
- Every turn starts with one draw: the deck or the squirrels. Nothing can be played without blood, so do not leave a turn with only costly cards in hand and an empty board.
- `battle_play_card` with `sacrifices` pays with cards on the board, and the new card may go into a slot that this frees: Squirrel, then Black Goat on it, then a two-blood card on that, all in one turn.
- Bones are kept for the whole battle, never beyond it.
- Items are for winning a turn sooner. A one-turn win costs no health and gives the opponent no turn.

What won battles:

- A strong card in the first hand with its blood at once (Goat bottle, a card worth 3 blood, The Smoke).
- Airborne attackers. Only Mighty Leap blocks them.
- A card that is submerged in your turn does not block: your card opposite it strikes the opponent directly.
- A small deck. Destroying weak cards at the stones is worth as much as the sigil.
- Child 13 pays for a card and survives. Each sacrifice switches it between 0/1 and an airborne 2/1.

## Bosses

| Boss | What to expect |
|---|---|
| Prospector (2 candles) | When the first candle goes out, **every card you have on the board turns to gold**: a wall that cannot attack or be sacrificed. Hold your best card back until then. |
| Angler (2 candles) | Hooks one of your cards over to his side. In the second phase he puts Bait Buckets opposite your cards, and a broken bucket becomes a Great White (4/2, submerged in your turn). |
| Trapper (2 candles) | Traps in the first phase. In the second he offers cards for your pelts (`battle_choose`): bring some, or face the cards you did not buy. |
| Leshy (3 candles) | He changes masks, and with a mask comes that boss's trick. The Prospector's mask turned a whole board to gold and lost a run. The second phase brings death cards and Grand Firs that block fliers, the third the moon. Keep a card in hand that you can still pay for. |
| Royal (instead of Leshy, with his challenge) | Cannons: `cannonAimedAt` in a slot shows where the next shot lands. |

## Runs played

| Date | Run | Result |
|---|---|---|
| 2026-12-24 | Vanilla deck, no challenges, no test aids, speed 4 | Three bosses beaten, lost to Leshy in his second phase |
| 2026-12-24 | One True God deck, everything unlocked (`menu_unlock_all`), no mods, no challenges, no test aids, speed 1, filmed | **Won**, no candle lost, 40 minutes |

What the One True God run taught:

- **One 1-blood card that wins in one turn beats a deck of good cards.** Most stones and fires and the one fusion went onto Mantis God: 1/1 with three strikes at the start, 4/6 with six flying ones at the end, 24 damage a turn. Nine battles and four bosses, no candle lost.
- **Feed a Ring Worm to a campfire early.** One was eaten in region 2. From then on every fire was safe twice: 4 health at one, 2 power at the next.
- **The next turn is yours after each candle.** A card that wins in one turn takes two candles before the boss moves once. The Trapper and the Angler fell in two turns, Leshy in four.
- **Against the Prospector keep three things for the second candle:** the best card, a Squirrel to pay for it, and one empty slot. Gold fills every slot in which you had a card.
- The hard battles were those in which Mantis God came late or not at all. A deck grows with every card choice on the way, so take cards that cost one blood or find another card, and keep Magpie's Glass for Leshy.
- Spend an item as soon as it saves a candle. The pack was filled again at the next backpack.

The same seed gives the same map only from the same save: the penalty for given-up runs changes the start.
