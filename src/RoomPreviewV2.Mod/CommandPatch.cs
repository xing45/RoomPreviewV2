using System;
using System.Reflection;
using HarmonyLib;

namespace RoomPreview
{
    /// <summary>d197: event-driven add/del - postfix on the synchronous command factory.</summary>
    internal static class CommandPatch
    {
        private static bool _installed;
        public static void ResetSeen()
        {
            try { _seenCreate.Clear(); GameBridge.Log("seen_create_reset=1"); } catch { }
        }
        private static readonly System.Collections.Generic.HashSet<string> _seenCreate = new System.Collections.Generic.HashSet<string>();
        private static int _placeIdx = -1;
        private static int _delIdx = -1;

        public static void Ensure()
        {
            if (_installed) return;
            _installed = true;
            try
            {
                Type t = GameBridge.T("PlacedRoomItemCommandFactory");
                if (t == null) { GameBridge.Log("cmd_patch=none type_missing"); return; }
                ListDelApis(t, "PlacedRoomItemCommandFactory");
                try { ListDelApis(GameBridge.T("PlacedRoomItemDeleter"), "PlacedRoomItemDeleter"); } catch { }
                try { ListDelApis2(GameBridge.T("RoomEditSceneSequence"), 5); } catch { }
                var harmony = new HarmonyLib.Harmony("RoomPreview.command");
                MethodInfo post = typeof(CommandPatch).GetMethod("Postfix",
                    BindingFlags.Static | BindingFlags.NonPublic);
                int n = 0;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.IsSpecialName) continue;
                    bool place = m.Name == "CreatePlaceCommand";
                    bool del = m.Name == "CreateDeleteCommand";
                    if (!place && !del) continue;
                    if (PatchGate.Skip(m)) { GameBridge.Log("cmd_patch=skip m=" + m.Name + " reason=async"); continue; }
                    int idx = -1;
                    var ps = m.GetParameters();
                    for (int i = 0; i < ps.Length; i++)
                    {
                        string pn = ps[i].ParameterType.Name;
                        if (pn.IndexOf("RoomItemPlacementId", StringComparison.Ordinal) >= 0) { idx = i; break; }
                    }
                    try
                    {
                        harmony.Patch(m, postfix: new HarmonyMethod(post));
                        if (place) _placeIdx = idx; else _delIdx = idx;
                        n++;
                        GameBridge.Log("patch_ok m=" + m.Name + " idarg=" + idx);
                    }
                    catch (Exception e) { GameBridge.Log("patch_fail m=" + m.Name + " err=" + e.GetType().Name); }
                }
                try
                {
                    Type dt = GameBridge.T("PlacedRoomItemDeleter");
                    if (dt != null)
                    {
                        MethodInfo dpost = typeof(CommandPatch).GetMethod("Postfix",
                            BindingFlags.Static | BindingFlags.NonPublic);
                        foreach (MethodInfo m in dt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            if (m.IsSpecialName) continue;
                            if (!m.Name.EndsWith("Delete", StringComparison.Ordinal)) continue;
                            int idx = -1;
                            var ps = m.GetParameters();
                            for (int i = 0; i < ps.Length; i++)
                                if (ps[i].ParameterType.Name.IndexOf("RoomItemPlacementId", StringComparison.Ordinal) >= 0) { idx = i; break; }
                            if (idx < 0) continue;
                            if (PatchGate.Skip(m)) { GameBridge.Log("cmd_patch=skip m=" + m.Name + " reason=async"); continue; }
                            try
                            {
                                harmony.Patch(m, postfix: new HarmonyMethod(dpost));
                                _delIdx = idx;
                                n++;
                                GameBridge.Log("patch_ok m=" + m.Name + " via=deleter idarg=" + idx);
                            }
                            catch (Exception e) { GameBridge.Log("patch_fail m=" + m.Name + " err=" + e.GetType().Name); }
                        }
                    }
                }
                catch { }
                try
                {
                    Type ft = GameBridge.T("PlacedRoomItemCommandFactory");
                    if (ft != null)
                    {
                        var cp = typeof(CommandPatch).GetMethod("CtorPostfix", BindingFlags.Static | BindingFlags.NonPublic);
                        int cn = 0;
                        foreach (ConstructorInfo ci in ft.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            try { harmony.Patch(ci, postfix: new HarmonyMethod(cp)); cn++; }
                            catch (Exception e) { GameBridge.Log("ctor_patch fail=" + e.GetType().Name); }
                        }
                        GameBridge.Log("ctor_patch n=" + cn);
                        if (cn == 0) GameBridge.Log("factory_cap=ctor_miss");
                    }
                }
                catch { }
                GameBridge.Log("cmd_patch installed=" + n);
            }
            catch (Exception e) { GameBridge.Log("cmd_patch=fail err=" + e.GetType().Name); }
        }

        private static void ListDelApis(Type t, string tag)
        {
            try
            {
                if (t == null) { GameBridge.Log("del_api t=" + tag + " type_missing"); return; }
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                {
                    if (m.IsSpecialName) continue;
                    if (m.Name.IndexOf("Delete", StringComparison.OrdinalIgnoreCase) < 0 &&
                        m.Name.IndexOf("Remove", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    GameBridge.Log("del_api t=" + tag + " m=" + m.Name + " args=" + m.GetParameters().Length);
                }
            }
            catch { }
        }

        private static void ListDelApis2(Type t, int max)
        {
            try
            {
                if (t == null) return;
                int n = 0;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name.IndexOf("Delete", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (n++ >= max) break;
                    GameBridge.Log("del_api t=RoomEditSceneSequence m=" + m.Name + " args=" + m.GetParameters().Length);
                }
            }
            catch { }
        }

        private static void CtorPostfix(object __instance)
        {
            try { if (__instance != null) FurnitureSync.CaptureFactory(__instance, "ctor"); } catch { }
        }

        private static void Postfix(MethodBase __originalMethod, object[] __args, object __instance)
        {
            try
            {
                bool isPlace = __originalMethod != null && __originalMethod.Name.IndexOf("Place", StringComparison.Ordinal) >= 0;
                int si = isPlace ? _placeIdx : _delIdx;
                string seenId = "-";
                if (__args != null && si >= 0 && si < __args.Length)
                {
                    try { seenId = GameBridge.Prop(__args[si], "Id")?.ToString() ?? "-"; } catch { }
                }
                if (SessionGate.Active && FurnitureSync.Applying)
                {
                    int ri = isPlace ? _placeIdx : _delIdx;
                    string rid = "-";
                    try { if (__args != null && ri >= 0 && ri < __args.Length) rid = GameBridge.Prop(__args[ri], "Id")?.ToString() ?? "-"; } catch { }
                    GameBridge.Log("create_skip op=" + (isPlace ? "add" : "del") + " reason=remote id=" + rid);
                    return;
                }
                string seenKey = (isPlace ? "add" : "del") + "|" + seenId;
                if (!_seenCreate.Contains(seenKey))
                {
                    _seenCreate.Add(seenKey);
                    GameBridge.Log("create_seen active=" + (SessionGate.Active ? 1 : 0) + " op=" + (isPlace ? "add" : "del") + " id=" + seenId);
                }
                if (!SessionGate.Active) return;
                if (__args == null) return;
                string nm = __originalMethod == null ? "-" : __originalMethod.Name;
                try { if (__instance != null) FurnitureSync.CaptureFactory(__instance, nm); } catch { }
                bool place = nm.IndexOf("Place", StringComparison.OrdinalIgnoreCase) >= 0;
                int idx = place ? _placeIdx : _delIdx;
                if (idx < 0 || idx >= __args.Length) { GameBridge.Log("create_skip op=" + nm + " reason=no_id"); return; }
                object idObj = __args[idx];
                string id = null;
                try { id = GameBridge.Prop(idObj, "Id")?.ToString(); } catch { }
                if (string.IsNullOrEmpty(id)) { GameBridge.Log("create_skip op=" + nm + " reason=no_id"); return; }
                if (place)
                {
                    GameBridge.Log("create_place id=" + id);
                    FurnitureSync.QueueAddEvent(id);
                }
                else
                {
                    GameBridge.Log("create_delete id=" + id + " via=deleter");
                    if (FurnitureSync.Suppressed("del", id)) { GameBridge.Log("create_skip op=del reason=suppress id=" + id); return; }
                    FurnitureSync.SendDelNow(id);
                }
            }
            catch (Exception e) { GameBridge.Log("create_skip op=ex err=" + e.GetType().Name); }
        }
    }
}
