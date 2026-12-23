using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance.GuiLayoutOff
{
    /// <summary>
    /// Unity runs a layout pass, which allocates, for every enabled script with an OnGUI, every frame. These scripts
    /// never use it. Each is checked again at load: one that now reaches GUILayout or a GUI window is left alone.
    /// </summary>
    public static class Main
    {
        private const int Depth = 5;

        private static readonly string[] Scripts =
        {
            "DV.Audio.EnvironmentSoundSystem",
            "DV.WorldTools.BiomeProvider",
            "DV.WeatherSystem.WeatherDriver",
            "RealisticBrakes.AirOverlay",
            "RealisticBrakes.BrokenLaunchWarning",
            "RealisticBrakes.Notice",
        };

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var harmony = new Harmony("dvperformance.gui-layout");
            var prefix = new HarmonyMethod(typeof(Main), nameof(TurnOff));
            var patched = 0;
            foreach (var name in Scripts)
            {
                var type = AccessTools.TypeByName(name);
                var method = type == null ? null : AccessTools.DeclaredMethod(type, "OnGUI", Type.EmptyTypes);
                if (method == null)
                {
                    entry.Logger.Log($"{name}: not present");
                    continue;
                }
                if (UsesLayout(method, new HashSet<MethodBase>(), 0, out var reason))
                {
                    entry.Logger.Warning($"{name}: left alone, it reaches {reason}");
                    continue;
                }
                harmony.Patch(method, prefix: prefix);
                patched++;
            }
            entry.Logger.Log($"layout pass off for {patched} of {Scripts.Length} scripts");
            return true;
        }

        private static void TurnOff(MonoBehaviour __instance)
        {
            if (__instance.useGUILayout)
                __instance.useGUILayout = false;
        }

        private static bool UsesLayout(MethodBase method, HashSet<MethodBase> seen, int depth, out string reason)
        {
            reason = null;
            if (!seen.Add(method) || method.IsAbstract || method.GetMethodBody() == null)
                return false;
            foreach (var instruction in PatchProcessor.ReadMethodBody(method))
            {
                if (!(instruction.Value is MethodBase callee) || callee.DeclaringType == null)
                    continue;
                var type = callee.DeclaringType;
                if (type == typeof(GUILayout) || type == typeof(GUILayoutUtility) ||
                    type == typeof(GUI) && (callee.Name == "Window" || callee.Name == "ModalWindow"))
                {
                    reason = $"{type.Name}.{callee.Name}";
                    return true;
                }
                if (typeof(Delegate).IsAssignableFrom(type) && callee.Name == "Invoke")
                {
                    reason = $"a delegate in {method.Name}";
                    return true;
                }
                if (depth < Depth && type.Assembly != typeof(GUI).Assembly && type.Assembly != typeof(object).Assembly &&
                    !callee.ContainsGenericParameters && !type.ContainsGenericParameters &&
                    UsesLayout(callee, seen, depth + 1, out reason))
                    return true;
            }
            return false;
        }
    }
}
