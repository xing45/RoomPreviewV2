using System;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;

namespace RoomPreview
{
    /// <summary>
    /// T-186b: separate user save clicks from idle auto-save without hooking b__16_1.
    /// Prefix on UnityEngine.UI.Button.Press; only the room-edit save button sets a 1s intent.
    /// Ctrl+F10 also marks the intent explicitly.
    /// </summary>
    internal static class SaveIntent
    {
        private static DateTime _until = DateTime.MinValue;
        private static IntPtr _button = IntPtr.Zero;
        private static bool _patched;
        private static DateTime _nextFind = DateTime.MinValue;

        public static void Mark(string via)
        {
            _until = DateTime.UtcNow.AddSeconds(1);
            Log("save_intent=1 via=" + via + " inEdit=" + (EnterRoom.InEditPhase ? 1 : 0));
        }

        public static bool Fresh => DateTime.UtcNow <= _until;

        /// <summary>T-238-412-C26: read-only patch state for diagnostics.</summary>
        public static bool Patched => _patched;

        public static void Ensure()
        {
            if (DateTime.UtcNow >= _nextFind)
            {
                _nextFind = DateTime.UtcNow.AddSeconds(2);
                if (_button == IntPtr.Zero) _button = GameBridge.FindRoomEditSaveButton();
            }
            if (_patched) return;
            try
            {
                Type bt = GameBridge.TFull("UnityEngine.UI.Button") ?? GameBridge.T("Button");
                if (bt == null) { Log("save_intent stage=type_missing"); return; }
                MethodInfo press = bt.GetMethod("Press",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                if (press == null) { Log("save_intent stage=press_missing"); return; }
                if (PatchGate.Skip(press)) { Log("save_intent stage=press_async"); return; }

                var harmony = new HarmonyLib.Harmony("RoomPreview.saveintent");
                MethodInfo pre = typeof(SaveIntent).GetMethod(nameof(Prefix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(press, prefix: new HarmonyMethod(pre));
                _patched = true;
                Log("save_intent patch=ok");
            }
            catch (Exception e) { Log("save_intent patch_fail err=" + e.GetType().Name); }
        }

        private static bool Prefix(object __instance)
        {
            try
            {
                var ob = __instance as Il2CppObjectBase;
                if (ob != null && _button != IntPtr.Zero && ob.Pointer == _button)
                {
                    Mark("button");
                    return true;
                }
                if (_button == IntPtr.Zero && EnterRoom.InEditPhase)
                {
                    string nm = null;
                    try
                    {
                        object go = GameBridge.Prop(__instance, "gameObject");
                        nm = GameBridge.Prop(go, "name") as string;
                    }
                    catch { }
                    if (string.IsNullOrEmpty(nm))
                    {
                        try { nm = GameBridge.Prop(__instance, "name") as string; } catch { }
                    }
                    string txt = null;
                    try { txt = GameBridge.Prop(__instance, "text") as string; } catch { }
                    if (string.IsNullOrEmpty(txt))
                    {
                        try { txt = GameBridge.Prop(__instance, "m_text") as string; } catch { }
                    }
                    if (ContainsSave(nm) || ContainsSave(txt)) Mark("button_name");
                }
            }
            catch { }
            return true;
        }

        private static bool ContainsSave(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.IndexOf("保存", StringComparison.Ordinal) >= 0 ||
                   s.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void Log(string s)
        {
            try { GameBridge.Log(s); } catch { }
        }
    }
}
