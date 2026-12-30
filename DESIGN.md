# Combat Engineers: Factory

Wording and decisions:
- The player's character is the **commander**.
- Unit names end with the type: "heavy transport spacecraft", "light harvester vehicle".
- The command view moves freely, however far from the commander and up into space, but never underground.
- Clicking picks the small craft on a big base, not the base around it. Double click goes to it.
- The commander is selectable like a grid: player name, "Commander", health. Grids show their health too.
- Keys: Space up, Ctrl down, R back to the commander.
- The commander never runs out of oxygen or hydrogen, but has health and can be killed. Later: a shield, to justify a lot of health.
- The final world starts like the current one (drop pod on Verdure), plus the outpost population center nearby.
- Ships and bases load around the view, not only around the commander. Only while the view is open, to save performance.
- The command view shows an icon for every grid in the world, whatever its antenna, coloured by faction and grouped like the game's own signal icons. Later: hide the enemy's until found by radar. **[decide]**
- Double click also works on radio signal icons, because distant grids are too small to hit.
- Hints never show while loading. One-line reminders fade after 5 seconds; the full list stays until hidden.
- Designs are the game's own blueprints, so they also show in the game's blueprint list. Building or unit is remembered per design.
- Default designs are vanilla ships and bases. The player's existing blueprints are never put on the bar by themselves; they can be opened in the editor and saved from there.
- The editor works like the one in Stormworks, opens only from the command view, has buttons to load and save, and shows the category list.
- Saving asks before overwriting the original. "Save as" makes a new design; a design is on the command view's hotbar only after "Add to hotbar".
- The game's hotbar and gauges are hidden in the command view and the editor.
- Units are not on the main bar: a selected garage, hangar or spaceport shows its vehicles, aircraft or spacecraft.
- The commander designs the defaults for each category; they replace the vanilla grids one by one (`add-default.ps1`).
- Editor: doors, bed, toilet, shower and furniture are under "Living quarters", antennas under "Command and control".
- Blocks that were ground off count as damage.
- Key hints sit in the top left corner. The game's colonization progress is not used and is hidden.
- The mode has its own world in the scenario list, based on Classic Survival (Verdure), switched to creative once the commander has landed.

An RTS mode for Space Engineers 2. Two planets fight each other. You crash-land in a drop pod next
to an outpost, grow an economy, design your own units and buildings, and defeat an AI opponent that
has exactly the same tools. You can command from above or drop into any unit and fight yourself.

Status marks: **[in slice 1]** being built now, **[later]** planned, **[decide]** needs a decision.

## 1. Views

- **Normal view**: on foot, riding along, or driving any unit.
- **RTS view** (F8): camera from above, mouse cursor, select and command. **[in slice 1]**
- Every key that works right now is shown on screen, and the hints can be hidden. **[in slice 1]**
- In RTS view the bottom hotbar holds building blueprints by category, expandable, and the player can
  assign their own blueprints. Clicking a production building opens a side bar of units/products. **[later]**

## 2. Categories come from blocks

A grid is sorted by the blocks on it. The editor shows the block list: each block that matters is
green with the role it gives next to it, and what is missing is shown too. A button chooses
**building** (stationary) or **unit** (moving). **[in slice 1: rules, list and toggle on grids in the world]**

Every building needs **bed + toilet + shower + power connector** and has one purpose only; blocks of another one make it unfinished. **[done]** On top of that:

| Building | Also needs | Tiers |
|---|---|---|
| Population centre | one connector + one liquid connector | outpost, village, town, city, mega-city |
| Power pole | only a power connector, no bed | - |
| Mining station | ore detector; with a drill automatic, without one by hand | manual, auto, hyper. Depth = 20 m, automatic ones + pistons; ore lies 200 m deep at most |
| Storage | storage manager joined to cargo container + connector and to liquid container + connector, power connector | no bed, toilet, shower |
| Redirecting station | 4 or more cargo connectors, 4 or more liquid ones, or both, no limit; 2 beds, toilet, shower, power connector, 2 people; containers allowed | - |
| Smelter | smelter block | small, medium, big |
| Refinery | refinery block | small, medium, big |
| High furnace | high furnace block (iron + coal, which is also its fuel -> steel plates and steel tubes, nowhere else) | small, medium, big |
| Assembler | assembler block | small, medium, big |
| Fabricator | fabricator block + 4 people | small, medium, big |
| O2/H2 generator | its generator, joined to cargo and to liquid container + connector | small, medium, big |
| O2 storage, H2 storage | their tanks, joined to a liquid connector | no bed, toilet, shower |
| Armory | gearforge (tools, weapons, ammunition) | small, medium, big |
| Barracks | locker + kitchen + coffee machine | small, medium, big |
| Turret | turret + connector and container, for solids and for liquids + 2 people; only shoots with power. Called autocannon, gatling or rocket turret, never armed | no bed, toilet, shower |
| Garage (wheeled units) | assembler + welder, joined to a cargo container and connector | small, medium, big |
| Container reactor | its reactor (uranium ore + water), joined to cargo and to liquid container + connector, 5 people, 5 beds | small, medium, big |
| Big reactor | the same with enriched uranium, 10 people, 10 beds | small, medium, big |
| Hangar (aircraft) | fabricator block + welder | small, medium, big |
| Spaceport (spacecraft, ion craft) | 2 fabricator blocks + welder | small, medium, big |
| Radar, wall | antenna / armour | **[decide]**: no bed, toilet and shower needed? |

Units:

- Type: wheels = **vehicle**, atmospheric thrusters only = **aircraft**, ion thrusters without hydrogen ones = **ion craft** (made in spaceports), hydrogen thrusters = **spacecraft**. Whatever flies needs thrusters to every side; the editor warns when the thrusters pointing down cannot lift it, empty or with full containers.
- Weight: **light, medium, heavy, mega**. Heavier costs more to start building.
- Armour: **armoured** = uses heavy armour blocks ("heavy armoured attack spacecraft").
- Weapons: **armed** = interior turret, **attack** = gatling or rocket turret.
- Job: drill = **harvester**, cargo container = **transport**.

Limits live in `rules.json` next to the plugin so they can be tuned without rebuilding.

## 3. Economy

- The command view shows the ore around it: kind, depth and amount (500 m, planets only). **[done, slice 1]**
- A mining station shows how much ore it stands on, ore per minute and how long that lasts, in the top left
  window: in hand and when selected later. Each drill counts the first ore straight below it. Stations mine
  at `MiningSpeed` of the game's drill speed, half as fast at `HalfSpeedDepth`. **[done]**
- Around the start lie fourteen small patches at the surface (iron, nickel, copper, silicon, coal, water, oil, a little magnesium, silver and lead, cobalt 260 m, gold 280 m, chromium 300 m and uranium 320 m away). Nothing
  else within 350 m. Further out deposits get bigger and deeper up to `OreFarMetres`, and pay more per minute
  of waiting even so. Oil is never near the start. Our world only. **[done, slice 1]**
- Water, coal and oil are new ores made from ice, which stays ice: water looks like ice, coal matte black, oil shiny black. **[done]**

- Ores: the game's own, plus coal, oil and water. Late game, space only: marespanelium and
  almostunobtainium, needed for the top classes such as mega attack spacecraft.
- **Buildings cost** the game's own components for their blocks, out of a starting stock and then out of all containers. **[first version]** Welders pay the same way for what they repair, and put back blocks that were shot off, by order or by themselves. **[first version, not yet played]**
- Ore moves by **conveyor route** (yellow = solids, blue = liquids) or by **transport units**.
- Chain: mining station -> smelter -> fabricator -> barracks / garage / hangar / spaceport.
- **Power**: a boiler turns coal + water into steam, a steam generator turns steam into electricity and gives back only a tenth of the water. Electricity goes by cable only, not through connectors or conveyors. Only a *battery bank* may have batteries (they come empty); every other building gets its electricity through its power connector, except the boiler house and the manual mining station. Solar and wind come later. **[blocks done, not yet played]** Population centres, mines, smelters, fabricators, barracks and the unit makers need it.
- **Population** is a resource that buildings and units use up.
- **Prosperity** of a population centre is how well it is fed, 100 % with everything it needs at full rate.
  **Development** rises slowly alone and faster with every resource; at 100 % the centre becomes the next stage.
  Only outposts can be placed, the next one needs a city first. **[done]** Stages unlock heavier classes.
- **Cables** between power connectors carry electricity from building to building: one per building, four per power pole. **[done]**

## 4. Infantry

Rifleman, automatic rifleman, sniper, rocket soldier. Made in barracks from weapons and ammo. Militia (with a pistol, no use against buildings), miners, welders and grinders in population centres.
**[rifleman, rocket soldier, militia, workers and orders for them and the commander: first version]**
**[the commander has a rifle, takes double damage, builds and grinds; what is ground off goes to a storage; rally points; production in buildings: first version]**
**[pump block for water and oil, boilers that run from their own containers, moving pistons in buildings: first version]**

Buildings are holograms until the work is done; welders make it faster. **[first version, not yet played]**

## 5. War

Fighting on the ground, in the air and in space between two planets. Heavy transport spacecraft carry
units across. The AI follows the same rules and economy as the player.

**Computer opponent**: base on its own starting patches 5 km from the player, same designs, prices and starting stock,
growing attacks on foot. No conveyors, cables, crafts or growth of its centre yet. **[first version]**
The final world has only two planets, each with a moon, and the sun in the middle; the opponent starts on the other one.

Vehicles, aircraft and spacecraft are built at their building in a few seconds, stand next to it switched on, and
take the same orders as soldiers: go, attack, attack-move, stop. **[first version, not yet played]**

## 6. What the game already provides (checked in build 4.1.1.97)

- Every required block exists: bed, toilet, shower, locker, drill, smelter, refinery, assembler,
  fabricator, two reactor sizes, interior/gatling/rocket turrets, wheels, all thruster types, water pump and tank.
- A camera override, spectator system, blueprint system, conveyors, and NPC code for ground and flying enemies.
- **Not in the game:** coal and oil. A plugin cannot easily add ore to terrain, so the first version
  should treat coal, oil and water as plugin-tracked resources with marked deposits.

## 7. Roadmap - each slice is playable

1. **Command view**: RTS camera, key hints, grid categories with reasons.
2. **Place and own**: blueprint hotbar, place whole buildings from above, save your own blueprints.
3. **Economy**: mining, smelting, fabricating, power, yellow/blue routes, population and prosperity.
4. **Units**: production side bar, select and order units, ride along and take control.
5. **Enemy**: AI base with the same economy, waves first, then a full opponent.
6. **Editor**: first version works, with select, paint and edit tools in a sidebar; next mirror mode, wheels and rotors.
7. **Two planets**: transports, space buildings, rare resources, mega classes.
8. **Own mode**: "Combat Engineers: Factory" in the Worlds menu with the crash-landing start.

The menu entry already exists (it opens a plain Verdure world). The crash-landing start beside an outpost comes here.

Biggest risks: many moving grids at once (performance), units finding their way over terrain, and an
AI that plays well. Slice 4 should measure how many units the game can handle before more is built on it.

Progress (2026-12-18, message 71): boiler is now a smelter copy with one steam recipe and its production
screen (the old reactor boiler stays hidden for old designs); boiler, drills and pumps must be joined by
conveyors; auto pumping station; hand pump item; manual stations get liquids; commander auto-build and
Unload switches; icon distances from the F8 camera; earlier outpost and rifle; editor underground below the
floor (floors.json), paste in place with arrows, yellow cargo.
