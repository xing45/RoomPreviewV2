using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace RoomPreview
{
    /// <summary>T-155: live RoomItemObjectHandler count + room name from CurrentSelectUserRoomId.bin.</summary>
    internal static class RoomProbe
    {
        public static int CountHandlers()
        {
            try
            {
                string sn = null;
                try { sn = GameBridge.ActiveSceneName(); } catch { }
                int picked = GameBridge.CountHandlersInScene(sn);
                if (picked >= 0)
                {
                    ProbeLog("pick", picked);
                    return picked;
                }
                int n = EnumHandlers();
                ProbeLog("enum", n);
                return n;
            }
            catch (Exception e)
            {
                GameBridge.Log("room_probe handlers=-1 reason=" + e.GetType().Name);
                return -1;
            }
        }

        private static string _probeLogSrc;
        private static int _probeLogN = -2;
        private static DateTime _probeLogAt = DateTime.MinValue;

        private static void ProbeLog(string src, int n)
        {
            var now = DateTime.UtcNow;
            if (src == _probeLogSrc && n == _probeLogN && now < _probeLogAt) return;
            _probeLogSrc = src;
            _probeLogN = n;
            _probeLogAt = now.AddSeconds(5);
            GameBridge.Log("room_probe handlers src=" + src + " n=" + n);
        }

        private static int EnumHandlers()
        {
            Type t = GameBridge.T("RoomItemObjectHandler");
            if (t == null) { GameBridge.Log("room_probe handlers=-1 reason=type_missing"); return -1; }
            var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(t));
            if (arr == null) return 0;
            int n = 0;
            for (int i = 0; i < arr.Length; i++)
            {
                object comp = null;
                try { comp = arr[i]; } catch { continue; }
                if (comp == null) continue;
                object go = GameBridge.Prop(comp, "gameObject");
                if (go == null) continue;
                bool active = ToBool(GameBridge.Prop(go, "activeInHierarchy"));
                object scene = GameBridge.Prop(go, "scene");
                bool valid = scene != null && InvokeBool(scene, "IsValid");
                if (!active || !valid) continue;
                n++;
            }
            return n;
        }

        /// <summary>T-238-412-C34: handlers owned by S_RoomEditScene (active), plus total instances.</summary>
        public static int CountEditHandlers(out int total)
        {
            total = 0;
            try
            {
                Type t = GameBridge.T("RoomItemObjectHandler");
                if (t == null) { GameBridge.Log("room_probe edit_handlers=-1 reason=type_missing"); return -1; }
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(t));
                if (arr == null) return 0;
                total = arr.Length;
                int n = 0;
                for (int i = 0; i < arr.Length; i++)
                {
                    object comp = null;
                    try { comp = arr[i]; } catch { continue; }
                    if (comp == null) continue;
                    object go = GameBridge.Prop(comp, "gameObject");
                    if (go == null) continue;
                    bool active = ToBool(GameBridge.Prop(go, "activeInHierarchy"));
                    if (!active) continue;
                    string sname = null;
                    try
                    {
                        var g = go as UnityEngine.GameObject;
                        if (g != null) sname = g.scene.name;
                    }
                    catch { }
                    if (sname == null)
                    {
                        try
                        {
                            object scene = GameBridge.Prop(go, "scene");
                            sname = GameBridge.Prop(scene, "name") as string;
                        }
                        catch { }
                    }
                    if (string.Equals(sname, "S_RoomEditScene", StringComparison.Ordinal)) n++;
                }
                return n;
            }
            catch (Exception e)
            {
                GameBridge.Log("room_probe edit_handlers=-1 reason=" + e.GetType().Name);
                return -1;
            }
        }

        /// <summary>Returns (slot, name); slot=-1 when roomId could not be matched.</summary>
        private static bool TrySlot(string path, out int slot)
        {
            slot = -1;
            string name = Path.GetFileNameWithoutExtension(path);
            const string prefix = "RoomSaveDataV2_";
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
            return int.TryParse(name.Substring(prefix.Length), out slot);
        }

        private static Dictionary<string, int> _table;
        private static Dictionary<int, string> _roomNames;
        private static Dictionary<int, int> _roomSlots;
        private static bool _tableBuilt;
        private static string _uiName;
        private static int _uiSlot = -1;

        internal const string SelectPassword = "-x+kGgj3+xtvr(,*)EkAELkj3_w|_Ds-OXp!3yM0";
        private static bool _memFailLogged;
        public static int LastRoomId = -1;
        /// <summary>T-158: slot of the room currently being viewed (file or UI probe); -1 = unknown.</summary>
        public static int CurrentSlot = -1;

        public static int ResolveCurrentSlot()
        {
            if (CurrentSlot >= 0) return CurrentSlot;
            if (TryFileName(out _, out int s, out _)) { CurrentSlot = s; return s; }
            return -1;
        }


        public static bool TryFileName(out string name, out int slot, out string reason)
        {
            name = null;
            slot = -1;
            reason = null;
            try
            {
                string dir = SaveStore.DefaultDir();
                string path = Path.Combine(dir, "CurrentSelectUserRoomId.bin");
                if (!File.Exists(path)) { reason = "missing"; return false; }
                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length < 32) { reason = "short"; return false; }

                byte[] salt = new byte[16], iv = new byte[16];
                Buffer.BlockCopy(raw, 0, salt, 0, 16);
                Buffer.BlockCopy(raw, 16, iv, 0, 16);

                byte[] key;
                using (var kdf = new System.Security.Cryptography.Rfc2898DeriveBytes(
                    SelectPassword, salt, 1000, System.Security.Cryptography.HashAlgorithmName.SHA1))
                    key = kdf.GetBytes(16);

                using var aes = System.Security.Cryptography.Aes.Create();
                aes.Key = key; aes.IV = iv;
                aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
                using var dec = aes.CreateDecryptor();
                byte[] pt = dec.TransformFinalBlock(raw, 32, raw.Length - 32);
                if (pt.Length < 6 || pt[0] != 1) { reason = "format"; return false; }

                int roomId = BitConverter.ToInt32(pt, 2);
                LastRoomId = roomId;
                EnsureNameTable();
                if (_roomNames != null && _roomNames.TryGetValue(roomId, out string n) &&
                    _roomSlots != null && _roomSlots.TryGetValue(roomId, out int s))
                {
                    name = n; slot = s; CurrentSlot = s; return true;
                }
                reason = "index_" + roomId;
                return false;
            }
            catch (Exception e)
            {
                reason = e.GetType().Name;
                return false;
            }
        }

        /// <summary>T-157: confirm SelectCurrentUserRoomIdRequest landed by decrypting CurrentSelectUserRoomId.bin.</summary>
        public static bool TryReadSelectRoomId(out int roomId)
        {
            roomId = -1;
            try
            {
                string path = Path.Combine(SaveStore.DefaultDir(), "CurrentSelectUserRoomId.bin");
                if (!File.Exists(path)) return false;
                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length < 48) return false;

                byte[] salt = new byte[16], iv = new byte[16];
                Buffer.BlockCopy(raw, 0, salt, 0, 16);
                Buffer.BlockCopy(raw, 16, iv, 0, 16);

                byte[] key;
                using (var kdf = new System.Security.Cryptography.Rfc2898DeriveBytes(
                    SelectPassword, salt, 1000, System.Security.Cryptography.HashAlgorithmName.SHA1))
                    key = kdf.GetBytes(16);

                using var aes = System.Security.Cryptography.Aes.Create();
                aes.Key = key; aes.IV = iv;
                aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
                using var dec = aes.CreateDecryptor();
                byte[] pt = dec.TransformFinalBlock(raw, 32, raw.Length - 32);
                if (pt.Length < 6 || pt[0] != 1) return false;
                roomId = BitConverter.ToInt32(pt, 2);
                return roomId >= 0;
            }
            catch { return false; }
        }

        public static bool TryMemoryName(out string name, out int slot)
        {
            name = null;
            slot = -1;
            try
            {
                Type t = GameBridge.T("ICurrentRoomNameGetter");
                if (t == null) { if (!_memFailLogged) { _memFailLogged = true; GameBridge.Log("name_mem_fail reason=type_missing"); } return false; }
                object getter = GameBridge.Resolve(t);
                if (getter == null) { if (!_memFailLogged) { _memFailLogged = true; GameBridge.Log("name_mem_fail reason=resolve"); } return false; }
                var m = getter.GetType().GetMethod("GetCurrentRoomName");
                if (m == null) { if (!_memFailLogged) { _memFailLogged = true; GameBridge.Log("name_mem_fail reason=method"); } return false; }
                object v = m.Invoke(getter, null);
                string s = v as string;
                if (string.IsNullOrEmpty(s)) return false;
                name = s.Trim();
                return true;
            }
            catch (Exception e)
            {
                if (!_memFailLogged) { _memFailLogged = true; GameBridge.Log("name_mem_fail reason=" + e.GetType().Name); }
                return false;
            }
        }

        public static string CachedName => _uiName;


        public static void EnsureNameTable()
        {
            if (_tableBuilt && _table != null) return;
            _tableBuilt = true;
            _table = new Dictionary<string, int>(StringComparer.Ordinal);
            _roomNames = new Dictionary<int, string>();
            _roomSlots = new Dictionary<int, int>();
            try
            {
                string dir = SaveStore.DefaultDir();
                foreach (string p in Directory.GetFiles(dir, "RoomSaveDataV2_*.bin"))
                {
                    int slot;
                    if (!TrySlot(p, out slot)) continue;
                    try
                    {
                        byte[] raw = File.ReadAllBytes(p);
                        if (!SaveStore.TryDecrypt(raw, slot, out byte[] plain, out _)) continue;
                        using JsonDocument doc = JsonDocument.Parse(plain);
                        if (!doc.RootElement.TryGetProperty("UserRoomDataWrapper", out JsonElement w)) continue;
                        if (!w.TryGetProperty("RoomName", out JsonElement rn) || rn.ValueKind != JsonValueKind.String) continue;
                        string name = (rn.GetString() ?? "").Trim();
                        if (name.Length == 0) continue;
                        if (!_table.ContainsKey(name)) _table[name] = slot;
                        if (doc.RootElement.TryGetProperty("UserRoomId", out JsonElement urid) &&
                            urid.TryGetProperty("Index", out JsonElement ridx))
                        {
                            int rid = ridx.GetInt32();
                            _roomNames[rid] = name;
                            _roomSlots[rid] = slot;
                        }
                    }
                    catch { }
                }
                GameBridge.Log("name_table names=" + _table.Count + " roomIds=" + (_roomNames == null ? 0 : _roomNames.Count));
                if (_table.Count == 0) GameBridge.Log("name_table_empty");
            }
            catch (Exception e) { GameBridge.Log("name_table_fail " + e.GetType().Name); }
        }

        private static bool _missingTmp;
        private static bool _missingText;

        /// <summary>Scan on-screen TMP/UGUI texts and match against the room-name table.</summary>
        public static (string name, int slot, int texts, int matches) FindNameByUi()
        {
            if (_uiName != null) return (_uiName, _uiSlot, 0, 0);

            EnsureNameTable();
            int texts = 0, matches = 0;
            string best = null;
            int bestSlot = -1, bestDepth = -1;

            Type[] types = { GameBridge.T("TMP_Text"), GameBridge.T("Text") };
            for (int ti = 0; ti < types.Length; ti++)
            {
                Type t = types[ti];
                if (t == null)
                {
                    if (ti == 0 && !_missingTmp) { _missingTmp = true; GameBridge.Log("ui_text_missing type=TMP_Text"); }
                    if (ti == 1 && !_missingText) { _missingText = true; GameBridge.Log("ui_text_missing type=Text"); }
                    continue;
                }
                try
                {
                    var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(t));
                    if (arr == null) continue;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        object comp;
                        try { comp = arr[i]; } catch { continue; }
                        if (comp == null || !GameBridge.IsSceneObject(comp)) continue;

                        object go = GameBridge.Prop(comp, "gameObject");
                        if (go == null) continue;
                        if (!ToBool(GameBridge.Prop(go, "activeInHierarchy"))) continue;
                        object scene = GameBridge.Prop(go, "scene");
                        if (scene == null || !InvokeBool(scene, "IsValid")) continue;

                        object raw = GameBridge.Prop(comp, "text");
                        string s = StripTags(raw as string).Trim();
                        if (s.Length == 0) continue;
                        texts++;

                        if (_table == null || !_table.TryGetValue(s, out int slot)) continue;
                        matches++;
                        int depth = Depth(comp);
                        if (depth > bestDepth) { bestDepth = depth; best = s; bestSlot = slot; }
                    }
                }
                catch { }
            }

            if (matches > 1) GameBridge.Log("ui_match=multi n=" + matches);
            if (best != null) { _uiName = best; _uiSlot = bestSlot; CurrentSlot = bestSlot; }
            return (best ?? _uiName, bestSlot >= 0 ? bestSlot : _uiSlot, texts, matches);
        }

        private static int Depth(object comp)
        {
            try
            {
                if (!GameBridge.IsAlive(comp)) return 0;
                object tr = GameBridge.Prop(comp, "transform");
                int d = 0;
                while (GameBridge.IsSceneObject(tr) && d < 3)
                {
                    object next = GameBridge.Prop(tr, "parent");
                    if (!GameBridge.IsAlive(next)) break;
                    tr = next;
                    d++;
                }
                return d;
            }
            catch { return 0; }
        }

        private static string StripTags(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool tag = false;
            foreach (char c in s)
            {
                if (c == '<') { tag = true; continue; }
                if (c == '>') { tag = false; continue; }
                if (!tag) sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool ToBool(object o)
        {
            try { return o is bool b ? b : Convert.ToBoolean(o); } catch { return false; }
        }

        private static bool InvokeBool(object o, string method)
        {
            try
            {
                var m = o.GetType().GetMethod(method);
                if (m == null) return false;
                object r = m.Invoke(o, null);
                return r is bool b && b;
            }
            catch { return false; }
        }
    }
}
