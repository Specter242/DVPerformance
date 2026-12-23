using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Xml.Serialization;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Speeds up Derail Valley and the mods it runs with. Each part is separate: it is patched in only while its setting
    /// is on, checks the method it changes is the one it knows, and one that fails leaves the game as it was.
    /// </summary>
    public static class Main
    {
        internal sealed class Part
        {
            public string Id;
            public string Title;
            public Func<UnityModManager.ModEntry, bool> Load;
            // Not proven in multiplayer: off while the Multiplayer mod is loaded.
            public bool AloneOnly;
            // Set up before the other mods load. The rest wait until they all have, to find the ones they change.
            public bool First;
        }

        internal static readonly Part[] Parts =
        {
            new Part { Id = "bundle-cache", Title = "Keep faster copies of mods' asset bundles (quicker start, needs a few GB)", Load = BundleCache.Load, First = true },
            new Part { Id = "mapify-gates", Title = "Mapify: set up its script switches only for a custom map", Load = MapifyGates.Load, First = true },
            new Part { Id = "terrain-spread", Title = "Load terrain a tile at a time", Load = TerrainSpread.Load },
            new Part { Id = "terrain-copies", Title = "Copy terrain data a tile at a time", Load = TerrainDataReuse.Main.Load },
            new Part { Id = "terrain-shadows", Title = "Work out the hills' long shadows only when the sun moves", Load = TerrainShadows.Load },
            new Part { Id = "vegetation-ahead", Title = "Grow trees and grass just before they come into view", Load = VegetationAhead.Load },
            new Part { Id = "vegetation-draw", Title = "Prepare trees and grass for drawing only when others come into view", Load = VegetationDraw.Load },
            new Part { Id = "ropes", Title = "Redraw hoses and cables only when they move", Load = RopeSkip.Load },
            new Part { Id = "rope-buffers", Title = "Reuse the ropes' memory", Load = RopeCurveBuffers.Main.Load },
            new Part { Id = "smoke-start", Title = "Start the smoke of industries coming into range over some frames", Load = SmokeStart.Load },
            new Part { Id = "finished-sounds", Title = "Put finished sounds away without waiting for the audio thread", Load = FinishedSounds.Load },
            new Part { Id = "train-sleep", Title = "Check parked trains once a physics step", Load = TrainSleep.Load },
            new Part { Id = "parked-locos", Title = "Work out parked locomotives away from you 20 times a second", Load = ParkedLocos.Load },
            new Part { Id = "save-smoothing", Title = "Write saves in the background", Load = SaveSmoothing.Main.Load },
            new Part { Id = "stationary-autosave", Title = "Autosave when the train stops (within a minute)", Load = StationaryAutosave.Main.Load },
            new Part { Id = "memory-at-stops", Title = "Clear unused memory when the train stands or the game is paused", Load = CollectAtStops.Load },
            new Part { Id = "idle-effects", Title = "Leave out the outline and sun shaft passes while they show nothing", Load = IdleEffects.Load },
            new Part { Id = "wet-surfaces", Title = "Leave out the passes for wet ground while nothing is wet", Load = WetSurfaces.Load },
            new Part { Id = "probe-pacing", Title = "Spread Very High reflections over frames", Load = ReflectionProbePacing.Main.Load },
            new Part { Id = "reflection-fade", Title = "Fade reflections in small steps instead of every frame", Load = ReflectionFade.Load },
            new Part { Id = "gui-layout", Title = "Skip unused interface layout", Load = GuiLayoutOff.Main.Load },
            new Part { Id = "allocations", Title = "Less memory use by other mods", Load = AllocFixes.Main.Load, AloneOnly = true },
            new Part { Id = "coupler-anchors", Title = "ZCouplers: move only nearby couplers' item points", Load = CouplerAnchors.Load },
            new Part { Id = "cars-put-away", Title = "Persistent Jobs: put far cars away a few at a time", Load = CarsPutAway.Load },
            new Part { Id = "multiplayer-lookup", Title = "Rearranged S282 and S060: remember the multiplayer mod", Load = MultiplayerLookupCache.Main.Load },
        };

        internal static UnityModManager.ModEntry Entry;
        private static Settings settings;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            Entry = entry;
            settings = UnityModManager.ModSettings.Load<Settings>(entry);
            Start(true);
            // Called first once every mod is loaded, before the main menu.
            entry.OnUpdate = (mod, _) =>
            {
                mod.OnUpdate = null;
                Start(false);
                BundleCache.Begin();
            };
            entry.OnGUI = Draw;
            entry.OnSaveGUI = settings.Save;
            return true;
        }

        private static void Start(bool first)
        {
            // The bench turns single parts off (or all but some) without touching the settings.
            var not = List("DVPERF_OFF");
            var only = List("DVPERF_ONLY");
            var multiplayer = UnityModManager.FindMod("Multiplayer")?.Active == true;
            foreach (var part in Parts.Where(p => p.First == first))
            {
                if (settings.Off.Contains(part.Id) || not.Contains(part.Id) || only.Count > 0 && !only.Contains(part.Id))
                {
                    Entry.Logger.Log($"{part.Id}: off");
                    continue;
                }
                if (part.AloneOnly && multiplayer)
                {
                    Entry.Logger.Log($"{part.Id}: off with the Multiplayer mod");
                    continue;
                }
                var watch = Stopwatch.StartNew();
                try
                {
                    Known.Check(part.Id);
                    Entry.Logger.Log($"{part.Id}: {(part.Load(Entry) ? "on" : "not used")} ({watch.ElapsedMilliseconds} ms)");
                }
                catch (NotSupportedException e)
                {
                    Entry.Logger.Log($"{part.Id}: off, the game has changed: {e.Message}");
                }
                catch (Exception e)
                {
                    // Some of its patches may be in by now.
                    new Harmony("dvperformance." + part.Id).UnpatchAll("dvperformance." + part.Id);
                    Entry.Logger.LogException($"{part.Id} failed; the game runs without it", e);
                }
            }
        }

        private static HashSet<string> List(string variable) =>
            new HashSet<string>((Environment.GetEnvironmentVariable(variable) ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));

        private static void Draw(UnityModManager.ModEntry entry)
        {
            GUILayout.Label("Changes take effect the next time the game starts.");
            foreach (var part in Parts)
            {
                var on = !settings.Off.Contains(part.Id);
                if (GUILayout.Toggle(on, " " + part.Title) == on)
                    continue;
                if (on)
                    settings.Off.Add(part.Id);
                else
                    settings.Off.Remove(part.Id);
            }
        }
    }

    public sealed class Settings : UnityModManager.ModSettings
    {
        [XmlArrayItem("Part")] public List<string> Off = new List<string>();

        public override void Save(UnityModManager.ModEntry entry) => Save(this, entry);
    }
}
