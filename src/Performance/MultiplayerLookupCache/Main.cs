using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityModManagerNet;

namespace Performance.MultiplayerLookupCache
{
    public static class Main
    {
        private static int lastIndex = -1;
        private static UnityModManager.ModEntry lastEntry;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var harmony = new Harmony("dvperformance.multiplayer-lookup");
            foreach (var type in new[] { "RearrangedS282.MultiplayerSync", "RearrangedS060.S060MultiplayerSync" })
            {
                var owner = AccessTools.TypeByName(type);
                if (owner == null) continue;
                var method = AccessTools.DeclaredMethod(owner, "TryLoadBridge");
                if (method == null) continue;
                harmony.Patch(method, transpiler: new HarmonyMethod(typeof(Main), nameof(ReplaceLookup)));
                entry.Logger.Log("Patched the Multiplayer lookup in " + type);
            }
            return true;
        }

        private static IEnumerable<CodeInstruction> ReplaceLookup(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var original = AccessTools.Method(typeof(UnityModManager), nameof(UnityModManager.FindMod), new[] { typeof(string) });
            var matches = 0;
            for (var i = 1; i < code.Count; i++)
            {
                if (code[i - 1].opcode == OpCodes.Ldstr && Equals(code[i - 1].operand, "Multiplayer") && code[i].Calls(original))
                {
                    code[i].operand = AccessTools.Method(typeof(Main), nameof(FindEntry));
                    matches++;
                }
            }
            if (matches != 1) throw new InvalidOperationException("Expected one Multiplayer lookup in TryLoadBridge.");
            return code;
        }

        private static UnityModManager.ModEntry FindEntry(string id)
        {
            var entries = UnityModManager.modEntries;
            if (lastIndex >= 0 && lastIndex < entries.Count && ReferenceEquals(entries[lastIndex], lastEntry) && lastEntry.Info.Id == id)
                return lastEntry;

            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i].Info.Id != id) continue;
                lastIndex = i;
                lastEntry = entries[i];
                return lastEntry;
            }
            lastIndex = -1;
            lastEntry = null;
            return null;
        }
    }
}
