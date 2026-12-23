using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DV.UserManagement;
using DV.UserManagement.Data;
using DV.UserManagement.Util;
using DV.Utils;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Performance.SaveSmoothing
{
    /// <summary>
    /// The first save of a session costs about twice as much as later ones, mostly in compiling the save code. Once
    /// the world has loaded, this compiles the save path's methods on the main thread a few milliseconds a frame, then
    /// runs the serializer, encryption and JPEG code once on small inputs. Nothing is written and no game state
    /// changes. It stays on the main thread because compiling a method can run a class's static initializer.
    /// </summary>
    internal sealed class Warmup : MonoBehaviour
    {
        private const double FrameBudgetMs = 2.0;
        private const int Depth = 5;
        private const float DelayAfterLoad = 10f;

        private static readonly HashSet<string> Assemblies = new HashSet<string>
        {
            "Assembly-CSharp", "DV.UserManagement", "DV.Common", "DV.Utils", "Newtonsoft.Json", "DV.ThingTypes",
            "DV.RailTrack", "DV.Simulation", "DV.BrakeSystem", "DV.Interaction", "mscorlib", "System", "System.Core",
            "System.Xml",
        };

        private static readonly FieldInfo InstanceField = AccessTools.Field(typeof(SingletonBehaviour<SaveGameManager>), "_instance");

        private void Update() => SnapshotWriter.WriteFailed();

        private IEnumerator Start()
        {
            while (true)
            {
                var manager = LoadedManager();
                if (manager != null)
                {
                    yield return new WaitForSecondsRealtime(DelayAfterLoad);
                    yield return Run(manager);
                    // Again after the next world load, for the save code of mods loaded with it.
                    while (WorldStreamingInit.IsLoaded)
                        yield return new WaitForSecondsRealtime(5f);
                }
                yield return new WaitForSecondsRealtime(2f);
            }
        }

        // The save manager of a loaded world, or null. Read from the singleton's field: its Instance property creates
        // a manager when there is none, which at the menu starts one before the game's preferences exist, and
        // searching the loaded scene for it would stall a frame.
        internal static SaveGameManager LoadedManager()
        {
            if (PlayerManager.PlayerTransform == null || !WorldStreamingInit.IsLoaded)
                return null;
            return InstanceField?.GetValue(null) as SaveGameManager;
        }

        private IEnumerator Run(SaveGameManager manager)
        {
            var total = Stopwatch.StartNew();
            var roots = Roots(manager).Where(m => m != null).ToList();
            var queue = new Queue<(MethodBase method, int depth)>(roots.Select(m => (m, 0)));
            var seen = new HashSet<MethodBase>(roots);
            int compiled = 0, failed = 0, frames = 1;
            double longestSliceMs = 0;
            var slice = Stopwatch.StartNew();
            while (queue.Count > 0)
            {
                if (slice.Elapsed.TotalMilliseconds >= FrameBudgetMs)
                {
                    longestSliceMs = Math.Max(longestSliceMs, slice.Elapsed.TotalMilliseconds);
                    yield return null;
                    frames++;
                    slice.Restart();
                }
                var (method, depth) = queue.Dequeue();
                if (!Compilable(method))
                    continue;
                try
                {
                    method.MethodHandle.GetFunctionPointer();
                    compiled++;
                }
                catch (Exception)
                {
                    failed++;
                    continue;
                }
                if (depth >= Depth)
                    continue;
                foreach (var callee in Callees(method))
                    if (seen.Add(callee))
                        queue.Enqueue((callee, depth + 1));
            }
            longestSliceMs = Math.Max(longestSliceMs, slice.Elapsed.TotalMilliseconds);
            yield return null;
            var exercise = Stopwatch.StartNew();
            Exercise(manager);
            Debug.Log($"[SaveSmoothing] warm-up compiled {compiled} methods ({failed} skipped) over {frames} frames, " +
                      $"longest slice {longestSliceMs:F1} ms; serializer pass {exercise.Elapsed.TotalMilliseconds:F1} ms; " +
                      $"{total.Elapsed.TotalSeconds:F1} s in all");
        }

        private static IEnumerable<MethodBase> Roots(SaveGameManager manager)
        {
            var save = typeof(SaveGameManager);
            foreach (var name in new[] { "Save", "UpdateInternalData", "DoSaveIO", "GetThumbnail", "CaptureScreenshot" })
                yield return AccessTools.DeclaredMethod(save, name);
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(GameSession)))
                if (m.Name == "SaveGame" || m.Name == "Save" || m.Name == "TrimSaves" || m.Name == "DeleteSaveGame")
                    yield return m;
            foreach (var c in AccessTools.GetDeclaredConstructors(typeof(SaveGameSnapshot)))
                yield return c;
            yield return AccessTools.DeclaredMethod(typeof(SaveGameSnapshot), "DeleteData");
            yield return AccessTools.DeclaredMethod(typeof(DV.UserManagement.Util.DataProtection), "EncryptBytes");
            yield return AccessTools.DeclaredMethod(typeof(DV.UserManagement.Storage.Paky), "Pack");
            // The handlers mods add to the save, and the stock code it runs through them.
            foreach (var field in new[] { "OnInternalDataUpdate", "AboutToSave" })
                if (AccessTools.Field(save, field)?.GetValue(manager) is Delegate handlers)
                    foreach (var handler in handlers.GetInvocationList())
                        yield return handler.Method;
        }

        private static bool Compilable(MethodBase m)
        {
            if (m.IsAbstract || m.ContainsGenericParameters || m.DeclaringType == null || m.DeclaringType.ContainsGenericParameters)
                return false;
            if (m.IsConstructor && m.IsStatic)
                return false;
            var flags = m.GetMethodImplementationFlags();
            if ((flags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0 || (m.Attributes & MethodAttributes.PinvokeImpl) != 0)
                return false;
            return true;
        }

        private static IEnumerable<MethodBase> Callees(MethodBase method)
        {
            List<KeyValuePair<OpCode, object>> body;
            try
            {
                body = PatchProcessor.ReadMethodBody(method).ToList();
            }
            catch (Exception)
            {
                yield break;
            }
            foreach (var pair in body)
            {
                if (pair.Value is MethodBase callee && callee.DeclaringType != null &&
                    Assemblies.Contains(callee.DeclaringType.Assembly.GetName().Name) || pair.Value is MethodBase handler &&
                    handler.DeclaringType != null && IsModAssembly(handler.DeclaringType.Assembly))
                    yield return (MethodBase)pair.Value;
            }
        }

        private static readonly Dictionary<Assembly, bool> ModAssemblies = new Dictionary<Assembly, bool>();

        // Mods' own code reached from a save handler (their assemblies load from the Mods folder).
        private static bool IsModAssembly(Assembly assembly)
        {
            if (!ModAssemblies.TryGetValue(assembly, out var isMod))
            {
                string location;
                try
                {
                    location = assembly.Location ?? "";
                }
                catch (Exception)
                {
                    location = "";
                }
                isMod = location.Replace('\\', '/').Contains("/Mods/") && assembly != typeof(Warmup).Assembly;
                ModAssemblies[assembly] = isMod;
            }
            return isMod;
        }

        // Runs the serialization, encryption and image code once on small inputs, so their first use in a save is
        // warm. Each step is independent; a failure skips only that step.
        private static void Exercise(SaveGameManager manager)
        {
            Try(() =>
            {
                var session = SingletonBehaviour<UserManager>.Instance?.CurrentUser?.CurrentSession;
                if (session?.LatestSave is SaveGameSnapshot latest)
                    JObject.FromObject(latest).ToString();
                if (session != null)
                    JObject.FromObject(session).ToString();
            });
            Try(() =>
            {
                var data = manager.data?.GetJsonObject();
                if (data == null)
                    return;
                // A small sample of each kind of value the save holds, cloned and written as the save does.
                var sample = new JObject();
                foreach (var property in data.Properties().Take(64))
                    sample[property.Name] = property.Value is JContainer container && container.Count > 0
                        ? FirstOf(container)
                        : property.Value.DeepClone();
                var text = sample.DeepClone().ToString(Formatting.None);
                DV.UserManagement.Util.DataProtection.EncryptBytes(UserManager.ENCODING.GetBytes(text), new byte[32]);
                sample.ToString();
            });
            Try(() =>
            {
                var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false);
                texture.EncodeToJPG();
                Destroy(texture);
            });
        }

        // The container's first entry alone, without cloning the rest.
        private static JToken FirstOf(JContainer container)
        {
            var first = container.First;
            if (container is JObject)
                return new JObject(((JProperty)first).DeepClone());
            if (container is JArray)
                return new JArray(first.DeepClone());
            return container.DeepClone();
        }

        private static void Try(Action step)
        {
            try
            {
                step();
            }
            catch (Exception e)
            {
                Main.Log.Warning($"warm-up step skipped: {e.Message}");
            }
        }
    }
}
