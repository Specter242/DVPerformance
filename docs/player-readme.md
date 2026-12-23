# Derail Valley Performance

Makes Derail Valley run faster and with fewer stutters, alone or with other
mods, with hardly a change to how it looks. It takes out work the game repeats when
nothing has changed, and spreads heavy work over several frames.

It changes nothing in the game's own files. Take the mod out and the game is
as it was. Saves made with it work without it.

## What it does

**The picture**

- Trees and grass are prepared for drawing only when other patches come into
  view, and grown a little ahead of time instead of all at once.
- The hills' long shadows are worked out only when the sun has moved.
- The passes for wet ground, rain ripples, sun shafts and outlines are left
  out while they show nothing.
- Hoses and cables are redrawn only when they move.
- Reflections fade in small steps. Very High reflections keep their detail
  but are renewed at the pace of High, one side a frame.

**The world**

- Terrain loads a tile at a time, and the smoke of industries coming into
  range starts over some frames.
- Parked trains and parked locomotives away from you take less work.
- Finished sounds are put away without holding the game up.
- Saves are written in the background, except in careers with a single save
  and when you save over another.
- Autosave waits for your train to stop, for up to a minute.
- Unused memory is cleared while your train stands or the game is paused,
  instead of during the drive, as far as your memory allows.

**Other mods**

- Mods' locomotives and cars load faster from the second start on (see
  below).
- Less repeated work in Mapify, ZCouplers, and Rearranged S282 and S060.
- Persistent Jobs puts far cars away a few at a time.
- A mod you don't have is skipped.

## Install

Requires Unity Mod Manager 0.32.4 or newer. Tested on Derail Valley
Build 99.

1. Install this zip with Unity Mod Manager, or extract the `0DVPerformance`
   folder into the game's `Mods` folder. Keep the folder's name: the 0 makes
   it load before the mods it speeds up.
2. Start the game. Each part has its own switch in Unity Mod Manager's
   window (Ctrl+F10). A change takes effect the next time the game starts.

## Faster loading and disk space

Most mods pack their models tightly, and the game unpacks them on every
start. This mod makes a faster copy of each, once, in the background, and
opens the copy from the next start on. The copies can take several GB with
many locomotive mods. They are in the mod's `cache` folder, and at least
10 GB of the disk is always left free. To do without them, turn off the
first switch and delete the `cache` folder. The mods' own files are never
changed.

## Good to know

- The Multiplayer mod and VR have not been tested.
- A part that doesn't recognize the game's code, after an update for
  example, turns itself off and says so in the log.
- If something looks or acts wrong, turn parts off one at a time to find the
  one, and report it with your `Player.log`.
