using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Most mods ship their asset bundles packed with LZMA, which Unity has to unpack whole, on one thread, each time the
    /// game starts: about 45 s for a dozen locomotives. This has Unity repack each one with LZ4, once, in the background,
    /// into this mod's cache folder, and opens the copy from the next start on. What is in the bundle is the same. The
    /// mods' own files are only read, and a bundle that has changed since is opened as it is and repacked.
    /// </summary>
    internal static class BundleCache
    {
        // Not worth a second copy below this.
        private const long Smallest = 2 << 20;
        // Room left free on the disk after a copy.
        private const long Spare = 10L << 30;

        private static UnityModManager.ModEntry entry;
        private static string folder;
        // Copies by original, and originals waiting to be copied.
        private static readonly Dictionary<string, string> Copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> Waiting = new List<string>();
        private static bool opening;

        public static bool Load(UnityModManager.ModEntry mod)
        {
            entry = mod;
            // The bench keeps it outside the mods it lays out afresh for each run.
            folder = Path.GetFullPath(Environment.GetEnvironmentVariable("DVPERF_CACHE") ?? Path.Combine(mod.Path, "cache"));
            Directory.CreateDirectory(folder);
            foreach (var file in Directory.GetFiles(folder, "*.part"))
                File.Delete(file);
            foreach (var note in Directory.GetFiles(folder, "*.txt"))
                Check(note);

            var harmony = new Harmony("dvperformance.bundle-cache");
            foreach (var types in new[] { new[] { typeof(string) }, new[] { typeof(string), typeof(uint) }, new[] { typeof(string), typeof(uint), typeof(ulong) } })
            {
                harmony.Patch(AccessTools.DeclaredMethod(typeof(AssetBundle), nameof(AssetBundle.LoadFromFile), types),
                    prefix: new HarmonyMethod(typeof(BundleCache), types.Length == 3 ? nameof(OpenAt) : nameof(Open)) { priority = Priority.Last });
                harmony.Patch(AccessTools.DeclaredMethod(typeof(AssetBundle), nameof(AssetBundle.LoadFromFileAsync), types),
                    prefix: new HarmonyMethod(typeof(BundleCache), types.Length == 3 ? nameof(UseAt) : nameof(Use)) { priority = Priority.Last });
            }
            mod.Logger.Log($"bundle-cache: {Copies.Count} bundles repacked before");
            return true;
        }

        /// <summary>Starts repacking what was opened packed, once every mod is loaded.</summary>
        public static void Begin()
        {
            if (folder == null)
                return;
            var runner = new GameObject("DVPerformance bundle cache");
            UnityEngine.Object.DontDestroyOnLoad(runner);
            runner.AddComponent<Runner>().StartCoroutine(Repack());
        }

        private sealed class Runner : MonoBehaviour
        {
        }

        // A note beside each copy: the original, its size and when it was written.
        private static void Check(string note)
        {
            var copy = Path.ChangeExtension(note, ".lz4");
            try
            {
                var lines = File.ReadAllLines(note);
                var original = new FileInfo(lines[0]);
                // The copy's own size, last: one cut short by a power cut is not opened.
                if (lines.Length == 3 && original.Exists && lines[1] == Stamp(original) && new FileInfo(copy).Length.ToString() == lines[2])
                {
                    Copies[lines[0]] = copy;
                    return;
                }
            }
            catch (Exception e)
            {
                entry.Logger.Log($"bundle-cache: dropping {Path.GetFileName(copy)}: {e.Message}");
            }
            Drop(copy);
        }

        private static string Stamp(FileInfo file) => file.Length + " " + file.LastWriteTimeUtc.Ticks;

        private static void Drop(string copy)
        {
            File.Delete(Path.ChangeExtension(copy, ".txt"));
            File.Delete(copy);
        }

        private static void Use(ref string path) => path = Find(path);

        private static void UseAt(ref string path, ulong offset)
        {
            if (offset == 0)
                path = Find(path);
        }

        private static bool Open(string path, ref AssetBundle __result, bool __runOriginal) => !__runOriginal || OpenCopy(path, ref __result);

        private static bool OpenAt(string path, ulong offset, ref AssetBundle __result, bool __runOriginal) =>
            !__runOriginal || offset != 0 || OpenCopy(path, ref __result);

        // Opens the copy in the original's place. One that doesn't open is dropped, and the original opened.
        private static bool OpenCopy(string path, ref AssetBundle result)
        {
            if (opening)
                return true;
            var copy = Find(path);
            if (copy == path)
                return true;
            opening = true;
            try
            {
                result = AssetBundle.LoadFromFile(copy);
                if (result != null)
                    return false;
                // Nothing opens a bundle that is open already, so only the original opening tells that the copy is bad.
                result = AssetBundle.LoadFromFile(path);
                if (result == null)
                    return false;
            }
            finally
            {
                opening = false;
            }
            entry.Logger.Log($"bundle-cache: the copy of {path} did not open; making it again");
            var full = Path.GetFullPath(path);
            Copies.Remove(full);
            Drop(copy);
            Waiting.Add(full);
            return false;
        }

        private static string Find(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || opening)
                    return path;
                var full = Path.GetFullPath(path);
                if (Copies.TryGetValue(full, out var copy))
                    return copy;
                if (!Waiting.Contains(full) && Packed(full))
                    Waiting.Add(full);
            }
            catch (Exception e)
            {
                entry.Logger.Log($"bundle-cache: leaving {path} alone: {e.Message}");
            }
            return path;
        }

        // Whether a file is an asset bundle packed as one LZMA stream.
        private static bool Packed(string path)
        {
            using (var file = File.OpenRead(path))
            {
                if (file.Length < Smallest)
                    return false;
                var head = new byte[128];
                var got = file.Read(head, 0, head.Length);
                if (got < head.Length || Encoding.ASCII.GetString(head, 0, 8) != "UnityFS\0")
                    return false;
                var at = 8;
                var version = Big(head, ref at);
                at = Array.IndexOf(head, (byte)0, at) + 1;
                at = Array.IndexOf(head, (byte)0, at) + 1;
                at += 8;
                var packed = (int)Big(head, ref at);
                var size = (int)Big(head, ref at);
                var flags = Big(head, ref at);
                var how = flags & 63;
                // Only Unity's LZMA bundles have their table of contents in LZMA.
                if (how == 1)
                    return true;
                // One stream has one block in its table; an LZ4 bundle one for every 128 KB.
                if (how != 2 && how != 3 || packed > 1 << 16 || size > 1 << 16)
                    return false;
                if (version >= 7)
                    at = (at + 15) & ~15;
                file.Position = (flags & 0x80) != 0 ? file.Length - packed : at;
                var table = new byte[packed];
                if (file.Read(table, 0, packed) != packed)
                    return false;
                // A hash (16), the number of blocks (4), then each block's sizes (8) and flags (2).
                var start = Unpack(table, 30);
                return start != null && start[16] == 0 && start[17] == 0 && start[18] == 0 && start[19] == 1 && (start[29] & 63) == 1;
            }
        }

        private static uint Big(byte[] b, ref int at)
        {
            var v = (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);
            at += 4;
            return v;
        }

        // The first bytes of an LZ4 block.
        private static byte[] Unpack(byte[] from, int wanted)
        {
            var to = new List<byte>();
            var i = 0;
            while (i < from.Length && to.Count < wanted)
            {
                var token = from[i++];
                var n = token >> 4;
                if (n == 15)
                    do n += from[i]; while (from[i++] == 255);
                for (var end = i + n; i < end;)
                    to.Add(from[i++]);
                if (i >= from.Length)
                    break;
                var back = from[i] | from[i + 1] << 8;
                i += 2;
                n = token & 15;
                if (n == 15)
                    do n += from[i]; while (from[i++] == 255);
                for (n += 4; n > 0; n--)
                    to.Add(to[to.Count - back]);
            }
            return to.Count >= wanted ? to.ToArray() : null;
        }

        private static IEnumerator Repack()
        {
            var done = 0;
            for (var i = 0;; i++)
            {
                while (i >= Waiting.Count)
                    yield return new WaitForSecondsRealtime(5f);
                var original = Waiting[i];
                string stamp, copy;
                try
                {
                    var file = new FileInfo(original);
                    if (new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace < file.Length * 4 + Spare)
                    {
                        entry.Logger.Log("bundle-cache: too little room on the disk; the rest stay packed");
                        yield break;
                    }
                    stamp = Stamp(file);
                    copy = Path.Combine(folder, Name(original));
                }
                catch (Exception e)
                {
                    entry.Logger.Log($"bundle-cache: leaving {original} packed: {e.Message}");
                    continue;
                }
                var started = Time.realtimeSinceStartup;
                var part = copy + ".part";
                var job = AssetBundle.RecompressAssetBundleAsync(original, part, BuildCompression.LZ4Runtime, 0u, ThreadPriority.Low);
                yield return job;
                try
                {
                    if (!job.success)
                        throw new IOException(job.humanReadableResult);
                    if (Stamp(new FileInfo(original)) != stamp)
                        throw new IOException("it changed meanwhile");
                    File.Delete(copy);
                    File.Move(part, copy);
                    // All of it on the disk before the note that says so.
                    using (var written = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite))
                        written.Flush(true);
                    File.WriteAllLines(Path.ChangeExtension(copy, ".txt"), new[] { original, stamp, new FileInfo(copy).Length.ToString() });
                    done++;
                    entry.Logger.Log($"bundle-cache: repacked {original} ({new FileInfo(copy).Length >> 20} MB, {Time.realtimeSinceStartup - started:0} s); {done} done");
                }
                catch (Exception e)
                {
                    entry.Logger.Log($"bundle-cache: leaving {original} packed: {e.Message}");
                    File.Delete(part);
                }
            }
        }

        // Its folder's and its own name, to be told by, and a hash of the whole path.
        private static string Name(string path)
        {
            string hash;
            using (var md5 = MD5.Create())
                hash = string.Concat(md5.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant())).Take(4).Select(b => b.ToString("x2")));
            var name = Path.GetFileName(Path.GetDirectoryName(path)) + "-" + Path.GetFileNameWithoutExtension(path);
            return string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '-')) + "-" + hash + ".lz4";
        }
    }
}
