using System;
using System.Reflection;
using HarmonyLib;

namespace RoomPreview
{
    /// <summary>P4.8: swallow the known KeyNotFoundException from CurrentSelectRoomObjectSetter
    /// (stale selected placement id after guest snapshot swap).</summary>
    internal static class SelectGuardPatch
    {
        private static bool _tried;
        private static int _n;
        private static bool _banner;
        private static DateTime _logAt = DateTime.MinValue;

        public static void Ensure()
        {
            if (_tried) return;
            _tried = true;
            try
            {
                Type t = GameBridge.T("CurrentSelectRoomObjectSetter");
                if (t == null) { GameBridge.Log("p20_sel_patch install=fail err=type_missing"); return; }
                MethodInfo target = null;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name.IndexOf("SetSelectRoomObject", StringComparison.Ordinal) >= 0 &&
                        m.GetParameters().Length == 1) { target = m; break; }
                }
                if (target == null)
                {
                    // P6: the setter is an explicit interface implementation; resolve via interface map.
                    try
                    {
                        Type it = GameBridge.T("ICurrentSelectRoomObjectSetter");
                        if (it != null)
                        {
                            InterfaceMapping map = t.GetInterfaceMap(it);
                            for (int i = 0; i < map.InterfaceMethods.Length; i++)
                            {
                                if (map.InterfaceMethods[i].Name == "SetSelectRoomObject")
                                {
                                    target = map.TargetMethods[i];
                                    GameBridge.Log("p20_sel_patch via=iface_map target=" + target.Name);
                                    break;
                                }
                            }
                        }
                    }
                    catch { }
                }
                if (target == null) { GameBridge.Log("p20_sel_patch install=fail err=method_missing"); return; }
                if (PatchGate.Skip(target)) { GameBridge.Log("p20_sel_patch install=skip reason=async"); return; }
                var harmony = new HarmonyLib.Harmony("RoomPreview.p48sel");
                MethodInfo fin = typeof(SelectGuardPatch).GetMethod(nameof(Finalizer),
                    BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(target, finalizer: new HarmonyMethod(fin));
                GameBridge.Log("p20_sel_patch install=ok target=" + target.Name + " decl=" + t.FullName);
            }
            catch (Exception e)
            {
                GameBridge.Log("p20_sel_patch install=fail err=" + e.GetType().Name);
            }
        }

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception == null) return null;
            try
            {
                string msg = __exception.Message ?? "";
                string etn = __exception.GetType().Name ?? "";
                if (etn.IndexOf("KeyNotFound", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("KeyNotFoundException", StringComparison.Ordinal) >= 0 ||
                    msg.IndexOf("not present in the dictionary", StringComparison.Ordinal) >= 0)
                {
                    _n++;
                    bool logIt = _n <= 10 || (_n % 100 == 0);
                    if (logIt && DateTime.UtcNow >= _logAt)
                    {
                        _logAt = DateTime.UtcNow.AddSeconds(1);
                        GameBridge.Log("p20_sel_skip n=" + _n + " msg=KeyNotFound");
                    }
                    if (!_banner)
                    {
                        _banner = true;
                        try { EnterOverlay.ShowBanner("选择状态异常，已忽略"); } catch { }
                        GameBridge.Log("sel_guard_banner=1");
                    }
                    return null;
                }
            }
            catch { }
            return __exception;
        }
    }
}
