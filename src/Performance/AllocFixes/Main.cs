using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using DV.LocoRestoration;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance.AllocFixes
{
    /// <summary>
    /// Eliminates top remaining per-frame managed heap allocations found by
    /// driving allocation profiles:
    /// 1. UnityModManager 0.32.4 UI.Update hoisted closure (40+ allocs/frame even when closed).
    /// 2. LocoRestorationController.GetForTrainCar LINQ closure (called every frame by DvMod.LeakDown).
    /// 3. ZCouplers 2.4.2 CouplerBreaker.FixedUpdate / CheckSplit LINQ & hoisted debug-log closures.
    /// 4. SnowPlows PlowDriver.OnGUI unnecessary IMGUI layout pass.
    ///
    /// Whole-body replacements are version-pinned and fail open on any other version.
    /// </summary>
    public static class Main
    {
        private static readonly Version SupportedUmmVersion = new Version(0, 32, 4, 0);
        private const string SupportedZCouplersVersion = "2.4.2";

        private static Harmony harmony;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            harmony = new Harmony("dvperformance.allocations");

            PatchUmmUpdate(entry);
            PatchLocoRestoration(entry);
            PatchZCouplers(entry);
            PatchSnowPlowsGui(entry);

            return true;
        }

        // --- 1. UnityModManager 0.32.4 UI.Update ---
        private static AccessTools.FieldRef<UnityModManager.UI, bool> ummOpenedRef;
        private static AccessTools.FieldRef<UnityModManager.UI, string> ummModFilterRef;
        private static Func<UnityModManager.Param> ummGetParams;
        private static Action<UnityModManager.UI, int> ummSetShowModSettings;
        private static Func<UnityModManager.UI, int> ummGetShowModSettings;
        private static Action<UnityModManager.UI> ummToggleWindowNoArg;
        private static Action<UnityModManager.UI, bool> ummToggleWindowArg;
        private static Action ummBindKeyboard;

        private static void PatchUmmUpdate(UnityModManager.ModEntry entry)
        {
            try
            {
                if (UnityModManager.version != SupportedUmmVersion)
                {
                    entry.Logger.Warning($"UMM version is {UnityModManager.version}, expected {SupportedUmmVersion}; skipping UI.Update patch");
                    return;
                }

                var uiType = typeof(UnityModManager.UI);
                var update = AccessTools.DeclaredMethod(uiType, "Update", Type.EmptyTypes);
                var toggleNoArg = AccessTools.DeclaredMethod(uiType, "ToggleWindow", Type.EmptyTypes);
                var toggleArg = AccessTools.DeclaredMethod(uiType, "ToggleWindow", new[] { typeof(bool) });
                var showProp = AccessTools.Property(uiType, "ShowModSettings");
                var paramsProp = AccessTools.Property(typeof(UnityModManager), "Params");
                var bindKb = AccessTools.DeclaredMethod(typeof(KeyBinding), "BindKeyboard", Type.EmptyTypes);

                if (update == null || toggleNoArg == null || toggleArg == null ||
                    showProp?.GetMethod == null || showProp.SetMethod == null ||
                    paramsProp?.GetMethod == null || bindKb == null)
                {
                    entry.Logger.Warning("UMM UI.Update signatures differ; skipping UMM patch");
                    return;
                }

                ummOpenedRef = AccessTools.FieldRefAccess<UnityModManager.UI, bool>("mOpened");
                ummModFilterRef = AccessTools.FieldRefAccess<UnityModManager.UI, string>("mModFilter");
                ummGetParams = (Func<UnityModManager.Param>)Delegate.CreateDelegate(typeof(Func<UnityModManager.Param>), paramsProp.GetMethod);
                ummGetShowModSettings = (Func<UnityModManager.UI, int>)Delegate.CreateDelegate(typeof(Func<UnityModManager.UI, int>), showProp.GetMethod);
                ummSetShowModSettings = (Action<UnityModManager.UI, int>)Delegate.CreateDelegate(typeof(Action<UnityModManager.UI, int>), showProp.SetMethod);
                ummToggleWindowNoArg = (Action<UnityModManager.UI>)Delegate.CreateDelegate(typeof(Action<UnityModManager.UI>), toggleNoArg);
                ummToggleWindowArg = (Action<UnityModManager.UI, bool>)Delegate.CreateDelegate(typeof(Action<UnityModManager.UI, bool>), toggleArg);
                ummBindKeyboard = (Action)Delegate.CreateDelegate(typeof(Action), bindKb);

                harmony.Patch(update, prefix: new HarmonyMethod(typeof(Main), nameof(UmmUpdatePrefix)));
                entry.Logger.Log("patched UnityModManager.UI.Update (0.32.4 zero-alloc hotkey loop)");
            }
            catch (Exception e)
            {
                entry.Logger.LogException("Failed to patch UnityModManager.UI.Update", e);
            }
        }

        private static bool UmmUpdatePrefix(UnityModManager.UI __instance)
        {
            if (__instance.Opened)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            try
            {
                ummBindKeyboard();
            }
            catch (Exception e)
            {
                UnityModManager.Logger.LogException("BindKeyboard", e);
            }

            var entries = UnityModManager.modEntries;
            var deltaTime = Time.deltaTime;
            for (var i = 0; i < entries.Count; i++)
            {
                var modEntry = entries[i];
                if (modEntry.Active && modEntry.OnUpdate != null)
                {
                    try
                    {
                        modEntry.OnUpdate(modEntry, deltaTime);
                    }
                    catch (Exception e2)
                    {
                        modEntry.Logger.LogException("OnUpdate", e2);
                    }
                }
            }

            var p = ummGetParams();
            if (p.Hotkey.Up() || UnityModManager.Param.DefaultHotkey.Up())
            {
                ummToggleWindowNoArg(__instance);
            }
            if (ummOpenedRef(__instance) && UnityModManager.Param.EscapeHotkey.Up())
            {
                ummToggleWindowNoArg(__instance);
            }

            for (var i = 0; i < entries.Count; i++)
            {
                var mod = entries[i];
                if (!mod.Active || !mod.Hotkey.Up())
                    continue;

                if (__instance.tabId == 0 && ummOpenedRef(__instance) && ummModFilterRef(__instance) == mod.Info.DisplayName)
                {
                    ummToggleWindowArg(__instance, false);
                    break;
                }

                __instance.tabId = 0;
                ummModFilterRef(__instance) = mod.Info.DisplayName;
                ummToggleWindowArg(__instance, true);
                var num = FindModIndexById(entries, mod.Info.Id);
                if (num >= 0 && ummGetShowModSettings(__instance) != num)
                {
                    ummSetShowModSettings(__instance, num);
                }
                break;
            }

            return false;
        }

        private static int FindModIndexById(List<UnityModManager.ModEntry> entries, string id)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i].Info.Id == id)
                    return i;
            }
            return -1;
        }

        // --- 2. LocoRestorationController.GetForTrainCar ---
        private static AccessTools.FieldRef<LocoRestorationController, TrainCar> locoFieldRef;
        private static AccessTools.FieldRef<LocoRestorationController, TrainCar> secondCarFieldRef;

        private static void PatchLocoRestoration(UnityModManager.ModEntry entry)
        {
            try
            {
                var method = AccessTools.DeclaredMethod(typeof(LocoRestorationController), nameof(LocoRestorationController.GetForTrainCar), new[] { typeof(TrainCar) });
                if (method == null)
                {
                    entry.Logger.Warning("LocoRestorationController.GetForTrainCar not found; skipping");
                    return;
                }
                locoFieldRef = AccessTools.FieldRefAccess<LocoRestorationController, TrainCar>("loco");
                secondCarFieldRef = AccessTools.FieldRefAccess<LocoRestorationController, TrainCar>("secondCar");
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(Main), nameof(GetForTrainCarPrefix)));
                entry.Logger.Log("patched LocoRestorationController.GetForTrainCar (zero-alloc loop)");
            }
            catch (Exception e)
            {
                entry.Logger.LogException("Failed to patch LocoRestorationController.GetForTrainCar", e);
            }
        }

        private static bool GetForTrainCarPrefix(TrainCar car, ref LocoRestorationController __result)
        {
            var list = LocoRestorationController.allLocoRestorationControllers;
            for (var i = 0; i < list.Count; i++)
            {
                var c = list[i];
                if (locoFieldRef(c) == car || secondCarFieldRef(c) == car)
                {
                    __result = c;
                    return false;
                }
            }
            __result = null;
            return false;
        }

        // --- 3. ZCouplers 2.4.2 CouplerBreaker.FixedUpdate ---
        // The official Windows release and the original Linux build differ in
        // caller paths passed to DebugLog. Never mix methods from different builds.
        private static bool KnownBreaker(string update, string split) =>
            (update == "bc5d3e5f91c5ea29ec804d9b9957768e9425d387ba342f41af8cc671b77de552" &&
             split == "65d17a37033c99390705bc8ec687a972958c1e9aea9249ad1b26c43d70f30e2f") ||
            (update == "0c53cf37696abc01ec2b795930bbe2dbf01a8fd16a80c95d88a7222daa164b84" &&
             split == "50bc1eccb50a06f2eb59cab8b7748eeebc3ad082014c30c66c315689cbbe41d8");

        private const float ZcMaxLateralOffset = 1.5f;
        private const float ZcMaxYawDegrees = 45f;
        private const int ZcSplitFramesToBreak = 10;

        private static void PatchZCouplers(UnityModManager.ModEntry entry)
        {
            try
            {
                var zcMod = UnityModManager.FindMod("ZCouplers");
                if (zcMod == null || !zcMod.Active)
                {
                    entry.Logger.Log("ZCouplers not active; skipping CouplerBreaker patch");
                    return;
                }
                if (zcMod.Info?.Version != SupportedZCouplersVersion)
                {
                    entry.Logger.Warning($"ZCouplers version is {zcMod.Info?.Version}, expected {SupportedZCouplersVersion}; skipping CouplerBreaker patch");
                    return;
                }

                var breakerType = AccessTools.TypeByName("DvMod.ZCouplers.Physics.CouplerBreaker");
                var mainType = AccessTools.TypeByName("DvMod.ZCouplers.Core.Main");
                var settingsType = AccessTools.TypeByName("DvMod.ZCouplers.Core.Settings");
                var cleanupType = AccessTools.TypeByName("DvMod.ZCouplers.Core.Utils.RecouplingPrevention");

                if (breakerType == null || mainType == null || settingsType == null || cleanupType == null ||
                    !typeof(MonoBehaviour).IsAssignableFrom(breakerType))
                {
                    entry.Logger.Warning("ZCouplers types differ; skipping CouplerBreaker patch");
                    return;
                }

                var fixedUpdate = AccessTools.DeclaredMethod(breakerType, "FixedUpdate", Type.EmptyTypes);
                var checkSplit = AccessTools.DeclaredMethod(breakerType, "CheckSplit", new[] { typeof(Coupler) });
                var jointF = AccessTools.Field(breakerType, "joint");
                var stressF = AccessTools.Field(breakerType, "jointStress");
                var recentF = AccessTools.Field(breakerType, "recentStress");
                var chanceF = AccessTools.Field(breakerType, "PerFrameBreakChance");
                var splitF = AccessTools.Field(breakerType, "splitFrames");
                var settingsF = AccessTools.Field(mainType, "settings");
                var springM = AccessTools.Method(settingsType, "GetSpringRate", Type.EmptyTypes);
                var strengthM = AccessTools.Method(settingsType, "GetCouplerStrength", Type.EmptyTypes);
                var cleanupM = AccessTools.Method(cleanupType, "CleanupOldRecords", new[] { typeof(Coupler) });
                var logM = AccessTools.Method(mainType, "DebugLog", new[] { typeof(Func<string>), typeof(string) });

                if (fixedUpdate == null || checkSplit == null ||
                    !IsInstanceFieldOfType(jointF, typeof(ConfigurableJoint)) ||
                    !IsInstanceFieldOfType(stressF, typeof(float)) ||
                    !IsInstanceFieldOfType(recentF, typeof(float[])) ||
                    !IsInstanceFieldOfType(chanceF, typeof(float)) ||
                    !IsInstanceFieldOfType(splitF, typeof(int)) ||
                    settingsF == null || !settingsF.IsStatic || settingsF.FieldType != settingsType ||
                    springM == null || springM.IsStatic || springM.ReturnType != typeof(float) ||
                    strengthM == null || strengthM.IsStatic || strengthM.ReturnType != typeof(float) ||
                    cleanupM == null || !cleanupM.IsStatic)
                {
                    entry.Logger.Warning("ZCouplers CouplerBreaker field/method layout differs; skipping");
                    return;
                }

                var fixedUpdateHash = ComputeMethodIlSha256(fixedUpdate);
                var checkSplitHash = ComputeMethodIlSha256(checkSplit);
                if (!KnownBreaker(fixedUpdateHash, checkSplitHash))
                {
                    entry.Logger.Warning($"ZCouplers CouplerBreaker IL hash mismatch (FixedUpdate={fixedUpdateHash}, CheckSplit={checkSplitHash}); skipping");
                    return;
                }

                ZcRuntime.Bind(
                    breakerType, settingsType,
                    jointF, stressF, recentF, chanceF, splitF,
                    settingsF, springM, strengthM, cleanupM, logM);

                // Priority.Last guarantees ZCouplers.MP's PreventCouplerBreakerOnClient prefix
                // runs first and vetoes client-side physics before this prefix executes.
                var prefix = new HarmonyMethod(typeof(ZcRuntime), nameof(ZcRuntime.FixedUpdatePrefix))
                {
                    priority = Priority.Last
                };
                harmony.Patch(fixedUpdate, prefix: prefix);
                entry.Logger.Log($"patched ZCouplers {SupportedZCouplersVersion} CouplerBreaker.FixedUpdate (IL-verified, Priority.Last, zero-alloc)");
            }
            catch (Exception e)
            {
                entry.Logger.LogException("Failed to patch ZCouplers CouplerBreaker", e);
            }
        }

        private static string ComputeMethodIlSha256(MethodBase method)
        {
            var il = method?.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length == 0)
                return null;
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(il);
                var chars = new char[hash.Length * 2];
                const string hex = "0123456789abcdef";
                for (var i = 0; i < hash.Length; i++)
                {
                    chars[i * 2] = hex[hash[i] >> 4];
                    chars[i * 2 + 1] = hex[hash[i] & 0xF];
                }
                return new string(chars);
            }
        }

        private static bool IsInstanceFieldOfType(FieldInfo field, Type expected) =>
            field != null && !field.IsStatic && field.FieldType == expected;

        private static class ZcRuntime
        {
            private static Func<MonoBehaviour, ConfigurableJoint> getJoint;
            private static Action<MonoBehaviour, float> setJointStress;
            private static Func<MonoBehaviour, float[]> getRecentStress;
            private static Func<MonoBehaviour, float> getBreakChance;
            private static Func<MonoBehaviour, int> getSplitFrames;
            private static Action<MonoBehaviour, int> setSplitFrames;
            private static Func<float> getCouplerStrength;
            private static Func<float> getSpringRate;
            private static Action<Coupler> cleanupOldRecords;
            private static Action<Func<string>, string> debugLog;

            internal static void Bind(
                Type breakerType, Type settingsType,
                FieldInfo jointF, FieldInfo stressF, FieldInfo recentF, FieldInfo chanceF, FieldInfo splitF,
                FieldInfo settingsF, MethodInfo springM, MethodInfo strengthM, MethodInfo cleanupM, MethodInfo logM)
            {
                getJoint = MakeGetter<ConfigurableJoint>(breakerType, jointF);
                setJointStress = MakeSetter<float>(breakerType, stressF);
                getRecentStress = MakeGetter<float[]>(breakerType, recentF);
                getBreakChance = MakeGetter<float>(breakerType, chanceF);
                getSplitFrames = MakeGetter<int>(breakerType, splitF);
                setSplitFrames = MakeSetter<int>(breakerType, splitF);
                getSpringRate = MakeStaticSettingsFloatGetter(settingsF, settingsType, springM);
                getCouplerStrength = MakeStaticSettingsFloatGetter(settingsF, settingsType, strengthM);
                cleanupOldRecords = (Action<Coupler>)Delegate.CreateDelegate(typeof(Action<Coupler>), cleanupM);
                debugLog = logM != null && logM.IsStatic ? (Action<Func<string>, string>)Delegate.CreateDelegate(typeof(Action<Func<string>, string>), logM) : null;
            }

            private static Func<MonoBehaviour, T> MakeGetter<T>(Type targetType, FieldInfo field)
            {
                var dm = new DynamicMethod("get_" + field.Name, typeof(T), new[] { typeof(MonoBehaviour) }, targetType, true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, targetType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<MonoBehaviour, T>)dm.CreateDelegate(typeof(Func<MonoBehaviour, T>));
            }

            private static Action<MonoBehaviour, T> MakeSetter<T>(Type targetType, FieldInfo field)
            {
                var dm = new DynamicMethod("set_" + field.Name, typeof(void), new[] { typeof(MonoBehaviour), typeof(T) }, targetType, true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, targetType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, field);
                il.Emit(OpCodes.Ret);
                return (Action<MonoBehaviour, T>)dm.CreateDelegate(typeof(Action<MonoBehaviour, T>));
            }

            private static Func<float> MakeStaticSettingsFloatGetter(FieldInfo settingsF, Type settingsType, MethodInfo method)
            {
                var dm = new DynamicMethod("call_" + method.Name, typeof(float), Type.EmptyTypes, settingsType, true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, settingsF);
                il.Emit(OpCodes.Callvirt, method);
                il.Emit(OpCodes.Ret);
                return (Func<float>)dm.CreateDelegate(typeof(Func<float>));
            }

            internal static bool FixedUpdatePrefix(MonoBehaviour __instance)
            {
                var joint = getJoint(__instance);
                if (joint == null)
                {
                    UnityEngine.Object.Destroy(__instance);
                    return false;
                }

                // GetComponent<T>() does not allocate in player builds and avoids CWT retention in Mono Boehm.
                var coupler = __instance.GetComponent<Coupler>();
                if (coupler != null && CheckSplitZeroAlloc(__instance, coupler))
                    return false;

                var rawForce = (coupler != null && IsInDraft(coupler)) ? joint.currentForce.magnitude : 0f;
                var recent = getRecentStress(__instance);
                var len = recent.Length;
                for (var i = len - 1; i > 0; i--)
                    recent[i] = recent[i - 1];
                recent[0] = rawForce;

                // Match LINQ Enumerable.Max(float[]) semantics: NaN loses to any finite value.
                var maxStress = recent[0];
                for (var i = 1; i < len; i++)
                {
                    var v = recent[i];
                    if (v > maxStress || float.IsNaN(maxStress))
                        maxStress = v;
                }
                setJointStress(__instance, maxStress);

                var couplerStrength = getCouplerStrength();
                if (couplerStrength > 0f && rawForce / couplerStrength > 0.9f)
                    LogHighStress(coupler, rawForce, couplerStrength);

                if (couplerStrength <= 0f)
                    return false;

                for (var i = 0; i < len; i++)
                {
                    if (!(recent[i] > couplerStrength))
                        return false;
                }

                if (UnityEngine.Random.value >= getBreakChance(__instance))
                    return false;

                LogBreak(coupler, rawForce, getSpringRate());
                if (coupler == null || !coupler.IsCoupled())
                    return false;

                coupler.Uncouple(true, false, true, false);
                cleanupOldRecords(coupler);
                return false;
            }

            private static bool CheckSplitZeroAlloc(MonoBehaviour instance, Coupler coupler)
            {
                var other = coupler.coupledTo;
                if (other == null || coupler.train == null || other.train == null)
                {
                    if (getSplitFrames(instance) != 0)
                        setSplitFrames(instance, 0);
                    return false;
                }

                var trainTransform = coupler.train.transform;
                var lateral = Mathf.Abs(trainTransform.InverseTransformDirection(other.transform.position - coupler.transform.position).x);
                var angle = Vector3.Angle(trainTransform.forward, other.train.transform.forward);
                var yaw = Mathf.Min(angle, 180f - angle);
                var splitRatio = Mathf.Max(lateral / ZcMaxLateralOffset, yaw / ZcMaxYawDegrees);

                if (splitRatio > 0.75f)
                    LogSplit(coupler, other, lateral, yaw, splitRatio);

                var frames = splitRatio > 1f ? getSplitFrames(instance) + 1 : 0;
                setSplitFrames(instance, frames);
                if (frames < ZcSplitFramesToBreak || !coupler.IsCoupled())
                    return false;

                LogSplitBreak(coupler, other, lateral, yaw);
                coupler.Uncouple(true, false, true, false);
                cleanupOldRecords(coupler);
                return true;
            }

            private static bool IsInDraft(Coupler coupler)
            {
                var coupledTo = coupler.coupledTo;
                if (coupledTo == null)
                    return false;
                var fromCenter = coupler.transform.position - coupler.train.transform.position;
                return Vector3.Dot(coupledTo.transform.position - coupler.transform.position, fromCenter) > 0f;
            }

            private static void LogHighStress(Coupler coupler, float rawForce, float strength)
            {
                if (debugLog == null) return;
                var carName = coupler?.train?.ID ?? "Unknown";
                var stressMN = rawForce / 1000000f;
                var ratio = rawForce / strength;
                debugLog(() => $"[{carName}] High stress: {stressMN:F2}MN ({ratio:P1} of limit)", "CouplerBreaker.cs");
            }

            private static void LogBreak(Coupler coupler, float rawForce, float springRate)
            {
                if (debugLog == null) return;
                debugLog(() => $"Breaking coupler: normForce={rawForce:F1}, spring={springRate:E2}", "CouplerBreaker.cs");
                var other = coupler?.coupledTo;
                if (coupler != null && coupler.IsCoupled())
                    debugLog(() => $"Force uncoupling {coupler.train?.ID} and {other?.train?.ID} due to coupler break", "CouplerBreaker.cs");
            }

            private static void LogSplit(Coupler coupler, Coupler other, float lateral, float yaw, float splitRatio)
            {
                if (debugLog == null) return;
                debugLog(() => $"[{coupler.train.ID}] Split from {other.train.ID}: lateral={lateral:F2}m, yaw={yaw:F1}° ({splitRatio:P0} of limit)", "CouplerBreaker.cs");
            }

            private static void LogSplitBreak(Coupler coupler, Coupler other, float lateral, float yaw)
            {
                if (debugLog == null) return;
                debugLog(() => $"Force uncoupling {coupler.train.ID} and {other.train.ID}: cars split apart (lateral={lateral:F2}m, yaw={yaw:F1}°)", "CouplerBreaker.cs");
            }
        }

        // --- 4. SnowPlows.PlowDriver.OnGUI ---
        private static void PatchSnowPlowsGui(UnityModManager.ModEntry entry)
        {
            try
            {
                var snowPlowsDriverType = AccessTools.TypeByName("SnowPlows.PlowDriver");
                var onGui = snowPlowsDriverType != null ? AccessTools.DeclaredMethod(snowPlowsDriverType, "OnGUI", Type.EmptyTypes) : null;
                if (onGui == null)
                    return;
                harmony.Patch(onGui, prefix: new HarmonyMethod(typeof(Main), nameof(DisableGuiLayoutPrefix)));
                entry.Logger.Log("disabled IMGUI layout pass on SnowPlows.PlowDriver.OnGUI");
            }
            catch (Exception e)
            {
                entry.Logger.LogException("Failed to patch SnowPlows.PlowDriver.OnGUI", e);
            }
        }

        private static void DisableGuiLayoutPrefix(MonoBehaviour __instance)
        {
            if (!__instance.useGUILayout)
                return;
            __instance.useGUILayout = false;
        }
    }
}
