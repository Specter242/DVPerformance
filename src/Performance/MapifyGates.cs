using System;
using System.Reflection;
using HarmonyLib;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Mapify puts a switch into every script of the game, some hundreds of them, so it can hold them still while it takes
    /// the stock map apart for a custom one. That takes 4 s of each start, and every script then asks the switch every
    /// frame. This puts them in only when Mapify first throws the switch; on the stock map, that's never.
    /// </summary>
    internal static class MapifyGates
    {
        private static UnityModManager.ModEntry entry;
        private static bool wanted;

        // Before Mapify is loaded: its own start is what this changes.
        public static bool Load(UnityModManager.ModEntry mod)
        {
            entry = mod;
            AppDomain.CurrentDomain.AssemblyLoad += OnLoaded;
            return true;
        }

        private static void OnLoaded(object sender, AssemblyLoadEventArgs loaded)
        {
            if (loaded.LoadedAssembly.GetName().Name != "Mapify")
                return;
            AppDomain.CurrentDomain.AssemblyLoad -= OnLoaded;
            try
            {
                var type = loaded.LoadedAssembly.GetType("Mapify.Patches.MonoBehaviourDisablerPatch", true);
                var install = AccessTools.DeclaredMethod(type, "Install", Type.EmptyTypes);
                var disable = AccessTools.DeclaredMethod(type, "DisableAll", Type.EmptyTypes);
                if (install == null || disable == null)
                {
                    entry.Logger.Log("mapify-gates: not the Mapify this was written for; left as it is");
                    return;
                }
                var harmony = new Harmony("dvperformance.mapify-gates");
                harmony.Patch(disable, prefix: new HarmonyMethod(typeof(MapifyGates), nameof(Want)));
                harmony.Patch(install, prefix: new HarmonyMethod(typeof(MapifyGates), nameof(IsWanted)));
            }
            catch (Exception e)
            {
                entry.Logger.LogException("mapify-gates failed; Mapify is left as it is", e);
            }
        }

        // DisableAll puts in what isn't yet before it throws the switch.
        private static void Want() => wanted = true;

        private static bool IsWanted() => wanted;
    }
}
