using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance.SaveSmoothing
{
    public static class Main
    {
        internal static UnityModManager.ModEntry.ModLogger Log;
        internal static int MainThread;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            Log = entry.Logger;
            MainThread = Thread.CurrentThread.ManagedThreadId;
            var harmony = new Harmony("dvperformance.save-smoothing");
            SnapshotWriter.Install(harmony);
            SeasonSettingsWriter.Install(harmony);
            var host = new GameObject("Save Smoothing");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<Warmup>();
            return true;
        }

        internal static bool OnMainThread => Thread.CurrentThread.ManagedThreadId == MainThread;
    }
}
