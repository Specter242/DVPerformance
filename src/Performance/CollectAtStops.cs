using System;
using DV;
using DV.Utils;
using UnityEngine;
using UnityEngine.Scripting;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Every couple of minutes the game stops for about 50 ms to clear away memory no longer used. This holds that back
    /// while the player's train moves, and has it done when the train stands or the game is paused. It is only put off so
    /// far: once enough has gathered, the game does it as ever.
    /// </summary>
    internal static class CollectAtStops
    {
        // Moving above, standing below, m/s.
        private const float Moving = 0.15f, Standing = 0.05f;
        // Standing this long before anything is cleared, s, and no less than this is worth it.
        private const float Settle = 1f;
        private const long Worth = 48L << 20;
        // Time a frame for clearing at a stop, ns. The last step takes what it takes.
        private const ulong Slice = 2_000_000;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            if (!GarbageCollector.isIncremental || GarbageCollector.GCMode != GarbageCollector.Mode.Enabled)
                return false;
            var host = new GameObject("DVPerformance memory");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<Keeper>();
            return true;
        }

        private sealed class Keeper : MonoBehaviour
        {
            // How much may gather, by how much memory the computer has: 512 MB with 32 GB, 1 GB at most.
            private readonly long most = Math.Min(1024L, Math.Max(192L, SystemInfo.systemMemorySize / 64L)) << 20;
            private bool held;
            private int collections = -1;
            private long after;
            private float stood;
            private bool pausedDone;

            private void Awake() => useGUILayout = false;

            private void Hold(bool on)
            {
                if (held == on)
                    return;
                // Someone else's: leave it.
                if (on && GarbageCollector.GCMode != GarbageCollector.Mode.Enabled)
                    return;
                held = on;
                GarbageCollector.GCMode = on ? GarbageCollector.Mode.Disabled : GarbageCollector.Mode.Enabled;
            }

            private void Update()
            {
                var now = GC.CollectionCount(0);
                var used = GC.GetTotalMemory(false);
                if (now != collections)
                {
                    collections = now;
                    after = used;
                }
                after = Math.Min(after, used);
                var gathered = used - after;
                if (!WorldStreamingInit.IsLoaded || LoadingScreenManager.IsLoading || UnloadWatcher.isUnloading || UnloadWatcher.isQuitting)
                {
                    Hold(false);
                    stood = 0f;
                    return;
                }
                if (Time.timeScale <= 0f)
                {
                    Hold(false);
                    // Nothing moves: at once.
                    if (!pausedDone && gathered >= Worth)
                        GC.Collect();
                    pausedDone = true;
                    return;
                }
                pausedDone = false;
                var car = PlayerManager.Car;
                var speed = car == null ? 0f : car.GetAbsSpeed();
                if (car != null && speed > Moving)
                {
                    stood = 0f;
                    Hold(gathered < most);
                }
                else if (car == null)
                {
                    stood = 0f;
                    Hold(false);
                }
                else if (speed < Standing)
                {
                    Hold(false);
                    stood += Time.unscaledDeltaTime;
                    if (stood >= Settle && gathered >= Worth)
                        GarbageCollector.CollectIncremental(Slice);
                }
                else if (!(gathered < most))
                    // Crawling, between the two.
                    Hold(false);
            }

            private void OnDisable() => Hold(false);

            private void OnApplicationQuit() => Hold(false);
        }
    }
}
