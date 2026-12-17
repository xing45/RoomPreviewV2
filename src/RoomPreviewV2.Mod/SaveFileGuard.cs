using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using HarmonyLib;

namespace RoomPreview
{
    internal static class SaveFileGuard
    {
        private static bool _installed;
        private static readonly Dictionary<string, string> _snap = new Dictionary<string, string>();
        private static bool _hasSnap;

        public static bool BlockFile(string path)
        {
            try
            {
                string nm = string.IsNullOrEmpty(path) ? "-" : Path.GetFileName(path);
                bool guest = GuestSession.Guest;
                bool rel = nm.IndexOf("RoomSaveDataV2", StringComparison.OrdinalIgnoreCase) >= 0;
                bool block = guest && rel;
                GameBridge.Log("blockfile path=" + nm + " guest=" + (guest ? 1 : 0) +
                    " action=" + (block ? "block" : "pass"));
                return block;
            }
            catch { return false; }
        }



        /// <summary>d178: read-only proof that the original repo.Save really ran and what happened to the file.</summary>


        private static FileSystemWatcher _watcher;
        private static void OnFsWrite(object sender, FileSystemEventArgs e)
        {
            try
            {
                long sz = -1;
                try { if (File.Exists(e.FullPath)) sz = new FileInfo(e.FullPath).Length; } catch { }
                GameBridge.Log("fs_write path=" + e.Name + " size=" + sz);
                try
                {
                    string gwhy2;
                    if (!GuardAllowed(out gwhy2)) { SkipLog(gwhy2); return; }
                    if (_hasSnap && _snap.ContainsKey(e.Name))
                        _pendingRestore[e.Name] = DateTime.UtcNow.AddMilliseconds(500);
                }
                catch { }
            }
            catch { }
        }

        public static void Watch()
        {
            try
            {
                if (_watcher != null) return;
                string dir = SaveStore.DefaultDir();
                if (!Directory.Exists(dir)) { GameBridge.Log("fs_watch=missing dir=" + dir); return; }
                _watcher = new FileSystemWatcher(dir, "RoomSaveDataV2_*.bin");
                _watcher.IncludeSubdirectories = false;
                _watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
                _watcher.Created += OnFsWrite;
                _watcher.Changed += OnFsWrite;
                _watcher.EnableRaisingEvents = true;
                GameBridge.Log("fs_watch=ok dir=" + dir);
            }
            catch (Exception e) { GameBridge.Log("fs_watch=fail err=" + e.GetType().Name); }
        }

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            // d179: no Harmony patch on the save chain at all. Host saves natively.
            GameBridge.Log("save_patch=none");
            try { Watch(); } catch { }
        }

        private static string _snapDir;
        private static DateTime _guardAt = DateTime.MinValue;
        private static bool _guardArmed;
        private static DateTime _skipLogAt = DateTime.MinValue;

        /// <summary>d198: only an arm_bytes guest session may snapshot/restore.</summary>
        public static bool Armed => _guardArmed;
        public static void MarkArmed() { _guardArmed = true; }
        public static void Disarm() { _guardArmed = false; _hasSnap = false; _snap.Clear(); _pendingRestore.Clear(); }

        private static bool GuardAllowed(out string why)
        {
            why = null;
            bool guest = false;
            try { guest = GuestSession.Guest; } catch { }
            if (!guest) { why = "not_guest"; return false; }
            try { if (GuestSession.HostMode) { why = "host"; return false; } } catch { }
            if (!_guardArmed) { why = "not_armed"; return false; }
            return true;
        }

        private static void SkipLog(string why)
        {
            try
            {
                if (DateTime.UtcNow < _skipLogAt) return;
                _skipLogAt = DateTime.UtcNow.AddSeconds(1);
                GameBridge.Log("guard_skip reason=" + why);
            }
            catch { }
        }
        private static DateTime _statAt = DateTime.MinValue;
        private static int _gChanged, _gRestored, _gFails;
        private static readonly Dictionary<string, DateTime> _pendingRestore = new Dictionary<string, DateTime>();

        private static bool GuestNow()
        {
            try { return GuestSession.Guest; } catch { return false; }
        }

        private static void RestoreOne(string name)
        {
            try
            {
                string dir = SaveStore.DefaultDir();
                string path = Path.Combine(dir, name);
                string now = Sha(path);
                string expect;
                if (!_snap.TryGetValue(name, out expect)) return;
                if (now == expect) return;
                _gChanged++;
                string snapPath = Path.Combine(_snapDir ?? "", name);
                bool ok = false;
                try
                {
                    if (File.Exists(snapPath))
                    {
                        File.Copy(snapPath, path, true);
                        ok = Sha(path) == expect;
                    }
                }
                catch { }
                if (ok) _gRestored++; else _gFails++;
                GameBridge.Log("guest_guard_restore path=" + name + " sha_now=" + now + " sha_snap=" + expect +
                    " ok=" + (ok ? 1 : 0));
            }
            catch { }
        }

        private static void Pump(bool allowed)
        {
            try
            {
                if (_pendingRestore.Count == 0) return;
                DateTime nowU = DateTime.UtcNow;
                List<string> due = null;
                foreach (var kv in _pendingRestore)
                    if (nowU >= kv.Value) { (due ?? (due = new List<string>())).Add(kv.Key); }
                if (due == null) return;
                for (int i = 0; i < due.Count; i++)
                {
                    _pendingRestore.Remove(due[i]);
                    if (!allowed) continue;
                    GameBridge.Log("guest_guard_event path=" + due[i] + " action=restore");
                    RestoreOne(due[i]);
                }
            }
            catch { }
        }

        /// <summary>d191: continuous guest watch - 5s sweep + event debounce + stats.</summary>
        public static void GuardTick()
        {
            bool isGuest = false;
            try { isGuest = GuestSession.Guest; } catch { }
            if (!isGuest) return;
            string gwhy;
            if (!GuardAllowed(out gwhy)) { SkipLog(gwhy); Pump(false); return; }
            Pump(true);
            if (DateTime.UtcNow < _guardAt) return;
            _guardAt = DateTime.UtcNow.AddSeconds(5);
            if (!GuestNow())
            {
                if (_hasSnap) { _hasSnap = false; _snap.Clear(); }
                return;
            }
            if (!_hasSnap)
            {
                GameBridge.Log("guard_skip reason=no_snapshot");
                return;
            }
            try
            {
                string dir = SaveStore.DefaultDir();
                var names = new List<string>(_snap.Keys);
                for (int i = 0; i < names.Count; i++) RestoreOne(names[i]);
                if (_gRestored > 0 && DateTime.UtcNow >= _statAt)
                {
                    _statAt = DateTime.UtcNow.AddSeconds(60);
                    GameBridge.Log("guest_guard_stats slots=" + _snap.Count + " changed=" + _gChanged +
                        " restored=" + _gRestored + " fails=" + _gFails);
                }
            }
            catch { }
        }

        /// <summary>d180: take the baseline only once per guest session (join time), arm may re-take it.</summary>
        public static void SnapshotSlotsIfEmpty()
        {
            if (_hasSnap) return;
            SnapshotSlots();
        }

        public static void SnapshotSlots()
        {
            try
            {
                _snap.Clear();
                _snapDir = Path.Combine(Path.GetTempPath(), "RoomPreview_guest_snap");
                try { if (Directory.Exists(_snapDir)) Directory.Delete(_snapDir, true); } catch { }
                try { Directory.CreateDirectory(_snapDir); } catch { }
                string dir = SaveStore.DefaultDir();
                if (Directory.Exists(dir))
                {
                    foreach (string p in Directory.GetFiles(dir, "RoomSaveDataV2_*.bin"))
                    {
                        string n = Path.GetFileName(p);
                        _snap[n] = Sha(p);
                        try { File.Copy(p, Path.Combine(_snapDir, n), true); } catch { }
                    }
                }
                _hasSnap = true;
                GameBridge.Log("guest_snap slots=" + _snap.Count + " via=tmp");
            }
            catch { }
        }

        /// <summary>d179: compare SHA table, restore any slot the guest session rewrote. No parsing.</summary>
        public static void VerifySlots()
        {
            if (!_hasSnap) return;
            string gwhy;
            if (!GuardAllowed(out gwhy))
            {
                _hasSnap = false; _snap.Clear();
                GameBridge.Log("guard_pass_" + gwhy + "=1 restore=0");
                return;
            }
            _hasSnap = false;
            try
            {
                string dir = SaveStore.DefaultDir();
                var now = new Dictionary<string, string>();
                if (Directory.Exists(dir))
                    foreach (string p in Directory.GetFiles(dir, "RoomSaveDataV2_*.bin"))
                        now[Path.GetFileName(p)] = Sha(p);

                int changed = 0, restored = 0;
                var fail = new List<string>();

                foreach (var kv in _snap)
                {
                    string cur;
                    bool exists = now.TryGetValue(kv.Key, out cur);
                    if (exists && cur == kv.Value) continue;
                    changed++;
                    string snapPath = Path.Combine(_snapDir ?? "", kv.Key);
                    bool ok = false;
                    try
                    {
                        if (File.Exists(snapPath))
                        {
                            File.Copy(snapPath, Path.Combine(dir, kv.Key), true);
                            ok = Sha(Path.Combine(dir, kv.Key)) == kv.Value;
                        }
                    }
                    catch { }
                    if (ok) restored++; else if (fail.Count < 5) fail.Add(kv.Key);
                }
                foreach (var kv in now)
                {
                    if (_snap.ContainsKey(kv.Key)) continue;
                    // file created during the guest session - roll it back by deleting
                    changed++;
                    bool ok = false;
                    try { File.Delete(Path.Combine(dir, kv.Key)); ok = !File.Exists(Path.Combine(dir, kv.Key)); }
                    catch { }
                    if (ok) restored++; else if (fail.Count < 5) fail.Add(kv.Key);
                }

                GameBridge.Log("guest_disk_guard slots=" + now.Count + " changed=" + changed +
                    " restored=" + restored + " fails=" + fail.Count + " ok=" + (fail.Count == 0 ? 1 : 0));
                if (fail.Count > 0) GameBridge.Log("GUARD_FAIL files=" + string.Join(",", fail.ToArray()));
            }
            catch { }
        }

        // ---------------- d304: post-disconnect disk shield ----------------
        // GuestSession.Clear() disarms the guest guard as soon as the session is torn down; if the injected host-room
        // scene is still loaded (the old bug: guest kept standing there), the game's own autosave writes that scene
        // into the guest's own slot (d303 log 06:06:47/06:07:18 RoomSaveDataV2_2.bin 5792B/0 -> 9904B/14 host items,
        // guard_skip reason=not_guest). Shield = snapshot before leaving + rollback any changed slot until own room loads.
        private static bool _dshOn;
        private static string _dshDir;
        private static readonly Dictionary<string, string> _dshSnap = new Dictionary<string, string>();
        private static DateTime _dshAt = DateTime.MinValue;
        private static int _dshRestored;

        public static void ShieldSnapshot(string why)
        {
            try
            {
                _dshSnap.Clear();
                _dshDir = Path.Combine(Path.GetTempPath(), "RoomPreview_guest_shield");
                try { if (Directory.Exists(_dshDir)) Directory.Delete(_dshDir, true); } catch { }
                try { Directory.CreateDirectory(_dshDir); } catch { }
                string dir = SaveStore.DefaultDir();
                if (Directory.Exists(dir))
                {
                    foreach (string p in Directory.GetFiles(dir, "RoomSaveDataV2_*.bin"))
                    {
                        string n = Path.GetFileName(p);
                        _dshSnap[n] = Sha(p);
                        try { File.Copy(p, Path.Combine(_dshDir, n), true); } catch { }
                    }
                }
                _dshOn = true;
                _dshAt = DateTime.MinValue;
                _dshRestored = 0;
                GameBridge.Log("disk_shield on=" + _dshSnap.Count + " why=" + (why ?? "-"));
            }
            catch (Exception e) { GameBridge.Log("disk_shield fail err=" + e.GetType().Name); }
        }

        public static void ShieldTick(bool enabled)
        {
            if (!_dshOn) return;
            try
            {
                if (enabled && DateTime.UtcNow < _dshAt) return;
                _dshAt = DateTime.UtcNow.AddMilliseconds(300);
                string dir = SaveStore.DefaultDir();
                if (!Directory.Exists(dir)) return;
                int changed = 0, restored = 0;
                foreach (string p in Directory.GetFiles(dir, "RoomSaveDataV2_*.bin"))
                {
                    string n = Path.GetFileName(p);
                    string expect;
                    if (!_dshSnap.TryGetValue(n, out expect)) continue;
                    string now = Sha(p);
                    if (now == expect) continue;
                    changed++;
                    string sp = Path.Combine(_dshDir ?? "", n);
                    bool ok = false;
                    try
                    {
                        if (File.Exists(sp))
                        {
                            File.Copy(sp, p, true);
                            ok = Sha(p) == expect;
                        }
                    }
                    catch { }
                    if (ok) { restored++; _dshRestored++; }
                    GameBridge.Log("disk_shield_restore path=" + n + " ok=" + (ok ? 1 : 0) + " expect=" + expect + " now=" + now);
                }
                if (!enabled)
                {
                    _dshOn = false;
                    GameBridge.Log("disk_shield off restored=" + _dshRestored + " last_changed=" + changed);
                }
            }
            catch (Exception e) { GameBridge.Log("disk_shield_tick fail err=" + e.GetType().Name); }
        }

        public static void ShieldOff(string why)
        {
            if (!_dshOn) return;
            ShieldTick(false);
            _dshOn = false;
            GameBridge.Log("disk_shield off reason=" + (why ?? "-") + " restored_total=" + _dshRestored);
        }

        private static string Sha(string path)
        {
            try
            {
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path))
                {
                    byte[] h = sha.ComputeHash(fs);
                    return BitConverter.ToString(h).Replace("-", "").Substring(0, 16);
                }
            }
            catch { return "?"; }
        }
    }
}
