using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using DV;
using DV.Common;
using DV.UI;
using DV.UserManagement;
using DV.UserManagement.Data;
using DV.UserManagement.Storage;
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
    /// Writes a new save snapshot's file on a worker thread. The main thread does everything that touches Unity or
    /// mutable game state (the metadata, the version stamp, the thumbnail's JPEG, creating the file); the worker
    /// serializes the snapshot's private deep copy of the save data, encrypts it, packs the chunks in the stock order
    /// and reopens the file as the snapshot's pack. Any later use of that snapshot's file waits for the worker.
    /// Where the game does away with the save before it on the strength of this one (careers with a single save, and
    /// saving over another), the file is written in place, as the game does. A write that fails is done again in place.
    /// </summary>
    internal static class SnapshotWriter
    {
        private static readonly object Gate = new object();
        private static Task pending;
        private static SaveGameSnapshot pendingSnapshot;
        // Only a new snapshot from GameSession.SaveGame is written in the background; other callers of WriteData
        // (FlushToDisk) expect the file to be complete when it returns.
        private static int creatingSnapshot, overwriting;
        // A snapshot whose write failed, until the main thread has written it, and its picture.
        private static volatile SaveGameSnapshot failed;
        private static byte[] failedThumbnail;
        private static bool again;

        internal static void Install(Harmony harmony)
        {
            var snapshot = typeof(SaveGameSnapshot);
            harmony.Patch(AccessTools.DeclaredMethod(snapshot, nameof(SaveGameSnapshot.WriteData)),
                prefix: new HarmonyMethod(typeof(SnapshotWriter), nameof(WriteData)));
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(GameSession)))
                if (method.Name == nameof(GameSession.SaveGame))
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(SnapshotWriter), nameof(EnterSaveGame)),
                        finalizer: new HarmonyMethod(typeof(SnapshotWriter), nameof(LeaveSaveGame)));
            var waitForThis = new HarmonyMethod(typeof(SnapshotWriter), nameof(WaitForThis));
            // GetFiles is left alone: it only checks that the file exists, which the main thread guarantees before
            // the worker starts, and DoSaveIO calls it right after the write.
            foreach (var name in new[] { "LoadData", "LoadThumbnail", "LoadCustomChunks", "FlushToDisk", "DeleteData", "Dispose" })
                harmony.Patch(AccessTools.DeclaredMethod(snapshot, name), prefix: waitForThis);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(SaveGameManager), nameof(SaveGameManager.MakeSaveBackup)),
                prefix: new HarmonyMethod(typeof(SnapshotWriter), nameof(WaitForBackup)));
            Application.quitting += WaitAll;
        }

        /// <summary>Blocks until any snapshot write in progress has finished.</summary>
        internal static void WaitAll()
        {
            Task task;
            lock (Gate)
                task = pending;
            if (task == null)
                return;
            try
            {
                task.Wait();
            }
            catch (AggregateException)
            {
                // Logged by the worker.
            }
            lock (Gate)
            {
                if (pending == task)
                {
                    pending = null;
                    pendingSnapshot = null;
                }
            }
            WriteFailed();
        }

        /// <summary>
        /// Writes a snapshot whose write failed again, the game's way. If that fails too, takes it out of its session, as
        /// if the save had failed in place (the stock write throws before the session lists it), and says so. Main thread only.
        /// </summary>
        internal static void WriteFailed()
        {
            var snapshot = failed;
            if (snapshot == null || !Main.OnMainThread)
                return;
            failed = null;
            lock (Gate)
            {
                if (ReferenceEquals(pendingSnapshot, snapshot))
                {
                    pending = null;
                    pendingSnapshot = null;
                }
            }
            // Gone from its session since: nobody wants it any more.
            if (!(snapshot.ParentSession is GameSession session) || !session.saves.Contains(snapshot))
                return;
            try
            {
                again = true;
                snapshot.thumbnailData = snapshot.thumbnailData ?? failedThumbnail;
                snapshot.WriteData();
                Debug.Log($"[SaveSmoothing] wrote {snapshot.BasePath} at the second try");
                return;
            }
            catch (Exception e)
            {
                Debug.LogError($"[SaveSmoothing] writing {snapshot.BasePath} failed again: {e}");
            }
            finally
            {
                again = false;
                failedThumbnail = null;
            }
            try
            {
                // The game's own write leaves the file open when it fails.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                session.DeleteSaveGame(snapshot);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SaveSmoothing] removing the failed save {snapshot.BasePath}: {e}");
            }
            try
            {
                // The game thinks it saved: have it offer to save again on the way out, and tell the player.
                var manager = Warmup.LoadedManager();
                if (manager != null)
                    manager.savedProgressGrace = 0;
                SingletonBehaviour<ACanvasController<CanvasController.ElementType>>.Instance.NotificationManager.ShowNotification(
                    "The last save could not be written. Check the free space on your disk and save again.", null, 15f, clearExisting: false, localize: false);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SaveSmoothing] telling of the failed save: {e}");
            }
        }

        private static void EnterSaveGame(ISaveGame overwrite)
        {
            creatingSnapshot++;
            if (overwrite != null)
                overwriting++;
        }

        private static Exception LeaveSaveGame(Exception __exception, ISaveGame overwrite)
        {
            creatingSnapshot--;
            if (overwrite != null)
                overwriting--;
            return __exception;
        }

        private static void WaitForThis(SaveGameSnapshot __instance)
        {
            bool mine;
            lock (Gate)
                mine = pending != null && ReferenceEquals(pendingSnapshot, __instance);
            if (mine)
                WaitAll();
        }

        private static void WaitForBackup(ISaveGame saveGame) => WaitForThis(saveGame as SaveGameSnapshot);

        private static bool WriteData(SaveGameSnapshot __instance)
        {
            if (again || !Main.OnMainThread)
                return true;
            WaitAll();
            if (creatingSnapshot == 0 || overwriting > 0 || Globals.G.GameParams.SingleSaveMode)
                return true;
            var s = __instance;
            if (s.Data == null)
                throw new InvalidOperationException("Save data isn't present");
            var watch = Stopwatch.StartNew();
            byte[] key = (s.ParentSession.Owner as User)?.EncryptionKey;
            var meta = JObject.FromObject(s);
            meta.SetVersion(s.ParentManager.SnapshotMetaVersion);
            var metaChunk = new Paky.InputData(2, meta.ToString());
            s.Data.SetVersion(s.ParentManager.SaveDataVersion);
            byte[] thumbnail = s.thumbnailData;
            if (thumbnail == null && s.Thumbnail != null && s.Thumbnail.isReadable)
                thumbnail = s.Thumbnail.EncodeToJPG();
            var custom = s.customChunks?.ToArray();
            if (s.LoadedPak != null)
            {
                s.LoadedPak.Close();
                s.LoadedPak = null;
            }
            var storage = s.Storage;
            var path = s.BasePath;
            var data = s.Data;
            var stream = storage.OpenFileForWriting(path);
            var mainMs = watch.Elapsed.TotalMilliseconds;
            var task = Task.Run(() =>
            {
                var work = Stopwatch.StartNew();
                try
                {
                    try
                    {
                        var chunks = new List<Paky.InputData>(4 + (custom?.Length ?? 0)) { metaChunk };
                        if (key != null)
                            chunks.Add(new Paky.InputData(1, storage.EncryptData(UserManager.ENCODING.GetBytes(data.ToString(Formatting.None)), key)));
                        else
                            chunks.Add(new Paky.InputData(1, data.ToString()));
                        if (thumbnail != null)
                            chunks.Add(new Paky.InputData(3, thumbnail));
                        if (custom != null)
                            foreach (var chunk in custom)
                                chunks.Add(new Paky.InputData(chunk.Type, chunk.Data));
                        Paky.Pack(chunks, "SAVE", 1, stream);
                    }
                    finally
                    {
                        stream.Close();
                    }
                    s.LoadedPak = new Paky(storage.OpenFileForReading(path), "SAVE", 1);
                    Debug.Log($"[SaveSmoothing] wrote {path} on a worker in {work.Elapsed.TotalMilliseconds:F1} ms " +
                              $"(main thread {mainMs:F1} ms)");
                }
                catch (Exception e)
                {
                    Debug.LogError($"[SaveSmoothing] writing {path} failed: {e}");
                    failedThumbnail = thumbnail;
                    failed = s;
                    throw;
                }
            });
            lock (Gate)
            {
                pending = task;
                pendingSnapshot = s;
            }
            return false;
        }
    }
}
