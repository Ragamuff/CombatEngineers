# Combat Engineers: Factory

> ## ⚠️ Alpha - work in progress
> This is an early, unfinished version. Expect bugs, missing things and rough edges. An update of the mod or of the game can break saved worlds. **Back up every save you care about.**

A real-time strategy mode for **Space Engineers 2**, for one player. Two freight pilots crashed into each other, and each says the other one should have braked. So now it is war.

![Miro, Ivan and the locals](SE2CombatEngineers/Pictures/story5.png)

- Lead everything from above in a command view, or step in as your commander.
- Dig for ore, make steam and electricity, and let towns grow.
- Design your own buildings, vehicles, aircraft and spacecraft block by block.
- Train soldiers, research better technology, and fight the locals and an enemy from the other planet.

By Muff ([Ragamuff](https://github.com/Ragamuff)). An unofficial, free fan project, not made or endorsed by Keen Software House.

## Before you run it

This is a plugin: code that runs inside the game with the same access to your PC as any program you start. It is not signed, and nobody has checked it for you. Only run it if you trust where you got it from. All of its source code is on GitHub.

## Install

You need Space Engineers 2 from Steam on Windows, up to date.

1. Download the zip from **Releases** on GitHub (not "Download ZIP" under *Code*, that is the source).
2. Unzip it into a folder of its own.
3. Double-click `launch.cmd`. It finds the game through Steam and starts it with the mod.
4. Start a new world with the scenario **Combat Engineers: Factory**.

If it can't find Steam, open PowerShell in that folder and run `.\find-game.ps1 -SteamDir "<folder with steam.exe>"` once.

**To play without the mod**, start the game from Steam as usual. **To remove it**, delete the folder. Don't open worlds of the mod without it: its new ores and blocks are missing then.

## How to play

Press **How to play** in the lobby, or **F1** in the command view. The most important keys:

| Key | |
|---|---|
| F8 | command view on and off |
| F1 | how to play |
| Left click | select, or drag a box |
| Right click | move there, or attack |
| W A S D, wheel | move and zoom |
| F10 | editor for your own designs |
| H | show or hide all key hints |

Every other key and every detail is in [the long description](https://github.com/Ragamuff/CombatEngineers/blob/main/SE2CombatEngineers/README.md) (`DETAILS.md` in the zip).

## Known limits

- One player only.
- A game update can stop parts of the mod until it is updated too.
- Very big fights can slow the game down.
- Weapons that are fixed to a craft don't fire on an attack order, only turrets do.

## Found a bug?

Open an issue on [GitHub](https://github.com/Ragamuff/CombatEngineers/issues). Say what you did and what happened, and add the newest log from `%APPDATA%\SpaceEngineers2\CombatEngineers\`. Look through it first: it can contain the names of your worlds and folders.

## Licence

Free to play, read, change for yourself and contribute to. Publishing it elsewhere, selling it or passing it off as your own is not allowed. The exact words are in [LICENSE.md](LICENSE.md). Please don't upload it to the Steam Workshop or mod.io, Keen doesn't allow plugins there.
