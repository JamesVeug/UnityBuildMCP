# Playing a run

How to play Kaycee's Mod with the tools, and what the runs so far taught. The tool list is in [README.md](README.md). What to build is in [STRATEGIES.md](STRATEGIES.md).

## The loop

1. `game_launch`, then `run_options` for the unlocked decks and challenges. Unless the user named some, choose them yourself.
2. `run_start`. With a run in progress it refuses: ask the user, or pass `on_existing` if they already said. Giving up a run in its first region is punished: the next one starts with an Opossum in place of one of its two Rabbit Pelts, and from the second in a row with a Ring Worm in place of the other.
3. Do what `state.next` says until `phase` is `Menu` with the screen `RunEnd`. Its text is the result.
4. `menu_click {"option": "back"}`, `game_quit`.

- Pass `rules: true` when an answer shows a sigil you do not know: the answer then explains every sigil in it. `rulebook` looks up a single one. What the rules leave out is under [Sigils](#sigils).
- Choices can be named by number or by a unique part of their label. **Prefer the label.** Lists get new numbers after every pick.
- An answer with `notReady` is not an error: call `game_wait`.
- An honest run uses no `test_...` tool and no `seed`. If one was used, say so with the result.
- `game_speed` 4 is comfortable; 8 works.

## Commentary

People may be watching. The panel in the game shows them your plan and your last thoughts.

- **Say why you pick the starter deck and the challenges:** `deck_thought` and `challenges_thought` of `run_start`. With no challenges, say why none.
- **Set the plan** with `commentary` right after `run_start` or `run_continue`, and again when it changes: what the deck is built around, what comes next, what the boss needs.
- **Give a `thought` at key decisions:** each path, each event pick, and the first move of each battle turn, for the whole turn. Routine moves stay silent.
- The panel says "Thinking..." by itself while the game waits for you. Do not write that yourself.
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
| Campfire | The fire gives either 1 power or 2 health. The first warming is safe. A second one gives the same again, at a 50% risk that the card is eaten. There is no third. If the eaten card had Touch of Death, the survivors die of it and later fires are safe. |
| Backpack | Fills every free slot, so there may be several picks. With a full pack you get the Pack Rat card. |
| Woodcarver | One piece per visit; a head and a base make a totem. See [Totems](#totems). |
| Trapper, trader | The trapper gives a Rabbit Pelt for nothing and sells more pelts for teeth. The trader takes every pelt you have, one card for each: a Rabbit Pelt buys one of eight cards, a Wolf Pelt one of eight with an extra sigil, a Golden Pelt one of four rare cards. Pelts are dead cards until then. |
| Cave trial | Three cards of your deck are drawn for the trial you choose, and a pass offers cards with extra sigils. Choose the trial most of your deck passes. |
| Bone altar | Gives up a card for a boon: 1 more bone at the start of every battle, or 8 for a Black Goat. A pelt gives nothing. |
| Mycologists | Merge two of the same card into one with the power and health of both. Without a pair they offer a plain copy of one of up to three cards of your deck. |
| Prospector's boulders | Break one of three. All are alike: mostly an insect card, one time in three a Golden Pelt. |
| Goobert | Adds a copy of a card you choose, with one thing off: 1 power or 2 health more or less, or another sigil in place of an added one. |
| Rare card | One of three, after each of the three bosses. |
| Nameless card of static | Becomes a random card each time it is drawn. |

## Cards

An answer gives a card's `cost`, `attack`, `health`, `sigils`, `tribes` and `notes`. `run_status` shows the whole deck. No tool looks up a card by its name: you know a card once it was offered or played.

- **Blood** is paid with cards on your side of the board, 1 for each. Terrain and pelts cannot be sacrificed.
- **Bones** come from your own cards that die, 1 for each, sacrificed ones included. Leshy's dead give none, except with Bone King or Scavenger. A card that costs bones needs an empty slot and no sacrifice.
- **Free** cards, such as Squirrels, need only an empty slot.
- A card strikes in the turn it is played. One with 0 power does not strike.
- Damage stays on a card until the battle ends. What an event changed on it stays for the run.
- When your card kills with more damage than needed, the rest hits the card queued behind. Leshy's excess on your cards is lost.
- When both piles are empty, a Starvation joins Leshy's side every turn, each stronger than the last (in Leshy's last phase the moon gains power instead). A small deck has to win before that.

## Totems

- **Getting one takes two visits** to a woodcarver: each time you take one of three pieces, heads and bases mixed. While you lack one of the two, it is on offer.
- **The head is a tribe:** Bird, Canine, Hooved, Insect or Reptile. Take the one most of your good cards have. A card without `tribes` (a Stoat) never gets anything.
- **The base is a sigil.** It goes on every card of the tribe, so take one that is good on all of them. See the drawbacks under [Sigils](#sigils).
- **Only one totem works at a time.** With a third piece you choose anew at each visit, and any head goes with any base. When there is no room for another piece, you get a card instead.
- **It works in battle only:** a card gets the sigil when it is drawn or comes onto your side. A card that has the sigil already gains nothing, and a totem's sigil cannot be passed on at the stones.
- `run.totem` is your totem, `totemPieces` in `run_status` are the parts you own.

**Leshy has totems too:** in a `totem battle` on the map, and with challenges in every battle or at the bosses. `battle.opponent.totem` names the `tribe` and what it `gives`. All his cards of that tribe have the sigil, the queued ones included, so read it before your first turn. His totem does nothing for your cards, nor yours for his.

## Battles

- The scales decide: `damageToWin` and `damageToLose`. What you overshoot turns into teeth.
- **You strike first.** After the bell your cards attack from left to right, then the opponent's queued cards move down into empty slots *and attack at once*. Plan against the queue, not only against the board.
- Every turn starts with one draw: the deck or the squirrels. Only free cards and cards that cost bones can be played on an empty board: when the hand holds nothing but blood cards, draw a squirrel.
- `battle_play_card` with `sacrifices` pays with cards on the board, and the new card may go into a slot that this frees: Squirrel, then Black Goat on it, then a two-blood card on that, all in one turn.
- Bones are kept for the whole battle, never beyond it.
- Items are for winning a turn sooner. A one-turn win costs no health and gives the opponent no turn.

What won battles:

- A strong card in the first hand with its blood at once (Goat bottle, a card worth 3 blood, The Smoke).
- Airborne attackers. Only Mighty Leap blocks them.
- A card that is submerged in your turn does not block: your card opposite it strikes the opponent directly.
- A small deck. Destroying weak cards at the stones is worth as much as the sigil.
- Child 13 pays for a card and survives. Each sacrifice switches it between 0/1 and an airborne 2/1.

## Sigils

`rulebook` has the rule of each. This is what the rule does not say, and whom it helps. It is read from the game's code, and most of it has not been tried in a run yet.

- A sigil works for the side its card is on, with one exception: **a card made "in your hand" and the bones a sigil gives go to you, even from Leshy's card.**
- Each side's turn runs in this order: Waterborne cards surface and Fledglings grow, cards are played, they strike from left to right, then Sprinter and Hefty move and Waterborne cards submerge.

| Sigil | On your card | On Leshy's card |
|---|---|---|
| Airborne | Strikes over every card without Mighty Leap. It still blocks ordinary strikers itself. | Strikes over your blockers. Keep a Mighty Leap for it. |
| Mighty Leap | Blocks Airborne strikers as well. | Stops your fliers: strike in another slot. |
| Waterborne | **Does not block:** in his turn he strikes you through it. Nothing strikes it either. | Your card opposite strikes him directly, but cannot kill it. Block it and let Sharp Quills hurt it. |
| Repulsive | The best blocker: only an Airborne card gets past it. | Your card opposite does nothing. Use an Airborne one, or another slot. |
| Guardian | Moves in front of what he plays, and leaves its slot open. | Moves in front of what you play. Play the card that should strike directly first, and a cheap one opposite an empty slot last. |
| Burrower | Takes the strikes on your empty slots, and can take several in a turn. | Takes your strikes on empty slots. Airborne ones pass, unless it has Mighty Leap too. |
| Sharp Quills | 1 damage back for each strike, also for the one that kills it. | Your strikers with 1 health die of it. |
| Touch of Death | Kills whatever it damages, whatever its health. Needs 1 power. | Kills your best blocker: put a Squirrel there. Made Of Stone is immune, and Armored holds off the first hit. |
| Stinky | An opposing card with 1 power does not strike at all. | Weakens your card opposite: put a strong one or a mere blocker there. |
| Annoying | **A drawback:** the card opposite gets 1 power. | A gift to your card opposite. |
| Leader | 1 power for each neighbour, none for itself. Two Leaders add up. Best in a middle slot. | Kill it first. |
| Bifurcated Strike | **Skips the slot in front**, and in an outer slot strikes only once. | Its opposite slot is safe, the two beside it are not. |
| Trifurcated Strike | Three strikes, two in an outer slot. | Block all three slots, or kill it. |
| Sprinter, Hefty | Moves after striking, so in his turn it blocks another slot. Hefty pushes your other cards along. | Moves after his attack. In your turn it stands where you see it. |
| Loose Tail | The first strike hits only the tail, if a slot beside is empty (right, else left). | Your first strike is lost on the tail. |
| Fledgling | Grows at the start of your next turn, some cards later. What events added stays. | Kill it before his next turn. |
| Unkillable | Comes back to the hand after every death, sacrifices too: blood and a bone again and again. | Killing it puts a copy in **your** hand. |
| Bees Within | A Bee (1/1 Airborne) for each hit. | Your hits put the Bee in **your** hand. |
| Bone King | 4 bones, also when sacrificed. | The 4 bones are **yours**. |
| Steel Trap | When killed, takes the card opposite with it. Not when sacrificed. | Kills your card opposite, whoever struck. Have a cheap one there; the pelt is **yours**. |
| Frozen Away | The card inside comes out when it is killed, not when it is sacrificed. | Killing it leaves another card in the slot. |
| Corpse Eater | Comes from the hand for nothing when a card of yours dies in combat, not by a sacrifice. | - |
| Many Lives | Pays blood again and again, but **frees no slot** for the new card. | - |
| Worthy Sacrifice | Pays 3 blood. | - |
| Fecundity | One copy only: in Kaycee's Mod the copy has no Fecundity. | - |
| Dam Builder, Bellist | Fills the empty slots beside it. What it makes has the card's other sigils. | More blockers. |
| Trinket Bearer | Nothing with a full pack: use an item first. | - |
| Brittle | **A drawback:** dies after its first attack. | Block that one attack. |
| Amorphous | Another sigil each time it is drawn. | - |
| Omni Strike, Tidal Lock (the moon) | - | It strikes every card you have, and only once directly on an empty board. Your Squirrels and Rabbits are taken at the start of its turn. |

These come with cards that Kaycee's Mod unlocks later, and are in the `rulebook` only from then on:

| Sigil | On your card | On Leshy's card |
|---|---|---|
| Armored | The first damage does nothing, Touch of Death included. | Strike it with a weak card first: yours strike from left to right. |
| Blood Lust | 1 power for each kill, until the battle ends. The Hodag keeps it for the run. | Every card it kills makes it stronger: do not feed it Squirrels. |
| Bone Digger | 1 bone at the end of each of your turns. | The bones are **yours**. |
| Brood Parasite | **Puts an egg on Leshy's side**, if the slot opposite is empty: it blocks your card, and one in ten is a Raven Egg. | The egg lands on your side. |
| Double Strike | Strikes twice in front. If the first kills the blocker, the second hits Leshy. | A weak blocker stops only the first strike. |
| Finical Hatchling | Hatches when drawn, if the deck has power 1 to 5, health 1 to 5 and all five tribes. The stones move it to another card, which then hatches too and keeps the power and health it was given. | - |
| Morsel | Sacrificed, it adds its power and health to the card it pays for, for this battle. | - |
| Rampager | Moves after striking and swaps places with a card in the way. | Changes which of his cards stands opposite yours. |
| Scavenger | Each of Leshy's dead gives you a bone. | The same: the bones are **yours**. |

Worth building with the stones or a totem:

- Sharp Quills and Touch of Death: whatever strikes the card dies.
- Touch of Death and Bifurcated or Trifurcated Strike: a kill in every slot struck.
- Many Lives and Worthy Sacrifice: 3 blood every time, for good.
- Unkillable on a card that costs no blood: a sacrifice that never runs out.
- Airborne on the card with the most power.

Not worth it: Waterborne or Sprinter on a card that should hold a slot, Annoying anywhere.

## Bosses

| Boss | What to expect |
|---|---|
| Prospector (2 candles) | When the first candle goes out, **every card you have on the board turns to gold**: a wall that cannot attack or be sacrificed. Hold your best card back until then. |
| Angler (2 candles) | Hooks one of your cards over to his side. In the second phase he puts Bait Buckets opposite your cards, and a broken bucket becomes a Great White (4/2, submerged in your turn). |
| Trapper (2 candles) | Traps in the first phase. In the second he offers cards for your pelts (`battle_choose`): bring some, or face the cards you did not buy. |
| Leshy (3 candles) | He changes masks, and with a mask comes that boss's trick. The Prospector's mask turned a whole board to gold and lost a run. The second phase brings death cards and Grand Firs that block fliers, the third the moon. Keep a card in hand that you can still pay for. |
| Royal (instead of Leshy, with his challenge; 3 candles) | Phases one and two: two Mole Seamen (1/8, Burrower and Mighty Leap) catch strikes on empty slots, fliers too. Cannons from your second turn on: `cannonAimedAt` in a slot shows where the next shot lands, a turn later. Phase two gives you four rodents. Phase three: a ship over all four slots, 2/80 with Mighty Leap and Omni Strike. **Magickal Bleach takes its Mighty Leap, and fliers pass it.** |

## Runs played

| Date | Run | Result |
|---|---|---|
| 2026-12-24 | Vanilla deck, no challenges, no test aids, speed 4 | Three bosses beaten, lost to Leshy in his second phase |
| 2026-12-24 | One True God deck, everything unlocked (`menu_unlock_all`), no mods, no challenges, no test aids, speed 1, filmed | **Won**, no candle lost, 40 minutes |
| 2026-12-24 | Eggs deck, everything unlocked, no mods, five challenges (Smaller Backpack, Pricey Pelts, No Hook, No Clover, Final Boss), no test aids, speed 1, filmed | **Won** against Royal, no candle lost, 34 minutes |

What the One True God run taught:

- **One 1-blood card that wins in one turn beats a deck of good cards.** Most stones and fires and the one fusion went onto Mantis God: 1/1 with three strikes at the start, 4/6 with six flying ones at the end, 24 damage a turn. Nine battles and four bosses, no candle lost.
- **Feed a Ring Worm to a campfire early.** One was eaten in region 2. From then on every fire was safe twice: 4 health at one, 2 power at the next.
- **The next turn is yours after each candle.** A card that wins in one turn takes two candles before the boss moves once. The Trapper and the Angler fell in two turns, Leshy in four.
- **Against the Prospector keep three things for the second candle:** the best card, a Squirrel to pay for it, and one empty slot. Gold fills every slot in which you had a card.
- The hard battles were those in which Mantis God came late or not at all. A deck grows with every card choice on the way, so take cards that cost one blood or find another card, and keep Magpie's Glass for Leshy.
- Spend an item as soon as it saves a candle. The pack was filled again at the next backpack.

What the Eggs run taught ([plan 8](STRATEGIES.md#8-hydra) has the steps):

- **Move the Egg's sigil onto a 1-blood card.** The only 1-blood card of a deck is in every opening hand, so the Hydra is too. A deck of 14 to 16 cards then did no harm.
- **Refuse good 1-blood cards from then on:** Mantis God, Black Goat, Cat and Child 13 were all left lying, because each could take the key card's place in the opening hand.
- **Goobert, then the Mycologists, on the key card:** the frog went from 2/2 to 5/4 in one region, and two fires made it 6/6. Its Hydra struck five times for 6.
- **A Hodag can be fed to an exact number.** It had to stop at 5 power, so from then on it struck nothing it could kill.
- **Bring a Pack Rat and a free item slot to Royal.** By luck it brought Magickal Bleach, and the ship was passed instead of sunk. Without it the Hydra would have needed three turns for the 80 health, and had the health to stand them.
- The slow battles were the two in which the Hodag was fed (7 and 9 turns). Of the other eleven, bosses included, none took more than three.

The same seed gives the same map only from the same save: the penalty for given-up runs changes the start.
