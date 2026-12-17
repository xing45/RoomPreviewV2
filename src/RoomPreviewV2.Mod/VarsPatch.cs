using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace RoomPreview
{
    /// <summary>
    /// T-139/T-143: capture RoomSceneVariables from RoomSceneSequence..ctor (RVA 0x6597270, dump_20261202).
    /// Every early exit is logged; short name -> full name fallback; 30s retry, max 10 attempts;
    /// postfix never throws into the constructor.
    /// </summary>
    internal static class VarsPatch
    {
        private const string SeqFullName = "Project.HomeScene.RoomScene.RoomSceneSequence";
        private const int MaxAttempts = 10;

        private static HarmonyLib.Harmony _harmony;
        private static bool _installed;
        private static bool _emptyLogged;
        private static int _attempts;
        private static DateTime _nextTryUtc = DateTime.MinValue;

        public static void Ensure()
        {
            if (_installed) return;
            if (_attempts >= MaxAttempts) return;
            if (DateTime.UtcNow < _nextTryUtc) return;
            _nextTryUtc = DateTime.UtcNow.AddSeconds(30);
            _attempts++;

            try
            {
                Type seq = GameBridge.T("RoomSceneSequence");
                string via = "short";
                if (seq == null)
                {
                    seq = GameBridge.TFull(SeqFullName);
                    via = "full";
                }

                if (seq == null)
                {
                    GameBridge.Log("vars_patch stage=type_missing name=RoomSceneSequence retry=" +
                                   _attempts + "/" + MaxAttempts + " candidates=" + Candidates());
                    return;
                }

                MethodBase ctor = null;
                foreach (ConstructorInfo c in seq.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    foreach (ParameterInfo p in c.GetParameters())
                    {
                        if (p.ParameterType.Name == "RoomSceneVariables") { ctor = c; break; }
                    }
                    if (ctor != null) break;
                }

                if (ctor == null)
                {
                    GameBridge.Log("vars_patch stage=ctor_missing via=" + via + " type=" + seq.FullName +
                                   " retry=" + _attempts + "/" + MaxAttempts);
                    return;
                }
                if (PatchGate.Skip(ctor)) { GameBridge.Log("vars_patch stage=skip reason=async"); return; }

                _harmony = _harmony ?? new HarmonyLib.Harmony("RoomPreview.vars");
                MethodInfo post = typeof(VarsPatch).GetMethod(nameof(Postfix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(ctor, postfix: new HarmonyMethod(post));
                _installed = true;
                GameBridge.Log("vars_patch stage=installed via=" + via + " target=" + seq.FullName +
                               " ctor_params=" + ctor.GetParameters().Length + " rva=0x6597270 retry=" +
                               _attempts + "/" + MaxAttempts);
            }
            catch (Exception e)
            {
                GameBridge.Log("vars_patch stage=fail retry=" + _attempts + "/" + MaxAttempts +
                               " err=" + e.GetType().Name + ": " + e.Message);
            }
        }

        private static string Candidates()
        {
            try
            {
                List<string> names = GameBridge.TypeNamesContaining("RoomSceneSequence", 8);
                return names.Count == 0 ? "none" : string.Join(",", names);
            }
            catch { return "scan_fail"; }
        }

        /// <summary>Postfix body is fully wrapped: any exception is swallowed and never reaches the ctor.</summary>
        private static void Postfix(object __instance)
        {
            try
            {
                if (__instance == null) return;

                Type t = __instance.GetType();
                object vars = null;

                FieldInfo f = AccessTools.Field(t, "<RoomSceneVariables>k__BackingField");
                if (f != null) { try { vars = f.GetValue(__instance); } catch { } }

                if (vars == null)
                {
                    PropertyInfo p = t.GetProperty("RoomSceneVariables",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (p != null && p.CanRead) { try { vars = p.GetValue(__instance); } catch { } }
                }

                if (vars != null)
                {
                    GameBridge.CaptureVars(vars);
                }
                else if (!_emptyLogged)
                {
                    _emptyLogged = true;
                    GameBridge.Log("vars_capture=empty type=" + t.FullName);
                }
            }
            catch { }
        }
    }
}
