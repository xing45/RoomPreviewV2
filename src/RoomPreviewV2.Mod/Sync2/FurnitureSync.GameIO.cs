using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using RoomPreviewV2.Core;

namespace RoomPreview
{
    // V2 GameIO: all direct interaction with game objects / native layout lives here.
    // Copied-from-proven-offsets helpers, trimmed of the legacy scene scanning and echo logic.
    internal static partial class FurnitureSync
    {
        private static object _placedDict;
        private static object _handlerGetter;
        private static object _handlerGetterDi;
        private static object _cmdFactory;
        private static object _factory;
        private static object _container;
        private static object _restorer;
        private static DateTime _editApiAt = DateTime.MinValue;
        private static DateTime _editApiCacheAt = DateTime.MinValue;
        private static object _cachedDeleter;
        private static object _cachedRestorer;
        private static void InvalidateEditApiCache() { _editApiCacheAt = DateTime.MinValue; _cachedDeleter = null; _cachedRestorer = null; }
        private static DateTime _relinkLogAt = DateTime.MinValue;

        // On edit-scene unload every service captured from that scene's DI container (factory, dictionary reader,
        // handler getter, restorer/deleter, RoomObjectInfo) belongs to the dead scene. Drop them so the next
        // edit-scene entry resolves fresh instances instead of reusing proxies over destroyed objects.
        private static void ClearSceneApiCache()
        {
            _handlerGetter = null; _handlerGetterDi = null; _placedDict = null;
            _factory = null; _cmdFactory = null; _container = null; _restorer = null;
            _roomObjectInfo = null; _roomObjectInfoAt = DateTime.MinValue;
            _editApiAt = DateTime.MinValue;
            InvalidateEditApiCache();
            try { GameBridge.ResetContainerCache(); } catch { }
        }

        // The game's UserRoomDataV2.ApplyToUserRoomItem (0x124B160: List.FindIndex -> set_Item) and
        // PlacedRoomItemDeleter.Delete (0x127D2C0: List.Find -> List.Remove) both act on the FIRST entry with a
        // given id. Two sources can append the same id (our synchronous ListAdd in EnsureRecordInGame + the
        // game's RoomItemObjectRestorer.RestoreAsync, which List.Adds every restored placement into live URD
        // at 0x1212470-0x121250B), so normalise the live list to the first occurrence to keep the same
        // authoritative entry the game itself uses. Removes only later duplicates with an equal id.
        private static long _urdDedupLogAtTicks;
        private static int DedupeUrdList(object list)
        {
            int n = CountList(list);
            if (n < 2) return 0;
            var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var dropped = new List<string>();
            for (int i = 0; i < n; )
            {
                object pl = ListItem(list, i);
                string id = pl == null ? null : IdOr(pl);
                if (string.IsNullOrEmpty(id)) { i++; continue; }
                if (!first.ContainsKey(id)) { first[id] = i; i++; continue; }
                if (!ListRemoveAt(list, i)) break;
                dropped.Add(id);
                n--;
            }
            if (dropped.Count > 0 && DateTime.UtcNow.Ticks >= _urdDedupLogAtTicks)
            {
                _urdDedupLogAtTicks = DateTime.UtcNow.AddSeconds(1).Ticks;
                int show = Math.Min(4, dropped.Count);
                GameBridge.Log("v2_urd_dedup removed=" + dropped.Count + " remain=" + CountList(list) +
                    " ids=" + string.Join(",", dropped.GetRange(0, show).ToArray()));
            }
            return dropped.Count;
        }

        // ---------------- basic reflection ----------------
        private static IntPtr PtrOf(object o)
        {
            if (o == null) return IntPtr.Zero;
            try
            {
                var b = o as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase;
                if (b != null) return b.Pointer;
            }
            catch { }
            try { var p = o.GetType().GetProperty("Pointer"); if (p != null) return (IntPtr)p.GetValue(o); } catch { }
            try { var f = o.GetType().GetField("Pointer"); if (f != null) return (IntPtr)f.GetValue(o); } catch { }
            return IntPtr.Zero;
        }

        private static bool SamePtr(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            try { IntPtr pa = PtrOf(a), pb = PtrOf(b); return pa != IntPtr.Zero && pa == pb; } catch { return false; }
        }

        private static string Trunc(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            return s.Length > n ? s.Substring(0, n) : s;
        }

        private static string N(float f)
        {
            return f.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static bool TryF(string s, out float f)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f);
        }

        private static float NormDeg(float r)
        {
            if (float.IsNaN(r) || float.IsInfinity(r)) return 0f;
            r %= 360f; if (r < 0f) r += 360f;
            if (r >= 359.9995f) r = 0f;
            return r;
        }

        private static bool BadNum(float x, float y, float z, float r)
        {
            return float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || float.IsNaN(r) ||
                   float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z) || float.IsInfinity(r);
        }

        private static float F(object vec, string axis)
        {
            try
            {
                object v = GameBridge.Prop(vec, axis);
                if (v != null) return Convert.ToSingle(v);
            }
            catch { }
            return float.NaN;
        }

        private static object RetypeOf(string typeName, IntPtr ptr)
        {
            try
            {
                Type t = GameBridge.T(typeName);
                if (t == null || ptr == IntPtr.Zero) return null;
                return Activator.CreateInstance(t, new object[] { ptr });
            }
            catch { return null; }
        }

        private static object InvokeRet(object obj, string name, params object[] args)
        {
            if (obj == null) return null;
            try
            {
                int want = args == null ? 0 : args.Length;
                foreach (MethodInfo m in obj.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != name) continue;
                    var ps = m.GetParameters();
                    if (ps.Length != want) continue;
                    bool fit = true;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        object a = args[i];
                        if (a == null) { if (ps[i].ParameterType.IsValueType) { fit = false; break; } continue; }
                        if (!ps[i].ParameterType.IsInstanceOfType(a)) { fit = false; break; }
                    }
                    if (!fit) continue;
                    try { return m.Invoke(obj, args); } catch { }
                }
            }
            catch { }
            return null;
        }

        private static string _invoke2Err = "no_method";
        private static bool Invoke2(object obj, string name, object a1, object a2)
        {
            _invoke2Err = "no_method";
            if (obj == null) return false;
            try
            {
                foreach (MethodInfo m in obj.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != name) continue;
                    var ps = m.GetParameters();
                    if (ps.Length != 2) continue;
                    if (a1 == null || !ps[0].ParameterType.IsInstanceOfType(a1)) { _invoke2Err = "arg0_type"; continue; }
                    object b2 = a2;
                    if (a2 != null && !ps[1].ParameterType.IsInstanceOfType(a2))
                    {
                        try { b2 = ps[1].ParameterType.IsValueType ? Activator.CreateInstance(ps[1].ParameterType) : a2; }
                        catch { b2 = a2; }
                    }
                    try { m.Invoke(obj, new[] { a1, b2 }); return true; }
                    catch (Exception e)
                    {
                        Exception ie = e;
                        if (e is TargetInvocationException && e.InnerException != null) ie = e.InnerException;
                        _invoke2Err = ie.GetType().Name;
                    }
                }
            }
            catch (Exception e) { _invoke2Err = e.GetType().Name; }
            return false;
        }

        private static bool Invoke(object obj, string name, object arg = null)
        {
            if (obj == null) return false;
            try
            {
                foreach (MethodInfo m in obj.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != name) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (arg == null && ps.Length != 0) continue;
                    if (arg != null && ps.Length != 1) continue;
                    m.Invoke(obj, arg == null ? null : new[] { arg });
                    return true;
                }
            }
            catch { }
            return false;
        }

        // ---------------- id and list helpers ----------------
        private static string StrId(object idObj)
        {
            if (idObj == null) return null;
            try
            {
                object v = GameBridge.Prop(idObj, "Id");
                if (v != null) return v.ToString();
            }
            catch { }
            return null;
        }

        private static string IdOr(object data)
        {
            if (data == null) return null;
            try { return StrId(GameBridge.Prop(data, "RoomItemPlacementId")); } catch { return null; }
        }

        private static object MakePlacementId(string id)
        {
            try
            {
                Type t = GameBridge.T("RoomItemPlacementId");
                if (t == null) return null;
                foreach (ConstructorInfo ci in t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = ci.GetParameters();
                    if (ps.Length != 1 || ps[0].ParameterType != typeof(string)) continue;
                    try { return ci.Invoke(new object[] { id }); } catch { }
                }
            }
            catch { }
            return null;
        }

        private static object MakeZoneId(string zone)
        {
            try
            {
                Type zt = GameBridge.T("RoomPlaceZoneId");
                if (zt == null) return null;
                foreach (ConstructorInfo ci in zt.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = ci.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType == typeof(string))
                        return ci.Invoke(new object[] { zone });
                }
            }
            catch { }
            return null;
        }

        public static int CountList(object list)
        {
            if (list == null) return -1;
            try
            {
                var m = list.GetType().GetMethod("get_Count", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (m != null)
                {
                    object v = m.Invoke(list, null);
                    if (v != null) return Convert.ToInt32(v);
                }
            }
            catch { }
            try
            {
                object c = GameBridge.Prop(list, "Count");
                if (c != null) return Convert.ToInt32(c);
            }
            catch { }
            try
            {
                var il = list as System.Collections.IList;
                if (il != null) return il.Count;
            }
            catch { }
            try
            {
                IntPtr ptr = PtrOf(list);
                if (ptr != IntPtr.Zero)
                {
                    int n = Marshal.ReadInt32(ptr, 0x18);
                    if (n >= 0 && n <= 100000) return n;
                }
            }
            catch { }
            return -1;
        }

        private static object ListItem(object list, int i)
        {
            if (list == null) return null;
            try
            {
                var m = list.GetType().GetMethod("get_Item", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(int) }, null);
                if (m != null) return m.Invoke(list, new object[] { i });
            }
            catch { }
            try
            {
                var p = list.GetType().GetProperty("Item", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (p != null) return p.GetValue(list, new object[] { i });
            }
            catch { }
            return null;
        }

        private static bool ListRemoveAt(object list, int i)
        {
            if (list == null) return false;
            try
            {
                var m = list.GetType().GetMethod("RemoveAt", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(int) }, null);
                if (m != null) { m.Invoke(list, new object[] { i }); return true; }
            }
            catch { }
            return false;
        }

        private static bool ListAdd(object list, object item)
        {
            if (list == null || item == null) return false;
            try
            {
                var m = list.GetType().GetMethod("Add", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (m != null && m.GetParameters().Length == 1) { m.Invoke(list, new[] { item }); return true; }
            }
            catch { }
            return false;
        }




        public static object UnwrapUrd(object o)
        {
            if (o == null) return null;
            string cn = "-";
            try { cn = GameBridge.ClassName(o); } catch { }
            if (cn == "UserRoomDataV2") return o;
            if (cn != "CurrentUserRoomData") return o;
            object inner = null;
            try { inner = GameBridge.Prop(o, "UserRoomData"); } catch { }
            if (inner == null) { try { inner = GameBridge.Prop(o, "<UserRoomData>k__BackingField"); } catch { } }
            return inner ?? o;
        }

        public static object GetItemList(object urd, string tag)
        {
            if (urd == null) return null;
            object list = null;
            try { list = GameBridge.Prop(urd, "UserRoomItemPlacementDataList"); } catch { }
            if (list == null) { try { list = GameBridge.Prop(urd, "<UserRoomItemPlacementDataList>k__BackingField"); } catch { } }
            if (list == null)
            {
                try
                {
                    IntPtr p = PtrOf(urd);
                    if (p != IntPtr.Zero)
                    {
                        IntPtr lp = Marshal.ReadIntPtr(p, 0x18);
                        if (lp != IntPtr.Zero)
                        {
                            Type et = GameBridge.T("UserRoomItemPlacementData");
                            list = GameBridge.ManagedListFor(lp, et);
                        }
                    }
                }
                catch { }
            }
            return list;
        }

        private static object UrdList()
        {
            object urd = HostUrd ?? GetCurrentUrd();
            if (urd == null) return null;
            return GetItemList(urd, "v2");
        }

        private static object FindUrdDataInList(object list, string id)
        {
            if (list == null || string.IsNullOrEmpty(id)) return null;
            int n = CountList(list);
            for (int i = 0; i < n; i++)
            {
                object pl = ListItem(list, i);
                if (pl == null) continue;
                if (string.Equals(IdOr(pl), id, StringComparison.OrdinalIgnoreCase)) return pl;
            }
            return null;
        }

        private static object FindUrdData(string id)
        {
            return FindUrdDataInList(UrdList(), id);
        }

        private static bool IdExistsInUrd(object list, string id)
        {
            return FindUrdDataInList(list, id) != null;
        }


        // ---------------- URD binding ----------------
        private static DateTime _hostUrdCheckAt = DateTime.MinValue;

        public static string BindHostUrd(object urd, out int n)
        {
            n = -1;
            string src = "prop";
            try
            {
                urd = UnwrapUrd(urd);
                object cand = urd;
                bool have = false;
                if (cand != null)
                {
                    object list = null;
                    try { list = GameBridge.Prop(cand, "UserRoomItemPlacementDataList"); } catch { }
                    n = CountList(list);
                    if (list != null && n >= 0) have = true;
                    if (!have)
                    {
                        object inner = null;
                        try { inner = GameBridge.Prop(cand, "UserRoomData"); } catch { }
                        if (inner != null && !ReferenceEquals(inner, cand))
                        {
                            cand = inner; src = "inner";
                            list = null; try { list = GameBridge.Prop(cand, "UserRoomItemPlacementDataList"); } catch { }
                            n = CountList(list);
                            if (list != null && n >= 0) have = true;
                        }
                    }
                }
                if (!have)
                {
                    src = "live";
                    object live = null;
                    try { live = GameBridge.GetCurrentUserRoomData(null, out _, out _); } catch { }
                    live = UnwrapUrd(live);
                    if (live != null)
                    {
                        object ll = null; try { ll = GameBridge.Prop(live, "UserRoomItemPlacementDataList"); } catch { }
                        int ln = CountList(ll);
                        n = ln;
                        if (ll != null && ln >= 0) { cand = live; have = true; }
                    }
                }
                if (have && cand != null) HostUrd = cand;
                GameBridge.Log("hosturd_bind src=" + src + " n=" + n + " type=" + (cand == null ? "-" : GameBridge.ClassName(cand)));
            }
            catch { return "err"; }
            return src;
        }

        public static int HostUrdCount()
        {
            try { return CountList(GetItemList(HostUrd, "count")); } catch { return -1; }
        }

        private static string Ptr6(object o)
        {
            try { long p = GameBridge.PtrOf(o); return p == 0 ? "-" : "0x" + p.ToString("x"); } catch { return "-"; }
        }

        private static bool HasUrdList(object urd)
        {
            try
            {
                if (urd == null) return false;
                object l = GameBridge.Prop(urd, "UserRoomItemPlacementDataList");
                return l != null && CountList(l) >= 0;
            }
            catch { return false; }
        }

        // The edit scene's commands (CreatePlaceCommand/CreateMoveCommand/deleter/native undo/redo) mutate
        // CurrentUserRoomData.UserRoomData.UserRoomItemPlacementDataList through the DI reader that wraps
        // RoomSceneVariables.CurrentUserRoomDataVariable (RoomSceneVariables.get_CurrentUserRoomData RVA 0x127ECD0
        // = CurrentUserRoomDataVariable.Read().UserRoomData). EnterRoom.CurrentFriendUrd / config.RoomData is only
        // the pre-scene injected object and may be a DIFFERENT UserRoomDataV2 instance: binding the engine to it
        // would watch a stale copy while the game edits another one. Live object always wins.
        private static object ResolveLiveUrd(out string via)
        {
            via = "-";
            // 1) ground truth: the edit command factory's own reader (_currentUserRoomDataReader@0x10). This is
            // literally the object PlacedRoomItemCommandFactory.ApplyToUserRoomItem (0x1279B50) writes, so binding
            // it makes "bound URD == URD written by game commands" true by construction.
            try
            {
                object f = _cmdFactory ?? _factory;
                if (f != null)
                {
                    object reader = GameBridge.Prop(f, "_currentUserRoomDataReader");
                    if (reader != null)
                    {
                        object cur = null;
                        try
                        {
                            MethodInfo rm = reader.GetType().GetMethod("Read", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                            if (rm != null) cur = rm.Invoke(reader, null);
                        }
                        catch { }
                        if (cur == null) { try { cur = GameBridge.Prop(reader, "Value"); } catch { } }
                        object urd = UnwrapUrd(cur);
                        if (urd != null && HasUrdList(urd)) { via = "factory"; return urd; }
                    }
                }
            }
            catch { }
            try
            {
                object urd = GetCurrentUrd();
                if (urd != null && HasUrdList(urd)) { via = "live"; return urd; }
            }
            catch { }
            try
            {
                object cur = GameBridge.GetCurrentUserRoomData(null, out _, out _);
                object urd = UnwrapUrd(cur);
                if (urd != null && HasUrdList(urd)) { via = "live_prop"; return urd; }
            }
            catch { }
            try
            {
                object f = UnwrapUrd(EnterRoom.CurrentFriendUrd);
                if (f != null && HasUrdList(f)) { via = "friend"; return f; }
            }
            catch { }
            return null;
        }

        private static void HostUrdTick()
        {
            if (!SessionGate.Active) return;
            if (DateTime.UtcNow < _hostUrdCheckAt) return;
            _hostUrdCheckAt = DateTime.UtcNow.AddSeconds(1);
            try
            {
                string via;
                object cur = ResolveLiveUrd(out via);
                // d303: for a guest the live room URD can be the guest OWN room (still standing in S_RoomScene
                // right before InjectReenter pushes title; guest log 05:26:47.704 old=- new=<own 0-item> clobbered
                // the 14-item friend URD -> reload_set host=0). Prefer the injected friend URD while it has more items.
                bool guestNow = false;
                try { guestNow = GuestSession.Guest || P3Link.GuestActive; } catch { }
                if (guestNow)
                {
                    object fu = null;
                    try { fu = UnwrapUrd(EnterRoom.CurrentFriendUrd); } catch { }
                    if (fu != null && HasUrdList(fu))
                    {
                        int fn = -1, cn = -1;
                        try { fn = CountList(GetItemList(fu, "tick_friend")); } catch { }
                        try { if (cur != null) cn = CountList(GetItemList(cur, "tick_live")); } catch { }
                        if (cur == null || !SamePtr(fu, cur))
                        {
                            if (cn < 0 || fn > cn) { cur = fu; via = "friend_guest"; }
                        }
                    }
                }
                if (cur == null) return;
                object list = null; try { list = GetItemList(cur, "tick"); } catch { }
                if (list == null || CountList(list) < 0) return;
                if (HostUrd != null && SamePtr(HostUrd, cur))
                {
                    // same URD object: watch for the item list itself being replaced (room data reset)
                    if (_engineInit && _engineListObj != null && !SamePtr(list, _engineListObj))
                    {
                        if (_listDriftObj == null || !SamePtr(list, _listDriftObj))
                        {
                            _listDriftObj = list; _listDriftSince = DateTime.UtcNow;
                            GameBridge.Log("hosturd_list_drift old=" + Ptr6(_engineListObj) + "/" + CountList(_engineListObj) +
                                " new=" + Ptr6(list) + "/" + CountList(list));
                        }
                        else if ((DateTime.UtcNow - _listDriftSince).TotalMilliseconds >= 800)
                        {
                            _listDriftObj = null; _listDriftSince = DateTime.MinValue;
                            GameBridge.Log("hosturd_list_rebind n=" + CountList(list));
                            ResetEngineState("urd_list_changed");
                        }
                    }
                    else if (_listDriftObj != null) { _listDriftObj = null; _listDriftSince = DateTime.MinValue; }
                    return;
                }
                object oldList = null; try { oldList = HostUrd == null ? null : GetItemList(HostUrd, "tick_old"); } catch { }
                GameBridge.Log("hosturd_rebind src=tick via=" + via +
                    " old=" + Ptr6(HostUrd) + " new=" + Ptr6(cur) +
                    " list_old=" + Ptr6(oldList) + "/" + (oldList == null ? "u" : CountList(oldList).ToString()) +
                    " list_new=" + Ptr6(list) + "/" + CountList(list));
                _listDriftObj = null; _listDriftSince = DateTime.MinValue;
                HostUrd = cur;
            }
            catch { }
        }

        private static object GetCurrentUrd()
        {
            object fallback = null;
            try
            {
                string act = "?"; bool editL = false;
                try { act = GameBridge.ActiveSceneName() ?? "?"; } catch { }
                try { editL = GameBridge.IsEditSceneLoaded(); } catch { }
                if (!editL && act != "S_RoomScene") return null;
                object cur = null;
                try { cur = GameBridge.GetCurrentUserRoomData(null, out _, out _); } catch { }
                object urd = UnwrapUrd(cur);
                if (urd != null)
                {
                    try { if (GameBridge.Prop(urd, "UserRoomItemPlacementDataList") != null || GameBridge.Prop(urd, "UserCustomRoomItemDataList") != null) return urd; } catch { }
                    fallback = urd;
                }
                Type rt = GameBridge.T("CurrentUserRoomData");
                Type open = GameBridge.T("IVariableReader`1");
                if (rt == null || open == null) return fallback;
                object reader = null;
                try { reader = GameBridge.Resolve(open.MakeGenericType(rt)); } catch { }
                if (reader == null) return fallback;
                var m = reader.GetType().GetMethod("Read", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                object v = m != null ? m.Invoke(reader, null) : GameBridge.Prop(reader, "Value");
                object u2 = UnwrapUrd(v);
                return u2 ?? fallback;
            }
            catch { return fallback; }
        }

        // ---------------- native data layout (proven offsets) ----------------
        // UserRoomItemPlacementData: PlacedPosition hasValue@0x28 x@0x2C y@0x30 z@0x34; PlacedRotation@0x38;
        // VerticalOffset@0x48 / RotationSpeed@0x50 / Scale@0x58 (Nullable<float>: hasValue byte, float at +4).
        private static bool ReadDataPos(object data, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            try
            {
                long dp = GameBridge.PtrOf(data);
                if (dp == 0) return false;
                var p = (IntPtr)dp;
                if (Marshal.ReadByte(p, 0x28) == 0) return false;
                x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(p, 0x2C));
                y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(p, 0x30));
                z = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(p, 0x34));
                if (BadNum(x, y, z, 0f)) return false;
                return true;
            }
            catch { return false; }
        }

        private static void WriteNative(object data, float x, float y, float z, float rot)
        {
            try
            {
                long dp = GameBridge.PtrOf(data);
                if (dp == 0) return;
                var p = (IntPtr)dp;
                Marshal.WriteInt32(p, 0x2C, BitConverter.SingleToInt32Bits(x));
                Marshal.WriteInt32(p, 0x30, BitConverter.SingleToInt32Bits(y));
                Marshal.WriteInt32(p, 0x34, BitConverter.SingleToInt32Bits(z));
                Marshal.WriteByte(p, 0x28, 1);
                Marshal.WriteInt32(p, 0x38, BitConverter.SingleToInt32Bits(rot));
            }
            catch { }
        }

        private static int NullableFloatOffset(string prop)
        {
            if (prop == "VerticalOffset") return 0x48;
            if (prop == "RotationSpeed") return 0x50;
            if (prop == "Scale") return 0x58;
            return -1;
        }

        private static float? ReadNullableF(object data, string prop)
        {
            if (data == null) return null;
            try
            {
                long dp = GameBridge.PtrOf(data);
                int off = NullableFloatOffset(prop);
                if (dp != 0 && off > 0)
                {
                    var p = (IntPtr)dp;
                    if (Marshal.ReadByte(p, off) == 0) return null;
                    float nf = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(p, off + 4));
                    if (float.IsNaN(nf) || float.IsInfinity(nf)) return null;
                    return nf;
                }
            }
            catch { }
            try
            {
                object v = GameBridge.Prop(data, prop);
                if (v == null) return null;
                object hv = GameBridge.Prop(v, "HasValue");
                bool has = true; try { if (hv != null) has = Convert.ToBoolean(hv); } catch { }
                if (!has) return null;
                object inner = GameBridge.Prop(v, "Value") ?? v;
                float f = Convert.ToSingle(inner);
                if (float.IsNaN(f) || float.IsInfinity(f)) return null;
                return f;
            }
            catch { return null; }
        }

        private static object MakeNullableFObj(float? v)
        {
            try
            {
                if (v.HasValue) return Activator.CreateInstance(typeof(Il2CppSystem.Nullable<float>), new object[] { v.Value });
                return Activator.CreateInstance(typeof(Il2CppSystem.Nullable<float>));
            }
            catch { return null; }
        }

        private static bool SetNullableF(object obj, string prop, float? v)
        {
            if (obj == null) return false;
            try
            {
                long dp = GameBridge.PtrOf(obj);
                int off = NullableFloatOffset(prop);
                if (dp != 0 && off > 0)
                {
                    var p = (IntPtr)dp;
                    Marshal.WriteInt32(p, off + 4, v.HasValue ? BitConverter.SingleToInt32Bits(v.Value) : 0);
                    Marshal.WriteByte(p, off, v.HasValue ? (byte)1 : (byte)0);
                    float? back = ReadNullableF(obj, prop);
                    return v.HasValue ? (back.HasValue && Math.Abs(back.Value - v.Value) < 0.001f) : !back.HasValue;
                }
            }
            catch { }
            try
            {
                object nv = MakeNullableFObj(v);
                if (nv == null) return false;
                var p = obj.GetType().GetProperty(prop, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (p != null && p.CanWrite) { p.SetValue(obj, nv); return true; }
            }
            catch { }
            return false;
        }

        private static bool SetNullableVector3(object obj, string field, float x, float y, float z)
        {
            if (obj == null) return false;
            try
            {
                long dp = GameBridge.PtrOf(obj);
                if (dp != 0 && field == "PlacedPosition")
                {
                    var p = (IntPtr)dp;
                    Marshal.WriteInt32(p, 0x2C, BitConverter.SingleToInt32Bits(x));
                    Marshal.WriteInt32(p, 0x30, BitConverter.SingleToInt32Bits(y));
                    Marshal.WriteInt32(p, 0x34, BitConverter.SingleToInt32Bits(z));
                    Marshal.WriteByte(p, 0x28, 1);
                    float bx, by, bz;
                    bool got = ReadDataPos(obj, out bx, out by, out bz);
                    bool eq = got && Math.Abs(bx - x) < 1e-3f && Math.Abs(by - y) < 1e-3f && Math.Abs(bz - z) < 1e-3f;
                    if (!eq) GameBridge.Log("pos_set FAIL want=" + N(x) + "," + N(y) + "," + N(z) + " got=" + (got ? N(bx) + "," + N(by) + "," + N(bz) : "-"));
                    return eq;
                }
            }
            catch { }
            return false;
        }

        private static bool ReadPos(object data, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (data == null) return false;
            if (ReadDataPos(data, out x, out y, out z)) return true;
            try
            {
                object p = GameBridge.Prop(data, "PlacedPosition");
                if (p == null) return false;
                object hv = GameBridge.Prop(p, "HasValue");
                bool has = true; try { if (hv != null) has = Convert.ToBoolean(hv); } catch { }
                if (!has) return false;
                object inner = null; try { inner = GameBridge.Prop(p, "Value"); } catch { }
                if (inner != null) p = inner;
                x = F(p, "x"); y = F(p, "y"); z = F(p, "z");
                if (BadNum(x, y, z, 0f)) return false;
                return true;
            }
            catch { return false; }
        }

        private static bool SetIdField(object pl, string field, string id)
        {
            try
            {
                var prop = pl.GetType().GetProperty(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                Type ft = prop == null ? null : prop.PropertyType;
                if (ft == null) return false;
                object idObj = null;
                foreach (ConstructorInfo ci in ft.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = ci.GetParameters();
                    if (ps.Length != 1 || ps[0].ParameterType != typeof(string)) continue;
                    try { idObj = ci.Invoke(new object[] { id }); } catch { }
                    break;
                }
                if (idObj == null) return false;
                try { prop.SetValue(pl, idObj); } catch { }
                try
                {
                    var bf = pl.GetType().GetField("<" + field + ">k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (bf != null) bf.SetValue(pl, idObj);
                }
                catch { }
                return true;
            }
            catch { return false; }
        }

        private static bool ClearParentPlacementId(object data)
        {
            if (data == null) return false;
            try
            {
                var pbf = data.GetType().GetField("<ParentRoomItemPlacementId>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pbf != null) pbf.SetValue(data, null);
            }
            catch { }
            try
            {
                var pbf2 = data.GetType().GetField("_ParentRoomItemPlacementId_k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pbf2 != null) pbf2.SetValue(data, null);
            }
            catch { }
            try { GameBridge.SetProp(data, "ParentRoomItemPlacementId", null); } catch { }
            string chk = "";
            try { chk = StrId(GameBridge.Prop(data, "ParentRoomItemPlacementId")) ?? ""; } catch { }
            return chk.Length == 0;
        }

        private static bool ParentFieldIs(object data, string parent)
        {
            try
            {
                string chk = StrId(GameBridge.Prop(data, "ParentRoomItemPlacementId")) ?? "";
                return string.Equals(chk, parent ?? "", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static bool SetParentPlacementId(object data, string parent)
        {
            if (data == null) return false;
            if (string.IsNullOrEmpty(parent) || parent == "-") return ClearParentPlacementId(data);
            object pid = MakePlacementId(parent);
            if (pid == null) return false;
            try { GameBridge.SetProp(data, "ParentRoomItemPlacementId", pid); if (ParentFieldIs(data, parent)) return true; } catch { }
            try
            {
                var pbf = data.GetType().GetField("<ParentRoomItemPlacementId>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pbf != null) { pbf.SetValue(data, pid); if (ParentFieldIs(data, parent)) return true; }
            }
            catch { }
            try
            {
                var pbf2 = data.GetType().GetField("_ParentRoomItemPlacementId_k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pbf2 != null) { pbf2.SetValue(data, pid); if (ParentFieldIs(data, parent)) return true; }
            }
            catch { }
            try { Invoke(data, "UpdateParentPlacementId", pid); if (ParentFieldIs(data, parent)) return true; } catch { }
            return false;
        }

        private static void RelinkHandlerData(object handler, object data)
        {
            try
            {
                if (handler == null || data == null) return;
                object cur = null;
                try { cur = GameBridge.Prop(handler, "UserRoomItemPlacementData"); } catch { }
                if (cur != null && SamePtr(cur, data)) return;
                Invoke(handler, "SetUserRoomItemPlacementData", data);
                if (DateTime.UtcNow >= _relinkLogAt)
                {
                    object after = null;
                    try { after = GameBridge.Prop(handler, "UserRoomItemPlacementData"); } catch { }
                    if (after == null || !SamePtr(after, data))
                    {
                        _relinkLogAt = DateTime.UtcNow.AddSeconds(5);
                        GameBridge.Log("relink_fail after=" + (after != null ? 1 : 0));
                    }
                }
            }
            catch { }
        }

        // ---------------- handler registry: getter/dict by id only (no scene scan) ----------------
        public static void CaptureFactory(object factory, string src)
        {
            try
            {
                if (factory == null) return;
                _cmdFactory = factory;
                object reader = null; try { reader = GameBridge.Prop(factory, "_currentPlacedRoomObjectsReader"); } catch { }
                object getter = null; try { getter = GameBridge.Prop(factory, "_placedRoomItemObjectHandlerGetter"); } catch { }
                object rest = null; try { rest = GameBridge.Prop(factory, "_roomItemObjectRestorer"); } catch { }
                if (getter != null) _handlerGetter = getter;
                if (rest != null) _restorer = rest;
                if (reader != null)
                {
                    try
                    {
                        object cpo = null;
                        var rm = reader.GetType().GetMethod("Read", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                        if (rm != null) cpo = rm.Invoke(reader, null);
                        object d = cpo == null ? null : GameBridge.Prop(cpo, "PlacedRoomObjects");
                        if (d != null) _placedDict = d;
                    }
                    catch { }
                }
                if (DateTime.UtcNow >= _selLogAt)
                {
                    _selLogAt = DateTime.UtcNow.AddSeconds(10);
                    GameBridge.Log("factory_cap getter=" + (_handlerGetter != null ? 1 : 0) + " restorer=" + (_restorer != null ? 1 : 0) + " dict=" + (_placedDict != null ? 1 : 0) + " src=" + (src ?? "-"));
                }
            }
            catch { }
        }
        private static DateTime _selLogAt = DateTime.MinValue;

        private static object DictGet(object dict, string id)
        {
            try
            {
                if (dict == null) return null;
                object key = MakePlacementId(id);
                foreach (MethodInfo m in dict.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "TryGetValue" || m.GetParameters().Length != 2) continue;
                    object[] args = { key, null };
                    object okv = m.Invoke(dict, args);
                    if (okv is bool b && b) return args[1];
                }
                foreach (MethodInfo m in dict.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "ContainsKey" || m.GetParameters().Length != 1) continue;
                    object okv = m.Invoke(dict, new[] { key });
                    if (okv is bool b2 && b2)
                    {
                        var ip = dict.GetType().GetProperty("Item", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (ip != null) return ip.GetValue(dict, new object[] { key });
                    }
                }
            }
            catch { }
            return null;
        }

        private static object GetterFrom(object getter, string id)
        {
            try
            {
                if (getter == null) return null;
                object key = MakePlacementId(id);
                foreach (MethodInfo m in getter.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name.IndexOf("GetPlacedRoomItemObject", StringComparison.Ordinal) < 0) continue;
                    if (m.GetParameters().Length != 1) continue;
                    return m.Invoke(getter, new[] { key });
                }
            }
            catch { }
            return null;
        }

        private static object GetterGet(string id)
        {
            object h = null;
            try { h = GetterFrom(_handlerGetter, id); } catch { }
            if (!IsLiveHandlerObj(h) && _handlerGetterDi != null && !ReferenceEquals(_handlerGetterDi, _handlerGetter))
            {
                try { h = GetterFrom(_handlerGetterDi, id); } catch { }
            }
            return h;
        }

        // Read-only fallback for a single id (local placement whose handler the getter has not registered
        // yet). Never deletes/scans for ghosts; only returns the handler whose placement data id matches.
        private static DateTime _exactScanAt = DateTime.MinValue;
        private static object FindHandlerByExactIdScan(string id)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return null;
                // d299: callers (PumpPendingCreates/PumpTombstones/GetHandlerForLocalAdd) retry every tick while a
                // handler is missing; a full Resources.FindObjectsOfTypeAll scan 10x/s is a main-thread hitch.
                if (DateTime.UtcNow < _exactScanAt) return null;
                _exactScanAt = DateTime.UtcNow.AddMilliseconds(400);
                Type ht = GameBridge.T("RoomItemObjectHandler");
                if (ht == null) return null;
                var arr = Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.From(ht));
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    object o = null; try { o = arr[i]; } catch { continue; }
                    if (!IsLiveHandlerObj(o)) continue;
                    object d = null; try { d = GameBridge.Prop(o, "UserRoomItemPlacementData"); } catch { }
                    if (d != null && string.Equals(IdOr(d), id, StringComparison.OrdinalIgnoreCase)) return o;
                }
            }
            catch { }
            return null;
        }

        // RoomItemObjectHandler.Init (0x11F36A0) writes _userRoomItem at +0xD0 (with data@0xC8, parentZone@0xD8).
        // The game's restorer adds the handler to PlacedRoomObjects BEFORE awaiting
        // InitRoomItemObjectAsync (Init -> SetParentAsync -> custom applier); _userRoomItem != 0 proves Init ran.
        private static bool HandlerHasUserRoomItem(object h)
        {
            try
            {
                IntPtr hp = PtrOf(h);
                if (hp == IntPtr.Zero) return false;
                return Marshal.ReadIntPtr(hp, 0xD0) != IntPtr.Zero;
            }
            catch { return true; }
        }

        private static bool IsLiveHandlerObj(object h)
        {
            try
            {
                if (h == null || !GameBridge.IsUnityAlive(h)) return false;
                var c = h as UnityEngine.Component;
                if (c == null) return false;
                var tr = c.transform;
                if (tr == null) return false;
                var go = c.gameObject;
                if (go == null || !GameBridge.IsUnityAlive(go)) return false;
                return true;
            }
            catch { return false; }
        }

        private static UnityEngine.Transform HandlerTransform(object h)
        {
            try
            {
                if (!GameBridge.IsUnityAlive(h)) return null;
                var c = h as UnityEngine.Component;
                return c == null ? null : c.transform;
            }
            catch { return null; }
        }

        private static object GetHandlerById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            object h = null;
            try { h = GetterGet(id); } catch { }
            if (!IsLiveHandlerObj(h)) { try { h = DictGet(_placedDict, id); } catch { } }
            if (!IsLiveHandlerObj(h)) return null;
            return h;
        }

        private static object GetHandlerForLocalAdd(string id)
        {
            object h = GetHandlerById(id);
            if (!IsLiveHandlerObj(h)) { try { h = FindHandlerByExactIdScan(id); } catch { } }
            return IsLiveHandlerObj(h) ? h : null;
        }

        // Best-effort removal from the captured placed-objects dictionary after a delete so a later restore
        // for the same id cannot resolve the old (hidden, about-to-be-destroyed) handler.
        private static void ForgetPlacedDict(string id)
        {
            try
            {
                if (_placedDict == null || string.IsNullOrEmpty(id)) return;
                object key = MakePlacementId(id);
                if (key == null) return;
                foreach (MethodInfo m in _placedDict.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "Remove" || m.GetParameters().Length != 1) continue;
                    m.Invoke(_placedDict, new[] { key });
                    return;
                }
            }
            catch { }
        }

        private static DateTime _attachSkipAt = DateTime.MinValue;
        private static void LogAttachSkip(string cid, string why, string detail)
        {
            if (DateTime.UtcNow < _attachSkipAt) return;
            _attachSkipAt = DateTime.UtcNow.AddSeconds(1);
            GameBridge.Log("attach_skip id=" + (cid ?? "-") + " reason=" + why + " err=" + (detail ?? "-"));
        }

        private static object _roomObjectInfo;
        private static DateTime _roomObjectInfoAt = DateTime.MinValue;
        private static DateTime _rootAttachFailLogAt = DateTime.MinValue;
        private static string _rootAttachLastDiag = "-";

        // RoomObjectInfo (room scene MonoBehaviour) exposes the ROOM-LEVEL zone parent transform:
        // GetRoomItemParentTransform(RoomPlaceZoneId) RVA 0x12E0E00 -> linkage(0x38).CreateParentTransformIfNecessary(
        // _roomItemParentTransform(0x40), zone). Handler.GetRoomItemParentTransform(zone) is the CHILD anchor of
        // that handler (for items placed on it), so using it on the item itself parents it under its own descendant.
        private static object GetRoomObjectInfo()
        {
            string via;
            return ResolveRoomObjectInfo(out via);
        }

        // d301: resolve + record HOW the RoomObjectInfo was obtained (cache / reader / di_resolve / scan / scan_any /
        // di_direct / none) so a failing furniture->floor detach can be diagnosed from logs.
        private static object ResolveRoomObjectInfo(out string via)
        {
            via = "none";
            try
            {
                if (_roomObjectInfo != null && GameBridge.IsUnityAlive(_roomObjectInfo)) { via = "cache"; return _roomObjectInfo; }
                if (DateTime.UtcNow < _roomObjectInfoAt) { via = "negcache"; return null; }
                _roomObjectInfoAt = DateTime.UtcNow.AddSeconds(1);
                Type ot = GameBridge.T("RoomObjectInfo");
                if (ot == null) { via = "no_type"; return null; }
                // 1) DI variable reader IVariableReader<RoomObjectInfo>
                try
                {
                    Type open = GameBridge.T("IVariableReader`1");
                    if (open != null)
                    {
                        Type closed = open.MakeGenericType(ot);
                        object reader = null;
                        try { reader = GameBridge.Resolve(closed); } catch { }
                        if (reader == null) { try { reader = DiResolve(_container, closed); } catch { } }
                        if (reader != null)
                        {
                            object v = null;
                            try
                            {
                                MethodInfo rm = reader.GetType().GetMethod("Read", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                                if (rm != null) v = rm.Invoke(reader, null);
                                if (v == null) v = GameBridge.Prop(reader, "Value");
                            }
                            catch { }
                            bool inScene = false;
                            try
                            {
                                var mono = v as UnityEngine.MonoBehaviour;
                                if (mono != null)
                                {
                                    var sc = mono.gameObject.scene;
                                    inScene = sc.IsValid() && sc.isLoaded;
                                }
                            }
                            catch { }
                            if (v != null && inScene && GameBridge.IsUnityAlive(v))
                            {
                                object tv = v.GetType() == ot ? v : (GameBridge.Retype(v, ot) ?? v);
                                _roomObjectInfo = tv; via = "reader"; return tv;
                            }
                        }
                    }
                }
                catch { }
                // 2) scene scan (Resources.FindObjectsOfTypeAll): prefer a loaded-scene object, else accept any alive one
                try
                {
                    var arr = FindAllOf("RoomObjectInfo");
                    object cand = null;
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        object o = null; try { o = arr[i]; } catch { continue; }
                        if (o == null) continue;
                        bool alive = false; try { alive = GameBridge.IsUnityAlive(o); } catch { }
                        if (!alive) continue;
                        if (cand == null) cand = o;
                        bool loaded = false;
                        try
                        {
                            var mono = o as UnityEngine.MonoBehaviour;
                            if (mono != null)
                            {
                                var sc = mono.gameObject.scene;
                                loaded = sc.IsValid() && sc.isLoaded;
                            }
                        }
                        catch { }
                        if (loaded)
                        {
                            object tv = o.GetType() == ot ? o : (GameBridge.Retype(o, ot) ?? o);
                            _roomObjectInfo = tv; via = "scan"; return tv;
                        }
                    }
                    if (cand != null)
                    {
                        object tv = cand.GetType() == ot ? cand : (GameBridge.Retype(cand, ot) ?? cand);
                        _roomObjectInfo = tv; via = "scan_any"; return tv;
                    }
                }
                catch { }
                // 3) DI direct / field type
                try
                {
                    object d = DiResolve(_container, ot);
                    if (d != null && GameBridge.IsUnityAlive(d))
                    {
                        object tv = d.GetType() == ot ? d : (GameBridge.Retype(d, ot) ?? d);
                        _roomObjectInfo = tv; via = "di_direct"; return tv;
                    }
                }
                catch { }
            }
            catch { }
            return null;
        }

        private static UnityEngine.Transform RootZoneTransform(object data, string zoneFallback)
        {
            string diag;
            return RootZoneTransformDiag(data, zoneFallback, out diag);
        }

        // d301: same as the old RootZoneTransform, but with a diagnostic string + fallbacks:
        //   zone(data.RoomPlaceZoneId) -> zone(MakeZoneId(zoneFallback)) -> zone(MakeZoneId(zs string)) ->
        //   RoomObjectInfo._roomItemParentTransform (0x40 base transform; zone anchors are created under it with the
        //   base's own pose, so local coordinates are identical).
        private static UnityEngine.Transform RootZoneTransformDiag(object data, string zoneFallback, out string diag)
        {
            diag = "-";
            try
            {
                object zid = null;
                try { if (data != null) zid = GameBridge.Prop(data, "RoomPlaceZoneId"); } catch { }
                string zs = null;
                try { zs = zid == null ? null : StrId(zid); } catch { }
                if (zid == null && !string.IsNullOrEmpty(zoneFallback) && zoneFallback != "-")
                {
                    try { zid = MakeZoneId(zoneFallback); } catch { }
                    if (zid != null) zs = zoneFallback;
                }
                if (zid == null) { diag = "zid_null zone=" + (zoneFallback ?? "-"); return null; }
                string infoVia;
                object info = ResolveRoomObjectInfo(out infoVia);
                if (info == null) { diag = "info_null zs=" + (zs ?? "-"); return null; }
                object t = null;
                try { t = InvokeRet(info, "GetRoomItemParentTransform", zid); } catch { }
                if (t != null) { diag = "zone(" + infoVia + ")"; return t as UnityEngine.Transform; }
                if (!string.IsNullOrEmpty(zs) && zs != "-")
                {
                    try
                    {
                        object zid2 = MakeZoneId(zs);
                        if (zid2 != null)
                        {
                            object t2 = InvokeRet(info, "GetRoomItemParentTransform", zid2);
                            if (t2 != null) { diag = "zone_str(" + infoVia + ")"; return t2 as UnityEngine.Transform; }
                        }
                    }
                    catch { }
                }
                try
                {
                    object bt = ReadPtrField(info, 0x40, "Transform");
                    UnityEngine.Transform btT = bt as UnityEngine.Transform;
                    if (btT != null) { diag = "base(" + infoVia + ") zs=" + (zs ?? "-"); return btT; }
                }
                catch { }
                try
                {
                    object bt2 = ReadObjProp(info, "RoomItemParentTransform", "_roomItemParentTransform");
                    UnityEngine.Transform btT2 = bt2 as UnityEngine.Transform;
                    if (btT2 != null) { diag = "base_prop(" + infoVia + ") zs=" + (zs ?? "-"); return btT2; }
                }
                catch { }
                diag = "zone_null(" + infoVia + ") zs=" + (zs ?? "-");
                return null;
            }
            catch (Exception e) { diag = "ex=" + e.GetType().Name; return null; }
        }

        private static bool IsSelfOrDescendant(object handler, UnityEngine.Transform t)
        {
            try
            {
                var c = handler as UnityEngine.Component;
                var self = c == null ? null : c.transform;
                if (self == null || t == null) return false;
                var cur = t;
                for (int i = 0; cur != null && i < 128; i++)
                {
                    if (PtrOf(cur) == PtrOf(self)) return true;
                    cur = cur.parent;
                }
            }
            catch { }
            return false;
        }

        private static DateTime _rootAttachLogAt = DateTime.MinValue;
        private static bool TryReattachRootToZone(object handler, object data, string zoneFallback = null)
        {
            try
            {
                if (handler == null) return false;
                string diag;
                UnityEngine.Transform zt = RootZoneTransformDiag(data, zoneFallback, out diag);
                string path = diag;
                if (zt == null)
                {
                    object hz = null;
                    try { hz = data == null ? null : GameBridge.Prop(data, "RoomPlaceZoneId"); } catch { }
                    if (hz != null)
                    {
                        object zpt = InvokeRet(handler, "GetRoomItemParentTransform", hz);
                        UnityEngine.Transform t2 = zpt as UnityEngine.Transform;
                        if (t2 != null && !IsSelfOrDescendant(handler, t2)) { zt = t2; path = "handler_fallback"; }
                    }
                }
                var c = handler as UnityEngine.Component;
                var tr = c == null ? null : c.transform;
                if (zt == null || tr == null)
                {
                    _rootAttachLastDiag = diag + (tr == null ? " tr_null" : "");
                    if (DateTime.UtcNow >= _rootAttachFailLogAt)
                    {
                        _rootAttachFailLogAt = DateTime.UtcNow.AddMilliseconds(300);
                        string idS = "-"; try { idS = IdOr(data) ?? "-"; } catch { }
                        string zoneS = "-"; try { zoneS = StrId(GameBridge.Prop(data, "RoomPlaceZoneId")) ?? "-"; } catch { }
                        if (zoneS == "-" && !string.IsNullOrEmpty(zoneFallback)) zoneS = zoneFallback;
                        GameBridge.Log("root_attach_fail id=" + idS + " zone=" + zoneS + " why=" + (tr == null ? "no_tr" : "no_zt") + " diag=" + _rootAttachLastDiag);
                    }
                    return false;
                }
                if (IsSelfOrDescendant(handler, zt))
                {
                    _rootAttachLastDiag = path + " cycle";
                    if (DateTime.UtcNow >= _rootAttachFailLogAt)
                    {
                        _rootAttachFailLogAt = DateTime.UtcNow.AddMilliseconds(300);
                        GameBridge.Log("root_attach_fail id=" + (IdOr(data) ?? "-") + " why=cycle path=" + path);
                    }
                    return false;
                }
                UnityEngine.Transform wasParent = null;
                bool same = false;
                try { var cur = tr.parent; wasParent = cur; same = cur != null && PtrOf(cur) == PtrOf(zt); } catch { }
                if (same) return true;
                bool sp = false;
                try { sp = Invoke2(handler, "SetParentAsync", zt, Il2CppSystem.Threading.CancellationToken.None); } catch { }
                if (!sp) { try { tr.SetParent(zt, true); sp = true; } catch { } }
                if (sp)
                {
                    try { Invoke(handler, "UpdatePosition"); } catch { }
                    try { Invoke(handler, "UpdateRotation"); } catch { }
                    if (DateTime.UtcNow >= _rootAttachLogAt)
                    {
                        _rootAttachLogAt = DateTime.UtcNow.AddMilliseconds(300);
                        string wasN = "-", anN = "-", idS = "-", zoneS = "-";
                        UnityEngine.Vector3 ae = UnityEngine.Vector3.zero;
                        try { wasN = wasParent == null ? "-" : (wasParent.name ?? "-"); } catch { }
                        try { anN = zt.name ?? "-"; } catch { }
                        try { ae = zt.eulerAngles; } catch { }
                        try { idS = IdOr(data) ?? "-"; } catch { }
                        try { zoneS = StrId(GameBridge.Prop(data, "RoomPlaceZoneId")) ?? "-"; } catch { }
                        GameBridge.Log("root_attach id=" + idS + " zone=" + zoneS + " parent_was=" + wasN + " anchor=" + anN +
                            " anchor_euler=" + N(ae.x) + "," + N(ae.y) + "," + N(ae.z) + " path=" + path);
                    }
                }
                else
                {
                    _rootAttachLastDiag = path + " setparent_fail " + (_invoke2Err ?? "-");
                    if (DateTime.UtcNow >= _rootAttachFailLogAt)
                    {
                        _rootAttachFailLogAt = DateTime.UtcNow.AddMilliseconds(300);
                        GameBridge.Log("root_attach_fail id=" + (IdOr(data) ?? "-") + " why=setparent err=" + (_invoke2Err ?? "-") + " diag=" + diag);
                    }
                }
                return sp;
            }
            catch { return false; }
        }

        // Native placement hierarchy (GameAssembly RoomItemPlaceTransformGetter.GetRoomItemPlaceTransform):
        // a child placed on another furniture is parented to the parent handler's per-zone anchor transform
        // (parentHandler.GetRoomItemParentTransform(zoneId)), NOT to the parent handler's own transform.
        // Parenting to the root keeps the child's localPosition relative to the parent base, which drops the
        // item to the floor ("强制地面"). The same call returns the existing ParentConstraint anchor.
        private static UnityEngine.Transform ZoneAnchorOf(object handler, object zoneObj)
        {
            try
            {
                if (handler == null || zoneObj == null) return null;
                object t = InvokeRet(handler, "GetRoomItemParentTransform", zoneObj);
                return t as UnityEngine.Transform;
            }
            catch { return null; }
        }

        private static object ChildZoneObj(object ch, object data, string zoneFallback)
        {
            object z = null;
            try { if (data != null) z = GameBridge.Prop(data, "RoomPlaceZoneId"); } catch { }
            if (z == null)
            {
                try
                {
                    if (ch != null)
                    {
                        object cd = GameBridge.Prop(ch, "UserRoomItemPlacementData");
                        if (cd != null) z = GameBridge.Prop(cd, "RoomPlaceZoneId");
                    }
                }
                catch { }
            }
            if (z == null && !string.IsNullOrEmpty(zoneFallback) && zoneFallback != "-")
            {
                try { z = MakeZoneId(zoneFallback); } catch { }
            }
            return z;
        }

        private static UnityEngine.Transform ChildParentTransform(object ph, object ch, object data, string zoneFallback, out string how)
        {
            how = "none";
            object zid = ChildZoneObj(ch, data, zoneFallback);
            UnityEngine.Transform anchor = ZoneAnchorOf(ph, zid);
            if (anchor != null) { how = "anchor"; return anchor; }
            if (ph != null)
            {
                // zone-id keying ambiguity guard: also try the parent item's own zone on the parent's linkage
                object pz = null;
                try
                {
                    object pd = GameBridge.Prop(ph, "UserRoomItemPlacementData");
                    if (pd != null) pz = GameBridge.Prop(pd, "RoomPlaceZoneId");
                }
                catch { }
                if (pz != null)
                {
                    anchor = ZoneAnchorOf(ph, pz);
                    if (anchor != null) { how = "anchor_parentzone"; return anchor; }
                }
            }
            // native fallback when the parent has no anchor for this zone: RoomItemPlaceTransformGetter calls
            // RoomObjectInfo.GetRoomItemParentTransform(zone) (0x12E0E00), never a handler's own anchor.
            UnityEngine.Transform zoneT = RootZoneTransform(data, zoneFallback);
            if (zoneT == null && ch != null)
            {
                try
                {
                    object cd = GameBridge.Prop(ch, "UserRoomItemPlacementData");
                    if (cd != null) zoneT = RootZoneTransform(cd, zoneFallback);
                }
                catch { }
            }
            if (zoneT != null && !IsSelfOrDescendant(ch, zoneT)) { how = "zone"; return zoneT; }
            return null;
        }

        private static bool AttachChildToParent(object ch, string parentId, string via, string cidLog, string zoneId = null, object data = null)
        {
            try
            {
                if (ch == null || string.IsNullOrEmpty(parentId) || parentId == "-") return false;
                object ph = GetHandlerById(parentId);
                if (ph == null)
                {
                    if (!string.IsNullOrEmpty(cidLog)) LogAttachSkip(cidLog, "no_parent", "-");
                    return false;
                }
                string how;
                UnityEngine.Transform pt = ChildParentTransform(ph, ch, data, zoneId, out how);
                if (pt == null)
                {
                    if (!string.IsNullOrEmpty(cidLog)) LogAttachSkip(cidLog, "no_anchor", "-");
                    return false;
                }
                if (IsSelfOrDescendant(ch, pt))
                {
                    if (!string.IsNullOrEmpty(cidLog)) LogAttachSkip(cidLog, "cycle", "target_is_self_or_descendant");
                    return false;
                }
                bool sp = false;
                try { sp = Invoke2(ch, "SetParentAsync", pt, Il2CppSystem.Threading.CancellationToken.None); } catch { }
                if (!sp)
                {
                    try
                    {
                        var c = ch as UnityEngine.Component;
                        var tr = c == null ? null : c.transform;
                        if (tr != null) { tr.SetParent(pt, true); sp = true; }
                    }
                    catch { }
                }
                if (!sp)
                {
                    if (!string.IsNullOrEmpty(cidLog)) LogAttachSkip(cidLog, _invoke2Err == "no_method" ? "no_method" : "invoke_fail", _invoke2Err);
                    return false;
                }
                try { Invoke(ch, "UpdatePosition"); } catch { }
                try { Invoke(ch, "UpdateRotation"); } catch { }
                if (!string.IsNullOrEmpty(cidLog)) GameBridge.Log("attach_setparent id=" + cidLog + " parent=" + parentId + " via=" + (via ?? "-") + " target=" + how);
                return true;
            }
            catch { return false; }
        }

        private static bool ApplyHandlerZoneInfo(object handler, string zoneIdStr, string parentId = null)
        {
            try
            {
                if (handler == null || string.IsNullOrEmpty(zoneIdStr) || zoneIdStr == "-") return false;
                object zid = MakeZoneId(zoneIdStr);
                if (zid == null) return false;
                object link = null;
                // d285x: resolve the zone info the same way native InitRoomItemObjectAsync does:
                // child item -> PARENT handler's linkage (zone ids like Floor_00 belong to the parent item);
                // root item  -> room-level linkage (RoomObjectInfo.RoomPlaceZoneIdLinkage).
                // Using the child's own linkage could resolve a same-named zone on the child itself.
                if (!string.IsNullOrEmpty(parentId) && parentId != "-")
                {
                    object ph = null;
                    try { ph = GetHandlerById(parentId); } catch { }
                    if (ph != null)
                    {
                        try { link = GameBridge.Prop(ph, "RoomPlaceZoneIdLinkage"); } catch { }
                        if (link != null)
                        {
                            object pinfo = null;
                            try { pinfo = InvokeRet(link, "GetRoomPlaceZoneObjectInfo", zid); } catch { }
                            if (pinfo != null) return Invoke(handler, "SetParentPlaceZone", pinfo);
                            link = null;
                        }
                    }
                }
                object info = null;
                if (link == null)
                {
                    try
                    {
                        object ri = GetRoomObjectInfo();
                        if (ri != null) link = GameBridge.Prop(ri, "RoomPlaceZoneIdLinkage");
                    }
                    catch { }
                    if (link == null) { try { link = FindFirstOf("RoomPlaceZoneIdLinkage"); } catch { } }
                }
                if (link != null) { try { info = InvokeRet(link, "GetRoomPlaceZoneObjectInfo", zid); } catch { } }
                if (info == null)
                {
                    // last resort: handler's own linkage
                    object own = null;
                    try { own = GameBridge.Prop(handler, "RoomPlaceZoneIdLinkage"); } catch { }
                    if (own != null) { try { info = InvokeRet(own, "GetRoomPlaceZoneObjectInfo", zid); } catch { } }
                }
                if (info == null) return false;
                return Invoke(handler, "SetParentPlaceZone", info);
            }
            catch { return false; }
        }

        // ---------------- DI / edit API (container lookups, restorer, deleter) ----------------
        private static object[] FindAllOf(string typeName)
        {
            try
            {
                Type t = GameBridge.T(typeName);
                if (t == null) return null;
                return Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.From(t));
            }
            catch { return null; }
        }

        private static object FindFirstOf(string typeName)
        {
            var arr = FindAllOf(typeName);
            if (arr == null) return null;
            for (int i = 0; i < arr.Length; i++)
            {
                object o = null; try { o = arr[i]; } catch { continue; }
                if (o != null) return o;
            }
            return null;
        }

        private static object ReadPtrField(object inst, int off, string typeName)
        {
            try
            {
                IntPtr p = PtrOf(inst);
                if (p == IntPtr.Zero) return null;
                IntPtr dp = Marshal.ReadIntPtr(p, off);
                if (dp == IntPtr.Zero) return null;
                return RetypeOf(typeName, dp);
            }
            catch { return null; }
        }

        private static object ReadObjProp(object o, string prop, string field)
        {
            if (o == null) return null;
            try { object v = GameBridge.Prop(o, prop); if (v != null) return v; } catch { }
            try
            {
                var f = o.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) return f.GetValue(o);
            }
            catch { }
            return null;
        }

        private static object DiResolve(object container, Type iface)
        {
            if (container == null || iface == null) return null;
            try
            {
                foreach (MethodInfo m in container.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "Resolve" && m.Name != "TryResolve") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType == typeof(Type))
                    {
                        try { object r = m.Invoke(container, new object[] { iface }); if (r != null) return r; } catch { }
                    }
                    else if (ps.Length == 0 && m.IsGenericMethodDefinition)
                    {
                        try { object r = m.MakeGenericMethod(iface).Invoke(container, null); if (r != null) return r; } catch { }
                    }
                }
            }
            catch { }
            return null;
        }

        private static object FindDiContainer()
        {
            if (_container != null) return _container;
            try
            {
                var ctxs = FindAllOf("SceneContext");
                for (int i = 0; ctxs != null && i < ctxs.Length; i++)
                {
                    object o = null; try { o = ctxs[i]; } catch { continue; }
                    object cont = ReadPtrField(o, 0xA8, "DiContainer");
                    if (cont == null) { try { cont = ReadObjProp(o, "Container", "_container"); } catch { } }
                    if (cont != null) { _container = cont; return cont; }
                }
            }
            catch { }
            return null;
        }

        private static void ResolveEditApi(out object deleter, out object restorer, out string via)
        {
            deleter = null; restorer = null; via = "-";
            if (DateTime.UtcNow < _editApiCacheAt && _cachedRestorer != null && _cachedDeleter != null)
            {
                deleter = _cachedDeleter; restorer = _cachedRestorer; via = "cache";
                return;
            }
            try { GameBridge.IsEditSceneLoaded(); } catch { }
            object factory = null;
            object container = null;
            try
            {
                var ctxs = FindAllOf("SceneContext");
                int n = ctxs == null ? 0 : ctxs.Length;
                Type fT = GameBridge.T("IPlacedRoomItemCommandFactory");
                for (int i = 0; i < n; i++)
                {
                    object o = null; try { o = ctxs[i]; } catch { continue; }
                    object cont = null; try { cont = ReadPtrField(o, 0xA8, "DiContainer"); } catch { }
                    if (cont == null) { try { cont = ReadObjProp(o, "Container", "_container"); } catch { } }
                    object f = (cont == null || fT == null) ? null : DiResolve(cont, fT);
                    if (f != null) { factory = f; _factory = f; _container = cont; container = cont; break; }
                }
            }
            catch { }
            if (factory != null)
            {
                restorer = ReadPtrField(factory, 0x58, "IRoomItemObjectRestorer");
                deleter = ReadPtrField(factory, 0x50, "IPlacedRoomItemDeleter");
                if (restorer != null || deleter != null) via = "container";
            }
            else if (_factory != null)
            {
                restorer = ReadPtrField(_factory, 0x58, "IRoomItemObjectRestorer");
                deleter = ReadPtrField(_factory, 0x50, "IPlacedRoomItemDeleter");
                if (restorer != null || deleter != null) via = "cached_factory";
            }
            if (restorer == null && _restorer != null) restorer = _restorer;
            if (restorer == null)
            {
                try
                {
                    Type pT = GameBridge.T("IPlaceCustomRoomItemProcessProvider");
                    object prov = (container == null || pT == null) ? null : DiResolve(container, pT);
                    if (prov == null && pT != null) prov = FindFirstOf("PlaceCustomRoomItemProcessProvider");
                    object r2 = prov == null ? null : ReadPtrField(prov, 0x28, "IRoomItemObjectRestorer");
                    object d2 = prov == null ? null : ReadPtrField(prov, 0x38, "IPlacedRoomItemDeleter");
                    if (restorer == null && r2 != null) { restorer = r2; via = "provider"; }
                    if (deleter == null && d2 != null) { deleter = d2; via = "provider"; }
                }
                catch { }
            }
            if (deleter == null)
            {
                try
                {
                    var seqs = FindAllOf("RoomEditSceneSequence");
                    object seq = seqs != null && seqs.Length > 0 ? seqs[0] : null;
                    object sd = seq == null ? null : ReadPtrField(seq, 0x260, "IPlacedRoomItemDeleter");
                    if (sd != null) { deleter = sd; if (via == "-") via = "sequence"; }
                }
                catch { }
            }
            if (deleter == null || restorer == null)
            {
                try
                {
                    object seq = FindFirstOf("RoomEditSceneSequence");
                    if (seq != null)
                    {
                        if (deleter == null) deleter = ReadObjProp(seq, "PlacedRoomItemDeleter", "PlacedRoomItemDeleter");
                        if (restorer == null) restorer = ReadObjProp(seq, "RoomItemObjectRestorer", "RoomItemObjectRestorer");
                        if ((deleter != null || restorer != null) && via == "-") via = "sequence";
                    }
                }
                catch { }
            }
            if (deleter == null)
            {
                try
                {
                    Type dt = GameBridge.T("PlacedRoomItemDeleter") ?? GameBridge.T("IPlacedRoomItemDeleter");
                    if (dt != null) { object d = GameBridge.Resolve(dt); if (d != null) { deleter = d; if (via == "-") via = "resolve"; } }
                }
                catch { }
            }
            if (deleter != null && restorer != null)
            {
                _cachedDeleter = deleter; _cachedRestorer = restorer;
                _editApiCacheAt = DateTime.UtcNow.AddSeconds(2);
            }
            if (DateTime.UtcNow >= _editApiAt)
            {
                _editApiAt = DateTime.UtcNow.AddSeconds(10);
                GameBridge.Log("edit_api via=" + via + " deleter=" + (deleter == null ? "none" : deleter.GetType().Name) + " restorer=" + (restorer == null ? "none" : restorer.GetType().Name));
            }
        }

        private static bool OfficialDelete(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            try
            {
                object edDel, edRes; string edVia;
                ResolveEditApi(out edDel, out edRes, out edVia);
                object d = edDel;
                if (d == null) return false;
                object idObj = MakePlacementId(id);
                if (idObj == null) return false;
                foreach (MethodInfo m in d.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "Delete" || m.GetParameters().Length != 1) continue;
                    try
                    {
                        m.Invoke(d, new[] { idObj });
                        object hu = HostUrd;
                        object list = hu == null ? null : GameBridge.Prop(hu, "UserRoomItemPlacementDataList");
                        bool still = list != null && IdExistsInUrd(list, id);
                        GameBridge.Log("del_official_call id=" + id + " via=" + edVia + " still_urd=" + (still ? 1 : 0));
                        return !still;
                    }
                    catch (Exception e)
                    {
                        Exception ie = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                        GameBridge.Log("del_official_err id=" + id + " err=" + ie.GetType().Name);
                        break;
                    }
                }
            }
            catch { }
            return false;
        }

        // ---------------- create / copy placement data ----------------
        private static object BuildBlank(string id, string item, string zone, string parent,
            float x, float y, float z, float rot, out string err, float? voff = null, float? scale = null, float? rotSpeed = null)
        {
            err = null;
            try
            {
                Type pt = GameBridge.T("UserRoomItemPlacementData");
                if (pt == null) { err = "no_type"; return null; }
                ConstructorInfo best = null;
                foreach (ConstructorInfo ci in pt.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
                    if (best == null || ci.GetParameters().Length > best.GetParameters().Length) best = ci;
                if (best == null) { err = "no_ctor"; return null; }
                var ps = best.GetParameters();
                object idObj = MakePlacementId(id);
                object parentObj = string.IsNullOrEmpty(parent) || parent == "-" ? null : MakePlacementId(parent);
                object zoneObj = MakeZoneId(zone);
                int iv = -1; if (!int.TryParse(item, out iv)) { err = "item_parse"; return null; }
                Type rit = GameBridge.T("RoomItemId");
                object itemObj = rit == null ? null : Activator.CreateInstance(rit, new object[] { iv });
                object npos = null;
                try { npos = Activator.CreateInstance(typeof(Il2CppSystem.Nullable<UnityEngine.Vector3>)); } catch { }
                object[] args = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                {
                    string pn = (ps[i].Name ?? "").ToLowerInvariant();
                    string tn = ps[i].ParameterType.Name;
                    if (tn.IndexOf("RoomPlaceZoneId", StringComparison.Ordinal) >= 0) args[i] = zoneObj;
                    else if (tn.IndexOf("RoomItemPlacementId", StringComparison.Ordinal) >= 0)
                        args[i] = pn.Contains("parent") ? parentObj : idObj;
                    else if (tn.IndexOf("RoomItemId", StringComparison.Ordinal) >= 0) args[i] = itemObj;
                    else if (tn == "Single" || tn == "float" || tn == "Double") args[i] = rot;
                    else if (tn.IndexOf("Nullable", StringComparison.Ordinal) >= 0)
                        args[i] = pn.Contains("position") ? npos : MakeNullableFObj(null);
                    else args[i] = null;
                }
                for (int i = 0; i < ps.Length; i++)
                {
                    string pn2 = (ps[i].Name ?? "").ToLowerInvariant();
                    if (pn2.Contains("parent") && args[i] == null) args[i] = idObj; // ctor NRE guard; cleared right after
                }
                try
                {
                    object pl = best.Invoke(args);
                    if (string.IsNullOrEmpty(parent) || parent == "-") ClearParentPlacementId(pl);
                    WriteNative(pl, x, y, z, rot);
                    SetNullableF(pl, "VerticalOffset", voff);
                    SetNullableF(pl, "Scale", scale);
                    SetNullableF(pl, "RotationSpeed", rotSpeed);
                    if (!string.IsNullOrEmpty(parent) && parent != "-") SetParentPlacementId(pl, parent);
                    GameBridge.Log("build=blank id=" + id + " item=" + item + " zone=" + (zone ?? "-") + " parent=" + (string.IsNullOrEmpty(parent) ? "-" : parent) +
                        " pos=" + N(x) + "," + N(y) + "," + N(z) + " rot=" + N(rot));
                    return pl;
                }
                catch (Exception e)
                {
                    err = (e is TargetInvocationException && e.InnerException != null ? e.InnerException : e).GetType().Name;
                    GameBridge.Log("build_blank_fail err=" + err);
                    return null;
                }
            }
            catch (Exception e) { err = "blank_" + e.GetType().Name; return null; }
        }

        private static object BuildDeepCopy(object proto, string id, string item, float x, float y, float z, float rot)
        {
            try
            {
                if (proto == null)
                {
                    object list0 = UrdList();
                    int n0 = CountList(list0);
                    if (n0 <= 0) return null;
                    proto = ListItem(list0, 0);
                    for (int i = 0; i < n0; i++)
                    {
                        object pl0 = ListItem(list0, i);
                        string it0 = pl0 == null ? null : StrId(GameBridge.Prop(pl0, "RoomItemId"));
                        if (string.Equals(it0, item, StringComparison.Ordinal)) { proto = pl0; break; }
                    }
                }
                if (proto == null) return null;
                object cp = null;
                foreach (MethodInfo m in proto.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "CreateDeepCopy" || m.GetParameters().Length != 0) continue;
                    try { cp = m.Invoke(proto, null); } catch { }
                    if (cp != null) break;
                }
                if (cp == null)
                {
                    foreach (ConstructorInfo ci in proto.GetType().GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        var ps = ci.GetParameters();
                        if (ps.Length != 1 || !ps[0].ParameterType.IsInstanceOfType(proto)) continue;
                        try { cp = ci.Invoke(new[] { proto }); } catch { }
                        if (cp != null) break;
                    }
                }
                if (cp == null) return null;
                SetIdField(cp, "RoomItemPlacementId", id);
                WriteNative(cp, x, y, z, rot);
                GameBridge.Log("build=deepcopy id=" + id + " proto=" + (IdOr(proto) ?? "-"));
                return cp;
            }
            catch { return null; }
        }

        private static bool RestoreWorldAsync(object pl, string id)
        {
            try
            {
                object edDel, edRes; string edVia;
                ResolveEditApi(out edDel, out edRes, out edVia);
                if (edRes == null) edRes = _restorer;
                if (edRes == null) { GameBridge.Log("restore_try id=" + id + " ok=0 err=no_restorer"); return false; }
                object hu = HostUrd ?? GetCurrentUrd();
                string detail = null;
                bool ok = false;
                _modRestoreCall++;
                try { ok = GameBridge.RestoreWithInstance(edRes, hu, pl, out detail, out _); }
                finally { _modRestoreCall--; }
                GameBridge.Log("restore_try id=" + id + " ok=" + (ok ? 1 : 0) + " detail=" + (detail ?? "-"));
                return ok;
            }
            catch (Exception e) { GameBridge.Log("restore_try id=" + id + " ok=0 err=" + e.GetType().Name); return false; }
        }

        // ---------------- custom materials (mirrors old proven payload format) ----------------
        private static bool ReadBoolProp(object o, string prop, string field)
        {
            if (o == null) return false;
            try { object v = GameBridge.Prop(o, prop); if (v is bool b1) return b1; } catch { }
            try
            {
                var f = o.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) { object v2 = f.GetValue(o); if (v2 is bool b2) return b2; }
            }
            catch { }
            return false;
        }

        private static string Esc(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            // '%' first so a literal "%2C"/"%7C" inside a material name survives the roundtrip
            return v.Replace("%", "%25").Replace("|", "%7C").Replace(",", "%2C");
        }

        private static string Unesc(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            return v.Replace("%2C", ",").Replace("%7C", "|").Replace("%25", "%");
        }

        private static object FindCustomIn(object urd, string id)
        {
            try
            {
                object cl = urd == null ? null : GameBridge.Prop(urd, "UserCustomRoomItemDataList");
                int cn = CountList(cl);
                for (int i = 0; i < cn; i++)
                {
                    object it = ListItem(cl, i);
                    if (string.Equals(IdOr2(it), id, StringComparison.OrdinalIgnoreCase)) return it;
                }
            }
            catch { }
            return null;
        }

        private static string IdOr2(object cust)
        {
            if (cust == null) return null;
            try { return StrId(GameBridge.Prop(cust, "RoomItemPlacementId")); } catch { return null; }
        }

        private static bool CustAnyCustomized(object cust)
        {
            try
            {
                if (cust == null) return false;
                object ml = GameBridge.Prop(cust, "CustomMaterialData");
                int mn = CountList(ml);
                for (int i = 0; i < mn; i++)
                {
                    object it = ListItem(ml, i);
                    if (ReadBoolProp(it, "IsCustomized", "<IsCustomized>k__BackingField")) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Returns "NM=n|M0:cz,ci,lt,r,g,b,a,name,tex|...|NS=0" or "" when not customized.</summary>
        private static string BuildCustomFields(object cust, out int nmat, out int nstk)
        {
            nmat = 0; nstk = 0;
            if (cust == null) return "";
            var sb = new StringBuilder();
            object ml = null; try { ml = GameBridge.Prop(cust, "CustomMaterialData"); } catch { }
            int mn = CountList(ml); nmat = mn < 0 ? 0 : mn;
            sb.Append("NM=").Append(nmat);
            for (int i = 0; i < mn; i++)
            {
                object it = ListItem(ml, i);
                bool cz = false; try { cz = ReadBoolProp(it, "IsCustomized", "<IsCustomized>k__BackingField"); } catch { }
                int ci = 0; try { ci = Convert.ToInt32(GameBridge.Prop(it, "ColorIndex")); } catch { }
                float lt = 0; try { lt = Convert.ToSingle(GameBridge.Prop(it, "ColorLightness")); } catch { }
                float r = 0, g2 = 0, b = 0, a = 0;
                try { object col = GameBridge.Prop(it, "MaterialColor"); r = F(col, "r"); g2 = F(col, "g"); b = F(col, "b"); a = F(col, "a"); } catch { }
                string nm = ""; try { nm = (GameBridge.Prop(it, "Name") as string) ?? ""; } catch { }
                string tx = ""; try { tx = (GameBridge.Prop(it, "TextureName") as string) ?? ""; } catch { }
                sb.Append("|M").Append(i).Append(':').Append(cz ? 1 : 0).Append(',').Append(ci).Append(',')
                  .Append(lt.ToString("F3", CultureInfo.InvariantCulture)).Append(',').Append(r.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                  .Append(g2.ToString("F3", CultureInfo.InvariantCulture)).Append(',').Append(b.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                  .Append(a.ToString("F3", CultureInfo.InvariantCulture)).Append(',').Append(Esc(nm)).Append(',').Append(Esc(tx));
            }
            object sl = null; try { sl = GameBridge.Prop(cust, "StickerItemData"); } catch { }
            int sn = CountList(sl); nstk = sn < 0 ? 0 : sn;
            sb.Append("|NS=").Append(nstk);
            return sb.ToString();
        }

        private static string CustomPayloadOf(string id)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return "";
                object urd = HostUrd ?? GetCurrentUrd();
                object cust = FindCustomIn(urd, id);
                if (cust == null || !CustAnyCustomized(cust)) return "";
                int nm, ns;
                return BuildCustomFields(cust, out nm, out ns);
            }
            catch { return ""; }
        }

        private static object MakeColorObj(float r, float g, float b, float a, Type colorType)
        {
            try
            {
                if (colorType == null || colorType == typeof(UnityEngine.Color)) return new UnityEngine.Color(r, g, b, a);
                foreach (ConstructorInfo ci in colorType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = ci.GetParameters();
                    if (ps.Length == 4 && ps[0].ParameterType == typeof(float))
                    { try { return ci.Invoke(new object[] { r, g, b, a }); } catch { } }
                }
            }
            catch { }
            return new UnityEngine.Color(r, g, b, a);
        }

        private static object MakeMaterialData(bool cz, int ci, float lt, float r, float g, float b, float a, string nm, string tx)
        {
            try
            {
                Type mt = GameBridge.T("SetMaterialRoomItemData");
                if (mt == null) return null;
                foreach (ConstructorInfo ct in mt.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = ct.GetParameters();
                    if (ps.Length < 5) continue;
                    object[] args = new object[ps.Length];
                    bool ok = true; int strIdx = 0;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        Type pt = ps[i].ParameterType;
                        string pn = (ps[i].Name ?? "").ToLowerInvariant();
                        string tn = pt.Name ?? "";
                        if (pt == typeof(bool) || tn == "Boolean") args[i] = cz;
                        else if (pt == typeof(int) || tn == "Int32") args[i] = ci;
                        else if (pt == typeof(float) || tn == "Single") args[i] = lt;
                        else if (tn.IndexOf("Color", StringComparison.Ordinal) >= 0) args[i] = MakeColorObj(r, g, b, a, pt);
                        else if (pt == typeof(string) || tn == "String")
                        {
                            if (pn.Contains("tex") || pn.Contains("address")) args[i] = tx;
                            else if (pn.Contains("name")) args[i] = nm;
                            else args[i] = strIdx == 0 ? nm : tx;
                            strIdx++;
                        }
                        else if (pt.IsValueType) { try { args[i] = Activator.CreateInstance(pt); } catch { args[i] = null; } }
                        else { ok = false; break; }
                    }
                    if (!ok) continue;
                    try
                    {
                        object mat = ct.Invoke(args);
                        if (mat != null)
                        {
                            try { GameBridge.SetProp(mat, "IsCustomized", cz); } catch { }
                            try { GameBridge.SetProp(mat, "ColorIndex", ci); } catch { }
                            try { GameBridge.SetProp(mat, "ColorLightness", lt); } catch { }
                            try { GameBridge.SetProp(mat, "Name", nm ?? ""); } catch { }
                            try { GameBridge.SetProp(mat, "TextureName", tx ?? ""); } catch { }
                            return mat;
                        }
                    }
                    catch { }
                }
                object m2 = null;
                try { m2 = Activator.CreateInstance(mt); } catch { }
                if (m2 == null) return null;
                try { GameBridge.SetProp(m2, "IsCustomized", cz); } catch { }
                try { GameBridge.SetProp(m2, "ColorIndex", ci); } catch { }
                try { GameBridge.SetProp(m2, "ColorLightness", lt); } catch { }
                try { GameBridge.SetProp(m2, "Name", nm ?? ""); } catch { }
                try { GameBridge.SetProp(m2, "TextureName", tx ?? ""); } catch { }
                try { GameBridge.SetProp(m2, "MaterialColor", MakeColorObj(r, g, b, a, null)); } catch { }
                return m2;
            }
            catch { return null; }
        }

        private static object NewListOf(Type elemType, List<object> items, Type listTypeHint = null)
        {
            try
            {
                if (elemType == null && listTypeHint == null) return null;
                Type lt = listTypeHint;
                if (lt == null) { try { lt = typeof(Il2CppSystem.Collections.Generic.List<>).MakeGenericType(elemType); } catch { lt = null; } }
                if (lt == null) { try { Type open = GameBridge.T("List`1"); if (open != null) lt = open.MakeGenericType(elemType); } catch { } }
                if (lt == null) return null;
                object list = null;
                foreach (ConstructorInfo ci in lt.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (ci.GetParameters().Length != 0) continue;
                    try { list = ci.Invoke(null); if (list != null) break; } catch { }
                }
                if (list == null) { try { list = Activator.CreateInstance(lt); } catch { } }
                if (list == null) return null;
                MethodInfo add = null;
                foreach (MethodInfo m in list.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    if (m.Name == "Add" && m.GetParameters().Length == 1) { add = m; break; }
                if (add == null) return null;
                for (int i = 0; add != null && i < items.Count; i++)
                    try { add.Invoke(list, new[] { items[i] }); } catch { return null; }
                return list;
            }
            catch { return null; }
        }

        private static object MakeCustomData(string id, object matsList)
        {
            try
            {
                Type ct = GameBridge.T("UserCustomRoomItemData");
                if (ct == null) return null;
                object pid = MakePlacementId(id);
                if (pid == null) return null;
                Type stType = GameBridge.T("SetStickerlItemData");
                object emptySt = stType == null ? null : NewListOf(stType, new List<object>());
                foreach (ConstructorInfo ci in ct.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = ci.GetParameters();
                    if (ps.Length < 4) continue;
                    object[] args = new object[ps.Length];
                    bool ok = true; int strIdx = 0;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        Type pt = ps[i].ParameterType;
                        string tn = pt.Name ?? "";
                        string pn = (ps[i].Name ?? "").ToLowerInvariant();
                        if (tn.IndexOf("RoomItemPlacementId", StringComparison.Ordinal) >= 0) args[i] = pid;
                        else if (tn.IndexOf("SetMaterialRoomItemData", StringComparison.Ordinal) >= 0) args[i] = matsList;
                        else if (tn.IndexOf("SetStickerlItemData", StringComparison.Ordinal) >= 0) args[i] = emptySt;
                        else if (tn.IndexOf("List", StringComparison.Ordinal) >= 0)
                        {
                            if (pn.Contains("material")) args[i] = matsList;
                            else if (pn.Contains("sticker")) args[i] = emptySt;
                            else args[i] = null;
                        }
                        else if (pt == typeof(string) || tn == "String") { args[i] = ""; strIdx++; }
                        else if (pt.IsValueType) { try { args[i] = Activator.CreateInstance(pt); } catch { args[i] = null; } }
                        else args[i] = null;
                        if (args[i] == null && (tn.IndexOf("RoomItemPlacementId", StringComparison.Ordinal) >= 0 || tn.IndexOf("SetMaterialRoomItemData", StringComparison.Ordinal) >= 0 || pn.Contains("material"))) ok = false;
                    }
                    if (!ok) continue;
                    try
                    {
                        object nc = ci.Invoke(args);
                        if (nc != null)
                        {
                            try { GameBridge.SetProp(nc, "CustomMaterialData", matsList); } catch { }
                            try { GameBridge.SetProp(nc, "RoomItemPlacementId", pid); } catch { }
                            if (emptySt != null) { try { GameBridge.SetProp(nc, "StickerItemData", emptySt); } catch { } }
                            return nc;
                        }
                    }
                    catch { }
                }
                return null;
            }
            catch { return null; }
        }

        private static bool CallApplyToUrdCustom(object urd, object cust)
        {
            if (urd == null || cust == null) return false;
            try
            {
                foreach (MethodInfo m in urd.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "ApplyToUserCustomRoomItem") continue;
                    var ps = m.GetParameters();
                    if (ps.Length != 1 || !ps[0].ParameterType.IsInstanceOfType(cust)) continue;
                    try { m.Invoke(urd, new[] { cust }); return true; } catch { }
                }
            }
            catch { }
            return false;
        }

        private static object SyncCustomMaterials(string id, string[] seg, int start)
        {
            try
            {
                object urd = HostUrd ?? GetCurrentUrd();
                if (urd == null) { GameBridge.Log("cust_sync id=" + id + " skip=no_urd"); return null; }
                object list = null; try { list = GameBridge.Prop(urd, "UserCustomRoomItemDataList"); } catch { }
                if (list == null) { GameBridge.Log("cust_sync id=" + id + " skip=no_list"); return null; }
                var mats = new List<object>();
                Type matType = null;
                for (int i = start; i < seg.Length; i++)
                {
                    string sgm = seg[i] ?? "";
                    if (sgm.Length < 4 || sgm[0] != 'M') continue;
                    int col = sgm.IndexOf(':');
                    if (col <= 1) continue;
                    int mi;
                    if (!int.TryParse(sgm.Substring(1, col - 1), out mi)) continue;
                    string[] fs = sgm.Substring(col + 1).Split(',');
                    if (fs.Length < 9) continue;
                    bool cz = fs[0] == "1";
                    int ci = 0; try { int.TryParse(fs[1], out ci); } catch { }
                    float lt = 0, r = 0, g = 0, b = 0, a = 0;
                    TryF(fs[2], out lt); TryF(fs[3], out r); TryF(fs[4], out g); TryF(fs[5], out b); TryF(fs[6], out a);
                    string nm = Unesc(fs[7] ?? "");
                    string tx = Unesc(fs[8] ?? "");
                    object mat = MakeMaterialData(cz, ci, lt, r, g, b, a, nm, tx);
                    if (mat != null) { mats.Add(mat); if (matType == null) matType = mat.GetType(); }
                }
                if (matType == null) matType = GameBridge.T("SetMaterialRoomItemData");
                object cust = FindCustomIn(urd, id);
                Type listHint = null;
                if (cust != null) { try { object oldMats = GameBridge.Prop(cust, "CustomMaterialData"); if (oldMats != null) listHint = oldMats.GetType(); } catch { } }
                if (mats.Count == 0)
                {
                    if (cust == null) return null;
                    object oldM = null; try { oldM = GameBridge.Prop(cust, "CustomMaterialData"); } catch { }
                    int oldN = CountList(oldM); if (oldN < 0) oldN = 0;
                    Type hl = oldM != null ? oldM.GetType() : listHint;
                    var defItems = new List<object>();
                    for (int di = 0; di < oldN; di++)
                    {
                        object dm = MakeMaterialData(false, 0, 0f, 0f, 0f, 0f, 0f, "", "");
                        if (dm != null) defItems.Add(dm);
                    }
                    object el = null;
                    if (defItems.Count > 0 && defItems.Count == oldN) el = NewListOf(matType, defItems, hl);
                    if (el == null && hl != null) { try { el = NewListOf(matType, new List<object>(), hl); } catch { } }
                    bool w0 = false;
                    if (el != null)
                    {
                        try { w0 = GameBridge.SetProp(cust, "CustomMaterialData", el); } catch { }
                        if (!w0)
                        {
                            var bf0 = cust.GetType().GetField("<CustomMaterialData>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            if (bf0 != null) { try { bf0.SetValue(cust, el); w0 = true; } catch { } }
                        }
                    }
                    if (w0) { try { CallApplyToUrdCustom(urd, cust); } catch { } }
                    GameBridge.Log("cust_sync id=" + id + " mode=clear n=" + defItems.Count + "/" + oldN + " w=" + (w0 ? 1 : 0));
                    return w0 ? cust : null;
                }
                object newList = NewListOf(matType, mats, listHint);
                if (newList == null) { GameBridge.Log("cust_sync id=" + id + " err=list_new"); return null; }
                if (cust != null)
                {
                    bool w = false;
                    try { w = GameBridge.SetProp(cust, "CustomMaterialData", newList); } catch { }
                    if (!w)
                    {
                        var bf = cust.GetType().GetField("<CustomMaterialData>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (bf != null) { try { bf.SetValue(cust, newList); w = true; } catch { } }
                    }
                    if (w) { try { CallApplyToUrdCustom(urd, cust); } catch { } }
                    GameBridge.Log("cust_sync id=" + id + " mode=update mats=" + mats.Count + " w=" + (w ? 1 : 0));
                    return w ? cust : null;
                }
                object nc = MakeCustomData(id, newList);
                if (nc == null) { GameBridge.Log("cust_sync id=" + id + " err=new_fail"); return null; }
                bool ok = false;
                try { ok = CallApplyToUrdCustom(urd, nc); } catch { }
                if (!ok) { try { ok = ListAdd(list, nc); } catch { } }
                GameBridge.Log("cust_sync id=" + id + " mode=new mats=" + mats.Count + " ok=" + (ok ? 1 : 0));
                return ok ? nc : null;
            }
            catch (Exception e) { GameBridge.Log("cust_sync id=" + id + " err=" + e.GetType().Name); return null; }
        }

        private static object MakeApplierCust(object cust)
        {
            if (cust == null) return null;
            try
            {
                Type ct = cust.GetType();
                foreach (ConstructorInfo ci in ct.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = ci.GetParameters();
                    if (ps.Length != 1 || !ps[0].ParameterType.IsInstanceOfType(cust)) continue;
                    try
                    {
                        object cp = ci.Invoke(new[] { cust });
                        if (cp != null)
                        {
                            Type stType = GameBridge.T("SetStickerlItemData");
                            object emptySt = stType == null ? null : NewListOf(stType, new List<object>());
                            if (emptySt != null) { try { GameBridge.SetProp(cp, "StickerItemData", emptySt); } catch { } }
                            return cp;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return cust;
        }

        private static object ResolveCustomApplier(out string asrc)
        {
            object applier = null; asrc = "none";
            try { Type at = GameBridge.T("IUserCustomRoomItemDataApplier"); if (at != null) { applier = GameBridge.Resolve(at); if (applier != null) asrc = "resolve"; } } catch { }
            if (applier == null) { try { Type at2 = GameBridge.T("IUserCustomRoomItemDataApplier"); if (at2 != null) { object cont = FindDiContainer(); if (cont != null) { applier = DiResolve(cont, at2); if (applier != null) asrc = "container"; } } } catch { } }
            if (applier == null) { try { object inst = FindFirstOf("RoomEditSceneInstaller"); applier = inst == null ? null : ReadPtrField(inst, 0x140, "IUserCustomRoomItemDataApplier"); if (applier != null) asrc = "installer"; } catch { } }
            if (applier == null) { try { Type impl = GameBridge.T("UserCustomRoomItemDataApplier"); if (impl != null) { applier = GameBridge.Resolve(impl); if (applier != null) asrc = "impl_resolve"; } } catch { } }
            if (applier == null) { try { Type impl2 = GameBridge.T("UserCustomRoomItemDataApplier"); if (impl2 != null) { object cont = FindDiContainer(); if (cont != null) { applier = DiResolve(cont, impl2); if (applier != null) asrc = "impl"; } } } catch { } }
            return applier;
        }

        private static bool ApplyCustToHandler(string id, object handler, object cust)
        {
            try
            {
                if (handler == null) { GameBridge.Log("cust_apply skip=no_handler id=" + id); return false; }
                object custPass = MakeApplierCust(cust);
                string asrc;
                object applier = ResolveCustomApplier(out asrc);
                if (applier == null) { GameBridge.Log("cust_apply skip=no_applier id=" + id); return false; }
                object callObj = applier, ciw = null;
                try
                {
                    IntPtr ap = PtrOf(applier);
                    if (ap != IntPtr.Zero)
                    {
                        object iw = RetypeOf("IUserCustomRoomItemDataApplier", ap);
                        if (iw != null) callObj = iw;
                        try { ciw = RetypeOf("UserCustomRoomItemDataApplier", ap); } catch { }
                    }
                }
                catch { }
                bool fired = false; string aerr = "-";
                object hit = null;
                object[] ctry = new object[] { callObj, ciw, applier };
                for (int ci = 0; ci < ctry.Length && !fired; ci++)
                {
                    object co = ctry[ci]; if (co == null) continue;
                    foreach (MethodInfo am in co.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (am.Name.IndexOf("ApplyUserCustomRoomItemDataAsync", StringComparison.Ordinal) < 0) continue;
                        var aps = am.GetParameters();
                        if (aps.Length < 2) continue;
                        object[] aa = new object[aps.Length]; bool fit = true;
                        for (int ai = 0; ai < aps.Length; ai++)
                        {
                            Type pt = aps[ai].ParameterType; string tn = pt.Name ?? ""; string pn = (aps[ai].Name ?? "").ToLowerInvariant();
                            if (tn.IndexOf("RoomItemObjectHandler", StringComparison.Ordinal) >= 0 || pn.Contains("handler") || pn.Contains("roomitemobject")) aa[ai] = handler;
                            else if (tn.IndexOf("UserCustomRoomItemData", StringComparison.Ordinal) >= 0 || pn.Contains("data")) aa[ai] = custPass;
                            else if (pt == typeof(bool)) aa[ai] = false;
                            else if (pt == typeof(Il2CppSystem.Threading.CancellationToken)) aa[ai] = Il2CppSystem.Threading.CancellationToken.None;
                            else if (pt.IsValueType) { try { aa[ai] = Activator.CreateInstance(pt); } catch { aa[ai] = null; } }
                            else if (pt.Namespace != null && pt.Namespace.StartsWith("Il2Cpp") && pt.BaseType != null && pt.BaseType.Name == "ValueType")
                            { try { aa[ai] = Activator.CreateInstance(pt); } catch { aa[ai] = null; } }
                            else aa[ai] = null;
                            if (ai < 2 && aa[ai] == null) { fit = false; break; }
                        }
                        if (!fit) continue;
                        try
                        {
                            am.Invoke(co, aa);
                            hit = co; fired = true;
                            bool rsC = false;
                            try { rsC = Invoke(handler, "SetUserCustomRoomItemData", cust); } catch { }
                            GameBridge.Log("cust_apply id=" + id + " ok=1 asrc=" + asrc + " restore=" + (rsC ? 1 : 0));
                            break;
                        }
                        catch (Exception e)
                        {
                            Exception ie = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                            aerr = ie.GetType().Name;
                        }
                    }
                }
                if (!fired) GameBridge.Log("cust_apply id=" + id + " ok=0 err=" + aerr + " asrc=" + asrc);
                return fired;
            }
            catch { return false; }
        }

        /// <summary>Apply a custom payload ("NM=..|M0:..|NS=0", or "" to clear) to URD + visual.</summary>
        private static bool ApplyCustomPayload(string id, string payload)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return false;
                if (string.IsNullOrEmpty(payload))
                {
                    object urd0 = HostUrd ?? GetCurrentUrd();
                    object oldC = FindCustomIn(urd0, id);
                    if (oldC != null && CustAnyCustomized(oldC))
                    {
                        object synced0 = SyncCustomMaterials(id, new[] { "NM=0", "NS=0" }, 0);
                        if (synced0 != null) oldC = synced0;
                    }
                    object h0 = GetHandlerById(id);
                    if (oldC != null && h0 != null && CustAnyCustomized(oldC) == false) ApplyCustToHandler(id, h0, oldC);
                    else if (oldC != null && h0 != null) ApplyCustToHandler(id, h0, oldC);
                    if (h0 == null) GameBridge.Log("cust_apply_pending id=" + id + " reason=no_handler clear=1");
                    return true;
                }
                string[] seg = payload.Split('|');
                object synced = SyncCustomMaterials(id, seg, 0);
                object urd = HostUrd ?? GetCurrentUrd();
                object cust = synced ?? FindCustomIn(urd, id);
                object h = GetHandlerById(id);
                if (h == null)
                {
                    GameBridge.Log("cust_apply_pending id=" + id + " reason=no_handler");
                    return false;
                }
                if (cust == null) { GameBridge.Log("cust_apply id=" + id + " skip=no_cust"); return false; }
                return ApplyCustToHandler(id, h, cust);
            }
            catch (Exception e) { GameBridge.Log("cust_apply id=" + id + " err=" + e.GetType().Name); return false; }
        }

        private static object HandlerFromGo(object g)
        {
            try
            {
                if (g == null) return null;
                var go = g as UnityEngine.GameObject;
                if (go == null) { var c = g as UnityEngine.Component; if (c != null) go = c.gameObject; }
                if (go == null) return null;
                Type ht = GameBridge.T("RoomItemObjectHandler");
                if (ht == null) return null;
                object[] arr = go.GetComponentsInChildren(Il2CppInterop.Runtime.Il2CppType.From(ht), true);
                if (arr != null)
                    for (int i = 0; i < arr.Length; i++)
                    {
                        object o = null; try { o = arr[i]; } catch { continue; }
                        if (o != null && IsLiveHandlerObj(o)) return o;
                    }
            }
            catch { }
            return null;
        }

    }
}
