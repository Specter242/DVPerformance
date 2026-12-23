using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Xml.Serialization;
using HarmonyLib;
using UnityModManagerNet;

namespace Performance.SaveSmoothing
{
    /// <summary>
    /// Dynamic Seasons saves its settings on every game save through Unity Mod Manager, which builds a new
    /// XmlSerializer for each call. This writes the same XML with one serializer, built on a
    /// worker thread at startup.
    /// </summary>
    internal static class SeasonSettingsWriter
    {
        private static Task<XmlSerializer> serializer;
        private static MethodInfo clamp;

        internal static void Install(Harmony harmony)
        {
            var settings = AccessTools.TypeByName("DVSeasons.Mod.SeasonModSettings");
            var save = settings == null ? null : AccessTools.DeclaredMethod(settings, "Save", new[] { typeof(UnityModManager.ModEntry) });
            clamp = settings == null ? null : AccessTools.DeclaredMethod(settings, "Clamp", Type.EmptyTypes);
            if (save == null || clamp == null)
            {
                Main.Log.Log("Dynamic Seasons settings not found; its settings save is unchanged");
                return;
            }
            serializer = Task.Run(() => new XmlSerializer(settings, (XmlAttributeOverrides)null));
            harmony.Patch(save, prefix: new HarmonyMethod(typeof(SeasonSettingsWriter), nameof(Save)));
        }

        // Mirrors SeasonModSettings.Save (Clamp, then UnityModManager.ModSettings.Save<T>(this, entry)).
        private static bool Save(UnityModManager.ModSettings __instance, UnityModManager.ModEntry __0)
        {
            XmlSerializer writer;
            try
            {
                writer = serializer.Result;
            }
            catch (Exception e)
            {
                Main.Log.Error($"Couldn't build the Dynamic Seasons settings serializer; using the stock save: {e}");
                return true;
            }
            clamp.Invoke(__instance, null);
            var path = __instance.GetPath(__0);
            try
            {
                using (var stream = new StreamWriter(path))
                    writer.Serialize(stream, __instance);
            }
            catch (Exception e)
            {
                __0.Logger.Error("Can't save " + path + ".");
                __0.Logger.LogException(e);
            }
            return false;
        }
    }
}
