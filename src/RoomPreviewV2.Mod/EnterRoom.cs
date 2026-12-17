using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace RoomPreview
{
    /// <summary>
    /// T-184: guest injection (zero disk). Snapshot bytes stay in memory, are decrypted and
    /// deserialized into a NEW UserRoomData, injected through ObservableVariable&lt;CurrentUserRoomData&gt;.Set,
    /// then MoveRoomEditRequest opens the edit scene. Exit restores the original JSON (new instance).
    /// No RoomSaveDataV2_*.bin / CurrentSelectUserRoomId.bin / Select / MoveToRoom requests.
    /// </summary>
    internal static class EnterRoom
    {
                // C50.2: entry is Home-only (no leave request — that is 部屋移動, not a return to lobby).
        private enum Phase
        {
            Idle, RoomPush, ReloadWait, EditPush, InEdit,
            ExitClose, ExitLeave, ExitPush, ExitWait, Message
        }

        private const float PushWindowSec = 2f;
        private const int MaxPushTries = 20;
        // P1.1h: 1s/4s/8s/12s after the first push; 20s hard fail (the official load can be late).
        private static readonly double[] PushRetryAt = { 1.0, 4.0, 8.0, 12.0 };
        private const float MessageSec = 2.5f;

        private static Phase _phase = Phase.Idle;
        private static DateTime _deadline = DateTime.MaxValue;
        private static DateTime _nextPoll = DateTime.MinValue;

        private static bool _injected;
        private static DateTime _nextIdleOff = DateTime.MinValue;
        private static object _pusher;
        private static string _pushVia = "none";
        private static int _pushTries;
        private static DateTime _nextPushAt = DateTime.MinValue;
        private static Type _pushReqType;
        private static bool _waitSeen;
        private static DateTime _pushStart = DateTime.MinValue;
        private static object _friend;
        private static DateTime _restoreAt = DateTime.MinValue;
        private static DateTime _reloadAt = DateTime.MinValue;
        private static DateTime _pushAt = DateTime.MinValue;
        private static string _guardDir;
        private static string _guardSlotPath;
        private static string _guardSelPath;
        private static string _guardSlotSha;
        private static int _guardSlot = -1;
        private static bool _loadDetected;
        private static bool _inputLocked;
        private static int _editConfirm;
        private static DateTime _editConfirmLogAt = DateTime.MinValue;
        private static int _editMissing;
        private static DateTime _heartbeatAt = DateTime.MinValue;
        private static string _lastAction = "-";
        private static bool _cursorWasLocked;

        private static DateTime _nextCursorAt = DateTime.MinValue;
        private static Texture2D _arrowTex;
        private static bool _cursorTexLogged;
        private static bool _cursorDrawLogged;
        private static DateTime _lastCursorDrawAt = DateTime.MinValue;
        private static DateTime _editEnterAt = DateTime.MinValue;
        private static bool _cursorFallbackLogged;
        private static DateTime _nextProbeLogAt = DateTime.MinValue;
        private static int _exitHandle0;
        private static DateTime _unlockAt = DateTime.MinValue;
        private static DateTime _unlockReadyAt = DateTime.MinValue;
        private static DateTime _nextUnlockLogAt = DateTime.MinValue;
        private static int _unlockExtends;
        private static int _unlockOkSamples;
        private static bool _readyOk;
        private static bool _selectPauseLogged;
        private static bool _foreignActive;
        // C50.2: foreign freeze watchdog — style/slot scene aborts the chain in <=1.5s, 8s hard cap.
        private static DateTime _foreignSince = DateTime.MinValue;
        private static DateTime _styleAbortAt = DateTime.MinValue;
        private static bool _foreignFreezeLogged;
        private static bool _overlayPending;
        private static int _exitSettledFrames;
        private static int _exitExpect = -1;
        private static int _exitUnknownFrames;
        // C44: target item count of the injected room + stale-target exit recovery state machine.
        private static int _expectItems = -1;
        // C44: RestoreAsync's UniTask must be observed; a faulted task otherwise surfaces as Unobserved.
        private static object _restoreUt;
        private static DateTime _restoreUtAt = DateTime.MinValue;
        private static DateTime _nextRestoreUtPoll = DateTime.MinValue;
        private static bool _restoreUtDone;
        private static DateTime _nextExitWaitLog = DateTime.MinValue;
        private static bool _exitFailed;
        private static bool _abortRecover;
        private static bool _editSeen;
        private static bool _editExited;
        private static bool _dialogSeen;
        private static bool _editClosedNotified;
        private static DateTime _reloadDiagAt = DateTime.MinValue;
        private static bool _selectWasLoaded;
        private static DateTime _selectLoadedAt = DateTime.MinValue;
        private static DateTime _diagUntil = DateTime.MinValue;
        private static DateTime _nextDiagAt = DateTime.MinValue;
        private static DateTime _saveReadAt = DateTime.MinValue;
        private static bool _saveIntentPrev;

        // C50 slot mode: guest snapshot lives in a mod free slot; the return slot is never an injection target.
        private static int _guestSlot = -1;
        private static int _guestRoomId = -1;
        private static int _returnSlot = -1;
        private static int _returnRoomId = -1;
        private static bool _slotMode;
        private static bool _leftRoom;
        private static string _srcShaBefore;
        private static DateTime _roomPushAt = DateTime.MinValue;
        private static bool _pushIssued;
        private static int _pushNoopCount;
        private static int _loadHandle0;
        private static int _loadSceneCount0;
        private static DateTime _gateAt = DateTime.MinValue;
        private static bool _gateDone;
        private static bool _exitPushIssued;
        private static int _exitPushNoop;
        private static DateTime _exitPushAt = DateTime.MinValue;
        private static bool _exitSelectStarted;
        private static DateTime _returnAt = DateTime.MinValue;
        // C50.2: last official MoveToRoomRequest push (5s window identifies request-induced scenes).
        private static DateTime _pushRequestAt = DateTime.MinValue;

        public static bool Busy => _phase != Phase.Idle;
        public static bool CursorGuiEnabled => _phase == Phase.InEdit;

        public static void MarkCursorGuiDrawn()
        {
            _lastCursorDrawAt = DateTime.UtcNow;
            if (!_cursorDrawLogged)
            {
                _cursorDrawLogged = true;
                Log("cursor_draw=arrow");
            }
        }

        public static Texture2D CursorTexture()
        {
            if (_arrowTex != null) return _arrowTex;
            try
            {
                var t = new Texture2D(12, 18, TextureFormat.RGBA32, false);
                var px = new Color32[12 * 18];
                for (int i = 0; i < px.Length; i++) px[i] = new Color32(0, 0, 0, 0);
                for (int y = 0; y < 18; y++)
                {
                    int w = Math.Min(11, y / 2 + 1);
                    for (int x = 0; x <= w; x++) px[y * 12 + x] = new Color32(255, 255, 255, 255);
                }
                for (int y = 10; y < 18; y++)
                    for (int x = 0; x <= 2; x++) px[y * 12 + x] = new Color32(255, 255, 255, 255);
                t.SetPixels32(px);
                t.Apply();
                t.hideFlags = HideFlags.DontSave;
                t.filterMode = FilterMode.Point;
                _arrowTex = t;
                if (!_cursorTexLogged) { _cursorTexLogged = true; Log("cursor_tex=arrow"); }
            }
            catch (Exception e)
            {
                if (!_cursorTexLogged) { _cursorTexLogged = true; Log("cursor_tex=block fallback=" + e.GetType().Name); }
            }
            return _arrowTex;
        }

        private static void EnsureMouseCursor()
        {
            if (DateTime.UtcNow < _nextCursorAt) return;
            _nextCursorAt = DateTime.UtcNow.AddMilliseconds(500);

            bool drawn = (DateTime.UtcNow - _lastCursorDrawAt).TotalSeconds < 1.0;
            try
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = !drawn;
            }
            catch { }

            if (!drawn && !_cursorFallbackLogged && _editEnterAt != DateTime.MinValue &&
                (DateTime.UtcNow - _editEnterAt).TotalSeconds >= 2)
            {
                _cursorFallbackLogged = true;
                try { Cursor.visible = true; } catch { }
                Log("cursor_fallback=os");
            }
        }
        public static bool PhaseIdle => _phase == Phase.Idle;
        public static bool InputLocked => _inputLocked;
        public static bool NeedsInputLock => InEditPhase && !InForeignScene;
        public static bool InEditPhase => _phase == Phase.InEdit;
        public static bool InSelectScene
        {
            get
            {
                try
                {
                    int c = UnityEngine.SceneManagement.SceneManager.sceneCount;
                    for (int i = 0; i < c; i++)
                    {
                        var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                        if (sc.IsValid() && sc.isLoaded && sc.name == "S_SelectRoomSlotScene") return true;
                    }
                }
                catch { }
                return false;
            }
        }

        public static bool InForeignScene
        {
            get
            {
                try
                {
                    int c = UnityEngine.SceneManagement.SceneManager.sceneCount;
                    for (int i = 0; i < c; i++)
                    {
                        var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                        if (!sc.IsValid() || !sc.isLoaded) continue;
                        string n = null;
                        try { n = sc.name; } catch { }
                        if (string.IsNullOrEmpty(n)) continue;
                        if (n == "S_HomeScene" || n == "S_RoomScene" || n == "S_RoomEditScene") continue;
                        if (n == "S_AvatarCustomScene" || n == "S_AvatarTopScene" ||
                            n == "S_SelectRoomSlotScene" || n == "S_SelectRoomStyleScene") return true;
                        if (n.IndexOf("Avatar", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                }
                catch { }
                return false;
            }
        }

        public static string ForeignScenes
        {
            get
            {
                try
                {
                    var names = new List<string>();
                    int c = UnityEngine.SceneManagement.SceneManager.sceneCount;
                    for (int i = 0; i < c; i++)
                    {
                        var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                        if (!sc.IsValid() || !sc.isLoaded) continue;
                        string n = null;
                        try { n = sc.name; } catch { }
                        if (string.IsNullOrEmpty(n)) continue;
                        if (n == "S_HomeScene" || n == "S_RoomScene" || n == "S_RoomEditScene") continue;
                        bool hit = n == "S_AvatarCustomScene" || n == "S_AvatarTopScene" ||
                                   n == "S_SelectRoomSlotScene" || n == "S_SelectRoomStyleScene" ||
                                   n.IndexOf("Avatar", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!hit) continue;
                        if (!names.Contains(n)) names.Add(n);
                    }
                    return names.Count == 0 ? "none" : string.Join(",", names.ToArray());
                }
                catch { return "?"; }
            }
        }
        public static string PhaseName => _phase.ToString();
        public static bool InWait => _phase == Phase.EditPush ||
                                     _phase == Phase.ReloadWait ||
                                     _phase == Phase.RoomPush ||
                                     _phase == Phase.ExitLeave ||
                                     _phase == Phase.ExitPush;

        /// <summary>T-218: explicit failure latch; probes/clicks stay disabled until next entry.</summary>

        public static bool Recovering => _failed || DateTime.UtcNow < _recoveryUntil;

        private static bool _failed;
        private static DateTime _recoveryUntil = DateTime.MinValue;

        /// <summary>T-184: true while the guest's CurrentUserRoomData is the injected friend data.</summary>
        public static bool GuestInjected => _injected;

        /// <summary>T-210: host UserRoomDataV2 currently being injected (for config hook).</summary>
        public static object CurrentFriendUrd => _friendUrd;

        /// <summary>SP9: inject through the official config hook (host URD), no slot prep / no base rewrite.</summary>
        public static bool ConfigInject = true;
        private static bool _configMode;
        public static int ReturnRoomId => _returnRoomId;

        /// <summary>SP9d: hand the host URD to the config hook path (no slot prep).</summary>
        public static void SetHostUrd(object urd) { _friendUrd = urd; }

        /// <summary>SP9d: depth-sort the host list + blank sub-avatars; returns placement count.</summary>
        public static int PrepareHostUrd(object urd)
        {
            int n = -1, maxD = 0, ooo = 0;
            try { SortPlacementList(urd, out n, out maxD, out ooo); } catch { }
            Log("friend_urd_sort n=" + n + " maxdepth=" + maxD + " outoforder=" + ooo);
            Log("friend_urd_subavatars cleared=0 skipped=config_keep_guest");
            return n;
        }

        private static object _friendUrd;


        /// <summary>T-186: full decrypted RoomSaveDataV2 JSON of the host snapshot (envelope for save).</summary>
        public static string SourceJson { get; private set; }

        public static void Abort()
        {
            _recoveryUntil = DateTime.UtcNow.AddSeconds(5);
            UnlockInput("abort");
            GuardCheck("abort_before");
            GuardRestore("abort");
            bool restored = RestoreOrig("abort");
            // d289: only undo the inactivity-save view when we really disabled it. Host close-room never did,
            // and SetActive(true) on a live edit-scene game view is a needless write on the host path.
            if (GameBridge.IdleSaveOff) GameBridge.SetIdleSaveDisabled(false);
            Log("enter_abort=manual restore=" + (restored ? "json" : "skip"));
            GuardCheck("abort_after");
            _failed = false;
            _recoveryUntil = DateTime.MinValue;
            Reset();
        }

        public static void BusyReset()
        {
            if (SelectPending)
            {
                Log("enter_busy_reset=skip phase=" + PhaseName + " select=1");
                return;
            }
            // C44: a watchdog reset during exit would hide the overlay and strand the room silently.
            // Keep the explicit state instead; the exit ticks own the outcome.
            if (_phase == Phase.ExitWait || _phase == Phase.ExitClose || _phase == Phase.ExitLeave ||
                _phase == Phase.ExitPush)
            {
                Log("enter_busy_reset=skip phase=" + PhaseName + " failed=" + (_exitFailed ? 1 : 0));
                if (!_exitFailed)
                {
                    EnterOverlay.ShowFull("正在返回原房…");
                    EnterOverlay.SetKeep(true);
                }
                return;
            }
            Log("enter_busy_reset phase=" + _phase);
            _phase = Phase.Idle;
            _deadline = DateTime.MaxValue;
            _nextPoll = DateTime.MinValue;
            EnterOverlay.Hide();
        }

        private static void Reset()
        {
            if (_editSeen && !_editExited)
            {
                NotifyEditClosed("pre_reset");
                return;
            }
            // d289: KillUiTweens = DOTween.KillAll(false, null), which in this game's DOTween calls
            // TweenManager.DespawnAll() -> despawns EVERY live DOTween tween in the whole game (and then throws
            // killall:NullReferenceException mid-loop). On the host's 断开联机 inside S_RoomEditScene EnterRoom
            // never ran a flow, so there is nothing of ours to clean: the old unconditional call zapped the
            // live edit scene's tweens (23:53:17 host log: enter_abort -> tween_killall=0 NRE -> 保存/取消/
            // 家具选中全无反应). Only clean tweens when this flow actually had state.
            bool hadFlow = _phase != Phase.Idle || _injected || _slotMode || _configMode || _editSeen ||
                           _guestSlot >= 0 || _exitSelectStarted || _exitPushIssued ||
                           _restoreAt != DateTime.MinValue || _reloadAt != DateTime.MinValue || _pushAt != DateTime.MinValue;
            _phase = Phase.Idle;
            _deadline = DateTime.MaxValue;
            _nextPoll = DateTime.MinValue;
            _injected = false;
            _nextIdleOff = DateTime.MinValue;
            _pusher = null;
            _pushVia = "none";
            _pushTries = 0;
            _nextPushAt = DateTime.MinValue;
            _pushReqType = null;
            _waitSeen = false;
            _pushStart = DateTime.MinValue;
            _friend = null;
            _friendUrd = null;
            _restoreAt = DateTime.MinValue;
            _reloadAt = DateTime.MinValue;
            _pushAt = DateTime.MinValue;
            _loadDetected = false;
            _editConfirm = 0;
            _editConfirmLogAt = DateTime.MinValue;
            _editMissing = 0;
            _exitHandle0 = 0;
            _unlockAt = DateTime.MinValue;
            _unlockReadyAt = DateTime.MinValue;
            _nextUnlockLogAt = DateTime.MinValue;
            _unlockExtends = 0;
            _unlockOkSamples = 0;
            _readyOk = false;
            _selectPauseLogged = false;
            _overlayPending = false;
            _expectItems = -1;
            ConfigHook.Suspended = false;
            _slotMode = false;
            _configMode = false;
            _leftRoom = false;
            _guestSlot = -1;
            _guestRoomId = -1;
            _returnRoomId = -1;
            _srcShaBefore = null;
            _roomPushAt = DateTime.MinValue;
            _pushIssued = false;
            _pushNoopCount = 0;
            _loadHandle0 = 0;
            _loadSceneCount0 = 0;
            _gateAt = DateTime.MinValue;
            _gateDone = false;
            _exitPushIssued = false;
            _exitPushNoop = 0;
            _exitPushAt = DateTime.MinValue;
            _selStage = SelStage.None;
            _selRoomId = -1;
            _selLabel = "-";
            _selVia = "-";
            _selDeadlineAt = DateTime.MinValue;
            _selNextPoll = DateTime.MinValue;
            _selOkCb = null;
            _selFailCb = null;
            _pushSettleAt = DateTime.MinValue;
            _selectOkHandle = 0;
            _pushRequestAt = DateTime.MinValue;
            _exitSelectStarted = false;
            _returnAt = DateTime.MinValue;
            _foreignSince = DateTime.MinValue;
            _styleAbortAt = DateTime.MinValue;
            _foreignFreezeLogged = false;
            _restoreUt = null;
            _restoreUtAt = DateTime.MinValue;
            _nextRestoreUtPoll = DateTime.MinValue;
            _restoreUtDone = false;
            _selectWasLoaded = false;
            _selectLoadedAt = DateTime.MinValue;
            _nextCursorAt = DateTime.MinValue;
            _lastCursorDrawAt = DateTime.MinValue;
            _editEnterAt = DateTime.MinValue;
            _cursorFallbackLogged = false;
            _nextProbeLogAt = DateTime.MinValue;
            _guardDir = null;
            _guardSlotPath = null;
            _guardSelPath = null;
            _guardSlotSha = null;
            _guardSlot = -1;
            SourceJson = null;
            if (hadFlow) { try { GameBridge.KillUiTweens(out _); } catch { } }
            else Log("tween_kill_skip=1 reason=no_flow");
            EnterOverlay.Hide();
        }

        /// <summary>T-203: byte-backup the current slot + select before any injection.</summary>

        /// <summary>T-203: compare the target slot SHA (and mtime) before restoring.</summary>
        private static bool GuardCheck(string tag)
        {
            try
            {
                if (_guardSlot < 0 || _guardSlotSha == null) { Log("save_untouched=? tag=" + tag + " slot=-"); return false; }
                if (!File.Exists(_guardSlotPath)) { Log("save_untouched=0 tag=" + tag + " target_missing"); return false; }
                string now = Sha(_guardSlotPath);
                bool same = string.Equals(now, _guardSlotSha, StringComparison.Ordinal);
                Log("save_untouched=" + (same ? 1 : 0) + " tag=" + tag +
                    " slot=" + _guardSlot + " sha=" + (same ? "same" : "changed"));
                return same;
            }
            catch (Exception e) { Log("save_untouched=? tag=" + tag + " err=" + e.GetType().Name); return false; }
        }

        /// <summary>T-203: restore the backed-up slot bytes first, then memory.</summary>
        private static bool GuardRestore(string tag)
        {
            if (_guardSlot < 0 || string.IsNullOrEmpty(_guardDir)) return false;
            bool ok = true;
            try
            {
                string bs = Path.Combine(_guardDir, Path.GetFileName(_guardSlotPath));
                if (_guardSlotSha != null && File.Exists(bs))
                {
                    File.Copy(bs, _guardSlotPath, true);
                    if (!string.Equals(Sha(_guardSlotPath), _guardSlotSha, StringComparison.Ordinal))
                    {
                        ok = false;
                        Log("save_restore_mismatch path=" + _guardSlotPath);
                    }
                }
                string bsel = Path.Combine(_guardDir, Path.GetFileName(_guardSelPath));
                if (File.Exists(bsel)) File.Copy(bsel, _guardSelPath, true);

                Log("save_restore=" + (ok ? "ok" : "fail") + " slot=" + _guardSlot + " tag=" + tag);
            }
            catch (Exception e)
            {
                Log("save_restore_fail path=" + _guardSlotPath + " err=" + e.GetType().Name);
                return false;
            }
            return ok;
        }

        private static string Sha(string path)
        {
            using SHA256 sha = SHA256.Create();
            using FileStream fs = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        private static void LockInput()
        {
            if (_inputLocked) return;
            string via = "none";
            try
            {
                _cursorWasLocked = Cursor.lockState == CursorLockMode.Locked;
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                via = "cursor";
            }
            catch { }

            int off = 0;
            try
            {
                Type pi = GameBridge.T("PlayerInput");
                if (pi != null)
                {
                    var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(pi));
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        object comp = null;
                        try { comp = arr[i]; } catch { }
                        if (comp == null) continue;
                        if (GameBridge.SetProp(comp, "enabled", false)) off++;
                    }
                }
            }
            catch { }

            if (off > 0) via = via == "cursor" ? "cursor+playerinput" : "playerinput";
            _inputLocked = true;
            Log("input_lock=" + via + " playerinput_off=" + off);
        }

        public static void UnlockInput(string why)
        {
            if (!_inputLocked) return;
            try
            {
                Cursor.lockState = _cursorWasLocked ? CursorLockMode.Locked : CursorLockMode.None;
                Cursor.visible = !_cursorWasLocked;
            }
            catch { }
            try
            {
                Type pi = GameBridge.T("PlayerInput");
                if (pi != null)
                {
                    var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(pi));
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        object comp = null;
                        try { comp = arr[i]; } catch { }
                        if (comp == null) continue;
                        GameBridge.SetProp(comp, "enabled", true);
                    }
                }
            }
            catch { }
            _inputLocked = false;
            Log("input_unlock=ok why=" + why);
        }


        /// <summary>C50.2: the only place that decides which slot the guest snapshot lands in.
        /// Strategy A (prebuild) vs B (reuse) waits on R11 Q5 (startup room-list caching), so this
        /// keeps the current NextFreeSlot behaviour and gives the next card one call site to switch.</summary>

        /// <summary>T-184: P2P entry — raw encrypted snapshot bytes + host slot hint, all in memory.</summary>


        private static string PlacementIdOf(object item)
        {
            try
            {
                object pid = GameBridge.Prop(item, "RoomItemPlacementId");
                return pid == null ? null : GameBridge.Prop(pid, "Id") as string;
            }
            catch { return null; }
        }

        private static string ParentPlacementIdOf(object item)
        {
            try
            {
                object pid = GameBridge.Prop(item, "ParentRoomItemPlacementId");
                return pid == null ? null : GameBridge.Prop(pid, "Id") as string;
            }
            catch { return null; }
        }

        /// <summary>SP9b: stable depth sort of the host placement list (parents first).</summary>
        private static void SortPlacementList(object urd, out int n, out int maxDepth, out int outOfOrder)
        {
            n = 0;
            maxDepth = 0;
            outOfOrder = 0;
            object list = GameBridge.Prop(urd, "UserRoomItemPlacementDataList");
            if (list == null) return;
            Type lt = list.GetType();
            System.Reflection.MethodInfo gc = lt.GetMethod("get_Count");
            System.Reflection.MethodInfo gi = lt.GetMethod("get_Item");
            System.Reflection.MethodInfo clr = lt.GetMethod("Clear");
            System.Reflection.MethodInfo add = lt.GetMethod("Add");
            if (gc == null || gi == null || clr == null || add == null) return;
            int count = Convert.ToInt32(gc.Invoke(list, null));
            n = count;
            if (count <= 0) return;

            var items = new List<object>(count);
            var byId = new Dictionary<string, int>(StringComparer.Ordinal);
            var parent = new string[count];
            for (int i = 0; i < count; i++)
            {
                object it = gi.Invoke(list, new object[] { i });
                items.Add(it);
                string id = PlacementIdOf(it);
                if (!string.IsNullOrEmpty(id) && !byId.ContainsKey(id)) byId[id] = i;
                parent[i] = ParentPlacementIdOf(it);
            }

            var depth = new int[count];
            for (int i = 0; i < count; i++)
            {
                int d = 0;
                string p = parent[i];
                var seen = new HashSet<string>(StringComparer.Ordinal);
                string cur = PlacementIdOf(items[i]);
                int guard = 0;
                while (!string.IsNullOrEmpty(p) && byId.TryGetValue(p, out int pi) && guard++ < 64)
                {
                    if (!string.IsNullOrEmpty(cur) && !seen.Add(cur)) break;
                    d++;
                    cur = p;
                    p = parent[pi];
                }
                depth[i] = d;
                if (d > maxDepth) maxDepth = d;
            }

            for (int i = 1; i < count; i++)
                if (depth[i] < depth[i - 1]) outOfOrder++;

            var order = new List<int>(count);
            for (int i = 0; i < count; i++) order.Add(i);
            order.Sort((a, b) => depth[a] != depth[b] ? depth[a].CompareTo(depth[b]) : a.CompareTo(b));

            clr.Invoke(list, null);
            for (int k = 0; k < order.Count; k++)
                add.Invoke(list, new[] { items[order[k]] });
        }

        /// <summary>SP9b: blank RoomSubAvatarDataList in memory.</summary>

        public static void Tick()
        {
            try
            {
                bool selNow = InSelectScene;
                if (_selectWasLoaded && !selNow)
                {
                    Log("select_close t=" + (int)Math.Max(0, (DateTime.UtcNow - _selectLoadedAt).TotalMilliseconds) +
                        "ms overlay=" + (EnterOverlay.Visible ? 1 : 0) +
                        " input=" + (_inputLocked ? 1 : 0) + " phase=" + PhaseName);
                }
                _selectWasLoaded = selNow;
                if (InForeignScene) { OnForeignTick(); return; }
                if (_foreignActive)
                {
                    _foreignActive = false;
                    _foreignSince = DateTime.MinValue;
                    _styleAbortAt = DateTime.MinValue;
                    Log("foreign_resume scene=" + ForeignScenes + " phase=" + PhaseName);
                }
                if (!InForeignScene) _selectPauseLogged = false;
                bool saveFresh = SaveIntent.Fresh;
                if (saveFresh && !_saveIntentPrev) _saveReadAt = DateTime.UtcNow.AddSeconds(1);
                _saveIntentPrev = saveFresh;
                if (_saveReadAt != DateTime.MinValue && DateTime.UtcNow >= _saveReadAt)
                {
                    _saveReadAt = DateTime.MinValue;
                    LogSaveReadback();
                }
                if (_diagUntil != DateTime.MinValue)
                {
                    if (DateTime.UtcNow > _diagUntil) _diagUntil = DateTime.MinValue;
                    else if (DateTime.UtcNow >= _nextDiagAt)
                    {
                        _nextDiagAt = DateTime.UtcNow.AddSeconds(5);
                        DiagPost();
                    }
                }
                if (_phase != Phase.Idle && !Recovering && DateTime.UtcNow >= _heartbeatAt)
                {
                    _heartbeatAt = DateTime.UtcNow.AddSeconds(1);
                    Log("heartbeat phase=" + PhaseName + " scene=" + SceneName() +
                        " handle=" + GameBridge.ActiveSceneHandle() + " last=" + _lastAction);
                }
                PollRestoreUt();
                if (SelectPending) { TickSelect(); return; }
                switch (_phase)
                {
                    case Phase.Idle: return;
                    case Phase.RoomPush: TickRoomPush(); return;
                    case Phase.ReloadWait: TickReloadWait(); return;
                    case Phase.EditPush: TickEditPush(); return;
                    case Phase.InEdit: TickInEdit(); return;
                    case Phase.ExitClose: TickExitClose(); return;
                    case Phase.ExitLeave: TickExitLeave(); return;
                    case Phase.ExitPush: TickExitPush(); return;
                    case Phase.ExitWait: TickExitWait(); return;
                    case Phase.Message:
                        if (DateTime.UtcNow >= _deadline) Reset();
                        return;
                }
            }
            catch (Exception e)
            {
                Log("crash_guard at=tick " + e.GetType().Name + ": " + e.Message);
                Log("enter_exception " + e.GetType().Name + ": " + e.Message);
                FailMem("进入失败（未写入）");
            }
        }

        /// <summary>C50/C50.1: official HomeSceneInstaller push; 250ms select settle, skip when the
        /// select already kicked a load, 1s without a handle change is a no-op, never success.</summary>
        private static void TickRoomPush()
        {
            if (_pushIssued) return;
            if (DateTime.UtcNow < _pushSettleAt) return;

            int h0 = GameBridge.ActiveSceneHandle();
            if (_selectOkHandle != 0 && h0 != _selectOkHandle)
            {
                _pushIssued = true;
                _roomPushAt = DateTime.UtcNow;
                _pushRequestAt = DateTime.UtcNow;
                _loadHandle0 = h0;
                try { _loadSceneCount0 = UnityEngine.SceneManagement.SceneManager.sceneCount; } catch { _loadSceneCount0 = 0; }
                Log("push=skip reason=after_select handle_before=" + _selectOkHandle +
                    " handle_now=" + h0 + " rooms=" + GameBridge.CountLoadedRooms());
                _phase = Phase.ReloadWait;
                _deadline = DateTime.UtcNow.AddSeconds(12);
                _nextPoll = DateTime.MinValue;
                return;
            }

            bool firstGate = GameBridge.HomePushGate(out bool firstConsumer, out int firstBusy, out string firstDet);
            if (!firstGate)
            {
                Log("push_arm_timeout=1 stage=first busy=" + firstBusy +
                    " consumer=" + (firstConsumer ? 1 : 0) + " " + (firstDet ?? "-"));
                bool armed = GameBridge.ForceArmConsumer(out string forceVia, out string forceErr);
                Log("consumer_force=" + (armed ? 1 : 0) + " via=" + (forceVia ?? "-") +
                    (string.IsNullOrEmpty(forceErr) ? "" : " err=" + forceErr));
                if (!armed)
                {
                    Log("home_not_armed=1 stage=first scene=" + SceneName() +
                        " consumer=" + (firstConsumer ? 1 : 0) + " busy=" + firstBusy);
                    EnterFailUi("home_not_armed");
                    return;
                }
            }

            _pushIssued = true;
            _roomPushAt = DateTime.UtcNow;
            _pushRequestAt = DateTime.UtcNow;
            _loadHandle0 = h0;
            try { _loadSceneCount0 = UnityEngine.SceneManagement.SceneManager.sceneCount; } catch { _loadSceneCount0 = 0; }
            Log("push=begin via=home_installer select=" + _guestRoomId +
                " handle_before=" + _loadHandle0 + " scene_count=" + _loadSceneCount0);
            bool ok = GameBridge.PushMoveToRoomRequest(out string via, out string err);
            GameBridge.ProbePushState("post", out int waitBusy, out string waitType);
            int accepted = (ok && waitBusy == 1 &&
                            waitType.IndexOf("MoveToRoomRequest", StringComparison.OrdinalIgnoreCase) >= 0) ? 1 : 0;
            GameBridge.LastPushAccepted = accepted;
            Log("push=end ok=" + (ok ? 1 : 0) + " via=" + (via ?? "-") +
                " push_accepted=" + accepted + " push_wait=" + (waitBusy == 1 ? 1 : 0) +
                " type=" + waitType +
                (string.IsNullOrEmpty(err) ? "" : " err=" + err));
            if (accepted == 0)
                Log("consumer_direct=fail reason=push_reject stage=first busy=" + waitBusy +
                    " type=" + waitType);
            _phase = Phase.ReloadWait;
            _deadline = DateTime.UtcNow.AddSeconds(12);
            _nextPoll = DateTime.MinValue;
        }

        /// <summary>C50: wait for the official MoveToRoom load (handle/scene-count change) + config gate, then edit.</summary>
        private static void TickReloadWait()
        {
            if (_failed) return;
            if (DateTime.UtcNow < _nextPoll) return;
            _nextPoll = DateTime.UtcNow.AddMilliseconds(150);

            int handle = GameBridge.ActiveSceneHandle();
            int scCount = 0;
            try { scCount = UnityEngine.SceneManagement.SceneManager.sceneCount; } catch { }
            bool roomLoaded = GameBridge.IsSceneLoaded("S_RoomScene");
            bool changed = roomLoaded && (handle != _loadHandle0 || scCount > _loadSceneCount0);

            if (!_loadDetected)
            {
                double t = (DateTime.UtcNow - _roomPushAt).TotalSeconds;
                if (!changed)
                {
                    if (_pushNoopCount < PushRetryAt.Length && t >= PushRetryAt[_pushNoopCount])
                    {
                        int n = _pushNoopCount + 1;
                        bool gate = GameBridge.HomePushGate(out bool hasConsumer, out int busy, out string hdet);
                        Log("push_retry n=" + n + " t=" + (int)t + "s gate=" + (gate ? 1 : 0) +
                            " home=" + (hasConsumer ? 1 : 0) + " busy=" + busy +
                            " " + (hdet ?? "-") + " rooms=" + GameBridge.CountLoadedRooms());
                        if (!gate)
                        {
                            Log("push_arm_timeout=1 stage=retry busy=" + busy +
                                " n=" + n + " t=" + (int)t + "s");
                            bool armed = GameBridge.ForceArmConsumer(out string rfVia, out string rfErr);
                            Log("consumer_force=" + (armed ? 1 : 0) + " via=" + (rfVia ?? "-") +
                                (string.IsNullOrEmpty(rfErr) ? "" : " err=" + rfErr));
                            if (!armed)
                            {
                                Log("home_not_armed=1 stage=retry consumer=" + (hasConsumer ? 1 : 0) +
                                    " busy=" + busy + " n=" + n);
                                EnterFailUi("home_not_armed");
                                return;
                            }
                        }
                        _pushNoopCount = n;
                        if (n == 1)
                            Log("push_noop=1 handle=" + handle + " changed=0 in=" + (int)t + "s rooms=" +
                                GameBridge.CountLoadedRooms());
                        GameBridge.ProbePushState("pre", out int preBusy, out string preType);
                        bool ok = GameBridge.PushMoveToRoomRequest(out string rvia, out string rerr);
                        _pushRequestAt = DateTime.UtcNow;
                        GameBridge.ProbePushState("post", out int postBusy, out string postType);
                        int accepted = (ok && postBusy == 1 &&
                                        postType.IndexOf("MoveToRoomRequest", StringComparison.OrdinalIgnoreCase) >= 0) ? 1 : 0;
                        GameBridge.LastPushAccepted = accepted;
                        Log("push_retry n_done=" + n + " ok=" + (ok ? 1 : 0) + " via=" + (rvia ?? "-") +
                            " push_accepted=" + accepted + " push_wait=" + (postBusy == 1 ? 1 : 0) +
                            " type=" + postType +
                            (string.IsNullOrEmpty(rerr) ? "" : " err=" + rerr));
                        if (accepted == 1)
                            Log("push_retry_sent n=" + n + " via=" + (rvia ?? "-"));
                        else
                            Log("consumer_direct=fail reason=push_reject n=" + n +
                                " busy=" + postBusy + " type=" + postType +
                                " pre_busy=" + preBusy);
                    }
                    if (t >= 30.0)
                    {
                        GameBridge.HomePushGate(out bool lastConsumer, out int lastBusy, out string lastDet);
                        if (_pushNoopCount == 0)
                        {
                            Log("home_not_armed=1 t=" + (int)t + "s consumer=" +
                                (lastConsumer ? 1 : 0) + " busy=" + lastBusy + " " + (lastDet ?? "-"));
                            EnterFailUi("home_not_armed");
                        }
                        else
                        {
                            Log("load=fail reason=push_noop handle=" + handle + " scene=" + SceneName() +
                                " rooms=" + GameBridge.CountLoadedRooms() +
                                " retries=" + _pushNoopCount);
                            EnterFailUi("push_noop");
                        }
                        return;
                    }
                    if (DateTime.UtcNow >= _reloadDiagAt)
                    {
                        _reloadDiagAt = DateTime.UtcNow.AddSeconds(1);
                        Log("reload_wait scene=" + SceneName() + " handle=" + handle +
                            " rooms=" + GameBridge.CountLoadedRooms() + " phase=" + PhaseName);
                    }
                    return;
                }

                _loadDetected = true;
                _gateAt = DateTime.UtcNow;
                _gateDone = false;
                Log("load ok=1 handle_before=" + _loadHandle0 + " handle_after=" + handle +
                    " scene_count=" + scCount +
                    " t=" + (int)Math.Max(0, (DateTime.UtcNow - _roomPushAt).TotalMilliseconds) + "ms");
            }

            if (!_gateDone)
            {
                bool hook = ConfigHook.HookOk && ConfigHook.LastConfig != null;
                int cfg = GameBridge.ConfigRoomDataCount(ConfigHook.LastConfig, out string gdet);
                if (hook && cfg > 0)
                {
                    _gateDone = true;
                    Log("load_gate config_hook=1/1 cfg_count=" + cfg + " expected=" + _expectItems +
                        " default_room=" + DefaultRoomFlag() + " " + (gdet ?? "-"));
                }
                else if ((DateTime.UtcNow - _gateAt).TotalSeconds >= 3.0)
                {
                    _gateDone = true;
                    int placed = GameBridge.PlacedRoomObjectCount(out _);
                    int handlers = RoomProbe.CountHandlers();
                    Log("load_gate config_hook=" + (hook ? 1 : 0) + "/" +
                        (ConfigHook.LastConfig != null ? 1 : 0) + " cfg_count=" + cfg +
                        " placed=" + placed + " handlers=" + handlers +
                        " default_room=" + DefaultRoomFlag() + " fallback=slot_read");
                    if (placed <= 0 && handlers <= 0)
                    {
                        Log("load_gate=fail reason=empty_room");
                        EnterFailUi("empty_room");
                        return;
                    }
                }
                else return;
            }

            if (!_readyOk)
            {
                _readyOk = true;
                int placed = GameBridge.PlacedRoomObjectCount(out _);
                Log("load_ready scene=" + SceneName() + " handle=" + handle +
                    " rooms=" + GameBridge.CountLoadedRooms() + " placed=" + placed +
                    " handlers=" + RoomProbe.CountHandlers() + " expected=" + _expectItems +
                    " expect_handlers=" + (_expectItems > 0 ? _expectItems + 4 : -1));
                SnapP2P.Pause(false, "reload");
                SaveBlockPatch.Ensure();
                GameBridge.SetIdleSaveDisabled(true, false);
                StartEditPush();
            }
        }

        private static void StartEditPush()
        {
            _pusher = GameBridge.ResolveMoveEditPusher(out _pushVia);
            _pushReqType = GameBridge.T("MoveRoomEditRequest");
            _waitSeen = false;
            Log("edit_pusher via=" + _pushVia);
            if (_pusher != null)
            {
                bool same = GameBridge.SameConsumerInstance(_pusher, _pushReqType, out string sdetail);
                Log("consumer_same=" + (same ? 1 : 0) + " " + sdetail);
            }
            _phase = Phase.EditPush;
            _pushTries = 0;
            _nextPushAt = DateTime.MinValue;
            _pushStart = DateTime.UtcNow;
            _deadline = DateTime.UtcNow.AddSeconds(PushWindowSec);
            _nextPoll = DateTime.MinValue;
        }

        /// <summary>C24: delay input unlock until 800ms after the edit scene settles.</summary>
        private static void ScheduleUnlock(string why)
        {
            if (!_readyOk)
            {
                Log("unlock_schedule=skip reason=not_ready why=" + (why ?? "-"));
                return;
            }
            _unlockAt = DateTime.UtcNow.AddMilliseconds(800);
            _unlockReadyAt = DateTime.UtcNow;
            _nextUnlockLogAt = DateTime.MinValue;
            _unlockExtends = 0;
            _unlockOkSamples = 0;
            Log("unlock_schedule=" + (why ?? "-") + " in=800ms");
        }

        /// <summary>C50: enter failure UI — official retry from home, or cancel back to home/24.</summary>
        private static void EnterFailUi(string reason)
        {
            Log("enter_fail=" + reason + " scene=" + SceneName() +
                " rooms=" + GameBridge.CountLoadedRooms() + " slot=" + _guestSlot);
            _failed = true;
            _recoveryUntil = DateTime.UtcNow.AddSeconds(5);
            _lastAction = "fail:" + reason;
            ScreenRecover("enter_fail");
            EnterOverlay.ContinueClicked = RetryEnter;
            EnterOverlay.StayClicked = CancelEnter;
            EnterOverlay.ShowExitFailure("进入房主房间失败：点「重试」再推一次，或「留在主页」");
            EnterOverlay.SetKeep(true);
            _deadline = DateTime.MaxValue;
        }

        /// <summary>C50: re-select the mod slot at home and push MoveToRoom again (official only).</summary>
        private static void RetryEnter()
        {
            Log("enter_retry=1 slot=" + _guestSlot + " scene=" + SceneName());
            EnterOverlay.ContinueClicked = null;
            EnterOverlay.StayClicked = null;
            EnterOverlay.Hide();
            EnterOverlay.SetKeep(false);
            _failed = false;
            _recoveryUntil = DateTime.MinValue;
            _pushIssued = false;
            _pushNoopCount = 0;
            _loadDetected = false;
            _gateDone = false;
            _readyOk = false;
            if (GameBridge.IsActiveScene("S_HomeScene"))
            {
                Log("enter_retry select_begin slot=guest roomid=" + _guestRoomId);
                BeginSelect(_guestRoomId, "guest", GuestSelectOk, RetrySelectFail);
                _deadline = DateTime.UtcNow.AddSeconds(15);
                _nextPoll = DateTime.MinValue;
                return;
            }
            Log("enter_retry need_home=1 scene=" + SceneName());
            EnterOverlay.ShowToast("请先返回大厅，再重试");
            _phase = Phase.Message;
            _deadline = DateTime.UtcNow.AddSeconds(MessageSec);
        }

        /// <summary>C50: cancel entry — select 24 and stay at home (no self load).</summary>
        private static void CancelEnter()
        {
            Log("enter_cancel=1 return_roomid=" + _returnRoomId + " scene=" + SceneName());
            EnterOverlay.ContinueClicked = null;
            EnterOverlay.StayClicked = null;
            EnterOverlay.Hide();
            EnterOverlay.SetKeep(false);
            try { SlotInjector.WriteSelectFile(_returnRoomId, out _); } catch { }
            try { SlotInjector.DiscardSlot(_guestSlot, _guestRoomId); } catch { }
            ScreenRecover("enter_cancel");
            UnlockInput("enter_cancel");
            SnapP2P.Pause(false, "reload");
            _failed = false;
            _recoveryUntil = DateTime.MinValue;
            _slotMode = false;
            _leftRoom = false;
            _phase = Phase.Message;
            _deadline = DateTime.UtcNow.AddSeconds(MessageSec);
        }
        /// <summary>T-198: reinject edit installer, then RestoreAsync rebuild; verify true list + handlers.</summary>
        /// <summary>C44: observe the RestoreAsync UniTask without blocking. A faulted task that is never
        /// awaited resurfaces as UnobservedTaskException on the next GC — that was the crash path.</summary>
        private static void PollRestoreUt()
        {
            if (_restoreUt == null || _restoreUtDone) return;
            if (DateTime.UtcNow < _nextRestoreUtPoll) return;
            _nextRestoreUtPoll = DateTime.UtcNow.AddMilliseconds(200);

            int st;
            if (!GameBridge.TryReadUniTaskStatus(_restoreUt, out st, out string sdet))
            {
                _restoreUtDone = true;
                Log("restore_ut=na " + (sdet ?? "-"));
                return;
            }
            if (st == 0)
            {
                if ((DateTime.UtcNow - _restoreUtAt).TotalSeconds < 10) return;
                _restoreUtDone = true;
                Log("restore_ut=pending timeout=1 waited=10s");
                return;
            }
            _restoreUtDone = true;
            if (st == 1) { Log("restore_ut=ok status=succeeded"); return; }
            if (st == 2)
            {
                string err = GameBridge.UniTaskException(_restoreUt);
                Log("restore_ut err=faulted" + (string.IsNullOrEmpty(err) ? "" : " detail=" + err));
                return;
            }
            Log("restore_ut status=canceled(" + st + ")");
        }

        private static void TickEditPush()
        {
            if (DateTime.UtcNow < _nextPoll) return;
            _nextPoll = DateTime.UtcNow.AddMilliseconds(100);

            bool editLoaded = GameBridge.IsSceneLoaded("S_RoomEditScene");
            bool editActive = false;
            try { bool? v = GameBridge.ReadIsRoomEditSceneActive(); editActive = v.HasValue && v.Value; } catch { }
            int ehPush = RoomProbe.CountEditHandlers(out _);
            int eudPush = GameBridge.EditUdItems(_friend, out _, out _);

            // C45: "name resolvable" is not "scene loaded". Require the exact scene + 2 confirmations.
            if (editLoaded)
            {
                _editConfirm++;
                if (_editConfirm < 2)
                {
                    if (DateTime.UtcNow >= _editConfirmLogAt)
                    {
                        _editConfirmLogAt = DateTime.UtcNow.AddMilliseconds(500);
                        Log("edit_confirm loaded=1 handlers=" + ehPush + " edit_ud=" + eudPush +
                            " edit_active=" + (editActive ? 1 : 0) + " try=" + _pushTries);
                    }
                    return;
                }

                int t = (int)Math.Max(0, (DateTime.UtcNow - _pushStart).TotalMilliseconds);
                object g2 = GameBridge.ResolveVarsViaInstaller(out string g2r);
                Log("gate2 vars=" + (g2 != null ? 1 : 0) + (g2 == null ? " reason=" + g2r : ""));

                // C50: the official slot load already carries the guest room; no restore/injection path.
                if (ehPush > 0)
                    Log("enter_edit=ok via=slot scene=S_RoomEditScene loaded=1 t=" + t +
                        " handlers=" + ehPush + " edit_ud=" + eudPush +
                        " edit_active=" + (editActive ? 1 : 0) + " try=" + _pushTries);
                else
                    Log("enter_edit=scene_only via=slot loaded=1 t=" + t +
                        " handlers=0 edit_ud=" + eudPush + " edit_active=" + (editActive ? 1 : 0) +
                        " try=" + _pushTries + " restore_pending=0");
                EnterOverlay.Hide();
                _readyOk = true;
                ScheduleUnlock("edit_ready");
                _phase = Phase.InEdit;
                _nextPoll = DateTime.MinValue;
                return;
            }
            _editConfirm = 0;
            if (editActive)
            {
                if (DateTime.UtcNow >= _editConfirmLogAt)
                {
                    _editConfirmLogAt = DateTime.UtcNow.AddMilliseconds(500);
                    Log("edit_hold reason=scene_not_loaded handlers=" + ehPush +
                        " edit_ud=" + eudPush + " edit_active=1 try=" + _pushTries);
                }
            }

            if (_pushTries < MaxPushTries && DateTime.UtcNow >= _nextPushAt)
            {
                _pushTries++;
                _nextPushAt = DateTime.UtcNow.AddMilliseconds(100);

                int before = GameBridge.ReadWaitFlag(_pusher, _pushReqType, out string bdetail);
                if (before == 1) _waitSeen = true;

                string detail;
                if (_pusher != null) GameBridge.PushMoveEditOnce(_pusher, out detail);
                else detail = "no_pusher";

                int after = GameBridge.ReadWaitFlag(_pusher, _pushReqType, out string adetail);
                if (after == 1) _waitSeen = true;

                if (_pushTries == 1 || _pushTries % 10 == 0)
                    Log("edit_push_try=" + _pushTries + " via=" + _pushVia + " detail=" + detail +
                        " wait_before=" + before + " wait_after=" + after);
                if (before < 0 || after < 0)
                    Log("wait_flag_unreadable try=" + _pushTries + " b=" + bdetail + " a=" + adetail);
            }

            if (DateTime.UtcNow > _deadline && _pushTries >= MaxPushTries)
            {
                string nullAt = GameBridge.DumpEditNulls();
                bool same = GameBridge.SameConsumerInstance(_pusher, _pushReqType, out string sdetail);
                string loader = GameBridge.ProbeEditLoader();
                Log("enter_edit=timeout try=" + _pushTries + " scene=" + SceneName() +
                    " active_scene=" + SceneName() + " edit_scene=" + (GameBridge.FindEditSceneName() ?? "null") +
                    " edit_loaded=" + (GameBridge.IsSceneLoaded("S_RoomEditScene") ? 1 : 0) +
                    " edit_active=" + (editActive ? 1 : 0) +
                    " wait_seen=" + (_waitSeen ? 1 : 0) + " consumer_same=" + (same ? 1 : 0) +
                    " null_at=" + nullAt + " " + sdetail + " " + loader);
                RestoreOrig("edit_timeout");
                GameBridge.SetIdleSaveDisabled(false);
                _phase = Phase.Message;
                _deadline = DateTime.UtcNow.AddSeconds(MessageSec);
                EnterOverlay.ShowFull("进入失败（未写入任何存档）");
            }
        }

        private static void TickInEdit()
        {
            if (DateTime.UtcNow < _nextPoll) return;
            _nextPoll = DateTime.UtcNow.AddMilliseconds(250);
            if (InForeignScene)
            {
                if (!_selectPauseLogged)
                {
                    _selectPauseLogged = true;
                    Log("foreign_pause scenes=" + ForeignScenes + " phase=" + PhaseName);
                }
                return;
            }

            if (_editEnterAt == DateTime.MinValue) _editEnterAt = DateTime.UtcNow;
            EnsureMouseCursor();

            if (_unlockAt != DateTime.MinValue)
            {
                int eh = RoomProbe.CountEditHandlers(out _);
                int eud = GameBridge.EditUdItems(_friend, out _, out _);
                int placedNow = GameBridge.PlacedRoomObjectCount(out _);
                bool editLoadedNow = GameBridge.IsSceneLoaded("S_RoomEditScene");
                // C45: unlock only on a real edit scene with real handlers (0 handlers was the empty-room bug).
                bool readyOk = editLoadedNow && eh > 0;
                if (readyOk) _unlockOkSamples++;
                else _unlockOkSamples = 0;

                if (readyOk)
                {
                    Log("edit_ready scene_loaded=1 placed=" + placedNow + " edit_handlers=" + eh +
                        " edit_ud=" + eud + " overlay_off=1");
                    EnterOverlay.Hide();
                    UnlockInput("edit_ready");
                    Log("unlock_settled edit_handlers=" + eh + " edit_ud=" + eud);
                    _unlockAt = DateTime.MinValue;
                    _unlockExtends = 0;
                    _unlockOkSamples = 0;
                }
                else if (!editLoadedNow || eh <= 0)
                {
                    if (_unlockExtends < 10)
                    {
                        _unlockExtends++;
                        _unlockAt = DateTime.UtcNow.AddMilliseconds(300);
                        if (DateTime.UtcNow >= _nextUnlockLogAt)
                        {
                            _nextUnlockLogAt = DateTime.UtcNow.AddMilliseconds(500);
                            Log("unlock_block reason=edit_empty scene_loaded=" + (editLoadedNow ? 1 : 0) +
                                " edit_handlers=" + eh + " edit_ud=" + eud +
                                " placed=" + placedNow + " since_ready=" +
                                (int)Math.Max(0, (DateTime.UtcNow - _unlockReadyAt).TotalMilliseconds) + "ms ext=" + _unlockExtends);
                        }
                    }
                    else if (DateTime.UtcNow >= _nextUnlockLogAt)
                    {
                        _nextUnlockLogAt = DateTime.UtcNow.AddMilliseconds(500);
                        Log("edit_wait scene_loaded=" + (editLoadedNow ? 1 : 0) +
                            " edit_handlers=" + eh + " edit_ud=" + eud +
                            " placed=" + placedNow + " phase=" + PhaseName);
                    }
                }

                if (_unlockAt != DateTime.MinValue && DateTime.UtcNow >= _nextUnlockLogAt)
                {
                    _nextUnlockLogAt = DateTime.UtcNow.AddMilliseconds(500);
                    Log("unlock_wait placed=" + placedNow + " edit_handlers=" + eh + " edit_ud=" + eud +
                        " since_ready=" +
                        (int)Math.Max(0, (DateTime.UtcNow - _unlockReadyAt).TotalMilliseconds) + "ms samples=" + _unlockOkSamples);
                }
            }

            int st = -1;
            string cdet = null;
            if (GameBridge.TryGetEditCloseState(out int cs, out string cd)) { st = cs; cdet = cd; }
            else cdet = cd;
            if (DateTime.UtcNow >= _nextProbeLogAt)
            {
                _nextProbeLogAt = DateTime.UtcNow.AddSeconds(1);
                Log("edit_probe status=" + st + " " + (cdet ?? "-"));
            }
            _editSeen = true;
            bool dlg = IsSceneLoadedName("S_DialogScene");
            if (dlg) _dialogSeen = true;
            if (st >= 1)
            {
                NotifyEditClosed("probe");
                return;
            }
            if (!GameBridge.IsEditSceneLoaded())
            {
                NotifyEditClosed(_dialogSeen && !dlg ? "dialog_closed" : "scene_unloaded");
                return;
            }

            SaveBlockPatch.Ensure();
            if (DateTime.UtcNow >= _nextIdleOff)
            {
                _nextIdleOff = DateTime.UtcNow.AddSeconds(2);
                GameBridge.SetIdleSaveDisabled(true, false);
                SaveIntent.Ensure();
            }

            bool editLoaded = GameBridge.IsEditSceneLoaded();
            bool editActive = false;
            try { bool? v = GameBridge.ReadIsRoomEditSceneActive(); editActive = v.HasValue && v.Value; } catch { }
            int placed = GameBridge.PlacedRoomObjectCount(out _);

            if (editLoaded || editActive || placed > 0)
            {
                _editMissing = 0;
                return;
            }

            _editMissing++;
            Log("edit_hold missing=" + _editMissing + " scene=" + SceneName() +
                " placed=0 edit_active=0");
            if (_editMissing >= 2)
            {
                Log("edit_exit scene=" + SceneName() + " placed=0 edit_active=0 missing=2");
                ExitDrop();
            }
        }

        private static bool IsSceneLoadedName(string name)
        {
            try
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneByName(name);
                return sc.IsValid() && sc.isLoaded;
            }
            catch { return false; }
        }

        /// <summary>T-238-412-C42: scene/dialog fallback close detection (TCS may never fire).</summary>
        private static void NotifyEditClosed(string why)
        {
            if (_editClosedNotified) return;
            if (_phase != Phase.InEdit && _phase != Phase.EditPush)
            {
                Log("edit_close_detect=skip src=" + (why ?? "-") + " phase=" + PhaseName);
                return;
            }
            _editClosedNotified = true;
            _editExited = true;
            Log("edit_close_detect src=" + (why ?? "-") + " scene=" + SceneName() + " phase=" + PhaseName);
            Log("edit_closed_signal gated=1 phase=" + PhaseName);
            ExitDrop();
        }

        /// <summary>C50.2: return to the origin slot is Home-only (no leave request). Close the edit scene with the
        /// official button, then wait for the player to reach the lobby; the push happens 1s after Home.</summary>
        private static void ExitDrop()
        {
            EnterOverlay.ShowFull("请先在游戏内返回大厅，随后将自动返回原房");
            _overlayPending = true;
            bool pre = RestoreOrig("exit_pre");
            GuardCheck("exit_before");
            GuardRestore("exit");
            Log("exit_pre_restore=" + (pre ? "ok" : "skip"));

            _friend = null;
            _friendUrd = null;
            Log("exit_clear_friend=1");

            if (GameBridge.IsEditSceneLoaded())
            {
                bool cr = GameBridge.PushCloseRoomEdit(out string cerr);
                Log("exit_close req=" + (cr ? 1 : 0) + " " + (cerr ?? "-"));
                _phase = Phase.ExitClose;
                _deadline = DateTime.UtcNow.AddSeconds(3);
                _nextPoll = DateTime.MinValue;
                return;
            }
            BeginOfficialReturn("exit");
        }

        private static void TickExitClose()
        {
            if (DateTime.UtcNow < _nextPoll) return;
            _nextPoll = DateTime.UtcNow.AddMilliseconds(200);
            if (!GameBridge.IsEditSceneLoaded())
            {
                Log("exit_close=ok");
                BeginOfficialReturn("exit_close");
                return;
            }
            if (DateTime.UtcNow > _deadline)
            {
                Log("exit_close=timeout scene=" + SceneName());
                BeginOfficialReturn("exit_close_timeout");
            }
        }

        // C50.1: select sync state machine. Memory truth first: official SelectCurrentUserRoomIdRequest
        // push → poll the DI reader (50ms x20) → DI setter → poll → file write only as the last resort.
        private enum SelStage { None, PushWait, DirectWait }

        private static SelStage _selStage;
        private static int _selRoomId = -1;
        private static string _selLabel = "-";
        private static string _selVia = "-";
        private static DateTime _selDeadlineAt = DateTime.MinValue;
        private static DateTime _selNextPoll = DateTime.MinValue;
        private static Action _selOkCb;
        private static Action _selFailCb;
        private static DateTime _pushSettleAt = DateTime.MinValue;
        private static int _selectOkHandle;

        private static bool SelectPending => _selStage != SelStage.None;

        /// <summary>C50.1: start an async select sync; callbacks fire from Tick (never inline).</summary>
        private static void BeginSelect(int roomId, string label, Action ok, Action fail)
        {
            if (roomId < 0)
            {
                Log("select_invalid abort=1 roomid=" + roomId + " via=" + (label ?? "-"));
                try { fail?.Invoke(); } catch { }
                return;
            }
            _selRoomId = roomId;
            _selLabel = label ?? "-";
            _selOkCb = ok;
            _selFailCb = fail;
            _selStage = SelStage.PushWait;
            _selVia = "push";
            _selNextPoll = DateTime.MinValue;
            _selDeadlineAt = DateTime.UtcNow.AddSeconds(1.0);

            int v = -1;
            try { GameBridge.TryReadCurrentSelectUserRoomId(out v); } catch { }
            Log("select_begin slot=" + _selLabel + " roomid=" + roomId + " sel_now=" + v);
            if (v == roomId) { FinishSelect(true, "memory", v); return; }

            bool okp = GameBridge.PushSelectUserRoomId(roomId, out string pv, out string perr);
            _selVia = "push:" + (pv ?? "-");
            Log("select_push slot=" + _selLabel + " roomid=" + roomId + " ok=" + (okp ? 1 : 0) +
                " via=" + (pv ?? "-") + (string.IsNullOrEmpty(perr) ? "" : " err=" + perr));
            if (!okp) _selDeadlineAt = DateTime.UtcNow.AddMilliseconds(150);
        }

        private static void TickSelect()
        {
            if (DateTime.UtcNow < _selNextPoll) return;
            _selNextPoll = DateTime.UtcNow.AddMilliseconds(50);

            int v = -1;
            bool hit = false;
            try { hit = GameBridge.TryReadCurrentSelectUserRoomId(out v) && v == _selRoomId; }
            catch { }
            if (hit) { FinishSelect(true, _selVia, v); return; }

            if (DateTime.UtcNow < _selDeadlineAt) return;

            if (_selStage == SelStage.PushWait)
            {
                bool ok = GameBridge.SetSelectUserRoomIdDirect(_selRoomId, out string dv);
                _selStage = SelStage.DirectWait;
                _selVia = "direct:" + (dv ?? "-");
                _selDeadlineAt = DateTime.UtcNow.AddSeconds(1.0);
                Log("select_direct slot=" + _selLabel + " roomid=" + _selRoomId +
                    " ok=" + (ok ? 1 : 0) + " via=" + (dv ?? "-") + " sel=" + v);
                return;
            }

            // Last resort: file write. Memory readback is still unmet, so this is reported honestly
            // (readback=0) and the chain fails instead of pretending the select landed.
            bool f = false;
            string ferr = null;
            try { f = SlotInjector.WriteSelectFile(_selRoomId, out ferr); } catch { }
            Log("select_write slot=" + _selLabel + " roomid=" + _selRoomId + " ok=" + (f ? 1 : 0) +
                " readback=0 sel=" + v + " via=file" +
                (string.IsNullOrEmpty(ferr) ? "" : " err=" + ferr));
            FinishSelect(false, "file", v);
        }

        private static void FinishSelect(bool ok, string via, int sel)
        {
            int roomId = _selRoomId;
            string label = _selLabel;
            Action okCb = _selOkCb;
            Action failCb = _selFailCb;
            _selStage = SelStage.None;
            _selOkCb = null;
            _selFailCb = null;
            _selRoomId = -1;
            _selNextPoll = DateTime.MinValue;
            _selDeadlineAt = DateTime.MinValue;
            _selVia = "-";

            Log("select_write slot=" + label + " roomid=" + roomId + " ok=" + (ok ? 1 : 0) +
                " readback=" + (ok ? 1 : 0) + " sel=" + sel + " via=" + via);
            if (ok)
            {
                // 4) file sync after the memory select actually landed
                bool synced = false;
                try { synced = SlotInjector.WriteSelectFile(roomId, out _); } catch { }
                Log("select_sync slot=" + label + " roomid=" + roomId + " ok=" + (synced ? 1 : 0));
                _selectOkHandle = GameBridge.ActiveSceneHandle();
                _pushSettleAt = DateTime.UtcNow.AddMilliseconds(500);
                if (okCb != null) { try { okCb(); } catch (Exception e) { Log("select_ok_cb=err " + e.GetType().Name); } }
            }
            else if (failCb != null)
            {
                try { failCb(); } catch (Exception e) { Log("select_fail_cb=err " + e.GetType().Name); }
            }
        }

        private static void GuestSelectOk()
        {
            Log("select_ready slot=guest roomid=" + _guestRoomId + " ok=1");
            _phase = Phase.RoomPush;
            _nextPoll = DateTime.MinValue;
        }


        private static void RetrySelectFail() { EnterFailUi("retry_select"); }

        private static void ExitSelectOk()
        {
            Log("exit_select slot=" + (_returnSlot >= 0 ? _returnSlot : -1) + " roomid=" + _returnRoomId + " ok=1");
            _exitSelectStarted = true;
            _phase = Phase.ExitPush;
            _nextPoll = DateTime.MinValue;
        }

        private static void ExitSelectFail()
        {
            Log("exit_select slot=" + (_returnSlot >= 0 ? _returnSlot : -1) + " roomid=" + _returnRoomId + " ok=0");
            ExitNoSettle(GameBridge.CountLoadedRooms(), RoomProbe.CountHandlers());
        }

        /// <summary>C50.2: Home-only return — never a leave request (that is 部屋移動). Wait for the
        /// lobby, then 1s later select the origin slot and push MoveToRoomRequest.</summary>
        private static void BeginOfficialReturn(string why)
        {
            _exitFailed = false;
            _exitPushIssued = false;
            _exitPushNoop = 0;
            _exitSettledFrames = 0;
            _exitUnknownFrames = 0;
            _exitSelectStarted = false;
            _exitExpect = ExitExpectedItems();
            _nextExitWaitLog = DateTime.MinValue;
            _exitHandle0 = GameBridge.ActiveSceneHandle();

            if (GameBridge.IsActiveScene("S_HomeScene"))
            {
                Log("exit_return_home=1 why=" + (why ?? "-") + " in=1s roomid=" + _returnRoomId);
                _phase = Phase.ExitPush;
                _returnAt = DateTime.UtcNow.AddSeconds(1.0);
                _deadline = DateTime.UtcNow.AddSeconds(40);
                _nextPoll = DateTime.MinValue;
                return;
            }

            Log("exit_wait_home=begin scene=" + SceneName() + " why=" + (why ?? "-") +
                " rooms=" + GameBridge.CountLoadedRooms());
            _phase = Phase.ExitLeave;
            _deadline = DateTime.UtcNow.AddSeconds(40);
            _nextPoll = DateTime.MinValue;
        }

        /// <summary>C50.2: wait for the player to reach the lobby; no request is pushed from a room.</summary>
        private static void TickExitLeave()
        {
            if (DateTime.UtcNow < _nextPoll) return;
            _nextPoll = DateTime.UtcNow.AddMilliseconds(250);

            if (GameBridge.IsActiveScene("S_HomeScene"))
            {
                Log("exit_wait_home=ok scene=S_HomeScene handle=" + GameBridge.ActiveSceneHandle() + " in=1s");
                _phase = Phase.ExitPush;
                _returnAt = DateTime.UtcNow.AddSeconds(1.0);
                _deadline = DateTime.UtcNow.AddSeconds(30);
                _nextPoll = DateTime.MinValue;
                return;
            }
            if (DateTime.UtcNow > _deadline)
            {
                Log("exit_wait_home=fail reason=timeout scene=" + SceneName() +
                    " rooms=" + GameBridge.CountLoadedRooms());
                ExitNoSettle(GameBridge.CountLoadedRooms(), RoomProbe.CountHandlers());
            }
        }

        /// <summary>C50.2: at Home → 1s settle → select 24 (memory chain) → 250ms settle → push.</summary>
        private static void TickExitPush()
        {
            if (_exitPushIssued) return;
            if (!GameBridge.IsActiveScene("S_HomeScene"))
            {
                if (DateTime.UtcNow > _deadline)
                {
                    Log("exit_return_home=fail reason=left_home scene=" + SceneName());
                    ExitNoSettle(GameBridge.CountLoadedRooms(), RoomProbe.CountHandlers());
                }
                return;
            }
            if (!_exitSelectStarted)
            {
                if (DateTime.UtcNow < _returnAt) return;
                if (!GameBridge.HomePushGate(out bool exitArmConsumer, out int exitArmBusy, out string exitArmDet))
                {
                    Log("push_arm_timeout=1 stage=exit_select busy=" + exitArmBusy +
                        " consumer=" + (exitArmConsumer ? 1 : 0) + " " + (exitArmDet ?? "-"));
                    bool earmed0 = GameBridge.ForceArmConsumer(out string efVia, out string efErr);
                    Log("consumer_force=" + (earmed0 ? 1 : 0) + " via=" + (efVia ?? "-") +
                        (string.IsNullOrEmpty(efErr) ? "" : " err=" + efErr));
                    if (!earmed0)
                    {
                        Log("home_not_armed=1 stage=exit consumer=" + (exitArmConsumer ? 1 : 0) +
                            " busy=" + exitArmBusy);
                        ExitNoSettle(GameBridge.CountLoadedRooms(), RoomProbe.CountHandlers());
                        return;
                    }
                }
                _exitSelectStarted = true;
                Log("exit_select slot=" + (_returnSlot >= 0 ? _returnSlot : -1) + " roomid=" + _returnRoomId + " begin via=return_home");
                BeginSelect(_returnRoomId, (_returnSlot >= 0 ? _returnSlot : -1).ToString(), ExitSelectOk, ExitSelectFail);
                return;
            }
            if (DateTime.UtcNow < _pushSettleAt) return;

            int h0 = GameBridge.ActiveSceneHandle();
            if (_selectOkHandle != 0 && h0 != _selectOkHandle)
            {
                _exitPushIssued = true;
                _exitPushAt = DateTime.UtcNow;
                _pushRequestAt = DateTime.UtcNow;
                _exitHandle0 = h0;
                Log("exit_push=skip reason=after_select handle_before=" + _selectOkHandle +
                    " handle_now=" + h0 + " rooms=" + GameBridge.CountLoadedRooms());
                _phase = Phase.ExitWait;
                _deadline = DateTime.UtcNow.AddSeconds(40);
                _nextPoll = DateTime.MinValue;
                return;
            }

            _exitPushIssued = true;
            _exitPushAt = DateTime.UtcNow;
            _pushRequestAt = DateTime.UtcNow;
            _exitHandle0 = h0;
            int sc0 = 0;
            try { sc0 = UnityEngine.SceneManagement.SceneManager.sceneCount; } catch { }
            Log("exit_push=begin via=home_installer select=" + (_returnSlot >= 0 ? _returnSlot : -1) + " roomid=" + _returnRoomId +
                " handle_before=" + _exitHandle0 + " scene_count=" + sc0);
            GameBridge.ProbePushState("exit_pre", out int exitPreBusy, out string exitPreType);
            bool ok = GameBridge.PushMoveToRoomRequest(out string via, out string err);
            GameBridge.ProbePushState("exit_post", out int exitBusy, out string exitType);
            int exitAccepted = (ok && exitBusy == 1 &&
                                exitType.IndexOf("MoveToRoomRequest", StringComparison.OrdinalIgnoreCase) >= 0) ? 1 : 0;
            GameBridge.LastPushAccepted = exitAccepted;
            Log("exit_push=end ok=" + (ok ? 1 : 0) + " via=" + (via ?? "-") +
                " exit_push_accepted=" + exitAccepted +
                " exit_push_wait=" + (exitBusy == 1 ? 1 : 0) +
                " type=" + exitType + " consumer_via=" + GameBridge.LastPushConsumerVia +
                (string.IsNullOrEmpty(err) ? "" : " err=" + err));
            if (exitAccepted == 0)
                Log("consumer_direct=fail reason=push_reject stage=exit busy=" + exitBusy +
                    " type=" + exitType);
            _phase = Phase.ExitWait;
            _deadline = DateTime.UtcNow.AddSeconds(20);
            _nextPoll = DateTime.MinValue;
        }
        /// <summary>C50: wait for the official 24 load — active S_RoomScene, every other room scene unloaded.</summary>
        private static void TickExitWait()
        {
            if (DateTime.UtcNow < _nextPoll) return;
            _nextPoll = DateTime.UtcNow.AddMilliseconds(250);
            if (InForeignScene)
            {
                if (!_selectPauseLogged)
                {
                    _selectPauseLogged = true;
                    Log("foreign_pause scenes=" + ForeignScenes + " phase=" + PhaseName);
                }
                return;
            }
            if (_exitFailed) return;

            int roomsNow = GameBridge.CountLoadedRooms();
            int handleNow = GameBridge.ActiveSceneHandle();
            int handlers = RoomProbe.CountHandlers();
            int placedNow = GameBridge.PlacedRoomObjectCount(out _);
            if (DateTime.UtcNow >= _nextExitWaitLog)
            {
                _nextExitWaitLog = DateTime.UtcNow.AddMilliseconds(500);
                Log("exit_wait scene=" + SceneName() + " rooms=" + roomsNow + " handlers=" + handlers +
                    " placed=" + placedNow + " handle=" + handleNow);
            }

            bool activeRoom = GameBridge.IsActiveScene("S_RoomScene");
            bool roomOk = activeRoom && roomsNow <= 1;

            double exitT = (DateTime.UtcNow - _exitPushAt).TotalSeconds;
            if (!activeRoom && _exitPushNoop < PushRetryAt.Length &&
                exitT >= PushRetryAt[_exitPushNoop])
            {
                bool exitGate = GameBridge.HomePushGate(out bool exitConsumer, out int exitGateBusy,
                                                        out string exitGateDetail);
                int exitN = _exitPushNoop + 1;
                if (!exitGate)
                {
                    Log("push_arm_timeout=1 stage=exit_retry busy=" + exitGateBusy +
                        " n=" + exitN + " t=" + (int)exitT + "s");
                    bool xarmed = GameBridge.ForceArmConsumer(out string xfVia, out string xfErr);
                    Log("consumer_force=" + (xarmed ? 1 : 0) + " via=" + (xfVia ?? "-") +
                        (string.IsNullOrEmpty(xfErr) ? "" : " err=" + xfErr));
                    if (!xarmed)
                    {
                        Log("home_not_armed=1 stage=exit_retry consumer=" + (exitConsumer ? 1 : 0) +
                            " busy=" + exitGateBusy + " n=" + exitN);
                        ExitNoSettle(GameBridge.CountLoadedRooms(), RoomProbe.CountHandlers());
                        return;
                    }
                }
                _exitPushNoop = exitN;
                if (exitN == 1)
                    Log("exit_push_noop=1 handle=" + handleNow + " changed=" +
                        (handleNow != _exitHandle0 ? 1 : 0) + " in=" + (int)exitT + "s rooms=" + roomsNow);
                bool ok = GameBridge.PushMoveToRoomRequest(out string via2, out string err2);
                _pushRequestAt = DateTime.UtcNow;
                GameBridge.ProbePushState("exit_retry_post", out int exitRetryBusy, out string exitRetryType);
                int exitAccepted = (ok && exitRetryBusy == 1 &&
                                    exitRetryType.IndexOf("MoveToRoomRequest", StringComparison.OrdinalIgnoreCase) >= 0) ? 1 : 0;
                GameBridge.LastPushAccepted = exitAccepted;
                Log("exit_push_retry n=" + exitN + " ok=" + (ok ? 1 : 0) + " via=" + (via2 ?? "-") +
                    " exit_push_accepted=" + exitAccepted + " wait=" + (exitRetryBusy == 1 ? 1 : 0) +
                    " type=" + exitRetryType + " consumer_via=" + GameBridge.LastPushConsumerVia +
                    (string.IsNullOrEmpty(err2) ? "" : " err=" + err2));
                if (exitAccepted == 0)
                    Log("consumer_direct=fail reason=push_reject n=" + exitN +
                        " busy=" + exitRetryBusy + " type=" + exitRetryType);
            }

            bool unknownCandidate = handlers == 0 && _exitExpect > 0 &&
                                    placedNow == _exitExpect && roomOk;
            if (unknownCandidate) _exitUnknownFrames++;
            else if (handlers > 0) _exitUnknownFrames = 0;
            if (_exitUnknownFrames == 8)
                Log("exit_handlers_unknown=1 placed=" + placedNow + " expected=" + _exitExpect +
                    " rooms=" + roomsNow + " handle=" + handleNow);

            bool settled = roomOk && (handlers > 0 || unknownCandidate);
            if (settled) _exitSettledFrames++;
            else _exitSettledFrames = 0;
            if (_exitSettledFrames < 2)
            {
                if (DateTime.UtcNow > _deadline) ExitNoSettle(roomsNow, handlers);
                return;
            }

            bool post = RestoreOrig("exit_post");
            bool shaSame = GuardCheck("exit_after");
            int srcAfter = -1;
            try
            {
                string srcPathOut = _returnSlot >= 0
                    ? Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + _returnSlot + ".bin") : null;
                string shaNow = (srcPathOut != null && File.Exists(srcPathOut)) ? Sha(srcPathOut) : "-";
                bool same = _srcShaBefore != null &&
                            string.Equals(_srcShaBefore, shaNow, StringComparison.Ordinal);
                srcAfter = same ? 1 : 0;
                Log("save_untouched=" + (same ? 1 : 0) + " slot=" + (_returnSlot >= 0 ? _returnSlot : -1) + " sha_before=" +
                    (_srcShaBefore ?? "-") + " sha_after=" + shaNow);
            }
            catch { Log("save_untouched=- slot=" + (_returnSlot >= 0 ? _returnSlot : -1) + " err=sha"); }
            Log("exit_to_origin=ok slot=" + (_returnSlot >= 0 ? _returnSlot : -1) + " handle=" + handleNow +
                " placed=" + placedNow + " handlers=" + handlers +
                " rooms=" + roomsNow + " sha_same=" + (shaSame ? 1 : 0) +
                " src_slot_unchanged=" + (srcAfter < 0 ? "-" : srcAfter.ToString()));
            Log("exit_drop=ok restore=" + (post ? "json" : "skip"));
            if (_abortRecover)
            {
                Log("abort_recover=ok placed=" + placedNow + " handlers=" + handlers +
                    " rooms=" + roomsNow);
                _abortRecover = false;
            }
            if (_overlayPending)
            {
                _overlayPending = false;
                Log("overlay_off handlers=" + handlers);
            }
            EnterOverlay.Hide();
            UnlockInput("restore_settled");
            ScreenRecover("exit_ok");
            try { SlotInjector.DiscardSlot(_guestSlot, _guestRoomId); } catch { }
            _failed = false;
            _recoveryUntil = DateTime.MinValue;
            _slotMode = false;
            _leftRoom = false;
            Reset();
            _diagUntil = DateTime.UtcNow.AddSeconds(60);
            _nextDiagAt = DateTime.UtcNow;
        }

        /// <summary>C50: item count of the origin slot (read-only) for the handlers-unknown branch.</summary>
        private static int ExitExpectedItems()
        {
            try
            {
                var metas = SaveStore.Scan(SaveStore.DefaultDir(), out _);
                for (int i = 0; metas != null && i < metas.Count; i++)
                    if (metas[i] != null && metas[i].Slot == (_returnSlot >= 0 ? _returnSlot : -1)) return metas[i].Items;
            }
            catch { }
            return -1;
        }

        /// <summary>C40/C50: no settled room after the official return — retry or stay, never lock input.</summary>
        private static void ExitNoSettle(int remain, int handlers)
        {
            if (_exitFailed) return;
            _exitFailed = true;
            if (_abortRecover)
                Log("abort_recover=fail reason=no_settle rooms=" + remain + " handlers=" + handlers);
            else
                Log("exit_to_origin=fail reason=no_settle rooms=" + remain + " handlers=" + handlers);
            ScreenRecover("no_settle");
            EnterOverlay.ContinueClicked = RetryExit;
            EnterOverlay.StayClicked = StayInRoom;
            EnterOverlay.ShowExitFailure("返回原房失败：点「重试」再试，或「留在房间」");
            EnterOverlay.SetKeep(true);
            _deadline = DateTime.MaxValue;
        }

        /// <summary>C50: retry the official return from wherever we are (home → push, room → leave).</summary>
        private static void RetryExit()
        {
            Log("exit_retry=1 scene=" + SceneName() + " rooms=" + GameBridge.CountLoadedRooms());
            EnterOverlay.ContinueClicked = null;
            EnterOverlay.StayClicked = null;
            EnterOverlay.Hide();
            EnterOverlay.SetKeep(false);
            _exitFailed = false;
            _exitUnknownFrames = 0;
            _exitSettledFrames = 0;
            _overlayPending = true;
            LockInput();
            _lastAction = "exit_retry";
            BeginOfficialReturn("retry");
            _nextPoll = DateTime.MinValue;
        }

        /// <summary>C47: stay in the current room, release the mask and input.</summary>
        private static void StayInRoom()
        {
            Log("exit_stay=1 scene=" + SceneName() + " rooms=" + GameBridge.CountLoadedRooms());
            EnterOverlay.ContinueClicked = null;
            EnterOverlay.StayClicked = null;
            EnterOverlay.Hide();
            EnterOverlay.SetKeep(false);
            ScreenRecover("exit_stay");
            _exitFailed = false;
            _failed = false;
            _recoveryUntil = DateTime.MinValue;
            _lastAction = "exit_stay";
            _phase = Phase.Message;
            _deadline = DateTime.UtcNow.AddSeconds(MessageSec);
        }
        /// <summary>T-238-412-C35: 1s after save intent, read the origin slot file state back.</summary>
        private static void LogSaveReadback()
        {
            try
            {
                string dir = SaveStore.DefaultDir();
                int scanFail;
                var metas = SaveStore.Scan(dir, out scanFail);
                RoomMeta m = null;
                for (int i = 0; metas != null && i < metas.Count; i++)
                    if (metas[i] != null && metas[i].Slot == (_returnSlot >= 0 ? _returnSlot : -1)) { m = metas[i]; break; }
                if (m == null)
                {
                    Log("save_readback missing scan_fail=" + scanFail);
                    return;
                }
                string sha8 = "-";
                long size = -1;
                string mt = "-";
                try
                {
                    var fi = new FileInfo(m.Path);
                    size = fi.Length;
                    mt = fi.LastWriteTime.ToString("HH:mm:ss");
                    using (var fs = File.OpenRead(m.Path))
                    using (var sha = SHA256.Create())
                    {
                        byte[] h = sha.ComputeHash(fs);
                        sha8 = h[0].ToString("x2") + h[1].ToString("x2") +
                               h[2].ToString("x2") + h[3].ToString("x2");
                    }
                }
                catch (Exception ex) { sha8 = "err:" + ex.GetType().Name; }
                Log("save_readback mtime=" + mt + " sha8=" + sha8 + " size=" + size);
            }
            catch (Exception ex) { Log("save_readback=na err=" + ex.GetType().Name); }
        }

        /// <summary>T-238-412-C26: read-only post-exit diagnostics, 5s cadence for 60s.</summary>
        private static void DiagPost()
        {
            try
            {
                string stack = SaveBlockPatch.LastStack ?? "-";
                string curCls = "-";
                long curPtr = 0;
                int curItems = -1;
                string curVia = "-";
                string curErr = null;
                bool curOk = GameBridge.TryReadCurrentUrdDiag(out curCls, out curPtr, out curItems, out curVia, out curErr);

                int friend = 0, wrapper = 0;
                if (curOk && curPtr != 0)
                {
                    long fp = GameBridge.PtrOf(_friend);
                    long fup = GameBridge.PtrOf(_friendUrd);
                    long wp = 0;
                    if (curPtr == fp || curPtr == fup) friend = 1;
                    if (curPtr == wp) wrapper = 1;
                }

                int sel = -1;
                bool sok = GameBridge.TryReadCurrentSelectUserRoomId(out sel);

                string save24 = "missing";
                int scanFail = -1;
                try
                {
                    string dir = SaveStore.DefaultDir();
                    var metas = SaveStore.Scan(dir, out scanFail);
                    RoomMeta m = null;
                    for (int i = 0; metas != null && i < metas.Count; i++)
                        if (metas[i] != null && metas[i].Slot == (_returnSlot >= 0 ? _returnSlot : -1)) { m = metas[i]; break; }
                    if (m != null)
                    {
                        string sha8 = "-";
                        long size = -1;
                        string mt = "-";
                        try
                        {
                            var fi = new FileInfo(m.Path);
                            size = fi.Length;
                            mt = fi.LastWriteTime.ToString("HH:mm:ss");
                            using (var fs = File.OpenRead(m.Path))
                            using (var sha = SHA256.Create())
                            {
                                byte[] h = sha.ComputeHash(fs);
                                sha8 = h[0].ToString("x2") + h[1].ToString("x2") +
                                       h[2].ToString("x2") + h[3].ToString("x2");
                            }
                        }
                        catch (Exception e) { sha8 = "err:" + e.GetType().Name; }
                        save24 = "mtime=" + mt + " sha8=" + sha8 + " size=" + size;
                    }
                }
                catch { }
                if (save24 == "missing") save24 = "missing scan_fail=" + scanFail;

                Log("diag_post guest_injected=" + (GuestInjected ? 1 : 0) +
                    " save_block=" + (SaveBlockPatch.Installed ? 1 : 0) +
                    " blocked_n=" + SaveBlockPatch.BlockedCount +
                    " last_source=" + (SaveBlockPatch.LastSource ?? "-") +
                    " last_tag=" + (SaveBlockPatch.LastTag ?? "-") +
                    " stack=" + stack +
                    " cur_urd=" + (curOk ? "ok" : "fail") +
                    " class=" + curCls + " ptr=0x" + curPtr.ToString("x") +
                    " items=" + curItems + " via=" + (curVia ?? "-") +
                    (curOk ? "" : " err=" + (curErr ?? "-")) +
                    " friend=" + friend + " wrapper=" + wrapper +
                    " select=" + (sok ? sel.ToString() : "?") +
                    " save24=" + save24 +
                    " save_async=" + SaveBlockPatch.BlockedCount +
                    " idle_save=" + (GameBridge.IdleSaveOff ? "off" : "on") +
                    " intent=" + (SaveIntent.Patched ? "patched" : "-") + "/" + (SaveIntent.Fresh ? "fresh" : "-"));
            }
            catch (Exception e) { Log("diag_post=fail err=" + e.GetType().Name); }
        }

        private static bool RestoreOrig(string tag)
        {
            // C50: no memory injection — the official slot owns the room data; nothing to restore.
            Log("exit_restore=skip tag=" + tag + " mode=slot");
            _injected = false;
            return false;
        }

        private static void FailMem(string reason)
        {
            Log(reason);
            Log("enter_abort mode=slot");
            _failed = true;
            _recoveryUntil = DateTime.UtcNow.AddSeconds(5);
            _lastAction = "fail:" + (reason ?? "-");
            RestoreOrig("abort");
            GuardCheck("fail_before");
            GuardRestore("fail");
            GuardCheck("fail_after");
            GameBridge.SetIdleSaveDisabled(false);

            // C50: once we left the room, return with the official chain (never a self load).
            if (_slotMode && _leftRoom)
            {
                _abortRecover = true;
                _exitFailed = false;
                _overlayPending = true;
                EnterOverlay.ShowFull("正在返回原房…");
                EnterOverlay.SetKeep(true);
                LockInput();
                Log("abort_recover via=official_return");
                BeginOfficialReturn("abort");
                return;
            }

            SnapP2P.Pause(false, "reload");
            UnlockInput("fail");
            try { SlotInjector.DiscardSlot(_guestSlot, _guestRoomId); } catch { }
            _slotMode = false;
            _leftRoom = false;
            _phase = Phase.Idle;
            _deadline = DateTime.MaxValue;
            _nextPoll = DateTime.MinValue;
            EnterOverlay.Hide();
            EnterOverlay.ShowToast("进入失败，已返回房间");
        }

        /// <summary>C50.2: foreign-scene watchdog. A style/slot scene is 部屋移動, never Home — abort the
        /// official chain within 1.5s instead of freezing; 8s of foreign freeze forces Reset + UnlockInput.
        /// A foreign scene that shows up inside the 5s push window is ours: abort at once (soft-lock proof).</summary>
        public static void OnForeignTick()
        {
            bool sel = InSelectScene;
            if (sel && !_selectWasLoaded) _selectLoadedAt = DateTime.UtcNow;
            _selectWasLoaded = sel;

            if (!_foreignActive)
            {
                _foreignActive = true;
                _foreignSince = DateTime.UtcNow;
                _styleAbortAt = DateTime.MinValue;
                _foreignFreezeLogged = false;
                Log("foreign_pause scene=" + ForeignScenes + " phase=" + PhaseName);
            }
            if (_inputLocked) UnlockInput("foreign");
            EnterOverlay.Hide();

            if (_phase == Phase.Idle || _phase == Phase.Message)
            {
                _foreignSince = DateTime.MinValue;
                _styleAbortAt = DateTime.MinValue;
                return;
            }

            // C50.2 add.: a style scene opened right after our own push is a side effect of the request.
            if (sel && _pushRequestAt != DateTime.MinValue)
            {
                double sincePush = (DateTime.UtcNow - _pushRequestAt).TotalMilliseconds;
                if (sincePush >= 0 && sincePush <= 5000)
                {
                    Log("foreign_abort=1 reason=pushed_foreign scene=" + ForeignScenes +
                        " since_push_ms=" + (int)sincePush + " phase=" + PhaseName);
                    AbortForeign("pushed_foreign", (int)sincePush);
                    return;
                }
            }

            if (sel)
            {
                if (_styleAbortAt == DateTime.MinValue)
                {
                    _styleAbortAt = DateTime.UtcNow.AddSeconds(1.5);
                    Log("leave_abort style_scene=1 scene=" + ForeignScenes + " phase=" + PhaseName +
                        " abort_in=1500ms");
                }
                if (DateTime.UtcNow >= _styleAbortAt)
                {
                    AbortForeign("style_scene", -1);
                    return;
                }
            }
            else _styleAbortAt = DateTime.MinValue;

            if (_foreignSince != DateTime.MinValue &&
                (DateTime.UtcNow - _foreignSince).TotalSeconds >= 8.0)
            {
                if (!_foreignFreezeLogged)
                {
                    _foreignFreezeLogged = true;
                    Log("foreign_freeze_force_reset=1 scene=" + ForeignScenes + " phase=" + PhaseName +
                        " t=8000ms");
                }
                AbortForeign("foreign_timeout", -1);
            }
        }

        /// <summary>C50.2: hard abort — no scene request, no disk write; discard only our own guest slot.</summary>
        private static void AbortForeign(string why, int sincePushMs)
        {
            string phase = PhaseName;
            int gs = _guestSlot, gid = _guestRoomId;
            if (why != "pushed_foreign")
                Log("foreign_abort=1 reason=" + why + " scene=" + ForeignScenes + " phase=" + phase +
                    " slot=" + gs + " edit=" + (GameBridge.IsEditSceneLoaded() ? 1 : 0));
            else
                Log("foreign_abort_apply=1 reason=" + why + " phase=" + phase + " slot=" + gs +
                    " since_push_ms=" + sincePushMs);

            EnterOverlay.ContinueClicked = null;
            EnterOverlay.StayClicked = null;
            EnterOverlay.SetKeep(false);
            ScreenRecover("foreign_abort");

            if (phase != "InEdit" && _slotMode && gs > 0)
            {
                try
                {
                    SlotInjector.DiscardSlot(gs, gid);
                    Log("guest_slot_discard=1 slot=" + gs + " via=abort:" + why);
                }
                catch (Exception e) { Log("guest_slot_discard=0 err=" + e.GetType().Name); }
            }

            ConfigHook.Suspended = false;
            Reset();
            // Reset keeps the explicit state while an edit-close notice is pending; force Idle so the
            // watchdog cannot re-fire every frame and the UI is usable again.
            _phase = Phase.Idle;
            _selStage = SelStage.None;
            _selOkCb = null;
            _selFailCb = null;
            _failed = false;
            _recoveryUntil = DateTime.MinValue;
            _lastAction = "abort:" + why;
            EnterOverlay.Hide();
            EnterOverlay.ShowToast(why == "style_scene"
                ? "已取消本次进入（检测到选房界面）"
                : "已退出本次进入");
        }
        /// <summary>C46: black-screen fallback — hide RoomScreenFader, restore cursor/input/timeScale.</summary>
        private static void ScreenRecover(string why)
        {
            int fader = -1;
            string fd = null;
            try { fader = GameBridge.ClearScreenFader(out fd); } catch { }
            try { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; } catch { }
            try { Time.timeScale = 1f; } catch { }
            try { if (_inputLocked) UnlockInput("screen_recover"); } catch { }
            Log("screen_recover=1 why=" + (why ?? "-") + " fader=" + fader + " " + (fd ?? "-") +
                " input=" + (_inputLocked ? 1 : 0));
        }


        /// <summary>Read-only diagnostic: chain probe without injection (kept for Ctrl+F9 fallback).</summary>
        public static void Probe(string trigger)
        {
            if (Busy) { Log("probe busy"); return; }
            Log("probe_begin trigger=" + trigger + " scene=" + SceneName() + " inject=0 write=0");
            Type it = GameBridge.T("RoomSceneInstaller");
            if (it != null)
            {
                try
                {
                    var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(it));
                    Log("probe_installer_n=" + (arr == null ? 0 : arr.Length));
                }
                catch (Exception e) { Log("probe_installer_fail err=" + e.GetType().Name); }
            }
            bool ok = GameBridge.ProbeVarsChain(out _, out _);
            Log(ok ? "probe_done chain_ok inject=0 write=0"
                   : "probe_done chain_fail inject=0 write=0");
        }


        /// <summary>P1.1: detect the loader's CreateDefaultRoom fallback (repo did not see the slot).</summary>
        private static int DefaultRoomFlag()
        {
            try
            {
                if (RoomProbe.TryMemoryName(out string n, out _) && !string.IsNullOrEmpty(n))
                    return n.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
                if (RoomProbe.TryFileName(out string fn, out _, out _) && !string.IsNullOrEmpty(fn))
                    return fn.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
            }
            catch { }
            return 0;
        }

        private static string SceneName()
        {
            try { return GameBridge.ActiveSceneName(); }
            catch { return "?"; }
        }

        private static void Log(string s)
        {
            try { GameBridge.Log(s); } catch { }
        }
    }
}
