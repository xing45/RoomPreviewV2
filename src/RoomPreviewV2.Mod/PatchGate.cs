using System;
using System.Reflection;

namespace RoomPreview
{
    /// <summary>SP9-d176: global guard - never patch async / state-machine methods.</summary>
    internal static class PatchGate
    {
        public static bool IsAsync(MethodBase m)
        {
            try
            {
                MethodInfo mi = m as MethodInfo;
                if (mi != null)
                {
                    Type rt = mi.ReturnType;
                    string rn = rt == null ? "" : rt.Name;
                    if (rn.IndexOf("UniTask", StringComparison.Ordinal) >= 0) return true;
                    if (rn.IndexOf("ValueTask", StringComparison.Ordinal) >= 0) return true;
                    if (rn == "Task" || rn.StartsWith("Task`", StringComparison.Ordinal)) return true;
                    if (rn == "IEnumerator") return false;
                }
                Type dt = m == null ? null : m.DeclaringType;
                string dn = dt == null ? "" : dt.Name;
                if (dn.IndexOf("d__", StringComparison.Ordinal) >= 0) return true;
            }
            catch { }
            return false;
        }

        public static bool Skip(MethodBase m)
        {
            if (!IsAsync(m)) return false;
            try { GameBridge.Log("patch_skip m=" + (m == null ? "-" : m.Name) + " reason=async"); } catch { }
            return true;
        }
    }
}
