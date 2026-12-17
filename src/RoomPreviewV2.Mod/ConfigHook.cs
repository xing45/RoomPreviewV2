using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace RoomPreview
{
    /// <summary>
    /// T-210: RoomSceneLoader.DisplayClass49_0.b__2(DiContainer) builds RoomSceneConfig from the
    /// selected disk wrapper; replace config.RoomData with the host wrapper in a prefix (postfix is too late).
    /// </summary>
    internal static class ConfigHook
    {
        private static bool _installed;
        private static bool _tried;
        private static Type _declType;
        public static object LastConfig;
        public static bool HookOk;
        public static string LastSet = "na";

        /// <summary>T-238-412-C44: while true b__2 must NOT swap config.RoomData back to the host URD
        /// (exit/reload recovery would otherwise re-inject the 674-item friend room).</summary>
        public static bool Suspended;

        public static void Ensure()
        {
            if (_installed || _tried) return;
            _tried = true;
            try
            {
                Type found = FindDisplayType();
                if (found == null) { Log("config_hook_fail at=type"); return; }
                _declType = found;

                MethodInfo target = found.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name.IndexOf("b__2", StringComparison.Ordinal) >= 0 &&
                                         m.GetParameters().Length == 1);
                if (target == null) { Log("config_hook_fail at=method"); return; }
                if (PatchGate.Skip(target)) { Log("config_hook_fail at=async"); return; }

                var harmony = new HarmonyLib.Harmony("RoomPreview.confighook");
                MethodInfo pre = typeof(ConfigHook).GetMethod(nameof(Prefix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(target, prefix: new HarmonyMethod(pre));
                _installed = true;
                Log("config_hook patch=ok target=" + target.Name);
            }
            catch (Exception e) { Log("config_hook_fail at=patch err=" + e.GetType().Name); }
        }

        private static void MarkOk(object cfg)
        {
            LastConfig = cfg;
            HookOk = true;
            LastSet = "ok";
            try
            {
                int n = GameBridge.ConfigRoomDataCount(cfg, out string d);
                Log("config_count=" + n + " " + (d ?? "-"));
            }
            catch { }
        }

        private static Type FindDisplayType()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] ts;
                try { ts = a.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { ts = ex.Types.Where(x => x != null).ToArray(); }
                catch { continue; }
                foreach (Type t in ts)
                {
                    if (t == null || t.Name == null) continue;
                    if (t.Name.IndexOf("DisplayClass49_0", StringComparison.Ordinal) < 0) continue;
                    if (t.FullName != null && t.FullName.IndexOf("RoomSceneLoader", StringComparison.Ordinal) < 0) continue;
                    return t;
                }
            }
            return null;
        }

        private static bool Prefix(object __instance)
        {
            try
            {
                if (Suspended)
                {
                    LastSet = "skip:suspended";
                    Log("config_hook=skip suspended=1");
                    return true;
                }
                object wrapper = EnterRoom.CurrentFriendUrd;
                if (wrapper == null) { LastSet = "skip:host_null"; Log("config_hook_fail at=host_urd"); return true; }

                Type v2Type = GameBridge.T("UserRoomDataV2");
                object v2 = v2Type == null ? wrapper : (GameBridge.CastObject(wrapper, v2Type) ?? wrapper);
                Log("config_hook roomdata_type=" + GameBridge.ClassName(v2));

                object config;
                string fvia;
                if (!GameBridge.ReadFieldIl2Cpp(__instance, _declType, "config", out config, out fvia))
                {
                    Log("config_hook_fail at=config");
                    return true;
                }
                if (config == null) { Log("config_hook_fail at=config_null"); return true; }

                Type cfgType = GameBridge.T("RoomSceneConfig");
                object typedCfg = cfgType == null ? config : (GameBridge.CastObject(config, cfgType) ?? config);
                Log("config_hook config_type=" + GameBridge.ClassName(typedCfg));

                if (GameBridge.SetProp(typedCfg, "RoomData", v2))
                {
                    MarkOk(typedCfg);
                    try
                    {
                        object baseId = v2 == null ? null : GameBridge.Prop(v2, "RoomBaseId");
                        int baseN = -1;
                        if (baseId != null)
                        {
                            GameBridge.Log("cfg_base_set=skip reason=no_member");
                            try { baseN = Convert.ToInt32(GameBridge.Prop(baseId, "Id")); }
                            catch { try { baseN = Convert.ToInt32(baseId); } catch { } }
                        }
                        // cfg_base_set logged as skip above
                    }
                    catch { }
                    try
                    {
                        object rdv = v2;
                        string hsrc = "cfg";
                        if (rdv == null)
                        {
                            try { rdv = GameBridge.GetCurrentUserRoomData(null, out _, out _); } catch { }
                            hsrc = "cur";
                        }
                        int hn0 = -1;
                        try
                        {
                            object hl0 = rdv == null ? null : GameBridge.Prop(rdv, "UserRoomItemPlacementDataList");
                            hn0 = hl0 is System.Collections.IList li0 ? li0.Count : -1;
                        }
                        catch { }
                        if (hn0 <= 0 && v2 != null)
                        {
                            object inner = null;
                            try { inner = GameBridge.Prop(v2, "UserRoomData"); } catch { }
                            if (inner != null)
                            {
                                rdv = inner;
                                hsrc = "cfg_inner";
                            }
                        }
                        int curN = -1;
                        try
                        {
                            object curL = FurnitureSync.HostUrd == null ? null : GameBridge.Prop(FurnitureSync.HostUrd, "UserRoomItemPlacementDataList");
                            curN = FurnitureSync.CountList(curL);
                        }
                        catch { }
                        int newN = -1;
                        try
                        {
                            object hl = rdv == null ? null : GameBridge.Prop(rdv, "UserRoomItemPlacementDataList");
                            newN = FurnitureSync.CountList(hl);
                        }
                        catch { }
                        if ((FurnitureSync.HostUrd == null || curN <= 0) && newN > 0)
                        {
                            FurnitureSync.HostUrd = rdv;
                            try
                            {
                                long up = 0;
                                try { up = GameBridge.PtrOf(rdv); } catch { }
                                GameBridge.Log("urd_same=" + (ReferenceEquals(FurnitureSync.HostUrd, rdv) ? 1 : 0) +
                                    " urn=" + up.ToString("x") + " src=" + (hsrc ?? "-"));
                            }
                            catch { }
                            try
                            {
                                object bid = rdv == null ? null : GameBridge.Prop(rdv, "RoomBaseId");
                                string idv = bid == null ? "-" : (GameBridge.Prop(bid, "Id")?.ToString() ?? "-");
                                GameBridge.Log("hosturd n=" + newN + " id=" + idv);
                                if (hsrc == "cfg")
                                    GameBridge.Log("hosturd src=cfg n=" + newN + " id=" + idv);
                                else if (hsrc == "cfg_inner")
                                    GameBridge.Log("hosturd src=cfg_inner n=" + newN + " id=" + idv);
                                else
                                    GameBridge.Log("hosturd src=cur n=" + newN + " id=" + idv);
                            }
                            catch { }
                        }
                        else
                        {
                            GameBridge.Log("hosturd keep=1 n=" + curN + " new=" + newN);
                        }
                    }
                    catch { }
                    Log("config_hook=ok via=prefix roomData=host");
                try { P20.TriggerEditAuto("config_hook"); } catch { }
                try { FurnitureSync.ArmSync(); } catch { }
                    return true;
                }

                // T-211: explicit setter set_RoomData(UserRoomDataV2)
                try
                {
                    MethodInfo sm = null;
                    foreach (MethodInfo m in typedCfg.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (m.Name == "set_RoomData" && m.GetParameters().Length == 1) { sm = m; break; }
                    }
                    if (sm != null)
                    {
                        sm.Invoke(typedCfg, new[] { v2 });
                        MarkOk(typedCfg);
                        Log("config_hook=ok via=prefix setter=set_RoomData");
                try { P20.TriggerEditAuto("config_hook"); } catch { }
                try { FurnitureSync.ArmSync(); } catch { }
                        return true;
                    }
                }
                catch (Exception e) { Log("config_hook_fail at=setter_call err=" + (e.InnerException ?? e).GetType().Name); }

                if (GameBridge.SetFieldIl2Cpp(typedCfg, cfgType, "RoomData", v2))
                {
                    MarkOk(typedCfg);
                    Log("config_hook=ok via=prefix roomData=host field=1");
                try { P20.TriggerEditAuto("config_hook"); } catch { }
                try { FurnitureSync.ArmSync(); } catch { }
                    return true;
                }

                LastSet = "fail";
                Log("config_hook_fail at=setter");
            }
            catch (Exception e) { Log("config_hook_fail at=exception err=" + e.GetType().Name); }
            return true;
        }

        private static void Log(string s)
        {
            try { GameBridge.Log(s); } catch { }
        }
    }
}
