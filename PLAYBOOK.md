# Playbook

How to play a settlement with this harness's tools, written for B-37 from the records in [RUNS.md](RUNS.md) (three tutorial games, the world map's tutorial and four settlements, 2026-11-29; settlement 5's lessons added after B-38), the "Found on the way" notes in [TODO.md](TODO.md) and the tools' own reads of the game's data. Nothing here comes from outside knowledge of the game: each rule names the settlement that taught it. Game 1.11.5R, the ATS API and ATS_Control only.

## What the tutorial says

Every tooltip of the four tutorial games, as `tutorial_texts` reads them from a settlement's HUD (2026-11-29), by phase. The world map's own tutorial is in RUNS.md (T-04).

| Phase | The game's words |
|---|---|
| CameraControl | Use [W], [A], [S], [D] or the mouse to move the camera. |
| Impatience | Neglecting your village will increase the Queen's Impatience and bring her wrath upon you… |
| Reputation | Fulfilling your duties will increase the town's Reputation, unlock new buildings and eventually bring you to victory. |
| ReputationPick | Now, choose a new blueprint. Select the crown icon below. |
| TimeControl | Press [SPACE] to resume. |
| Wood | Build a Woodcutters' Camp and explore the forest. You have to keep the fire going at all times. |
| ResolveLow | Villagers with low Resolve will start leaving, increasing the Queen's Impatience. |
| ResolveHigh | Keeping Resolve exceptionally high will grant passive Reputation over time. |
| Needs | Satisfying your villagers' needs with complex food, homes, and services will increase their Resolve. |
| NeedsMany | Each species has a different mix of needs. It's hard to please everyone all of the time. |
| Farm | Farmers can plant only on farm fields, and those can only be built on fertile soil... Crops are planted in the first season (drizzle) and harvested during the second (clearance). |
| Tut2Goal | Build a Farm, harvest grain, and serve some ale in a Tavern. |
| HostilityGeneral | As your town grows, the forest around you becomes more and more hostile. |
| HostilityLevels | Each Hostility level lowers the Resolve of your villagers and makes the Storm harsher. |
| HostilityManage | One of your main responsibilities is to manage hostility as you develop your settlement. |
| SeasonalEffectsActivation | Each region has a unique set of seasonal effects called Forest Mysteries. The positive ones are active during Drizzle and the negative ones during the Storm. |
| SeasonalEffectsLevels | The higher the Hostility level, the more negative effects the Storm will bring. |
| Tut3Goal | Establish a trade hub in this region and keep the forest at bay. |
| Rainpunk | Rainpunk is a technology that harnesses the power of charged rainwater to enhance industrial buildings. |
| InstallingEngines | Let's try to install Rainpunk Engines in this Toolshop. Press the button to connect pipes. |
| UsingEngines | Each piped building is equipped with two engines: a primary one to improve production and a secondary one to improve working conditions. |
| RainpunkPrice | However, using Rainpunk comes at a price. |
| BlightrotGrowth | The consumption of Rainwater leads to the growth of a parasite known as Blightrot. During Drizzle and Clearance, Cysts retreat into their protective shells and pose no threat. However, during the Storm, Blightrot will attempt to corrupt your Hearth and devour your villagers. |
| Tut4Goal | Build a metallurgical complex in this region and repel the Blightrot. |

The tutorial's own summary of the game, then: keep the fire going, do your duties (orders) for reputation, keep each race's resolve up with complex food, homes and services (low resolve loses villagers and adds impatience; very high resolve gives reputation), keep hostility down, and expect the storm to be the hard season.

## How a settlement is won and lost

Reputation to win, impatience to lose (`settlement_status`). In the four settlements reputation came from:

| Settlement | Difficulty | Result | Orders | Resolve | Glade events | Other |
|---|---|---|---|---|---|---|
| Glademire | Settler | won, year 6 | 10 | 1 | 1 | |
| Blackburn | Settler | won, year 6 | 9 | 1 | 1.5 | 0.5 (trader perk) |
| Harness Hollow | Pioneer | lost, year 7, 10.5 of 14 | 8 | 2 | 0.5 | |
| Harness Ridge | Veteran | lost, year 9, 13.35 of 14 | 9 | 3.35 | 1 | |
| Harness Haven | Viceroy | lost, year 9, 9.06 of 14 | 9 (all nine) | 0.06 | 0 | |

So: **orders are the game** (nine or ten of twelve to fourteen points), and every other source is a point or two. **But orders are capped:** a settlement offers nine or ten order slots and no more (`orders_status`' `coming` is empty once the last has opened; Harness Haven did all nine and had 9 points). At 14 to win, count at the first order pick where the other four or five points will come from: resolve over a threshold (needs complex food and services, so food first), Queen's Grace from caches sent to the Citadel (Tools), a trader's reputation perk. A settlement that completes an order a year and a half point besides wins on Settler in six years; on the harder ones the impatience ran out first. The impatience grows at a fixed rate (0.19 to 0.25 a minute at the start in these runs) and each villager who leaves adds to it at once: Harness Hollow went from 9.4 to 14 in 200 s once the fire went out, Harness Ridge from 9.4 to 12.3 in its last storm.

## Before embarking

- **The field** (`world_status`, `world_field`): a field with a Royal Outpost beside it gave one more option per order (Glademire). "Fertile Grounds" promised fertile soil in glades and none of nine opened had any (Blackburn): a modifier is a chance, not a promise. Look at the biome's goods: Marshlands grew no grain, roots or vegetables, so all flour came from traders (Blackburn).
- **The caravan** (`embark_status`): count the villagers. Harness Ridge's caravan had six, and every early job waited for hands. Prefer the caravan with more villagers and races whose needs the biome can serve.
- **Embark points**: Wood 40 every time (the fire and the first camps), then food (Eggs, Roots) or Clay for bricks. The points fall with the field's distance, not with the difficulty picked: the screen takes the penalty of the field's own least difficulty (`BuildingsPickScreen`; `data_difficulties`' `embarkPointsPenalty`), so a field whose least difficulty is Viceroy leaves a three-point profile nothing to buy.

## The opening (the first drizzle)

What worked in all four settlements, in this order:

1. `popup_close` the forest mysteries, read `forest_mysteries` and `picks_status` (the year's cornerstone waits at once).
2. Two Woodcutters' Camps beside the trees nearest the hearth and the glades to open, with a road (`build_find_spot`, `build_place`, `road_place`). Allow Coal as a second fuel (`hearth_fuel`) if any is in store.
3. Shelters **inside the hearth's range** (11.5 fields): `build_find_spot` lists only those; Glademire housed nobody in six Shelters built outside it for most of a year.
4. A Crude Workstation for Planks (with Pipes off), a Stonecutters' Camp on clay if there is any.
5. **Food camps on every food node of the clearing**, at once. The clearing's and first glades' small nodes hold 15 to 60 charges and ran dry by year 3 in three settlements (tutorial 3, Harness Hollow, Harness Ridge).
6. **Open glades from the first drizzle** (`glade_path`, then `camp_mode` back to NoGlades once it opens: an OnlyMarked camp idles when its marked trees are gone, Blackburn). Harness Hollow opened its first two in year 1 and still starved; Harness Ridge opened nine and found the large nodes, but they needed advanced camps the blueprints never gave.
7. **Staff every building the moment it is finished.** `time_run` stops at `building_finished`; `outlook`'s "now" list names finished buildings with no workers. Harness Ridge lost by two minutes this way, twice.
8. **But keep two villagers free to build** until the first newcomers: with eight villagers all staffed, Harness Win's trappers' camp site waited for builders until a camp was put to sleep.

## Food

Food decided every loss: 36 hunger effects in Harness Hollow, 140 in Harness Ridge, two runs out in Blackburn.

- Watch `goods_status`' `food.minutesLeft` and `outlook`'s food line every season.
- A workshop turns raw food into complex food as soon as it may, and can empty the store in a season (Blackburn: a Cookhouse and a Makeshift Post took every egg). Limit them (`recipe_set {limit}`) while raw food is short. A limit counts the product in store, not the input: Harness Win's Provisioner, limited to 20 Flour, still ate the Grain an order needed while the Cookhouse used the Flour; put it to sleep instead when an input must be kept.
- A workshop takes only the first alternative of each ingredient slot until told otherwise: Glademire's Cookhouse stood idle a season with Meat, Fish, Berries and Eggs in store. `recipe_set {ingredient, allowed: true}` for every food it can use.
- Take the farm and advanced camp blueprints when they come (Small Farm, Trappers', Herbalists', Foragers'), and build them: Harness Hollow drew Small Farm and Herb Garden and never built them.
- Newcomers eat: pick groups the food can carry (Harness Hollow took five or six each time and reached 46 villagers on 8 food a minute).
- Traders sell food for Amber, packs and spare goods: the last resort in three settlements, and it worked while the wood lasted. A glade merchant (a Wandering Merchant in a glade) left after about a year with no warning (`trader_status`' `leavesIn` was null): trade with one at once.
- Complex food stretches raw food: Jerky makes 10 from 4 to 6 Meat (Smokehouse, Butcher, Kiln), Skewers 10 from 7 raw. Consumption control's raw food toggles (`needs_permit {raw_food, on: false}`) stop villagers eating the Meat before the workshop gets it.
- A Human firekeeper makes the impatience grow 25% slower (the Humans' hearth speciality); a Beaver firekeeper burns 20% less fuel, a Lizard one gives +1 resolve. On a hard difficulty the Human one comes first.

## The storm on a hard difficulty

From Veteran on, the storm's mysteries scale with hostility (Looming Darkness: -4 resolve per level; Harness Haven reached level 8 at the end) and a race whose resolve target falls below 0 starts losing villagers, each adding impatience. What held five storms in Harness Haven without a loss:

- At the storm's start read `resolve_status` (the targets appear a few seconds in) and `hostility_status` (the sources).
- **Take every woodcutter off for the storm** (`workers_unassign`): woodcutters are 24 hostility each (12 with Flame Amulets), often a whole level. Put them back at the year's turn; the fire's own buffer (`hearth_status`' `burningTimeLeft`, about two minutes) covers the storm.
- **A wood sacrifice** (`hearth_sacrifice`): 50, 100 or 150 hostility for 40, 80 or 120 Wood a minute. Its effect stops the moment the wood is gone, and it burns the store to 0 in under a minute at level 3: keep a reserve the size of the storm (two minutes) and of the fire, or the targets fall back (storm 6).
- Move the favour (`resolve_favor`) to the race with the most villagers below 0; it has a 60 s cooldown that only runs while the clock runs.
- Cornerstones that lower hostility pay off every storm: Friends of the Forest (Beavers add none), Flame Amulets (woodcutters halved).
- Payments the mysteries ask for (Sacred Flame Rituals: 3 Wood per villager) cost 2 villagers if unpaid (`payments_status`): leave them on Instant and count them in the wood reserve; the one set to manual ended Harness Haven.
- A dangerous glade event worked on can carry its own effect (the Open Vault's ritual: +300 hostility while worked on, `effects_status`' perks): read `effects_status` after starting one.

## Fuel and the fire

- The fire out ends the settlement: every house stops counting, every race's resolve falls below its leaving threshold (Harness Hollow, year 7).
- Plank makers burn wood: three of them burned what the woodcutters cut. Keep two to four Woodcutters' Camps and a wood reserve of a few hundred (Harness Ridge never lost the fire, with Wood at 450 at its most).
- Do not sell the wood the hearth needs; act on `outlook`'s fuel line when it counts down (Harness Hollow watched it go from 27 minutes to 0).
- A wood sacrifice through a storm (`hearth_sacrifice`) burns the store to nothing (Glademire): use Coal for sacrifices, or none.

## Orders

- Pick by what can be made now or soon (`order_options`, then `data_recipes` for anything unknown). Orders that sat unfinished cost the most: "15 Harmony", "150 Wood with 15 Packs of Provisions" (Harness Hollow), a farm field or twelve villagers of each food need where none could be had (Blackburn), "30 villagers with Luxury" with seventeen Beavers the only race needing it (tutorial 3).
- Cheap ones done from stock early: Egg Collection, Wood Delivery, Building Materials, Three Packs (a Makeshift Post), Infrastructure (path fields), Aesthetics (Flower Beds or Gardens), Exploration and Trailblazing (glades: worth planning, every settlement opened many).
- Resolve orders ("Beaver Resolve 22", "The Clan") are done by moving the favour (`resolve_favor`) to that race for a moment (Harness Hollow).
- `time_run` stops at `order_ready`: deliver at once. Under a forest mystery like No contact (reputation does not lower impatience in the storm, Harness Ridge), deliver after the storm.

## Resolve

- Each race's threshold (`resolve_status`, `resolve_levers`) is where its resolve starts to give reputation; each point it gives raises the threshold (tutorial 3's Lizards went from 15 to 29 after two points). Resolve gives a few points, never the win.
- `resolve_favor` lifts the favoured race by 5 and lowers the others by 5: use it on a race sitting just under its threshold (tutorial 3, Harness Ridge's Humans in year 7) and for resolve orders.
- Storm mysteries that lower resolve (Aura of Fear: resolve falls twice as fast, Harness Ridge) send races under their leaving threshold every storm. Before each storm: houses for everyone, coats if the rain asks for them (Glademire's Beavers), complex food in store, a service (a Tavern) for the race closest to leaving.
- Houses outside the hearth's range count for nothing (`building_status`' `house.residents`).

## Glade events, caches and the trader

- A cursed dangerous event acts on a timer from the moment its glade opens (tutorial 1's Ancient Shrine killed three villagers 45 s after the glade opened, before its 30 s of work ended): read `relics_list` before opening a dangerous glade, have its goods in store and workers free, and `relic_start` at once.
- Abandoned caches sent to the Citadel give Queen's Grace (0.5 to 1 reputation) for Tools (Blackburn three times; Harness Ridge's last point needed 16 Tools). Tools are worth buying from a trader for that.
- The Improvised Tools cornerstone gives 10 Tools for every glade discovered in a storm: mark glade paths in the drizzle and switch the camps to `OnlyMarked` when the storm starts. On a Watchtower field (glades add no hostility) it gave Harness Win 60 Tools, three caches' Queen's Grace and 25 Tools to sell.
- A glade path's tree outside every camp's range (`glade_path`'s `outOfEveryCamp`) needs a camp beside it: `inCampRange` names the camps that reach each tree (a camp's range is 8 fields; one 11 fields away did not reach, Harness Win).
- A trader's perk can be reputation (Generous Donation: 0.5 for 20 Amber, Blackburn). Ancient Tablets sell for 8 Amber each (tutorial 3).
- `trader_call` brings the trader early when food or a missing good cannot wait (Harness Ridge's Bricks and Planks for a Tavern).
- Small Encampments: "Welcome New People" for villagers or "Send to the Citadel" for Amber; take Amber when food is short.

## Cornerstones and blueprints

- Blueprints that paid: a plank maker early (Carpenter, Lumber Mill), a Cookhouse or Provisioner for complex food, the advanced food camps, a Kiln; a Clothier when coats or packs are wanted. Blueprints that did not: those for goods nothing asked for.
- Cornerstones that mattered: Small Press (Oil from Flour for an order, Blackburn), Rooty Ground, Large Berry Baskets, Survivor Bonding; Deserted Caravans slowed the traders by half (Glademire), so avoid it when the traders are the food plan. Declining pays Amber (worth it once the useful ones are taken: Harness Hollow).

## How each difficulty changed the plan

From `data_difficulties` and the four records:

| Difficulty | To win / to lose | Forest mysteries (good / bad) | Other | What changed |
|---|---|---|---|---|
| Settler | 12 / 14 | 2 / 1 | Settler's Luck: 35% chance a villager eats nothing at a break | Food mistakes forgiven; won twice in six years |
| Pioneer | 14 / 14 | 2 / 3 | | Two more points to find; food and fuel mistakes ended it |
| Veteran | 14 / 14 | 1 / 4 | Blightrot (footprint and corruption on); rewards x4 | Every storm hit resolve; the last point came too late |
| Viceroy | 14 / 14 | 1 / 4 ("Devastating") | Blightrot; rewards x5 | The storm mysteries go up to hostility level 4 (a wood payment per villager); nine orders were all done and still 5 points short |

From Settler to Veteran the target rose by two points while the help fell: one good mystery against four bad, no Settler's Luck, blightrot from Veteran on. The settlements that lost lost on tempo: reputation came at the Settler rate (about two points a year from year 2) while the impatience needed it faster. On a hard difficulty plan for **ten orders by year 6** and a resolve point or two in drizzles, and keep every villager (each who leaves adds impatience).

## Which read for which decision

| Decision | Reads |
|---|---|
| Where to settle, which caravan | `world_status`, `world_field`, `embark_status` |
| What needs attention now | `outlook` (now list, deadlines), `alerts`, `events` |
| Is food or fuel running out | `goods_status` (`food.minutesLeft`, fuel), `outlook` |
| Where to build | `map_text`, `build_find_spot`, `map_resources` |
| Why a building is idle | `building_status` (each worker's task in the game's words), `buildings_list` |
| Which order to pick | `order_options`, `data_recipes`, `goods_status` |
| Which glade to open, and when | `glades_status`, `glade_path`, `relics_list` once open |
| Whether a race will leave | `resolve_status`, `resolve_levers`, `forest_mysteries` (the next storm's) |
| What to sell and buy | `trader_status` |
| Which blueprint or cornerstone | `picks_status`, `data_buildings`, `data_effect` |
| Why the settlement was won or lost | `settlement_summary`, then RUNS.md |
