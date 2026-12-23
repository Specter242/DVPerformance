using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Performance
{
    /// <summary>
    /// The game's methods that parts replace or rely on, as they were when the part was written. A part whose methods
    /// have changed since stays off. The marks are of the code itself, with names in place of numbers, so an update that
    /// leaves a method alone leaves its mark alone. tools/known prints them for the game installed.
    /// </summary>
    public static class Known
    {
        public static readonly string[][] Methods =
        {
            // Part, assembly, type, method, mark.
            new[] { "terrain-spread", "DV.TerrainSystem", "DV.TerrainSystem.TerrainGrid", "UpdateWorld", "1465053a5fe12a1c" },
            new[] { "terrain-spread", "Assembly-CSharp", "DV.TerrainSystem.MeshTerrain", "ToggleMeshes", "3462a5a11598bf8d" },
            new[] { "terrain-spread", "Assembly-CSharp", "DV.TerrainSystem.MeshTerrain", "OnTerrainsMoved", "3df10ba9c7650ac8" },
            new[] { "terrain-shadows", "DV.TerrainSystem", "ShadowTracer", "DispatchRaymarch", "aeff1c2f8f71c3cc" },
            new[] { "terrain-shadows", "DV.TerrainSystem", "ShadowTracer", "Update", "f3da128fab797698" },
            new[] { "vegetation-draw", "AwesomeTechnologies.VegetationStudioPro.Runtime", "AwesomeTechnologies.VegetationSystem.VegetationSystemPro", "DrawCellsIndirectComputeShader", "39b2a1074e9ff571" },
            new[] { "vegetation-draw", "AwesomeTechnologies.VegetationStudioPro.Runtime", "AwesomeTechnologies.VegetationSystem.VegetationSystemPro", "RenderVegetationItemLODIndirect", "b298ffd6cae6cbe6" },
            new[] { "ropes", "Assembly-CSharp", "Obi.ObiRope", "OnSolverFrameEnd", "0fd577fec71bb877" },
            new[] { "ropes", "Assembly-CSharp", "Obi.ObiRope", "UpdateVisualRepresentation", "7b9cb3fdc3523407" },
            new[] { "ropes", "Assembly-CSharp", "Obi.ObiRope", "UpdateProceduralRopeMesh", "ec077cee40acc131" },
            new[] { "train-sleep", "Assembly-CSharp", "DV.Optimizers.TrainsOptimizer", "Update", "8cec341b987ef30d" },
            new[] { "parked-locos", "Assembly-CSharp", "DV.Simulation.Cars.SimController", "Update", "b36f1e69c0b92ec2" },
            new[] { "save-smoothing", "DV.UserManagement", "DV.UserManagement.Data.SaveGameSnapshot", "WriteData", "bceba611d27e5c2b" },
            new[] { "save-smoothing", "DV.UserManagement", "DV.UserManagement.Data.SaveGameSnapshot", "FlushToDisk", "52a288dfb86302f7" },
            new[] { "save-smoothing", "DV.UserManagement", "DV.UserManagement.Data.SaveGameSnapshot", "DeleteData", "ee5b50b08360284d" },
            new[] { "save-smoothing", "DV.UserManagement", "DV.UserManagement.Data.GameSession", "SaveGame", "cbff5d16f1f4f1dc" },
            new[] { "save-smoothing", "DV.UserManagement", "DV.UserManagement.Data.GameSession", "DeleteSaveGame", "b74eaacd941f9217" },
            new[] { "save-smoothing", "DV.UserManagement", "DV.UserManagement.Storage.Paky", "Pack", "ef4d377dd8f6c2ce" },
            new[] { "save-smoothing", "Assembly-CSharp", "SaveGameManager", "DoSaveIO", "113aa7c539c5143d" },
            new[] { "save-smoothing", "Assembly-CSharp", "SaveGameManager", "MakeSaveBackup", "ac9cf5b1d9e94885" },
            new[] { "stationary-autosave", "Assembly-CSharp", "SaveGameManager", "AutoSaveCoro", "b7b67c7c108983f7" },
            new[] { "idle-effects", "sc.posteffects.runtime", "SCPE.Sunshafts", "IsEnabledAndSupported", "ef5fc61d20ac2fea" },
            new[] { "idle-effects", "sc.posteffects.runtime", "SCPE.SunshaftsRenderer", "Render", "f38a1d1187bdf771" },
            new[] { "idle-effects", "DV.Highlighting", "DV.Highlighting.HighlightEffectRenderer", "Render", "5a63cd656a51800c" },
            new[] { "wet-surfaces", "DV.WeatherSystem", "PlaceholderSoftware.WetStuff.WetStuff", "OnPreRender", "b3d369d025453d63" },
            new[] { "wet-surfaces", "DV.WeatherSystem", "RainRipples", "OnPreRender", "9244cb1adb126dbe" },
            new[] { "probe-pacing", "Assembly-CSharp", "DynamicReflectionProbe", "SetOptions", "2d79684ea00ac06d" },
            new[] { "reflection-fade", "Assembly-CSharp", "DynamicReflectionProbe", "BlitCubemap", "364e3b54e1f3a62e" },
            new[] { "allocations", "Assembly-CSharp", "DV.LocoRestoration.LocoRestorationController", "GetForTrainCar", "692b65f26aa37542" },
        };

        /// <summary>Throws if a method a part changes is not the one it was written for.</summary>
        public static void Check(string part)
        {
            foreach (var m in Methods.Where(m => m[0] == part))
            {
                var now = Mark(m[1], m[2], m[3]);
                if (now != m[4])
                    throw new NotSupportedException($"{m[2]}.{m[3]} is not the one this was written for ({now})");
            }
        }

        public static string Mark(string assembly, string type, string name)
        {
            var owner = Type.GetType(type + ", " + assembly);
            var all = owner?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.Name == name).Select(Text).OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (all == null || all.Count == 0)
                return "missing";
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", all))).Take(8).Select(b => b.ToString("x2")));
        }

        private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (OpCode)f.GetValue(null)).ToDictionary(c => c.Value);

        private static string Text(MethodInfo method)
        {
            // What a coroutine does is in the class made for it.
            var steps = method.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType
                .GetMethod("MoveNext", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return Say(method) + Body(method) + (steps == null ? "" : Body(steps));
        }

        private static string Body(MethodBase method)
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null)
                return "";
            var from = method.Module;
            var text = new StringBuilder();
            for (var at = 0; at < il.Length;)
            {
                var code = Codes[il[at] == 0xFE ? (short)(0xFE00 | il[at + 1]) : il[at]];
                at += code.Size;
                text.Append('\n').Append(code.Name).Append(' ');
                int size;
                switch (code.OperandType)
                {
                    case OperandType.InlineNone: size = 0; break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: size = 1; break;
                    case OperandType.InlineVar: size = 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: size = 8; break;
                    case OperandType.InlineSwitch: size = 4 + 4 * BitConverter.ToInt32(il, at); break;
                    default: size = 4; break;
                }
                switch (code.OperandType)
                {
                    case OperandType.InlineString:
                        text.Append(from.ResolveString(BitConverter.ToInt32(il, at)));
                        break;
                    case OperandType.InlineSig:
                        break;
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineType:
                    case OperandType.InlineTok:
                        text.Append(Say(from.ResolveMember(BitConverter.ToInt32(il, at),
                            method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null,
                            method.IsGenericMethod ? method.GetGenericArguments() : null)));
                        break;
                    default:
                        for (var i = 0; i < size; i++)
                            text.Append(il[at + i].ToString("x2"));
                        break;
                }
                at += size;
            }
            return text.ToString();
        }

        private static string Say(MemberInfo member)
        {
            if (member is Type type)
                return type.IsGenericType ? type.Namespace + "." + type.Name + "<" + string.Join(",", type.GetGenericArguments().Select(Say)) + ">" : type.Namespace + "." + type.Name;
            var name = (member.DeclaringType == null ? "" : Say(member.DeclaringType)) + "::" + member.Name;
            if (member is MethodBase method)
                name += "(" + string.Join(",", method.GetParameters().Select(p => Say(p.ParameterType))) + ")";
            return name;
        }
    }
}
