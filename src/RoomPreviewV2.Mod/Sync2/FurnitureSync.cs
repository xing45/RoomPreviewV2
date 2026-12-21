using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using RoomPreviewV2.Core;

namespace RoomPreview
{
    /// <summary>V2 sync facade + engine.
    /// Data flow (shared document / collaborative canvas model):
    ///   host RoomDocument (single writer, monotonic rev)  <-- OP --  guest
    ///   host -- PATCH(rev) --> all peers --> SceneBinder (id->visual, no scene scanning) --> game URD/visual.
    /// Local edits are detected from the game's URD data / command hooks, submitted as ops; a document change
    /// only lands through a host PATCH (guest) or ApplyLocal (host). No digest loop, no dual write channels,
    /// no scene-wide sweeps, never destroy game objects that are not in our own id table.</summary>
    internal static partial class FurnitureSync
    {
        public static object HostUrd { get; set; }

        private static bool _tried;
        private static string _token = Guid.NewGuid().ToString("N").Substring(0, 8);
        private static string _peerToken = "0";
        private static bool _applying;
        public static bool Applying { get { return _applying; } }

        public static bool Rebuilding;

        // d285v: canonical rotation enforcement. RoomItemObjectHandler.UpdateRotation() (RVA 0x11F51F0)
        // picks its base rotation from a hidden state (_isDragging byte at 0x99, zone info at 0xD8).
        // For normal (non-dragging) handlers the game's own math is deterministic:
        //   localRotation = LookRotation(Vector3.up, Vector3.up) * (Euler(90,0,0) * Euler(0, P, 0))
        // Both peers have the same transform.parent (zone anchor) because positions line up, so forcing
        // exactly this result removes any local-state divergence (stale dragging flag / zone-info branch /
        // silent reflection-exception) that makes the partner see furniture turned 180 (east <-> west).
        private struct RotWatch { public float Rot; public DateTime Until; }
        private static readonly Dictionary<string, RotWatch> _rotWatch = new Dictionary<string, RotWatch>(StringComparer.OrdinalIgnoreCase);
        private static DateTime _rotNextCheckAt = DateTime.MinValue;
        private static DateTime _rotLogAt = DateTime.MinValue;
        // d294 (RoomItemTransformUI compatibility): throttles for scale enforce + verify-hold logs.
        private static DateTime _scaleLogAt = DateTime.MinValue;
        private static DateTime _rotHoldLogAt = DateTime.MinValue;
        private static DateTime _posDiffLogAt = DateTime.MinValue;
        // d295/d296: guest dialog hold. Clicking the game's 取消 in the guest's edit scene opens S_DialogScene
        // (confirm discard); confirming makes the game's own discard rollback delete every item the guest
        // added this session (and revert custom/updates) via PlacedRoomItemDeleter -> our CommandPatch/watch
        // forwarded those deletes to the host, wiping the guest's furniture out of the host's room after the
        // guest left. BUT S_DialogScene is ALSO the plain delete-confirm dialog: d295 dropped every guest op
        // for 2.2s after any dialog, so a confirmed Delete was swallowed -> host kept the item while the guest
        // had deleted it (ghost furniture, host could still move it, guest never saw it). d296 buffers guest
        // ops while a dialog was just seen (hold 1.5s after last seen): if the guest leaves the edit scene /
        // session (exit-discard rollback) the buffer is dropped; otherwise it is flushed to the host in order.
        private static DateTime _guestDialogAt = DateTime.MinValue;
        private sealed class HeldOp { public OpKind Kind; public PlacementRecord Rec; public string Id; public string Why; }
        private static readonly List<HeldOp> _heldOps = new List<HeldOp>();
        private static DateTime _holdBufLogAt = DateTime.MinValue;

        public static string Token { get { return _token; } }
        public static string Token4 { get { return _token.Length >= 4 ? _token.Substring(0, 4) : _token; } }
        public static string PeerToken4 { get { return string.IsNullOrEmpty(_peerToken) || _peerToken == "0" ? "0" : (_peerToken.Length > 4 ? _peerToken.Substring(0, 4) : _peerToken); } }
        public static bool NeedPeerToken { get { return string.IsNullOrEmpty(_peerToken) || _peerToken == "0"; } }

        public static string BuildSha8
        {
            get
            {
                try { return typeof(FurnitureSync).Assembly.ManifestModule.ModuleVersionId.ToString("N").Substring(0, 8); }
                catch { return "--------"; }
            }
        }


        // ---------------- engine state ----------------
        private static HostAuthority _host;
        private static ClientSession _guest;
        private static bool _engineInit;
        private static object _engineUrd;
        private static string _clientId = "";
        private static string _epoch = "";
        private static string _hostEpoch = "";
        private static readonly ChunkAssembler _chunks = new ChunkAssembler(8);
        // d314: host receives RV2 frames from up to 3 guests -> one ChunkAssembler per sender (interleaved
        // multi-frame messages from different guests must not share part tables).
        private static readonly Dictionary<string, ChunkAssembler> _chunkByFrom = new Dictionary<string, ChunkAssembler>(StringComparer.Ordinal);
        private struct TxFrame { public ulong To; public string Key; public string Text; }
        private static readonly Queue<TxFrame> _txFrames = new Queue<TxFrame>();
        // d287: bulk frames (SNAP/ICON chunks) go to "latest only" queues and are drip-fed; control frames
        // (HELLO/OP/PATCH/RESYNC/REV/PONG) jump ahead in _txFrames. Fixes the d286 channel collapse:
        // every HELLO forced a full ICON (20 frames) + full SNAP (5 frames) into Steam P2P reliable channel 0.
        // d314: TxFrame.To = 0 means host broadcast / guest->host; != 0 means unicast to that guest.
        private static readonly Queue<TxFrame> _txSnap = new Queue<TxFrame>();
        private static readonly Queue<TxFrame> _txIcon = new Queue<TxFrame>();
        private static DateTime _nextLowFrameAt = DateTime.MinValue;
        private const int LowFrameIntervalMs = 40;
        private static bool _snapReceived;
        // d324: guest engine initialized from the injected P3/RP2 room state (doc has host snapshot records).
        // Local edits may be emitted without waiting for the RV2 SNAP; RV2 SNAP still supplies epoch/rev authority
        // and the HELLO loop keeps running while !_snapReceived.
        private static bool _rp2SnapReady;
        // d328: manual refresh (F9) + auto storm fallback.
        private static bool _forceSnapApply;
        private static DateTime _forceSnapUntil = DateTime.MinValue;
        private static DateTime _manualKeyAt = DateTime.MinValue;
        private static DateTime _lastAutoRefreshAt = DateTime.MinValue;
        private static DateTime _updBurstStart = DateTime.MinValue;
        private static int _updBurstN;
        private static bool _helloSeen;
        // d314: per-peer (keyed by remote SteamId string) HELLO/snapshot bookkeeping on the host.
        private static readonly HashSet<string> _helloSeenBy = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _lastSnapAtBy = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        // d323: per-peer rev vector + patch resend/ack state. A one-way relay stall (21:58 session: host->guest RV2
        // frames lost for 16s while guest->host kept flowing) swallowed every host PATCH; host now re-sends patches
        // from the guest's last reported REV until the guest acks a newer rev.
        private static readonly Dictionary<string, int> _peerAckRev = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _resyncReplyAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        // d325: per-peer ack stall tracking (pumps with unchanged ack) -> fall back to a full SNAP instead of repeating patches.
        private static readonly Dictionary<string, int> _peerAckLast = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> _peerAckStall = new Dictionary<string, int>(StringComparer.Ordinal);
        private static DateTime _lastPatchResendAt = DateTime.MinValue;
        private static DateTime _lastRevAckAt = DateTime.MinValue;
        private static DateTime _lastTimerSnapAt = DateTime.MinValue;
        // d313: host applied at least one remote OP in this edit scene. The game's native Save button is enabled
        // only when CanRoomEditUndo == RoomEditCommandHistory.CanUndo() (_currentUndoIndex.HasValue, RVA 0x12F0E10 /
        // 0x12FD730), and remote ops applied via official restorer/deleter never push game command history, so the
        // host's 保存 button stayed interactable=false. NuGuestFooterTick forces it interactable while this is set.
        private static bool _hostRemoteDirty;
        private static DateTime _hostDirtyLogAt = DateTime.MinValue;
        public static bool HostRemoteDirty { get { return _hostRemoteDirty; } }
        public static void MarkHostRemoteDirty(string why)
        {
            try
            {
                bool was = _hostRemoteDirty;
                _hostRemoteDirty = true;
                if (!was && DateTime.UtcNow >= _hostDirtyLogAt)
                {
                    _hostDirtyLogAt = DateTime.UtcNow.AddSeconds(1);
                    GameBridge.Log("v2_host_dirty=1 why=" + (why ?? "-"));
                }
            }
            catch { }
        }
        public static void ClearHostRemoteDirty(string why)
        {
            try
            {
                if (!_hostRemoteDirty) return;
                _hostRemoteDirty = false;
                GameBridge.Log("v2_host_dirty=0 why=" + (why ?? "-"));
            }
            catch { }
        }
        private static int _timerSnaps;
        private static int _helloTries;
        private static bool _addHoldLogged;
        private static DateTime _addTimeoutLogAt = DateTime.MinValue;
        private static DateTime _lastHelloAt = DateTime.MinValue;
        private static DateTime _lastResyncReqAt = DateTime.MinValue;
        private static DateTime _watchSuppressUntil = DateTime.MinValue;
        private static DateTime _watchAt = DateTime.MinValue;
        private static DateTime _lastSyncCheckAt = DateTime.MinValue;
        private static DateTime _customAt = DateTime.MinValue;
        private static DateTime _logAt = DateTime.MinValue;
        private static DateTime _opPumpAt = DateTime.MinValue;
        private static DateTime _tickStatAt = DateTime.MinValue;

        // RV2 ICON (d314): per-peer avatar JPEGs keyed by peer hash8 ("who"). Host relays a guest's icon to
        // the other guests and replays stored icons to a newly joined guest; guests keep host + other guests.
        public sealed class PeerIconView { public string Who; public string Hash; public byte[] Bytes; }
        private sealed class PeerIconEntry { public string Hash; public byte[] Bytes; public DateTime At; }
        private static readonly Dictionary<string, PeerIconEntry> _peerIcons = new Dictionary<string, PeerIconEntry>(StringComparer.Ordinal);
        private static string _sentIconHash = "";
        private static DateTime _iconLastLogAt = DateTime.MinValue;
        private static DateTime _iconReqAt = DateTime.MinValue;
        private static DateTime _iconReqLogAt = DateTime.MinValue;
        public static List<PeerIconView> GetPeerIcons()
        {
            var list = new List<PeerIconView>();
            try
            {
                foreach (var kv in _peerIcons)
                {
                    PeerIconEntry e = kv.Value;
                    if (e == null || e.Bytes == null || e.Bytes.Length < 16) continue;
                    list.Add(new PeerIconView { Who = kv.Key, Hash = e.Hash ?? "", Bytes = e.Bytes });
                }
            }
            catch { }
            list.Sort((a, b) => string.CompareOrdinal(a.Who ?? "", b.Who ?? ""));
            return list;
        }

        // id table: what we created/adopted and applied to the scene
        private static readonly Dictionary<string, PlacementRecord> _rendered = new Dictionary<string, PlacementRecord>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _pendingCreates = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> _restoreTries = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _pendingAttach = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _pendingAttachAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _appliedCustom = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _customCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _localNewSeenAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _localNewKey = new Dictionary<string, string>(StringComparer.Ordinal);
        // ids first seen as a local ADD through the watcher (= restored/created by the GAME's own restorer, e.g.
        // native undo of a delete). The game restorer adds the data to URD first and only later finishes
        // InitRoomItemObjectAsync (handler.Init -> SetParentAsync -> custom applier, each awaited). Until that
        // pipeline has settled the mod must not refresh/custom-apply the handler (it raced the initializer and
        // could fault the game's edit request loop -> move/delete stop working).
        private static readonly Dictionary<string, DateTime> _gameRestoredAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> _localSubmitted = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _localUpdAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _missingSince = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<long, DateTime> _opLastSent = new Dictionary<long, DateTime>();
        private static readonly Dictionary<long, int> _opTries = new Dictionary<long, int>();
        // d306: op timeout resync throttle (was: RequestResync every 7.2s forever) + tx trim log throttle.
        private static DateTime _lastOpTimeoutResyncAt = DateTime.MinValue;
        private static DateTime _txTrimLogAt = DateTime.MinValue;
        // d306: reuse buffers in WatchLocalEdits (ran every 100ms, allocated 4 collections per call).
        private static readonly Dictionary<string, PlacementRecord> _watchCur = new Dictionary<string, PlacementRecord>(StringComparer.Ordinal);
        private static readonly List<KeyValuePair<string, PlacementRecord>> _watchCurList = new List<KeyValuePair<string, PlacementRecord>>();
        private static readonly HashSet<string> _watchSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _watchNewSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> _pendingLocalAddAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly HashSet<string> _createdByUs = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _customInSync = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _customPending = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _preInitDeletes = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _addWaitLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<KeyValuePair<UnityEngine.GameObject, DateTime>> _deferredDestroy = new List<KeyValuePair<UnityEngine.GameObject, DateTime>>();
        private static DateTime _customWarnAt = DateTime.MinValue;
        private static DateTime _factoryTryAt = DateTime.MinValue;
        private static DateTime _liveRecheckAt = DateTime.MinValue;
        private static DateTime _idleSceneCheckAt = DateTime.MinValue;
        private static object _engineListObj;
        private static object _listDriftObj;
        private static DateTime _listDriftSince = DateTime.MinValue;
        private static DateTime _watchGuardLogAt = DateTime.MinValue;
        private static readonly Dictionary<string, string> _customTarget = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _customRetryAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _adoptLogAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _tombstones = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> _recentLocalDel = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        private static bool IsGuest { get { try { return P3Link.GuestActive; } catch { return false; } } }
        private static RoomDocument Doc { get { return IsGuest ? (_guest == null ? null : _guest.Document) : (_host == null ? null : _host.Document); } }

        // ---------------- lifecycle / facade methods expected by boot layer ----------------
        private static bool _oldConflictLogged;

        private static int _oldVersionChecked; // 0 = unknown, 1 = clean, 2 = old RoomPreview.dll present
        public static bool OldVersionLoaded()
        {
            // d299: was called every Tick and enumerated AppDomain assemblies (~400+) + GetName each frame.
            // The loaded assembly set cannot change after startup -> cache the answer once.
            if (_oldVersionChecked != 0) return _oldVersionChecked == 2;
            bool found = false;
            try
            {
                var self = typeof(FurnitureSync).Assembly;
                var asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    var a = asms[i];
                    if (a == null || a == self) continue;
                    string n = null;
                    try { n = a.GetName().Name; } catch { }
                    if (string.Equals(n, "RoomPreview", StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                }
            }
            catch { }
            _oldVersionChecked = found ? 2 : 1;
            return found;
        }

        public static void Ensure()
        {
            if (_tried) return;
            _tried = true;
            if (OldVersionLoaded())
            {
                if (!_oldConflictLogged) { _oldConflictLogged = true; GameBridge.Log("v2_conflict old_roompreview_dll_loaded=1 action=disabled remove Mods/RoomPreview.dll"); }
                return;
            }
            try { SaveFileGuard.Install(); } catch { }
            try
            {
                Type t = GameBridge.T("RoomItemDragMoveHandleObjectPresenter");
                MethodInfo target = null;
                if (t != null)
                {
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (m.Name.IndexOf("b__16_2", StringComparison.Ordinal) >= 0) { target = m; break; }
                    }
                }
                if (target != null && !PatchGate.Skip(target))
                {
                    var harmony = new HarmonyLib.Harmony("RoomPreviewV2.presenter");
                    MethodInfo post = typeof(FurnitureSync).GetMethod(nameof(OnPresenterPostfix), BindingFlags.Static | BindingFlags.NonPublic);
                    harmony.Patch(target, postfix: new HarmonyMethod(post));
                    GameBridge.Log("p4_hook ok target=" + target.Name + " v2=1");
                }
                else GameBridge.Log("p4_hook skip v2=1");
            }
            catch (Exception e) { GameBridge.Log("p4_hook fail err=" + e.GetType().Name); }
            try { InstallGameHooks(); } catch { }
        }

        // Read-only diagnostic hooks (no behavior change): record the real data identity/timing of the game's
        // own URD writes and native undo/redo calls, so the next log proves (instead of guessing) whether the
        // bound URD is the same object the edit scene mutates and when native undo fires.
        private static bool _gameHooksTried;
        private static void InstallGameHooks()
        {
            if (_gameHooksTried) return;
            _gameHooksTried = true;
            try
            {
                var harmony = new HarmonyLib.Harmony("RoomPreviewV2.gamehooks");
                try
                {
                    Type ft = GameBridge.T("PlacedRoomItemCommandFactory");
                    MethodInfo target = null;
                    if (ft != null)
                    {
                        foreach (MethodInfo m in ft.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            if (m.Name != "ApplyToUserRoomItem") continue;
                            var ps = m.GetParameters();
                            if (ps.Length == 1 && ps[0].ParameterType.Name.IndexOf("UserRoomItemPlacementData", StringComparison.Ordinal) >= 0) { target = m; break; }
                        }
                    }
                    if (target != null && !PatchGate.Skip(target))
                    {
                        MethodInfo post = typeof(FurnitureSync).GetMethod(nameof(OnGameUrdApplyPostfix), BindingFlags.Static | BindingFlags.NonPublic);
                        harmony.Patch(target, postfix: new HarmonyMethod(post));
                        GameBridge.Log("v2_hook apply_to_urd ok=1 target=" + target.Name);
                    }
                    else GameBridge.Log("v2_hook apply_to_urd ok=0 target=" + (target == null ? "null" : "skip"));
                }
                catch (Exception e) { GameBridge.Log("v2_hook apply_to_urd ex=" + e.GetType().Name); }
                try
                {
                    Type ht = GameBridge.T("RoomEditCommandHistory");
                    int n = 0;
                    if (ht != null)
                    {
                        MethodInfo preU = typeof(FurnitureSync).GetMethod(nameof(OnNativeUndoPrefix), BindingFlags.Static | BindingFlags.NonPublic);
                        MethodInfo postU = typeof(FurnitureSync).GetMethod(nameof(OnNativeUndoPostfix), BindingFlags.Static | BindingFlags.NonPublic);
                        MethodInfo preR = typeof(FurnitureSync).GetMethod(nameof(OnNativeRedoPrefix), BindingFlags.Static | BindingFlags.NonPublic);
                        MethodInfo postR = typeof(FurnitureSync).GetMethod(nameof(OnNativeRedoPostfix), BindingFlags.Static | BindingFlags.NonPublic);
                        foreach (MethodInfo m in ht.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            // UndoAsync/RedoAsync return UniTask (async state machine). PatchGate.Skip rejects async-returning
                            // methods, so it is deliberately not used here: the public stub itself is a plain method and the
                            // Harmony prefix fires once per call. xref: UndoAsync called from RoomEditSceneSequence
                            // <WaitEditStateRequestSequenceAsync>b__238_7 (0x651C7CF), RedoAsync from b__238_9 (0x651CEEF).
                            // d302: postfix only restores the temporarily-cleared _currentUndoIndex when the re-entry gate suppressed a call.
                            if (m.Name == "UndoAsync") { try { harmony.Patch(m, prefix: new HarmonyMethod(preU), postfix: new HarmonyMethod(postU)); n++; } catch (Exception e) { GameBridge.Log("v2_hook native_undo patch_fail m=" + m.Name + " ex=" + e.GetType().Name); } }
                            else if (m.Name == "RedoAsync") { try { harmony.Patch(m, prefix: new HarmonyMethod(preR), postfix: new HarmonyMethod(postR)); n++; } catch (Exception e) { GameBridge.Log("v2_hook native_undo patch_fail m=" + m.Name + " ex=" + e.GetType().Name); } }
                        }
                    }
                    GameBridge.Log("v2_hook native_undo n=" + n);
                }
                catch (Exception e) { GameBridge.Log("v2_hook native_undo ex=" + e.GetType().Name); }
            }
            catch (Exception e) { GameBridge.Log("v2_hook ex=" + e.GetType().Name); }
            try { InstallUndoTraceHooks(); } catch (Exception e) { GameBridge.Log("undo_trace_hook ex=" + e.GetType().Name); }
        }

        // ---------------- d297: undo/restore trace (diagnostics for the game's native-undo restore) ----------------
        // 2026-12-17 02:29 guest native undo: RoomItemObjectRestorer.RestoreAsync added the URD data
        // (v2_local_add watch_add at 03.334) but no handler ever appeared (h=0 for 10s) and the game's
        // UndoAsync never completed -> RoomEditSceneSequence request loop stopped consuming requests
        // (can't click/move furniture). These read-only trace hooks fire only for 30s after native undo/redo
        // and log where the game's restore stops (restorer -> prefab load -> instantiate -> init).
        private static bool _undoTraceHooksTried;
        private static DateTime _undoTraceUntil = DateTime.MinValue;
        private static int _modRestoreCall;
        private static bool UndoTraceOn { get { return DateTime.UtcNow <= _undoTraceUntil; } }

        private static void InstallUndoTraceHooks()
        {
            if (_undoTraceHooksTried) return;
            _undoTraceHooksTried = true;
            try
            {
                // d298: OPT-IN ONLY. d297 installed these 5 Harmony patches on the room-load hot path by
                // default (RoomItemObjectRestorer.RestoreAsync / RoomItemObjectInitializer.InitRoomItemObjectAsync /
                // RoomItemObjectInstantiate.Instantiate / RoomItemFactory.LoadPrefabAsync x2, all with
                // object[] __args). In the first d297 session the guest's room preview then loaded only
                // 5->10 of 14 handlers with placed=0 (AutoEditTick waits for placed==expect && handlers>=expect+4),
                // so the "正在进入…" overlay stayed forever ("卡住了进不去"). d296 (no such hooks) loaded the
                // same host room fine. Hooks are now disabled unless env RPV2_UNDO_TRACE=1 is set.
                if (Environment.GetEnvironmentVariable("RPV2_UNDO_TRACE") != "1")
                {
                    GameBridge.Log("undo_trace_hook off=1 (set RPV2_UNDO_TRACE=1 to enable)");
                    return;
                }
                var harmony = new HarmonyLib.Harmony("RoomPreviewV2.undotrace");
                int n = 0;
                try
                {
                    Type t = GameBridge.T("RoomItemObjectRestorer");
                    MethodInfo stub = null;
                    if (t != null)
                        foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                            if (m.Name.EndsWith("RestoreAsync", StringComparison.Ordinal) && m.GetParameters().Length == 4) { stub = m; break; }
                    MethodInfo pre = typeof(FurnitureSync).GetMethod(nameof(OnTraceRestorerEnter), BindingFlags.Static | BindingFlags.NonPublic);
                    if (stub != null && pre != null) { harmony.Patch(stub, prefix: new HarmonyMethod(pre)); n++; }
                    else GameBridge.Log("undo_trace_hook restorer " + (stub == null ? "null" : "pre_null"));
                }
                catch (Exception e) { GameBridge.Log("undo_trace_hook restorer ex=" + e.GetType().Name); }
                try
                {
                    Type t = GameBridge.T("RoomItemObjectInitializer");
                    MethodInfo stub = null;
                    if (t != null)
                        foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                            if (m.Name.IndexOf("InitRoomItemObjectAsync", StringComparison.Ordinal) >= 0 && m.GetParameters().Length == 5) { stub = m; break; }
                    MethodInfo pre = typeof(FurnitureSync).GetMethod(nameof(OnTraceInitEnter), BindingFlags.Static | BindingFlags.NonPublic);
                    if (stub != null && pre != null) { harmony.Patch(stub, prefix: new HarmonyMethod(pre)); n++; }
                    else GameBridge.Log("undo_trace_hook init " + (stub == null ? "null" : "pre_null"));
                }
                catch (Exception e) { GameBridge.Log("undo_trace_hook init ex=" + e.GetType().Name); }
                try
                {
                    Type t = GameBridge.T("RoomItemObjectInstantiate");
                    MethodInfo stub = null;
                    if (t != null)
                        foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                            if (m.Name.IndexOf("Instantiate", StringComparison.Ordinal) >= 0 && m.GetParameters().Length == 2 && !m.IsAbstract) { stub = m; break; }
                    MethodInfo pre = typeof(FurnitureSync).GetMethod(nameof(OnTraceInstantiateEnter), BindingFlags.Static | BindingFlags.NonPublic);
                    MethodInfo post = typeof(FurnitureSync).GetMethod(nameof(OnTraceInstantiateExit), BindingFlags.Static | BindingFlags.NonPublic);
                    if (stub != null && pre != null && post != null) { harmony.Patch(stub, prefix: new HarmonyMethod(pre), postfix: new HarmonyMethod(post)); n++; }
                    else GameBridge.Log("undo_trace_hook instantiate " + (stub == null ? "null" : "pre_null"));
                }
                catch (Exception e) { GameBridge.Log("undo_trace_hook instantiate ex=" + e.GetType().Name); }
                try
                {
                    Type t = GameBridge.T("RoomItemFactory");
                    int c = 0;
                    if (t != null)
                    {
                        MethodInfo preItem = typeof(FurnitureSync).GetMethod(nameof(OnTracePrefabEnter), BindingFlags.Static | BindingFlags.NonPublic);
                        MethodInfo preKey = typeof(FurnitureSync).GetMethod(nameof(OnTracePrefabKey), BindingFlags.Static | BindingFlags.NonPublic);
                        foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            if (m.Name == null || m.Name.IndexOf("LoadPrefabAsync", StringComparison.Ordinal) < 0) continue;
                            ParameterInfo[] ps = m.GetParameters();
                            if (ps.Length != 2) continue;
                            if (ps[0].ParameterType == typeof(string))
                            {
                                if (preKey != null) { harmony.Patch(m, prefix: new HarmonyMethod(preKey)); c++; }
                            }
                            else
                            {
                                if (preItem != null) { harmony.Patch(m, prefix: new HarmonyMethod(preItem)); c++; }
                            }
                        }
                    }
                    n += c;
                    GameBridge.Log("undo_trace_hook prefab n=" + c);
                }
                catch (Exception e) { GameBridge.Log("undo_trace_hook prefab ex=" + e.GetType().Name); }
                GameBridge.Log("undo_trace_hook total=" + n);
            }
            catch (Exception e) { GameBridge.Log("undo_trace_hook ex=" + e.GetType().Name); }
        }

        private static void OnTraceRestorerEnter(object[] __args)
        {
            try
            {
                if (!UndoTraceOn) return;
                int p = 0, c = 0; bool initLoad = false;
                try { if (__args != null && __args.Length > 0) p = CountList(__args[0]); } catch { }
                try { if (__args != null && __args.Length > 1) c = CountList(__args[1]); } catch { }
                try { if (__args != null && __args.Length > 3 && __args[3] != null) initLoad = Convert.ToBoolean(__args[3]); } catch { }
                GameBridge.Log("undo_trace restorer_enter by=" + (_modRestoreCall > 0 ? "mod" : "game") + " p=" + p + " c=" + c + " initLoad=" + (initLoad ? 1 : 0));
            }
            catch { }
        }

        private static void OnTraceInitEnter(object[] __args)
        {
            try
            {
                if (!UndoTraceOn) return;
                string id = "-"; bool hasH = false, move = false, initLoad = false;
                try { if (__args != null && __args.Length > 0) hasH = __args[0] != null; } catch { }
                try { if (__args != null && __args.Length > 1 && __args[1] != null) id = IdOr(__args[1]) ?? "-"; } catch { }
                try { if (__args != null && __args.Length > 3 && __args[3] != null) move = Convert.ToBoolean(__args[3]); } catch { }
                try { if (__args != null && __args.Length > 4 && __args[4] != null) initLoad = Convert.ToBoolean(__args[4]); } catch { }
                GameBridge.Log("undo_trace init_enter id=" + id + " h=" + (hasH ? 1 : 0) + " move=" + (move ? 1 : 0) + " initLoad=" + (initLoad ? 1 : 0) + " by=" + (_modRestoreCall > 0 ? "mod" : "game"));
            }
            catch { }
        }

        private static void OnTraceInstantiateEnter(object[] __args)
        {
            try
            {
                if (!UndoTraceOn) return;
                bool hasPrefab = false, hasParent = false;
                try { if (__args != null && __args.Length > 0) hasPrefab = __args[0] != null; } catch { }
                try { if (__args != null && __args.Length > 1) hasParent = __args[1] != null; } catch { }
                GameBridge.Log("undo_trace instantiate_enter prefab=" + (hasPrefab ? 1 : 0) + " parent=" + (hasParent ? 1 : 0) + " by=" + (_modRestoreCall > 0 ? "mod" : "game"));
            }
            catch { }
        }

        private static void OnTraceInstantiateExit(object __result)
        {
            try
            {
                if (!UndoTraceOn) return;
                GameBridge.Log("undo_trace instantiate_exit ok=" + (__result != null ? 1 : 0) + " by=" + (_modRestoreCall > 0 ? "mod" : "game"));
            }
            catch { }
        }

        private static void OnTracePrefabEnter(object[] __args)
        {
            try
            {
                if (!UndoTraceOn) return;
                string id = "-";
                try { if (__args != null && __args.Length > 0 && __args[0] != null) id = Convert.ToString(__args[0]) ?? "-"; } catch { }
                GameBridge.Log("undo_trace prefab_enter item=" + id + " by=" + (_modRestoreCall > 0 ? "mod" : "game"));
            }
            catch { }
        }

        private static void OnTracePrefabKey(object[] __args)
        {
            try
            {
                if (!UndoTraceOn) return;
                string key = "-";
                try { if (__args != null && __args.Length > 0) key = Convert.ToString(__args[0]) ?? "-"; } catch { }
                GameBridge.Log("undo_trace prefab_key key=" + key + " by=" + (_modRestoreCall > 0 ? "mod" : "game"));
            }
            catch { }
        }

        private static void OnGameUrdApplyPostfix(object[] __args, object __instance)
        {
            try
            {
                _effectN++;
                string id = "-";
                if (__args != null && __args.Length > 0 && __args[0] != null) id = IdOr(__args[0]) ?? "-";
                object live = null;
                object reader = null;
                try { reader = __instance == null ? null : GameBridge.Prop(__instance, "_currentUserRoomDataReader"); } catch { }
                if (reader != null)
                {
                    object cur = null;
                    try
                    {
                        MethodInfo rm = reader.GetType().GetMethod("Read", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                        if (rm != null) cur = rm.Invoke(reader, null);
                    }
                    catch { }
                    if (cur == null)
                    {
                        try
                        {
                            foreach (Type it in reader.GetType().GetInterfaces())
                            {
                                if (!it.IsGenericType || it.Name.IndexOf("IVariableReader", StringComparison.Ordinal) != 0) continue;
                                MethodInfo im = it.GetMethod("Read", BindingFlags.Public | BindingFlags.Instance);
                                if (im != null) { cur = im.Invoke(reader, null); break; }
                            }
                        }
                        catch { }
                    }
                    if (cur == null) { try { cur = GameBridge.Prop(reader, "Value"); } catch { } }
                    live = UnwrapUrd(cur);
                }
                object ll = null; try { ll = live == null ? null : GameBridge.Prop(live, "UserRoomItemPlacementDataList"); } catch { }
                object bl = null; try { bl = HostUrd == null ? null : GameBridge.Prop(HostUrd, "UserRoomItemPlacementDataList"); } catch { }
                object el = _engineListObj;
                GameBridge.Log("game_urd_apply id=" + id +
                    " live_urd=" + Ptr6(live) + " live_list=" + Ptr6(ll) + "/" + CountList(ll) +
                    " bound_urd=" + Ptr6(HostUrd) + " bound_list=" + Ptr6(bl) + "/" + CountList(bl) +
                    " eng_list=" + Ptr6(el) + "/" + CountList(el) +
                    " reader=" + (reader == null ? 0 : 1) +
                    " same_urd=" + (live != null && HostUrd != null && SamePtr(live, HostUrd) ? 1 : 0) +
                    " same_list=" + (ll != null && bl != null && SamePtr(ll, bl) ? 1 : 0) +
                    " same_eng=" + (ll != null && el != null && SamePtr(ll, el) ? 1 : 0));
            }
            catch { }
        }
        // ---------------- d302: rapid undo re-entry gate (overlap deadlock guard) ----------------
        // Game's RoomEditCommandHistory.UndoAsync reads _currentUndoIndex (this+0x18, Nullable<int>) at entry, awaits
        // command.UndoTask(ct), and only AFTER the await decrements _currentUndoIndex. Two UndoAsync calls that overlap
        // (rapid Ctrl+Z) both read the same index -> both invoke the same UndoTask -> both await forever.
        // Evidence (d301 host, 05:09:04): undo#1 ok (idx 2->1), undo#2 (.728) emitted delete but idx still 1 at .865,
        // undo#3 (.861) read the same top (idx 1) -> aIdx frozen at 1 for 15s -> edit request loop dead.
        // Guard: while a previous undo is still pending (probe window active and _currentUndoIndex raw unchanged since
        // that undo started), a re-entrant UndoAsync call has its _currentUndoIndex temporarily cleared (write 0) so the
        // game's own entry check sees "nothing to undo" and returns a completed UniTask; the postfix restores the raw
        // value immediately (the original stub runs its state machine's entry path synchronously before returning).
        private static bool _undoGateSaved;
        private static DateTime _undoGateAt = DateTime.MinValue;
        private static long _undoGateRaw;
        private static long _undoGateSig;      // d307: full history signature (see UndoGateSig)
        // d308: monotonic counter bumped on every local sync effect (EmitLocal / game ApplyToUserRoomItem).
        // A native undo that produced ANY effect is complete - even if the history signature cycled back to the
        // same values (undo of a fresh add + another fresh add at index 0 keeps rIdx=0 and the same list sizes).
        private static long _effectN;
        private static long _undoGateEffectN;
        private static bool _undoGateRestoring;
        private static long _undoGateRestorePtr;
        private static long _undoGateRestoreRaw;
        private static string _undoGateWhich = "-";

        private static void OnNativeUndoPrefix(object __instance)
        {
            try
            {
                if (UndoGateCheck("undo", __instance)) return;
                GameBridge.Log("native_undo_call");
                _undoTraceUntil = DateTime.UtcNow.AddSeconds(30);
                // d308/d309: undo of a MOVE command hangs the game's request loop -> handle it in the mod.
                // Do NOT skip UndoAsync (Harmony prefix false leaves the UniTask return buffer zeroed -> the il2cpp
                // caller NREs and the process crashes, d308 07:04:09). TryModUndoMove zeroes _currentUndoIndex and
                // registers UndoGateRestore(newRRaw) so the original call no-ops and returns a completed UniTask.
                if (TryModUndoMove(__instance)) return;
                if (TryModUndoDelete(__instance)) return;
                UndoProbeBegin("undo", __instance);
            }
            catch { }
        }
        private static void OnNativeUndoPostfix(object __instance) { try { UndoGateRestore(); } catch { } }
        private static void OnNativeRedoPrefix(object __instance)
        {
            try
            {
                if (UndoGateCheck("redo", __instance)) return;
                GameBridge.Log("native_redo_call");
                _undoTraceUntil = DateTime.UtcNow.AddSeconds(30);
                UndoProbeBegin("redo", __instance);
            }
            catch { }
        }
        private static void OnNativeRedoPostfix(object __instance) { try { UndoGateRestore(); } catch { } }

        // d307: signature = both _currentUndoIndex raw values + all four history-list counts. Comparing the raw
        // index alone false-suppressed real undos (d305 06:30:41..44): undo #2 took rIdx 13->12, then a new placed
        // item brought rIdx back to 13 while rData/rChg changed 15/13 -> 14/14. Only an UNCHANGED signature means
        // the previous undo is still pending (its awaits never decremented anything and no new command landed).
        private static long UndoGateSig(long p, long raw)
        {
            long sig = raw;
            long pData = UndoProbeI64(p + 0x20); if (pData != 0) sig = sig * 31 + UndoProbeCount(pData);
            long pChg = UndoProbeI64(p + 0x28); if (pChg != 0) sig = sig * 31 + UndoProbeCount(pChg);
            long pAh = UndoProbeI64(p + 0x10);
            if (pAh != 0)
            {
                long aIdxRaw = UndoProbeI64(pAh + 0x18);
                long pCmd = UndoProbeI64(pAh + 0x10);
                long pAChg = UndoProbeI64(pAh + 0x20);
                sig = sig * 31 + aIdxRaw;
                if (pCmd != 0) sig = sig * 31 + UndoProbeCount(pCmd);
                if (pAChg != 0) sig = sig * 31 + UndoProbeCount(pAChg);
            }
            return sig;
        }

        private static bool UndoGateCheck(string which, object inst)
        {
            try
            {
                if (inst == null) return false;
                long p = GameBridge.PtrOf(inst);
                if (p == 0) return false;
                DateTime now = DateTime.UtcNow;
                long raw = Marshal.ReadInt64((IntPtr)(p + 0x18));
                long sig = UndoGateSig(p, raw);
                bool probeActive = _undoProbeEnd != DateTime.MinValue && now <= _undoProbeEnd;
                bool noEffect = _effectN == _undoGateEffectN;
                if (probeActive && _undoGateSaved && raw != 0 && raw == _undoGateRaw && sig == _undoGateSig && noEffect)
                {
                    _undoGateRestorePtr = p + 0x18;
                    _undoGateRestoreRaw = raw;
                    _undoGateWhich = which;
                    _undoGateRestoring = true;
                    try { Marshal.WriteInt64((IntPtr)(p + 0x18), 0); }
                    catch { _undoGateRestoring = false; return false; }
                    GameBridge.Log("native_undo_call suppressed=1 which=" + which + " rh=0x" + p.ToString("x") +
                        " raw=0x" + raw.ToString("x") + " sig=0x" + sig.ToString("x") + " dt_ms=" + (int)Math.Max(0, (now - _undoGateAt).TotalMilliseconds));
                    return true;
                }
                _undoGateSaved = raw != 0;
                _undoGateRaw = raw;
                _undoGateSig = sig;
                _undoGateEffectN = _effectN;
                _undoGateAt = now;
            }
            catch { }
            return false;
        }

        private static void UndoGateRestore()
        {
            if (!_undoGateRestoring) return;
            _undoGateRestoring = false;
            try
            {
                if (_undoGateRestorePtr != 0) Marshal.WriteInt64((IntPtr)_undoGateRestorePtr, _undoGateRestoreRaw);
                GameBridge.Log("undo_overlap_restore which=" + _undoGateWhich + " rh=0x" + (_undoGateRestorePtr - 0x18).ToString("x") +
                    " raw=0x" + _undoGateRestoreRaw.ToString("x"));
                _undoGateRestorePtr = 0;
            }
            catch { }
        }

        // d308: native undo of a MOVE command (PlacedRoomItemCommandFactory.<>c__DisplayClass18_0 UndoTask b__1)
        // awaits DraftRoomItemCreator.CreateDraftRoomItemAsync -> RoomItemObjectInitializer.InitRoomItemObjectAsync,
        // which never completes (d305 06:30:46, d307 06:48:40 / 06:50:11: dtCls=<>c__DisplayClass18_0, undo_probe
        // end stuck=1, request loop frozen -> cannot click/move/place any furniture). Add/delete/custom undo work.
        // Intercept it in the UndoAsync prefix: read beforeMove from the display-class target, apply it through the
        // mod's own local write + sync op, then fix the history bookkeeping exactly like a completed UndoAsync would
        // (rIdx-1, aIdx-1, rChg-1, aChg-1) and return false to skip the hanging native call.
        private static void ShrinkListLast(long listPtr)
        {
            if (listPtr == 0) return;
            try
            {
                int size = Marshal.ReadInt32((IntPtr)(listPtr + 0x18));
                if (size <= 0) return;
                long items = UndoProbeI64(listPtr + 0x10);
                if (items != 0) Marshal.WriteInt64((IntPtr)(items + 0x20 + (long)(size - 1) * 8), 0);
                Marshal.WriteInt32((IntPtr)(listPtr + 0x18), size - 1);
            }
            catch { }
        }

        private static bool TryModUndoMove(object inst)
        {
            try
            {
                long p = inst == null ? 0 : GameBridge.PtrOf(inst);
                if (p == 0) return false;
                long ah = UndoProbeI64(p + 0x10);
                if (ah == 0) return false;
                long aIdxRaw = UndoProbeI64(ah + 0x18);
                if ((aIdxRaw & 0xFF) == 0) return false;
                int idx = (int)((aIdxRaw >> 32) & 0xFFFFFFFF);
                long pCmd = UndoProbeI64(ah + 0x10);
                if (pCmd == 0) return false;
                int cnt = UndoProbeCount(pCmd);
                if (idx < 0 || idx >= cnt) return false;
                long cmdItems = UndoProbeI64(pCmd + 0x10);
                if (cmdItems == 0) return false;
                long top = UndoProbeI64(cmdItems + 0x20 + (long)idx * 8);
                if (top == 0) return false;
                long topDel = UndoProbeI64(top + 0x18);
                if (topDel == 0) return false;
                long tgt = UndoProbeI64(topDel + 0x20);
                if (tgt == 0) return false;
                string cls = UndoProbeClsName(tgt);
                if (string.IsNullOrEmpty(cls) || cls.IndexOf("DisplayClass18_0", StringComparison.Ordinal) < 0) return false;
                long beforePtr = UndoProbeI64(tgt + 0x18);      // <>c__DisplayClass18_0.beforeMove
                if (beforePtr == 0) return false;
                if (Doc == null) return false;
                object beforeObj = new Il2CppSystem.Object((IntPtr)beforePtr);
                try { Type bt = GameBridge.T("UserRoomItemPlacementData"); if (bt != null) { object typed = GameBridge.Retype(beforeObj, bt); if (typed != null) beforeObj = typed; } } catch { }
                PlacementRecord rb = ReadUrdRecord(beforeObj, false);
                if (rb == null || string.IsNullOrEmpty(rb.Id)) { GameBridge.Log("mod_undo_move skip reason=read_before"); return false; }
                PlacementRecord cur = Doc.Get(rb.Id);
                if (cur != null)
                {
                    rb.CustomPayload = cur.CustomPayload ?? "";
                    rb.CustomHash = cur.CustomHash ?? "-";
                    rb.Rev = cur.Rev;
                }
                string id = rb.Id;
                // ---- history bookkeeping (same net effect as a completed UndoAsync: rIdx-1, aIdx-1, rChg-1, aChg-1)
                long rIdxRaw = UndoProbeI64(p + 0x18);
                bool rhas = (rIdxRaw & 0xFF) != 0;
                int rv = (int)((rIdxRaw >> 32) & 0xFFFFFFFF);
                long newRRaw = rhas && rv - 1 >= 0 ? ((((long)(rv - 1)) << 32) | 1L) : 0L;
                long newARaw = idx - 1 >= 0 ? ((((long)(idx - 1)) << 32) | 1L) : 0L;
                Marshal.WriteInt64((IntPtr)(p + 0x18), newRRaw);
                Marshal.WriteInt64((IntPtr)(ah + 0x18), newARaw);
                ShrinkListLast(UndoProbeI64(p + 0x28));
                ShrinkListLast(UndoProbeI64(ah + 0x20));
                // ---- local URD + visual (we skipped the native task; guest would otherwise keep the afterMove pose)
                try
                {
                    object pl = FindUrdData(id);
                    object h = GetHandlerById(id);
                    if (pl != null)
                    {
                        bool prev = _applying; _applying = true;
                        try { WriteRecordToData(pl, rb, true); } finally { _applying = prev; }
                        if (h != null && IsLiveHandlerObj(h))
                        {
                            try
                            {
                                if (!string.IsNullOrEmpty(rb.ZoneId)) { try { ApplyHandlerZoneInfo(h, rb.ZoneId, rb.ParentId); } catch { } }
                                RefreshVisual(id, h, pl, rb, "mod_undo_move");
                            }
                            catch { }
                        }
                        _rendered[id] = rb.Clone();
                    }
                }
                catch { }
                // ---- sync (host: ApplyLocalUpdate+PATCH; guest: Update op, host echo applies the patch)
                try { _localSubmitted[id] = StructKey(rb); _localUpdAt[id] = DateTime.UtcNow; } catch { }
                EmitLocal(OpKind.Update, rb, id, "mod_undo_move");
                // d309: let the original UndoAsync run but make it a no-op (index 0 -> "nothing to undo" -> completed
                // UniTask), then the postfix restores _currentUndoIndex to the NEW decremented value from our
                // bookkeeping above. (Skipping the method made the il2cpp caller deref a null UniTask -> crash.)
                _undoGateRestorePtr = p + 0x18;
                _undoGateRestoreRaw = newRRaw;
                _undoGateWhich = "undo_move";
                _undoGateRestoring = true;
                try { Marshal.WriteInt64((IntPtr)(p + 0x18), 0); }
                catch { _undoGateRestoring = false; _undoGateRestorePtr = 0; }
                GameBridge.Log("mod_undo_move ok=1 id=" + id + " rIdx=" + (rhas && rv - 1 >= 0 ? (rv - 1).ToString() : "null") +
                    " aIdx=" + (idx - 1 >= 0 ? (idx - 1).ToString() : "null") + " native=noop_restore=1");
                return true;
            }
            catch (Exception e)
            {
                GameBridge.Log("mod_undo_move fail err=" + e.GetType().Name);
                return false;
            }
        }


        // d326: native undo of a DELETE command (DisplayClass19_0, b__5 = RestoreAsync) hangs the game's request
        // loop exactly like the move undo did in d308 (23:47:11 session: undo_probe 15s stuck=1, furniture could be
        // clicked/selected but not moved or placed afterwards). Take over on the guest: restore every deleted URD
        // record from <>c__DisplayClass19_0.deletedRoomItemCaches (List<UserRoomItemPlacementData> @ +0x38) through
        // the mod's own local/visual/sync path, do the history bookkeeping, then make the native UndoAsync call a no-op.
        private static bool TryModUndoDelete(object inst)
        {
            try
            {
                if (!IsGuest) return false;
                long p = inst == null ? 0 : GameBridge.PtrOf(inst);
                if (p == 0) return false;
                long ah = UndoProbeI64(p + 0x10);
                if (ah == 0) return false;
                long aIdxRaw = UndoProbeI64(ah + 0x18);
                if ((aIdxRaw & 0xFF) == 0) return false;
                int idx = (int)((aIdxRaw >> 32) & 0xFFFFFFFF);
                long pCmd = UndoProbeI64(ah + 0x10);
                if (pCmd == 0) return false;
                int cnt = UndoProbeCount(pCmd);
                if (idx < 0 || idx >= cnt) return false;
                long cmdItems = UndoProbeI64(pCmd + 0x10);
                if (cmdItems == 0) return false;
                long top = UndoProbeI64(cmdItems + 0x20 + (long)idx * 8);
                if (top == 0) return false;
                long topDel = UndoProbeI64(top + 0x18);
                if (topDel == 0) return false;
                long tgt = UndoProbeI64(topDel + 0x20);
                if (tgt == 0) return false;
                string cls = UndoProbeClsName(tgt);
                if (string.IsNullOrEmpty(cls) || cls.IndexOf("DisplayClass19_0", StringComparison.Ordinal) < 0) return false;

                // ---- history bookkeeping (same net effect as a completed UndoAsync: rIdx-1, aIdx-1, shrink lists)
                long rIdxRaw = UndoProbeI64(p + 0x18);
                bool rhas = (rIdxRaw & 0xFF) != 0;
                int rv = (int)((rIdxRaw >> 32) & 0xFFFFFFFF);
                long newRRaw = rhas && rv - 1 >= 0 ? ((((long)(rv - 1)) << 32) | 1L) : 0L;
                long newARaw = idx - 1 >= 0 ? ((((long)(idx - 1)) << 32) | 1L) : 0L;
                Marshal.WriteInt64((IntPtr)(p + 0x18), newRRaw);
                Marshal.WriteInt64((IntPtr)(ah + 0x18), newARaw);
                ShrinkListLast(UndoProbeI64(p + 0x28));
                ShrinkListLast(UndoProbeI64(ah + 0x20));

                int restored = 0, tried = 0;
                try
                {
                    long cacheList = UndoProbeI64(tgt + 0x38);
                    int nCache = UndoProbeCount(cacheList);
                    long items = cacheList != 0 ? UndoProbeI64(cacheList + 0x10) : 0;
                    if (nCache > 0 && items != 0)
                    {
                        var recs = new List<PlacementRecord>();
                        Type bt = null; try { bt = GameBridge.T("UserRoomItemPlacementData"); } catch { }
                        for (int i = 0; i < nCache && i < 64; i++)
                        {
                            try
                            {
                                long ep = UndoProbeI64(items + 0x20 + (long)i * 8);
                                if (ep == 0) continue;
                                object obj = new Il2CppSystem.Object((IntPtr)ep);
                                if (bt != null) { try { object typed = GameBridge.Retype(obj, bt); if (typed != null) obj = typed; } catch { } }
                                PlacementRecord r = ReadUrdRecord(obj, false);
                                if (r == null) continue;
                                if (string.IsNullOrEmpty(r.Id)) r.Id = PlacementRecord.SanitizeId(IdOr(obj));
                                if (string.IsNullOrEmpty(r.Id)) continue;
                                r.Id = PlacementRecord.SanitizeId(r.Id);
                                try
                                {
                                    PlacementRecord curDoc = Doc == null ? null : Doc.Get(r.Id);
                                    if (curDoc != null)
                                    {
                                        r.CustomPayload = curDoc.CustomPayload ?? "";
                                        r.CustomHash = curDoc.CustomHash ?? "-";
                                        r.Rev = curDoc.Rev;
                                    }
                                }
                                catch { }
                                recs.Add(r);
                            }
                            catch { }
                        }
                        // parents first (deletedRoomItemCaches holds the deleted tree)
                        for (int pass = 0; pass < 2; pass++)
                        {
                            for (int i = 0; i < recs.Count; i++)
                            {
                                PlacementRecord r = recs[i];
                                if (r == null) continue;
                                bool hasPar = !string.IsNullOrEmpty(r.ParentId) && recs.Exists(x => x != null && string.Equals(x.Id, r.ParentId, StringComparison.OrdinalIgnoreCase));
                                if ((pass == 0) == hasPar) continue;
                                tried++;
                                string id = r.Id;
                                try
                                {
                                    _localSubmitted.Remove(id);
                                    _recentLocalDel.Remove(id);
                                    _missingSince.Remove(id);
                                    try { _localNewKey.Remove(id); _localNewSeenAt.Remove(id); } catch { }
                                    _customCache[id] = r.CustomPayload ?? "";
                                    AppliedOp a = new AppliedOp { Rev = 0, Seq = 0, ClientId = _clientId, Kind = OpKind.Add, Id = id, Result = r.Clone() };
                                    ApplyPatchToGame(a, "mod_undo_delete");
                                    _localSubmitted[id] = StructKey(r);
                                    _localUpdAt[id] = DateTime.UtcNow;
                                    EmitLocal(OpKind.Add, r, id, "mod_undo_delete");
                                    restored++;
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch { }

                _undoGateRestorePtr = p + 0x18;
                _undoGateRestoreRaw = newRRaw;
                _undoGateWhich = "undo_delete";
                _undoGateRestoring = true;
                try { Marshal.WriteInt64((IntPtr)(p + 0x18), 0); }
                catch { _undoGateRestoring = false; _undoGateRestorePtr = 0; }
                GameBridge.Log("mod_undo_delete ok=1 restored=" + restored + "/" + tried + " rIdx=" + (rhas && rv - 1 >= 0 ? (rv - 1).ToString() : "null") +
                    " aIdx=" + (idx - 1 >= 0 ? (idx - 1).ToString() : "null") + " native=noop_restore=1");
                return true;
            }
            catch (Exception e)
            {
                GameBridge.Log("mod_undo_delete fail err=" + e.GetType().Name);
                return false;
            }
        }

        // ---------------- d300: native undo/redo state probe (mod-side read-only, no new game hooks) ----------------
        // Chain (disassembly 4.1.2):
        //   RoomEditSceneSequence.<WaitEditStateRequestSequenceAsync>b__238_7 awaits RoomEditCommandHistory.UndoAsync (@0x12F1190)
        //     -> RoomEditCommandHistory.UndoAsync: if _currentUndoIndex (this+0x18, Nullable<int>) has value ->
        //        await AsyncCommandHistory.UndoAsync (@0xDA6F10): command = _roomEditCommandHistory[_currentUndoIndex];
        //        await command.UndoTask(ct) (for a move: PlacedRoomItemCommandFactory <CreateMoveCommand>b__1 @0x1282CD0;
        //        for a delete: <CreateDeleteCommand>b__5 -> RoomItemObjectRestorer.RestoreAsync)
        //     Only AFTER command.UndoTask completes does AsyncCommandHistory.UndoAsync decrement its own _currentUndoIndex
        //     (AsyncCommandHistory+0x18) and toggle its change list (+0x20); RoomEditCommandHistory.UndoAsync then
        //     decrements its own _currentUndoIndex (RoomEditCommandHistory+0x18) and toggles its data list (+0x28).
        // Polling both Nullable<int>s (hasValue byte @+0, value dword @+4) + list counts every 250ms for 15s after a
        // native undo proves how far the game got: inner UndoTask never finished (both indices unchanged) / only inner
        // finished (ah idx-1, rh idx unchanged) / both finished (both idx-1).
        private static DateTime _undoProbeStartAt = DateTime.MinValue;
        private static DateTime _undoProbeEnd = DateTime.MinValue;
        private static DateTime _undoProbeNextAt = DateTime.MinValue;
        private static int _undoProbeN;
        private static long _undoProbeRh;
        private static object _undoProbeRhKeep;
        private static long _undoProbeLastR;
        private static long _undoProbeLastA;

        private static void UndoProbeBegin(string why, object rhObj)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                _undoProbeStartAt = now;
                _undoProbeEnd = now.AddSeconds(15);
                _undoProbeNextAt = now;
                _undoProbeN = 0;
                // d301: Harmony prefix binds __instance = the RoomEditCommandHistory on which UndoAsync was called
                // (d300 probe could not find it via Zenject containers -> rh=0 every time).
                _undoProbeRh = rhObj == null ? 0 : GameBridge.PtrOf(rhObj);
                _undoProbeRhKeep = rhObj;
                GameBridge.Log("undo_probe begin why=" + why + " win_s=15 rh=" + (_undoProbeRh == 0 ? "0" : "0x" + _undoProbeRh.ToString("x")));
            }
            catch { }
        }

        private static int UndoProbeCount(long listPtr)
        {
            if (listPtr == 0) return -1;
            try { return Marshal.ReadInt32((IntPtr)(listPtr + 0x18)); } catch { return -1; }
        }

        private static long UndoProbeI64(long addr)
        {
            try { return Marshal.ReadInt64((IntPtr)addr); } catch { return 0; }
        }

        private static string UndoProbeNullable(long raw)
        {
            bool has = (raw & 0xFF) != 0;
            int val = (int)((raw >> 32) & 0xFFFFFFFF);
            return has ? val.ToString() : "null";
        }

        private static string UndoProbeCStr(long ptr, int max)
        {
            try
            {
                if (ptr == 0) return "-";
                var sb = new StringBuilder();
                for (int i = 0; i < max; i++)
                {
                    byte c = Marshal.ReadByte((IntPtr)(ptr + i));
                    if (c == 0) break;
                    sb.Append((char)c);
                }
                return sb.ToString();
            }
            catch { return "?"; }
        }

        // Il2CppClass_1: image@0, gc_desc@8, const char* name@0x10 (ASCII)
        private static string UndoProbeClsName(long objPtr)
        {
            try
            {
                if (objPtr == 0) return "-";
                long klass = UndoProbeI64(objPtr);
                if (klass == 0) return "?";
                long namePtr = UndoProbeI64(klass + 0x10);
                return UndoProbeCStr(namePtr, 64);
            }
            catch { return "?"; }
        }

        private static long UndoProbeRhFromContainer(object container)
        {
            if (container == null) return 0;
            try
            {
                Type ht = GameBridge.T("RoomEditCommandHistory");
                if (ht != null)
                {
                    object rh = DiResolve(container, ht);
                    if (rh != null) { long p = GameBridge.PtrOf(rh); if (p != 0) { _undoProbeRhKeep = rh; return UndoProbeI64(p + 0x10) != 0 ? p : 0; } }
                }
            }
            catch { }
            try
            {
                string[] names = { "IRoomEditSceneHandler", "RoomEditSceneSequence" };
                for (int i = 0; i < names.Length; i++)
                {
                    Type st = GameBridge.T(names[i]);
                    if (st == null) continue;
                    object seq = DiResolve(container, st);
                    if (seq == null) continue;
                    long sp = GameBridge.PtrOf(seq);
                    if (sp == 0) continue;
                    long p = UndoProbeI64(sp + 0xF8);
                    if (p != 0) { _undoProbeRhKeep = seq; return p; }
                }
            }
            catch { }
            return 0;
        }

        private static long UndoProbeFindRh()
        {
            long p = UndoProbeRhFromContainer(_container);
            if (p != 0) return p;
            try
            {
                var ctxs = FindAllOf("SceneContext");
                for (int i = 0; ctxs != null && i < ctxs.Length; i++)
                {
                    object o = null; try { o = ctxs[i]; } catch { continue; }
                    if (o == null) continue;
                    object cont = null;
                    try { cont = ReadPtrField(o, 0xA8, "DiContainer"); } catch { }
                    if (cont == null) { try { cont = ReadObjProp(o, "Container", "_container"); } catch { } }
                    if (cont == null) continue;
                    p = UndoProbeRhFromContainer(cont);
                    if (p != 0) return p;
                }
            }
            catch { }
            return 0;
        }

        private static void UndoProbeTick(DateTime now)
        {
            if (_undoProbeEnd == DateTime.MinValue) return;
            if (now > _undoProbeEnd)
            {
                bool stuckNow = _undoGateSaved && _undoProbeLastR == _undoGateRaw && _effectN == _undoGateEffectN;
                GameBridge.Log("undo_probe end n=" + _undoProbeN + " rIdx=" + UndoProbeNullable(_undoProbeLastR) +
                    " aIdx=" + UndoProbeNullable(_undoProbeLastA) +
                    " stuck=" + (stuckNow ? 1 : 0));
                _undoProbeEnd = DateTime.MinValue;
                return;
            }
            if (now < _undoProbeNextAt) return;
            _undoProbeNextAt = now.AddMilliseconds(250);
            _undoProbeN++;
            try
            {
                long prh = _undoProbeRh;
                if (prh == 0) { prh = UndoProbeFindRh(); if (prh != 0) _undoProbeRh = prh; }
                if (prh == 0) { GameBridge.Log("undo_probe n=" + _undoProbeN + " rh=0"); return; }
                long rIdxRaw = UndoProbeI64(prh + 0x18);     // RoomEditCommandHistory._currentUndoIndex (Nullable<int>)
                long pData = UndoProbeI64(prh + 0x20);       // _roomEditCommandDataHistory (List<RoomEditCommandData>)
                long pChg = UndoProbeI64(prh + 0x28);        // _changeRoomEditCommandDataList
                long pAh = UndoProbeI64(prh + 0x10);         // _asyncCommandHistory (AsyncCommandHistory)
                long aIdxRaw = 0, pCmd = 0, pAChg = 0;
                if (pAh != 0)
                {
                    aIdxRaw = UndoProbeI64(pAh + 0x18);      // AsyncCommandHistory._currentUndoIndex
                    pCmd = UndoProbeI64(pAh + 0x10);         // _roomEditCommandHistory (List<AsyncCommand>)
                    pAChg = UndoProbeI64(pAh + 0x20);        // _changeRoomEditCommandList
                }
                long top = 0, topDel = 0, topDelM = 0, topDelT = 0;
                if (pCmd != 0)
                {
                    long cnt = UndoProbeCount(pCmd);
                    bool has = (aIdxRaw & 0xFF) != 0;
                    int idx = (int)((aIdxRaw >> 32) & 0xFFFFFFFF);
                    if (has && idx >= 0 && idx < cnt)
                    {
                        long items = UndoProbeI64(pCmd + 0x10);
                        if (items != 0) top = UndoProbeI64(items + 0x20 + idx * 8);
                        if (top != 0)
                        {
                            topDel = UndoProbeI64(top + 0x18);
                            if (topDel != 0) { topDelM = UndoProbeI64(topDel + 0x10); topDelT = UndoProbeI64(topDel + 0x20); }
                        }
                    }
                }
                _undoProbeLastR = rIdxRaw;
                _undoProbeLastA = aIdxRaw;
                if (_undoProbeN == 1 || _undoProbeN == 5)
                {
                    try
                    {
                        long dataItems = pData != 0 ? UndoProbeI64(pData + 0x10) : 0;
                        bool rhas = (rIdxRaw & 0xFF) != 0;
                        int rv = (int)((rIdxRaw >> 32) & 0xFFFFFFFF);
                        long ent = 0;
                        if (dataItems != 0 && rhas && rv >= 0 && rv < UndoProbeCount(pData)) ent = UndoProbeI64(dataItems + 0x20 + rv * 8);
                        int kind = ent == 0 ? -1 : Marshal.ReadInt32((IntPtr)(ent + 0x18));
                        int put = ent == 0 ? -1 : Marshal.ReadInt32((IntPtr)(ent + 0x1C));
                        string topCls = top != 0 ? UndoProbeClsName(top) : "-";
                        string dtCls = topDelT != 0 ? UndoProbeClsName(topDelT) : "-";
                        string w = "";
                        if (topDelT != 0) for (int wi = 0; wi < 8; wi++) w += " w" + (wi + 1) + "=0x" + UndoProbeI64(topDelT + 0x10 + wi * 8).ToString("x");
                        GameBridge.Log("undo_probe detail n=" + _undoProbeN + " topKind=" + kind + " topPut=" + put +
                            " topCls=" + topCls + " dtCls=" + dtCls + w);
                    }
                    catch { }
                }
                GameBridge.Log("undo_probe n=" + _undoProbeN +
                    " ms=" + (int)Math.Max(0, (now - _undoProbeStartAt).TotalMilliseconds) +
                    " rh=0x" + prh.ToString("x") +
                    " rIdx=" + UndoProbeNullable(rIdxRaw) + " rData=" + UndoProbeCount(pData) + " rChg=" + UndoProbeCount(pChg) +
                    " ah=0x" + pAh.ToString("x") +
                    " aIdx=" + UndoProbeNullable(aIdxRaw) + " aCmd=" + UndoProbeCount(pCmd) + " aChg=" + UndoProbeCount(pAChg) +
                    " top=0x" + top.ToString("x") + " del=0x" + topDel.ToString("x") +
                    " dm=0x" + topDelM.ToString("x") + " dt=0x" + topDelT.ToString("x"));
            }
            catch (Exception e) { GameBridge.Log("undo_probe err=" + e.GetType().Name); }
        }

        public static void ArmSync()
        {
            try { CommandPatch.ResetSeen(); } catch { }
            try { OnRecvStart(); } catch { }
            GameBridge.Log("v2_arm ok=1 role=" + (IsGuest ? "guest" : "host") + " token=" + Token4 + " peer=" + (_peerToken ?? "0"));
        }

        // If the edit scene is already gone, every il2cpp proxy we cached from it (URD, DI services, RoomObjectInfo)
        // points at destroyed / possibly recycled native objects. Drop them so the next scene resolves fresh ones.
        private static void DropDeadSceneRefsIfUnloaded()
        {
            try
            {
                if (GameBridge.IsEditSceneLoaded()) return;
                HostUrd = null;
                _engineUrd = null;
                ClearSceneApiCache();
            }
            catch { }
        }

        public static void SessionReset()
        {
            DropDeadSceneRefsIfUnloaded();
            ResetIconState();
            ResetEngineState("session_reset");
        }

        public static void OnRecvStart()
        {
            ResetEpochs();
        }

        public static void OnLinkEnd()
        {
            ResetEpochs();
            ResetIconState();
            DropDeadSceneRefsIfUnloaded();
            ResetEngineState("link_end");
        }

        public static void ResetEpochs()
        {
            _chunks.Reset();
            try { foreach (var kv in _chunkByFrom) kv.Value.Reset(); _chunkByFrom.Clear(); } catch { }
            try { _inbox.Clear(); } catch { }
            try { _txFrames.Clear(); } catch { }
            try { _txSnap.Clear(); } catch { }
            try { _txIcon.Clear(); } catch { }
            _nextLowFrameAt = DateTime.MinValue;
            _helloTries = 0;
            _sentIconHash = "";
            GameBridge.Log("epochs_reset keep_peer=" + PeerToken4 + " v2=1");
        }


        private static readonly Queue<string> _inbox = new Queue<string>();

        public static void SetPeerToken(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return;
            string nt = tok.Trim();
            if (nt != _peerToken) { _peerToken = nt; }
            try
            {
                if (IsGuest && nt != _token)
                {
                    _token = nt;
                    GameBridge.Log("tok_adopt own=" + Token4 + " via=guest");
                }
            }
            catch { }
        }

        private static void ResetEngineState(string why)
        {
            if (why == "edit_scene_lost" || why == "session_reset") ClearHostRemoteDirty(why);
            _engineInit = false;
            _engineUrd = null;
            _engineListObj = null;
            _listDriftObj = null;
            _listDriftSince = DateTime.MinValue;
            _host = null;
            _guest = null;
            _epoch = "";
            _hostEpoch = "";
            _snapReceived = false;
            _rp2SnapReady = false;
            _helloSeen = false;
            _helloSeenBy.Clear();
            _lastSnapAtBy.Clear();
            _peerAckRev.Clear();
            _resyncReplyAt.Clear();
            _peerAckLast.Clear();
            _peerAckStall.Clear();
            _lastPatchResendAt = DateTime.MinValue;
            _lastRevAckAt = DateTime.MinValue;
            _lastTimerSnapAt = DateTime.MinValue;
            _timerSnaps = 0;
            _rendered.Clear();
            _pendingCreates.Clear();
            _restoreTries.Clear();
            _pendingAttach.Clear();
            _pendingAttachAt.Clear();
            _appliedCustom.Clear();
            _customCache.Clear();
            _customInSync.Clear();
            _customPending.Clear();
            _customTarget.Clear();
            _customRetryAt.Clear();
            _adoptLogAt.Clear();
            _tombstones.Clear();
            _recentLocalDel.Clear();
            _createdByUs.Clear();
            _preInitDeletes.Clear();
            _addWaitLogged.Clear();
            _deferredDestroy.Clear();
            Rebuilding = false;
            _localNewSeenAt.Clear();
            _localNewKey.Clear();
            _gameRestoredAt.Clear();
            _localSubmitted.Clear();
            _localUpdAt.Clear();
            _guestDialogAt = DateTime.MinValue;
            try
            {
                if (_heldOps.Count > 0)
                {
                    GameBridge.Log("v2_hold_drop n=" + _heldOps.Count + " reason=" + (why ?? "-"));
                    _heldOps.Clear();
                }
            }
            catch { _heldOps.Clear(); }
            _missingSince.Clear();
            _opLastSent.Clear();
            _opTries.Clear();
            _lastOpTimeoutResyncAt = DateTime.MinValue;
            _watchCur.Clear();
            _watchCurList.Clear();
            _watchSeen.Clear();
            _watchNewSet.Clear();
            _pendingLocalAddAt.Clear();
            _rotWatch.Clear();
            _rotNextCheckAt = DateTime.MinValue;
            _chunks.Reset();
            try { foreach (var kv in _chunkByFrom) kv.Value.Reset(); _chunkByFrom.Clear(); } catch { }
            _inbox.Clear();
            _txFrames.Clear();
            _txSnap.Clear();
            _txIcon.Clear();
            _nextLowFrameAt = DateTime.MinValue;
            _lastTimerSnapAt = DateTime.MinValue;
            _helloTries = 0;
            _addHoldLogged = false;
            _lastSyncCheckAt = DateTime.MinValue;
            _lastResyncReqAt = DateTime.MinValue;
            InvalidateEditApiCache();
            _applying = false;
            if (why != "quiet") GameBridge.Log("v2_engine_reset why=" + (why ?? "-"));
        }

        public static void NoteTickMs(double ms)
        {
            if (DateTime.UtcNow < _tickStatAt) return;
            _tickStatAt = DateTime.UtcNow.AddSeconds(10);
            try
            {
                RoomDocument d = Doc;
                GameBridge.Log("v2_stat tick_ms=" + ms.ToString("0.00") + " role=" + (IsGuest ? "guest" : "host") +
                    " rev=" + (d == null ? -1 : d.Rev) + " doc=" + (d == null ? -1 : d.Count) +
                    " rendered=" + _rendered.Count + " pending_create=" + _pendingCreates.Count +
                    " pending_attach=" + _pendingAttach.Count + " hosturd=" + HostUrdCount() +
                    " guest=" + (IsGuest ? "1" : "0") + " undo=0 redo=0");
            }
            catch { }
        }

        public static void CtorProbe() { GameBridge.Log("v2_build=" + BuildSha8 + " proto=" + Protocol.Version + " engine=coredoc rel=d328"); }
        public static void DumpZoneListOnce() { }
        public static void PurgeClones() { }
        public static void NoteUnknownPrefix() { NoteUnknownPrefix(null); }
        private static DateTime _prefixAt = DateTime.MinValue;
        public static void NoteUnknownPrefix(string head)
        {
            if (DateTime.UtcNow < _prefixAt) return;
            _prefixAt = DateTime.UtcNow.AddSeconds(2);
            GameBridge.Log("v2_drop unknown head=" + Trunc(head, 64));
        }
        public static bool Suppressed(string op, string id) { return false; }
        public static void OnRt2Custom(string id, string payload) { GameBridge.Log("v2_ignore_rt2c id=" + (id ?? "-")); }
        public static void OnRt2Digest(string line) { }
        public static void OnRt2Query(string line) { }
        public static void OnRt2Mismatch(string line) { }
        public static void OnRt2State(string line) { }
        public static void OnRt2CustomReq(string line) { }
        public static void OnRt2Received(string line, string from) { NoteUnknownPrefix(line); }

        public static void SendDelNow(string id) { SendDelNow(id, "event"); }
        public static void SendDelNow(string id, string via) { SubmitLocalDelete(id, via ?? "hook"); }

        public static void QueueAddEvent(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (!SessionGate.Active) return;
            if (_pendingCreates.ContainsKey(id)) { GameBridge.Log("v2_add_skip id=" + id + " reason=remote_create"); return; }
            _pendingLocalAddAt[id] = DateTime.UtcNow;
            GameBridge.Log("v2_add_queue id=" + id);
        }


        // ReloadRoomViaLoader copied from old proven implementation (used only by P20 fallback paths).
        public static bool ReloadRoomViaLoader(out string err)
        {
            err = null;
            try
            {
                object container = FindDiContainer();
                object seq = null; bool seqOk = false;
                try { Type st = GameBridge.T("RoomSceneSequence"); if (container != null && st != null) { seq = DiResolve(container, st); seqOk = seq != null; } } catch { }
                GameBridge.Log("route=loader step=resolve seq=" + (seqOk ? 1 : 0));
                object channel = null; bool chanOk = false;
                try
                {
                    if (seq != null)
                    {
                        FieldInfo cf = null;
                        foreach (FieldInfo fi in seq.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            string fn = fi.Name ?? "";
                            if (fn.IndexOf("ResetRoomRequestChannelWriter", StringComparison.OrdinalIgnoreCase) >= 0) { cf = fi; break; }
                        }
                        if (cf != null)
                        {
                            try { channel = cf.GetValue(seq); } catch { }
                            if (channel == null)
                            {
                                try
                                {
                                    IntPtr cp = PtrOf(seq);
                                    IntPtr fp = cp == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(cp, 0xB0);
                                    if (fp != IntPtr.Zero) { try { channel = Activator.CreateInstance(cf.FieldType, new object[] { fp }); } catch { } }
                                }
                                catch { }
                            }
                        }
                        if (channel == null && cf == null)
                        {
                            try
                            {
                                Type cwOpen = GameBridge.T("ChannelWriter`1");
                                Type rst = GameBridge.T("ResetRoomRequest");
                                if (cwOpen != null && rst != null)
                                {
                                    Type cw = cwOpen.MakeGenericType(rst);
                                    IntPtr cp = PtrOf(seq);
                                    IntPtr fp = cp == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(cp, 0xB0);
                                    if (fp != IntPtr.Zero) channel = Activator.CreateInstance(cw, new object[] { fp });
                                }
                            }
                            catch { }
                        }
                        chanOk = channel != null;
                    }
                }
                catch { }
                object loader = null;
                try
                {
                    Type lt = GameBridge.T("IRoomSceneLoader");
                    if (lt != null)
                    {
                        loader = GameBridge.Resolve(lt);
                        if (loader == null && container != null) loader = DiResolve(container, lt);
                    }
                    if (loader == null)
                    {
                        Type lt2 = GameBridge.T("RoomSceneLoader");
                        if (lt2 != null)
                        {
                            loader = GameBridge.Resolve(lt2);
                            if (loader == null && container != null) loader = DiResolve(container, lt2);
                        }
                    }
                }
                catch { }
                if (loader == null) { err = "loader_null"; return false; }
                MethodInfo m = null;
                foreach (MethodInfo mi in loader.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (mi.Name.IndexOf("LoadSceneAsync", StringComparison.Ordinal) < 0) continue;
                    if (mi.GetParameters().Length >= 2) { m = mi; break; }
                }
                if (m == null) { err = "method_missing"; return false; }
                var ps = m.GetParameters();
                object[] args = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                {
                    Type pt = ps[i].ParameterType;
                    if (pt.Name.IndexOf("Channel", StringComparison.Ordinal) >= 0 || pt.Name.IndexOf("ResetRoomRequest", StringComparison.Ordinal) >= 0) args[i] = channel;
                    else if (pt == typeof(bool)) args[i] = false;
                    else if (pt == typeof(Il2CppSystem.Threading.CancellationToken)) args[i] = Il2CppSystem.Threading.CancellationToken.None;
                    else if (pt.IsValueType) { try { args[i] = Activator.CreateInstance(pt); } catch { args[i] = null; } }
                    else if (pt.Namespace != null && pt.Namespace.StartsWith("Il2Cpp") && pt.BaseType != null && pt.BaseType.Name == "ValueType")
                    { try { args[i] = Activator.CreateInstance(pt); } catch { args[i] = null; } }
                    else args[i] = null;
                }
                try
                {
                    m.Invoke(loader, args);
                    GameBridge.Log("loader_call ok=1 chan=" + (chanOk ? 1 : 0));
                    return true;
                }
                catch (Exception e) { err = e.GetType().Name; GameBridge.Log("loader_call ok=0 err=" + err); return false; }
            }
            catch (Exception e) { err = e.GetType().Name; return false; }
        }

        // ---------------- document init / records ----------------
        private static string StructKey(PlacementRecord r)
        {
            if (r == null) return "";
            return r.ItemId + "|" + (r.ParentId ?? "") + "|" + (r.ZoneId ?? "") + "|" +
                   PlacementRecord.Fmt(r.X) + "," + PlacementRecord.Fmt(r.Y) + "," + PlacementRecord.Fmt(r.Z) + "|" +
                   PlacementRecord.Fmt(r.Rot) + "|" + PlacementRecord.FmtOpt(r.VOff) + "|" +
                   PlacementRecord.FmtOpt(r.Scale) + "|" + PlacementRecord.FmtOpt(r.RotSpeed);
        }

        // d306: allocation-free equivalent of StructKey(a) == StructKey(b) (Fmt = G9 round-trip of NormF).
        private static bool FmtEq(float a, float b)
        {
            return PlacementRecord.NormF(a) == PlacementRecord.NormF(b);
        }

        private static bool FmtOptEq(float? a, float? b)
        {
            bool ah = a.HasValue && !float.IsNaN(a.Value) && !float.IsInfinity(a.Value);
            bool bh = b.HasValue && !float.IsNaN(b.Value) && !float.IsInfinity(b.Value);
            if (ah != bh) return false;
            return !ah || FmtEq(a.Value, b.Value);
        }

        private static bool StructKeyEquals(PlacementRecord a, PlacementRecord b)
        {
            if (a == null || b == null) return a == b;
            if (a.ItemId != b.ItemId) return false;
            if (!string.Equals(a.ParentId ?? "", b.ParentId ?? "", StringComparison.Ordinal)) return false;
            if (!string.Equals(a.ZoneId ?? "", b.ZoneId ?? "", StringComparison.Ordinal)) return false;
            if (!FmtEq(a.X, b.X) || !FmtEq(a.Y, b.Y) || !FmtEq(a.Z, b.Z) || !FmtEq(a.Rot, b.Rot)) return false;
            return FmtOptEq(a.VOff, b.VOff) && FmtOptEq(a.Scale, b.Scale) && FmtOptEq(a.RotSpeed, b.RotSpeed);
        }

        private static string HashPayload(string payload)
        {
            if (string.IsNullOrEmpty(payload)) return "-";
            return RoomDocument.Fnv1a64Hex(payload).Substring(0, 12);
        }

        private static string SanitizeRef(string s) { return PlacementRecord.SanitizeRef(s); }

        private static PlacementRecord ReadUrdRecord(object pl, bool withCustom)
        {
            try
            {
                if (pl == null) return null;
                string rawId = IdOr(pl);
                string id = PlacementRecord.SanitizeId(rawId);
                if (id.Length == 0) return null;
                var r = new PlacementRecord { Id = id };
                int item = 0; int.TryParse(StrId(GameBridge.Prop(pl, "RoomItemId")) ?? "", out item);
                r.ItemId = item;
                r.ParentId = SanitizeRef(StrId(GameBridge.Prop(pl, "ParentRoomItemPlacementId")) ?? "");
                r.ZoneId = SanitizeRef(StrId(GameBridge.Prop(pl, "RoomPlaceZoneId")) ?? "");
                float x, y, z;
                if (!ReadPos(pl, out x, out y, out z)) return null;
                r.X = PlacementRecord.NormF(x); r.Y = PlacementRecord.NormF(y); r.Z = PlacementRecord.NormF(z);
                float rot = 0f; try { rot = Convert.ToSingle(GameBridge.Prop(pl, "PlacedRotation")); } catch { }
                r.Rot = PlacementRecord.NormDeg(rot);
                r.VOff = ReadNullableF(pl, "VerticalOffset");
                r.Scale = ReadNullableF(pl, "Scale");
                r.RotSpeed = ReadNullableF(pl, "RotationSpeed");
                if (withCustom)
                {
                    string cp = CustomPayloadOf(id);
                    r.CustomPayload = cp;
                    r.CustomHash = HashPayload(cp);
                }
                else
                {
                    string cp = "";
                    if (_customCache.TryGetValue(id, out cp)) { r.CustomPayload = cp; r.CustomHash = HashPayload(cp); }
                    else
                    {
                        PlacementRecord dr = Doc == null ? null : Doc.Get(id);
                        if (dr != null) { r.CustomPayload = dr.CustomPayload ?? ""; r.CustomHash = dr.CustomHash ?? "-"; }
                        else r.CustomHash = "-";
                    }
                }
                return r;
            }
            catch { return null; }
        }

        private static RoomDocument BuildDocumentFromUrd()
        {
            var doc = new RoomDocument();
            object list = UrdList();
            int n = CountList(list);
            var snap = new Snapshot();
            _customCache.Clear();
            var byId = new Dictionary<string, PlacementRecord>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            for (int i = 0; i < n; i++)
            {
                object pl = ListItem(list, i);
                PlacementRecord r = ReadUrdRecord(pl, true);
                if (r == null) continue;
                // first occurrence is authoritative: game ApplyToUserRoomItem (FindIndex->set_Item) and
                // PlacedRoomItemDeleter.Delete (Find->Remove) both operate on the first matching entry
                if (byId.ContainsKey(r.Id)) continue;
                _customCache[r.Id] = r.CustomPayload ?? "";
                order.Add(r.Id);
                byId[r.Id] = r;
            }
            for (int i = 0; i < order.Count; i++) snap.Records.Add(byId[order[i]]);
            snap.Rev = 0;
            snap.Hash = RoomDocument.ComputeHash(snap.Records);
            doc.LoadSnapshot(snap);
            doc.SetRev(0);
            return doc;
        }

        private static bool WriteRecordToData(object pl, PlacementRecord r, bool identity)
        {
            if (pl == null || r == null) return false;
            bool ok = true;
            try { if (!SetNullableVector3(pl, "PlacedPosition", r.X, r.Y, r.Z)) ok = false; } catch { ok = false; }
            try { if (!GameBridge.SetProp(pl, "PlacedRotation", PlacementRecord.NormDeg(r.Rot))) ok = false; } catch { ok = false; }
            try { if (!SetNullableF(pl, "VerticalOffset", r.VOff)) ok = false; } catch { ok = false; }
            try { if (!SetNullableF(pl, "Scale", r.Scale)) ok = false; } catch { ok = false; }
            try { if (!SetNullableF(pl, "RotationSpeed", r.RotSpeed)) ok = false; } catch { ok = false; }
            try
            {
                if (string.IsNullOrEmpty(r.ZoneId) || r.ZoneId == "-")
                {
                    var zbf = pl.GetType().GetField("<RoomPlaceZoneId>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (zbf != null) { try { zbf.SetValue(pl, null); } catch { } }
                    else { try { GameBridge.SetProp(pl, "RoomPlaceZoneId", null); } catch { } }
                }
                else if (!SetIdField(pl, "RoomPlaceZoneId", r.ZoneId)) ok = false;
            }
            catch { ok = false; }
            try { if (!SetParentPlacementId(pl, r.ParentId)) ok = false; } catch { ok = false; }
            if (identity)
            {
                try { if (!SetIdField(pl, "RoomItemPlacementId", r.Id)) ok = false; } catch { ok = false; }
                try
                {
                    Type rit = GameBridge.T("RoomItemId");
                    if (rit != null)
                    {
                        object rid = Activator.CreateInstance(rit, new object[] { r.ItemId });
                        bool iok = GameBridge.SetProp(pl, "RoomItemId", rid);
                        if (!iok)
                        {
                            try
                            {
                                var bf = pl.GetType().GetField("<RoomItemId>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                                if (bf != null) { bf.SetValue(pl, rid); iok = true; }
                            }
                            catch { }
                        }
                        if (!iok) ok = false;
                    }
                }
                catch { ok = false; }
            }
            return ok;
        }

        // ---------------- engine init ----------------
        private static void EnsureEngine()
        {
            if (!SessionGate.Active) return;
            if (!GameBridge.IsEditSceneLoaded()) return;
            if (HostUrd == null) { try { HostUrdTick(); } catch { } }
            // Engine already initialized and still bound to the same URD: no need to re-run the live resolution
            // (reflection into the game's ObservableVariable) every frame. Re-check every 500ms; HostUrdTick also
            // re-checks every second. A changed HostUrd pointer or a replaced URD falls through immediately.
            if (_engineInit && HostUrd != null && SamePtr(HostUrd, _engineUrd) && DateTime.UtcNow < _liveRecheckAt) return;
            _liveRecheckAt = DateTime.UtcNow.AddMilliseconds(500);
            // live-authority: the edit scene mutates RoomSceneVariables.CurrentUserRoomData. If the bound object
            // differs (config / EnterRoom.CurrentFriendUrd can be a pre-scene copy), switch to the live one.
            try
            {
                string lvia;
                object live0 = ResolveLiveUrd(out lvia);
                if (live0 != null && (HostUrd == null || !SamePtr(HostUrd, live0)))
                {
                    GameBridge.Log("hosturd_prefer src=" + lvia + " old=" + Ptr6(HostUrd) + " new=" + Ptr6(live0));
                    HostUrd = live0;
                }
            }
            catch { }
            if (HostUrd == null) return;
            if (_engineInit && SamePtr(HostUrd, _engineUrd)) return;
            // Resolve the game edit factory via DI once the edit scene is loaded; this gives us the
            // placed-object dictionary reader, handler getter and restorer even before the first local add.
            if (_handlerGetter == null && _placedDict == null && DateTime.UtcNow >= _factoryTryAt)
            {
                _factoryTryAt = DateTime.UtcNow.AddMilliseconds(300);
                try
                {
                    object edDel, edRes; string edVia;
                    ResolveEditApi(out edDel, out edRes, out edVia);
                    if (_factory != null) CaptureFactory(_factory, "init");
                    if (_restorer == null && edRes != null) _restorer = edRes;
                    if (_handlerGetter == null)
                    {
                        // DI fallback: the game binds IPlacedRoomItemObjectHandlerGetter in its container
                        object cont = _container ?? FindDiContainer();
                        Type gt = GameBridge.T("IPlacedRoomItemObjectHandlerGetter");
                        if (cont != null && gt != null)
                        {
                            object g = DiResolve(cont, gt);
                            if (g != null)
                            {
                                _handlerGetterDi = g;
                                if (_handlerGetter == null) { _handlerGetter = g; GameBridge.Log("handler_getter via=di_fallback"); }
                            }
                        }
                    }
                }
                catch { }
            }
            if (_handlerGetter == null && _placedDict == null) return;

            var preAdds = new List<string>(_pendingLocalAddAt.Keys);
            var preDels = new List<string>(_preInitDeletes);
            ResetEngineState("quiet");
            object docUrd = UnwrapUrd(HostUrd);
            if (docUrd == null) return;
            RoomDocument doc = BuildDocumentFromUrd();
            _engineUrd = HostUrd;
            try { _engineListObj = GetItemList(HostUrd, "engine"); } catch { _engineListObj = null; }
            // refresh DI containers once per engine init so GameBridge.Resolve (custom applier, RoomObjectInfo
            // reader, legacy getters) sees the current scene's containers instead of the first-ever snapshot
            try { GameBridge.RefreshContainers(); } catch { }
            _clientId = "g" + RoomPreviewV2.Core.Ids.NewClientId();
            if (IsGuest)
            {
                _guest = new ClientSession(_clientId);
                var snap = SnapshotCodec.FromDocument(doc);
                _guest.ApplySnapshot(snap);
                _host = null;
                _snapReceived = false;
                _rp2SnapReady = true; // d324: doc already built from injected P3/RP2 room state
            }
            else
            {
                _host = new HostAuthority(doc, "host");
                _guest = null;
                _epoch = RoomPreviewV2.Core.Ids.NewClientId();
                _snapReceived = true; // host owns truth
                _rp2SnapReady = true;
            }
            // adopt all items currently in URD as already present in scene
            foreach (PlacementRecord r in doc.Records) _rendered[r.Id] = r.Clone();
            _engineInit = true;
            try { EnsureIconTx("engine_init", false); } catch { }
            _lastHelloAt = DateTime.MinValue;
            _lastTimerSnapAt = DateTime.MinValue;
            _watchSuppressUntil = DateTime.UtcNow.AddMilliseconds(1200);
            _watchAt = DateTime.UtcNow.AddMilliseconds(100);
            var stats = new StringBuilder();
            stats.Append("records=").Append(doc.Count).Append(" custom=").Append(_customCache.Count);
            GameBridge.Log("v2_engine_init role=" + (IsGuest ? "guest" : "host") + " client=" + _clientId +
                " rev=" + doc.Rev + " " + stats.ToString() + " getter=" + (_handlerGetter != null ? 1 : 0) + " dict=" + (_placedDict != null ? 1 : 0));
            try
            {
                object liveU = UnwrapUrd(GameBridge.GetCurrentUserRoomData(null, out _, out _));
                object frU = UnwrapUrd(EnterRoom.CurrentFriendUrd);
                GameBridge.Log("v2_urd_diag bound=" + Ptr6(HostUrd) + " list=" + Ptr6(_engineListObj) +
                    " live=" + Ptr6(liveU) + " live_same=" + (liveU != null && SamePtr(HostUrd, liveU) ? 1 : 0) +
                    " live_list=" + Ptr6(liveU == null ? null : GetItemList(liveU, "diag")) +
                    " live_n=" + (liveU == null ? "u" : CountList(GetItemList(liveU, "diag")).ToString()) +
                    " friend=" + Ptr6(frU) + " friend_same=" + (frU != null && SamePtr(HostUrd, frU) ? 1 : 0));
            }
            catch { }
            try { ReconcilePendingAttach("init"); } catch { }
            // edits issued between edit-scene load and engine init: flush them as ops now
            try
            {
                for (int i = 0; i < preAdds.Count; i++)
                {
                    PlacementRecord r = doc.Get(preAdds[i]);
                    if (r == null)
                    {
                        // placed before engine init: placement data may live only on the handler; let the
                        // pending-add pump read it from the captured getter
                        _pendingLocalAddAt[preAdds[i]] = DateTime.UtcNow;
                        continue;
                    }
                    GameBridge.Log("v2_preinit_add id=" + r.Id);
                    _localSubmitted[r.Id] = StructKey(r);
                    EmitLocal(OpKind.Add, r.Clone(), r.Id, "preinit_add");
                }
                for (int i = 0; i < preDels.Count; i++)
                {
                    GameBridge.Log("v2_preinit_del id=" + preDels[i]);
                    EmitLocal(OpKind.Delete, null, preDels[i], "preinit_del");
                }
            }
            catch { }
        }

        // ---------------- outbound / inbound RV2 ----------------
        private static void SendRv2(ProtocolMessage msg, ulong to = 0)
        {
            try
            {
                if (msg == null) return;
                if (!SnapP2P.HasPeer) return;
                List<string> frames = ChunkCodec.Encode(msg.Encode());
                string t = msg.Type ?? "";
                // d287/d314: SNAP/ICON are bulk (multi-frame) -> "latest only per target" queues, drip-fed in PumpTx.
                if (t == "SNAP")
                {
                    string skey = "S|" + to.ToString();
                    int old = ReplaceQueued(_txSnap, to, skey, frames);
                    if (old > 0) GameBridge.Log("v2_tx_drop type=SNAP replaced=" + old + " new=" + frames.Count + " to=" + (to == 0 ? "all" : SnapP2P.Hash8(to)));
                    return;
                }
                if (t == "ICON")
                {
                    // d314: key by target + who so icons from different guests (broadcast To=0) never replace each other
                    string ikey = "I|" + to.ToString() + "|" + msg.Get("who", "");
                    int old = ReplaceQueued(_txIcon, to, ikey, frames);
                    if (old > 0) GameBridge.Log("v2_tx_drop type=ICON replaced=" + old + " new=" + frames.Count + " to=" + (to == 0 ? "all" : SnapP2P.Hash8(to)) + " who=" + msg.Get("who", "-"));
                    return;
                }
                // d306: cap the control-frame queue so a stalled link cannot grow it without bound.
                const int TxFramesCap = 512;
                if (_txFrames.Count + frames.Count > TxFramesCap)
                {
                    int dropN = _txFrames.Count + frames.Count - TxFramesCap;
                    for (int i = 0; i < dropN && _txFrames.Count > 0; i++) _txFrames.Dequeue();
                    if (DateTime.UtcNow >= _txTrimLogAt)
                    {
                        _txTrimLogAt = DateTime.UtcNow.AddSeconds(2);
                        GameBridge.Log("v2_tx_trim type=" + msg.Type + " dropped=" + dropN + " cap=" + TxFramesCap);
                    }
                }
                string ckey = "C|" + (msg.Type ?? "") + "|" + to.ToString();
                for (int i = 0; i < frames.Count; i++) _txFrames.Enqueue(new TxFrame { To = to, Key = ckey, Text = frames[i] });
                if (frames.Count > 1) GameBridge.Log("v2_tx_frames type=" + msg.Type + " frames=" + frames.Count + " queued=" + _txFrames.Count + " to=" + (to == 0 ? "all" : SnapP2P.Hash8(to)));
            }
            catch { }
        }

        private static int ReplaceQueued(Queue<TxFrame> q, ulong to, string key, List<string> frames)
        {
            int old = 0;
            var keep = new List<TxFrame>();
            while (q.Count > 0)
            {
                TxFrame f = q.Dequeue();
                if (f.Key == key) old++; else keep.Add(f);
            }
            for (int i = 0; i < keep.Count; i++) q.Enqueue(keep[i]);
            for (int i = 0; i < frames.Count; i++) q.Enqueue(new TxFrame { To = to, Key = key, Text = frames[i] });
            return old;
        }

        private static void PumpTx()
        {
            try
            {
                // control frames first (small, latency sensitive)
                int n = 0;
                while (_txFrames.Count > 0 && n < 8)
                {
                    TxFrame f = _txFrames.Dequeue();
                    SnapP2P.SendRt(f.Text, f.To);
                    n++;
                }
                // d287: drip-feed bulk frames: at most one low-priority frame per LowFrameIntervalMs
                // (<= 25 frames/s -> SNAP 5 frames ~0.2s, ICON 20 frames ~0.8s). SNAP before ICON.
                DateTime now = DateTime.UtcNow;
                if (now >= _nextLowFrameAt && (_txSnap.Count > 0 || _txIcon.Count > 0))
                {
                    TxFrame f = _txSnap.Count > 0 ? _txSnap.Dequeue() : _txIcon.Dequeue();
                    SnapP2P.SendRt(f.Text, f.To);
                    _nextLowFrameAt = now.AddMilliseconds(LowFrameIntervalMs);
                }
            }
            catch { }
        }

        private static ChunkAssembler ChunksFor(string from)
        {
            string k = from ?? "";
            if (k.Length == 0) return _chunks;
            ChunkAssembler ca;
            if (!_chunkByFrom.TryGetValue(k, out ca))
            {
                if (_chunkByFrom.Count >= 8) return _chunks;
                ca = new ChunkAssembler(8);
                _chunkByFrom[k] = ca;
            }
            return ca;
        }

        private static ulong PeerOf(string from)
        {
            ulong id;
            return ulong.TryParse(from ?? "", out id) ? id : 0;
        }

        public static void OnRv2Packet(string frame, string from)
        {
            try
            {
                if (string.IsNullOrEmpty(frame)) return;
                string full;
                if (!ChunksFor(from).Feed(frame, out full)) return;
                if (string.IsNullOrEmpty(full)) return;
                ProtocolMessage m; string err;
                if (!ProtocolMessage.TryParse(full, out m, out err))
                {
                    GameBridge.Log("v2_parse_fail err=" + err + " head=" + Trunc(full, 60));
                    return;
                }
                HandleRv2(m, from);
            }
            catch (Exception e) { GameBridge.Log("v2_rx_ex err=" + e.GetType().Name); }
        }

        private static void HandleRv2(ProtocolMessage m, string from)
        {
            if (!SessionGate.Active) return;
            string t = m.Type;
            if (t == "ICON") { HandleIconMessage(m, from); return; }
            if (t == "ICONQ")
            {
                // d320: a peer reports it is missing our avatar (ICON lost on a stalled relay) -> send it to that peer.
                ulong rq = PeerOf(from);
                if (rq != 0) { try { SendLocalIconTo(rq, "req"); } catch { } }
                return;
            }
            if (!_engineInit) return;
            bool guest = IsGuest;
            if (t == "HELLO")
            {
                int v = m.GetInt("v", 0);
                string build = m.Get("build", "-");
                string name = m.Get("name", "-");
                ulong fromPeer = PeerOf(from);
                if (v != Protocol.Version) { GameBridge.Log("v2_hello_bad peer=" + name + " v=" + v); SendRv2(Protocol.Nack("version"), fromPeer); return; }
                if (build != BuildSha8) { GameBridge.Log("v2_hello_bad peer=" + name + " build=" + build + " self=" + BuildSha8); SendRv2(Protocol.Nack("build"), fromPeer); return; }
                GameBridge.Log("v2_hello_rx role=" + (guest ? "guest" : "host") + " peer=" + name + " client=" + m.Get("client", "-") + " build=" + build + " from=" + SnapP2P.Hash8(fromPeer));
                if (guest)
                {
                    // guest: tell the host our avatar (hash-deduped) and keep asking for a snapshot until one arrives
                    try { EnsureIconTx("hello", false); } catch { }
                    if (!_snapReceived && DateTime.UtcNow - _lastHelloAt > TimeSpan.FromMilliseconds(700)) SendHello();
                }
                else
                {
                    // d314: per-guest HELLO/snapshot state; one SNAP per guest per 6s (targeted), then our icon
                    // plus the icons of the other guests already stored on the host.
                    string who = from ?? "";
                    bool first = _helloSeenBy.Add(who);
                    _helloSeen = true;
                    _timerSnaps = 0;
                    DateTime lastAt;
                    double sinceMs = _lastSnapAtBy.TryGetValue(who, out lastAt) ? (DateTime.UtcNow - lastAt).TotalMilliseconds : 999999.0;
                    if (first || sinceMs > 6000.0)
                    {
                        SendSnapshot("hello", fromPeer);
                        try { SendLocalIconTo(fromPeer, "hello"); } catch { }
                        try { ReplayPeerIconsTo(fromPeer); } catch { }
                    }
                    else GameBridge.Log("v2_hello_nosnap since_ms=" + ((int)sinceMs).ToString() + " who=" + SnapP2P.Hash8(fromPeer));
                }
                return;
            }
            if (t == "NACK")
            {
                GameBridge.Log("v2_nack why=" + m.Get("why", "-"));
                return;
            }
            if (t == "SNAP")
            {
                if (!guest) return;
                Snapshot s; string e;
                if (!Protocol.TrySnapshot(m, out s, out e)) { GameBridge.Log("v2_snap_bad err=" + e); return; }
                bool forceSnap = (m.Get("mf", "") == "1") || (_forceSnapApply && DateTime.UtcNow <= _forceSnapUntil);
                {
                    // d326: a stale/duplicate SNAP must never roll the guest doc back. 23:47:22.780 PATCH rev=46 applied,
                    // then SNAP rev=45 arrived and reset rev to 45 -> gap rev=47 local=45 -> repeated SNAPs (v2_snap_ok 83x).
                    // d328: manual refresh (forceSnap: F9 RESYNC(-1) reply or host mf=1) bypasses both skips.
                    string snapEp0 = m.Get("ep", "");
                    bool sameEp0 = snapEp0.Length == 0 || _hostEpoch.Length == 0 || string.Equals(snapEp0, _hostEpoch, StringComparison.Ordinal);
                    int curRev0 = _guest.Rev;
                    if (sameEp0 && s.Rev < curRev0 && !forceSnap)
                    {
                        if (DateTime.UtcNow >= _logAt) { _logAt = DateTime.UtcNow.AddMilliseconds(200); GameBridge.Log("v2_snap_stale rev=" + s.Rev + " local=" + curRev0 + " ep=" + snapEp0); }
                        _snapReceived = true; _rp2SnapReady = true;
                        try { SendRevAck(true); } catch { }
                        return;
                    }
                    if (sameEp0 && s.Rev == curRev0 && !forceSnap && string.Equals(s.Hash ?? "", _guest.Document.ContentHash() ?? "", StringComparison.Ordinal))
                    {
                        _snapReceived = true; _rp2SnapReady = true;
                        try { SendRevAck(true); } catch { }
                        return;
                    }
                }
                if (!_guest.ApplySnapshot(s)) { GameBridge.Log("v2_snap_apply_fail"); return; }
                bool wasForceSnap = forceSnap;
                _forceSnapApply = false; _forceSnapUntil = DateTime.MinValue;
                string snapEp = m.Get("ep", "");
                if (_hostEpoch.Length > 0 && snapEp.Length > 0 && !string.Equals(snapEp, _hostEpoch, StringComparison.Ordinal))
                {
                }
                _hostEpoch = snapEp;
                _snapReceived = true;
                _rp2SnapReady = true;
                    _watchSuppressUntil = DateTime.UtcNow.AddMilliseconds(900);
                ReconcileFromDoc("snap");
                // re-arm any still-unconfirmed local ops so they are resent right after the snapshot
                try
                {
                    List<PlacementOp> pend = _guest.PendingOps();
                    for (int i = 0; i < pend.Count; i++)
                    {
                        _opTries[pend[i].Seq] = 1;
                        _opLastSent[pend[i].Seq] = DateTime.UtcNow.AddMilliseconds(-900);
                    }
                }
                catch { }
                GameBridge.Log("v2_snap_ok rev=" + _guest.Rev + " count=" + _guest.Document.Count + " hash=" + _guest.Document.ContentHash() + (wasForceSnap ? " force=1" : ""));
                try { SendRevAck(true); } catch { }
                return;
            }
            if (t == "OP")
            {
                if (guest) return;
                PlacementOp op; string e;
                if (!Protocol.TryOp(m, out op, out e)) { GameBridge.Log("v2_op_bad err=" + e); return; }
                if (string.IsNullOrEmpty(op.ClientId)) op.ClientId = "guest";
                AppliedOp a = _host.Apply(op);
                bool dedupeOld = a != null && a.Rev < _host.Rev;
                SendPatch(a);
                if (!dedupeOld)
                {
                    ApplyPatchToGame(a, "host_remote");
                    MarkHostRemoteDirty("op_" + OpKinds.ToWire(op.Kind));
                }
                if (DateTime.UtcNow >= _logAt)
                {
                    _logAt = DateTime.UtcNow.AddMilliseconds(200);
                    GameBridge.Log("v2_op_rx client=" + op.ClientId + " seq=" + op.Seq + " kind=" + OpKinds.ToWire(op.Kind) +
                        " id=" + op.Id + " rev=" + (a == null ? -1 : a.Rev) + " fixed=" + (a != null && a.ParentFixed ? 1 : 0) + " dedupe=" + (dedupeOld ? 1 : 0));
                }
                return;
            }
            if (t == "PATCH")
            {
                if (!guest) return;
                string pep = m.Get("ep", "");
                if (pep.Length > 0 && _hostEpoch.Length > 0 && pep != _hostEpoch)
                {
                    RequestResync("epoch " + pep + " != " + _hostEpoch);
                    return;
                }
                if (pep.Length > 0 && _hostEpoch.Length == 0) _hostEpoch = pep;
                AppliedOp a; string e;
                if (!Protocol.TryPatch(m, out a, out e)) { GameBridge.Log("v2_patch_bad err=" + e); return; }
                PatchOutcome o = _guest.OnPatch(a);
                if (o == PatchOutcome.Applied)
                {
                    ApplyPatchToGame(a, "guest");
                    if (DateTime.UtcNow >= _logAt)
                    {
                        _logAt = DateTime.UtcNow.AddMilliseconds(200);
                        GameBridge.Log("v2_patch_rx kind=" + OpKinds.ToWire(a.Kind) + " id=" + a.Id + " rev=" + a.Rev +
                            " origin=" + a.ClientId + " self=" + _clientId + " fixed=" + (a.ParentFixed ? 1 : 0) +
                            " cascade=" + (a.CascadeIds == null ? 0 : a.CascadeIds.Count));
                    }
                    try { SendRevAck(false); } catch { }
                }
                else if (o == PatchOutcome.Gap)
                {
                    RequestResync("gap rev=" + a.Rev + " local=" + _guest.Rev);
                }
                return;
            }
            if (t == "RESYNC")
            {
                if (guest) return;
                ulong fromPeer = PeerOf(from);
                int since = m.GetInt("rev", -1);
                string sep = m.Get("ep", "");
                if (sep.Length > 0 && _epoch.Length > 0 && sep != _epoch)
                {
                    SendSnapshot("epoch", fromPeer);
                    return;
                }
                if (since > _host.Rev)
                {
                    SendSnapshot("ahead", fromPeer);
                    return;
                }
                List<AppliedOp> patches = _host.PatchesSince(since);
                if (patches == null)
                {
                    GameBridge.Log("v2_resync since=" + since + " -> snap rev=" + _host.Rev + " to=" + SnapP2P.Hash8(fromPeer));
                    SendSnapshot("resync", fromPeer);
                }
                else if (patches.Count == 0)
                {
                    // up to date: answer with a tiny revision check so the client can confirm consistency
                    ProtocolMessage rv = new ProtocolMessage { Type = "REV" }
                        .Set("rev", _host.Rev.ToString(CultureInfo.InvariantCulture))
                        .Set("ep", _epoch ?? "");
                    SendRv2(rv, fromPeer);
                }
                else
                {
                    string rkey = from ?? "";
                    SetAckRev(rkey, since, true);
                    DateTime lastRep;
                    if (_resyncReplyAt.TryGetValue(rkey, out lastRep) && (DateTime.UtcNow - lastRep).TotalSeconds < 1.0)
                    {
                        // d323: duplicate RESYNCs arrive in bursts after a relay stall (5 in 3ms at 22:00:54.233);
                        // one reply per peer per second prevents 20-frame PATCH bursts into an already jammed link.
                        return;
                    }
                    _resyncReplyAt[rkey] = DateTime.UtcNow;
                    if (patches.Count > 8)
                    {
                        // d325: 32-patch cap repeated forever while the guest sat at a gap (host log 23:20:04..23:22:04 n=32+).
                        // A full SNAP realigns rev in one shot; pending guest ops survive ApplySnapshot.
                        SendSnapshot("resync_bulk", fromPeer);
                        GameBridge.Log("v2_resync since=" + since + " patches=" + patches.Count + " n=snap_bulk rev=" + _host.Rev + " to=" + SnapP2P.Hash8(fromPeer));
                    }
                    else
                    {
                        GameBridge.Log("v2_resync since=" + since + " patches=" + patches.Count + " rev=" + _host.Rev + " to=" + SnapP2P.Hash8(fromPeer));
                        for (int i = 0; i < patches.Count && i < 8; i++) SendPatchTo(patches[i], fromPeer);
                    }
                }
                return;
            }
            if (t == "REV")
            {
                int hrev = m.GetInt("rev", -1);
                string hep = m.Get("ep", "");
                if (!guest)
                {
                    // d323: guest reports its current rev. Host keeps per-peer ack rev and re-sends missing patches.
                    ulong fromPeer = PeerOf(from);
                    if (fromPeer == 0 || hrev < 0) return;
                    string akey = from ?? "";
                    SetAckRev(akey, hrev, true);
                    if (hep.Length > 0 && _epoch.Length > 0 && hep != _epoch)
                    {
                        SendSnapshot("rev_epoch", fromPeer);
                        return;
                    }
                    if (hrev < _host.Rev)
                    {
                        DateTime lastRep;
                        if (_resyncReplyAt.TryGetValue(akey, out lastRep) && (DateTime.UtcNow - lastRep).TotalSeconds < 1.0) return;
                        _resyncReplyAt[akey] = DateTime.UtcNow;
                        ResendPatchesTo(fromPeer, hrev, "rev");
                    }
                    else if (hrev > _host.Rev) SendSnapshot("rev_ahead", fromPeer);
                    return;
                }
                if (hrev == _guest.Rev && (hep.Length == 0 || hep == _hostEpoch)) return;
                GameBridge.Log("v2_rev_mismatch host=" + hrev + " local=" + _guest.Rev + " hep=" + hep + " kep=" + _hostEpoch);
                _lastResyncReqAt = DateTime.MinValue;
                RequestResync("rev_mismatch");
                return;
            }
            if (t == "PING") { SendRv2(Protocol.Pong(m.GetLong("t", 0)), PeerOf(from)); return; }
            if (t == "PONG") { return; }
            if (t == "BYE") { GameBridge.Log("v2_bye"); return; }
        }

        // ---------------- avatar icons (RV2 ICON) ----------------
        private static void ResetIconState()
        {
            _peerIcons.Clear();
            _sentIconHash = "";
        }

        private static void StorePeerIcon(string who, string hash, byte[] data, string why)
        {
            if (string.IsNullOrEmpty(who) || data == null || data.Length < 16) return;
            PeerIconEntry cur;
            if (_peerIcons.TryGetValue(who, out cur) && cur != null && cur.Hash == hash && cur.Bytes != null && cur.Bytes.Length == data.Length) return;
            _peerIcons[who] = new PeerIconEntry { Hash = hash ?? "", Bytes = data, At = DateTime.UtcNow };
            if (_peerIcons.Count > 8)
            {
                string oldest = null; DateTime at = DateTime.MaxValue;
                foreach (var kv in _peerIcons) if (kv.Value != null && kv.Value.At < at) { at = kv.Value.At; oldest = kv.Key; }
                if (oldest != null) _peerIcons.Remove(oldest);
            }
            GameBridge.Log("icon_rx who=" + who + " bytes=" + data.Length + " h=" + (hash ?? "") + " why=" + why);
        }

        private static void RemovePeerIcon(string who, string why)
        {
            if (string.IsNullOrEmpty(who)) return;
            if (_peerIcons.Remove(who)) GameBridge.Log("icon_rm who=" + who + " why=" + (why ?? "-"));
        }

        // d291: host side peer-left cleanup (guest left the lobby / disconnected). Drop the peer avatar + the
        // "icon already sent" marker (so the next/rejoining guest gets our ICON again) and re-arm the host
        // handshake state for the next HELLO (fresh SNAP). Host doc/epoch stays untouched.
        public static void OnPeerLeft(string why = "lobby")
        {
            try
            {
                ResetIconState();
                if (!IsGuest)
                {
                    _helloSeen = false;
                            _lastTimerSnapAt = DateTime.MinValue;
                    _snapReceived = false;
                    _rp2SnapReady = false;
                    _timerSnaps = 0;
                    _helloTries = 0;
                    _helloSeenBy.Clear();
                    _lastSnapAtBy.Clear();
                    _peerAckRev.Clear();
                    _resyncReplyAt.Clear();
                    _peerAckLast.Clear();
                    _peerAckStall.Clear();
                }
                GameBridge.Log("v2_peer_left why=" + (why ?? "-"));
            }
            catch (Exception e) { try { GameBridge.Log("v2_peer_left err=" + e.GetType().Name); } catch { } }
        }

        // d314: host side single guest left while others stay. Drop only that peer's icon/hello state and tell
        // the remaining guests to remove its avatar (ICON with empty d + who).
        public static void OnPeerLeft(ulong peer, string why = "lobby")
        {
            try
            {
                string who = SnapP2P.Hash8(peer);
                string key = peer.ToString();
                _helloSeenBy.Remove(key);
                _lastSnapAtBy.Remove(key);
                _peerAckRev.Remove(key);
                _resyncReplyAt.Remove(key);
                _peerAckLast.Remove(key);
                _peerAckStall.Remove(key);
                try { _chunkByFrom.Remove(key); } catch { }
                _peerIcons.Remove(who);
                if (!IsGuest)
                {
                    ProtocolMessage rm = new ProtocolMessage { Type = "ICON" }.Set("d", "").Set("h", "").Set("who", who);
                    SendRv2(rm, 0);
                    if (_helloSeenBy.Count == 0)
                    {
                        _helloSeen = false;
                                    _lastTimerSnapAt = DateTime.MinValue;
                        _timerSnaps = 0;
                    }
                }
                GameBridge.Log("v2_peer_left why=" + (why ?? "-") + " who=" + who);
            }
            catch (Exception e) { try { GameBridge.Log("v2_peer_left err=" + e.GetType().Name); } catch { } }
        }

        private static string IconHash(byte[] data)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; data != null && i < data.Length; i++)
            {
                h ^= data[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        private static string B64uEncode(byte[] data)
        {
            if (data == null || data.Length == 0) return "";
            return Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        private static byte[] B64uDecode(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Replace('-', '+').Replace('_', '/');
            int rem = s.Length % 4;
            if (rem == 2) s += "==";
            else if (rem == 3) s += "=";
            else if (rem == 1) return null;
            return Convert.FromBase64String(s);
        }

        // True only when the sync peer is another Steam user (not self).
        // Hosting alone: BindP2P sets syncPeer = owner = self -> HasPeer is true but there is no real peer.
        public static bool HasRealPeer()
        {
            try
            {
                try { if (SnapP2P.PeerCount > 0) return true; } catch { }
                if (!SnapP2P.HasPeer) return false;
                ulong sp = SnapP2P.SyncPeer;
                if (sp == 0) return false;
                ulong self = ManagedSteam.SelfId();
                if (self != 0 && sp == self) return false;
                return true;
            }
            catch { return false; }
        }

        public static void EnsureIconTx(string why, bool force = false)
        {
            try
            {
                if (!SessionGate.Active || !HasRealPeer()) return;
                string hash, key;
                byte[] jpeg = AvatarIcons.TryGetLocalJpeg(out hash, out key);
                if (jpeg == null || jpeg.Length < 16 || string.IsNullOrEmpty(hash)) return;
                if (!force && _sentIconHash == hash) return;
                _sentIconHash = hash;
                ProtocolMessage msg = new ProtocolMessage { Type = "ICON" }
                    .Set("d", B64uEncode(jpeg))
                    .Set("h", hash)
                    .Set("who", SnapP2P.SelfHash8);
                SendRv2(msg);
                if (DateTime.UtcNow >= _iconLastLogAt)
                {
                    _iconLastLogAt = DateTime.UtcNow.AddMilliseconds(500);
                    GameBridge.Log("icon_tx why=" + why + " bytes=" + jpeg.Length + " h=" + hash + " key=" + Path.GetFileName(key ?? "-"));
                }
            }
            catch (Exception e) { try { GameBridge.Log("icon_tx_err " + e.GetType().Name); } catch { } }
        }

        // d314: host -> one guest (on its HELLO). The guest may have missed a broadcast icon before it joined.
        private static void SendLocalIconTo(ulong to, string why)
        {
            try
            {
                if (to == 0) return;
                string hash, key;
                byte[] jpeg = AvatarIcons.TryGetLocalJpeg(out hash, out key);
                if (jpeg == null || jpeg.Length < 16 || string.IsNullOrEmpty(hash)) return;
                ProtocolMessage msg = new ProtocolMessage { Type = "ICON" }
                    .Set("d", B64uEncode(jpeg))
                    .Set("h", hash)
                    .Set("who", SnapP2P.SelfHash8);
                SendRv2(msg, to);
                if (DateTime.UtcNow >= _iconLastLogAt)
                {
                    _iconLastLogAt = DateTime.UtcNow.AddMilliseconds(500);
                    GameBridge.Log("icon_tx why=" + why + " to=" + SnapP2P.Hash8(to) + " bytes=" + jpeg.Length + " h=" + hash);
                }
            }
            catch { }
        }

        // d314: host -> new guest: replay the icons of the other guests already in the room.
        private static void ReplayPeerIconsTo(ulong to)
        {
            try
            {
                if (to == 0 || _peerIcons.Count == 0) return;
                string selfH = SnapP2P.SelfHash8;
                var copy = new List<ProtocolMessage>();
                foreach (var kv in _peerIcons)
                {
                    PeerIconEntry e = kv.Value;
                    if (e == null || e.Bytes == null || string.IsNullOrEmpty(kv.Key)) continue;
                    if (string.Equals(kv.Key, selfH, StringComparison.Ordinal)) continue;
                    copy.Add(new ProtocolMessage { Type = "ICON" }.Set("d", B64uEncode(e.Bytes)).Set("h", e.Hash ?? "").Set("who", kv.Key));
                }
                for (int i = 0; i < copy.Count; i++) SendRv2(copy[i], to);
                if (copy.Count > 0) GameBridge.Log("icon_replay to=" + SnapP2P.Hash8(to) + " n=" + copy.Count);
            }
            catch { }
        }

        private static void HandleIconMessage(ProtocolMessage m, string from)
        {
            try
            {
                string selfH = SnapP2P.SelfHash8;
                string who = m.Get("who", "");
                if (string.IsNullOrEmpty(who))
                {
                    ulong fid = PeerOf(from);
                    if (fid != 0) who = SnapP2P.Hash8(fid);
                }
                if (string.IsNullOrEmpty(who)) return;
                if (string.Equals(who, selfH, StringComparison.Ordinal)) return; // own icon relayed back / ignore
                bool guest = IsGuest;
                string d = m.Get("d", "");
                if (string.IsNullOrEmpty(d))
                {
                    if (guest) RemovePeerIcon(who, "empty");
                    return;
                }
                byte[] data = null;
                try { data = B64uDecode(d); } catch { data = null; }
                if (data == null || data.Length < 16 || data.Length > 60000)
                {
                    GameBridge.Log("icon_rx_bad len=" + (data == null ? 0 : data.Length));
                    return;
                }
                string h = m.Get("h", "");
                if (string.IsNullOrEmpty(h)) h = IconHash(data);
                if (guest)
                {
                    StorePeerIcon(who, h, data, "rx");
                    return;
                }
                // host: a guest's icon -> store it and relay to all guests (the sender ignores who==self)
                PeerIconEntry cur;
                bool changed = !(_peerIcons.TryGetValue(who, out cur) && cur != null && cur.Hash == h && cur.Bytes != null && cur.Bytes.Length == data.Length);
                StorePeerIcon(who, h, data, "host_rx");
                if (changed)
                {
                    ProtocolMessage outm = new ProtocolMessage { Type = "ICON" }
                        .Set("d", B64uEncode(data))
                        .Set("h", h)
                        .Set("who", who);
                    SendRv2(outm, 0);
                }
            }
            catch (Exception e) { try { GameBridge.Log("icon_rx_err " + e.GetType().Name); } catch { } }
        }

        private static void SendPatch(AppliedOp a) { SendPatchTo(a, 0); }

        private static void SendPatchTo(AppliedOp a, ulong to)
        {
            if (a == null) return;
            ProtocolMessage pm = Protocol.Patch(a);
            pm.Set("ep", _epoch);
            SendRv2(pm, to);
        }

        // ---------------- d323: rev ack + periodic PATCH re-send ----------------

        private static int AckRevOf(string peerKey)
        {
            int r;
            if (!string.IsNullOrEmpty(peerKey) && _peerAckRev.TryGetValue(peerKey, out r)) return r;
            return 0;
        }

        private static void SetAckRev(string peerKey, int rev, bool allowLower)
        {
            try
            {
                if (string.IsNullOrEmpty(peerKey) || rev < 0) return;
                int cur;
                bool has = _peerAckRev.TryGetValue(peerKey, out cur);
                if (!has || allowLower || rev > cur) _peerAckRev[peerKey] = rev;
            }
            catch { }
        }

        private static void SendRevAck(bool force)
        {
            try
            {
                if (!IsGuest || _guest == null) return;
                DateTime now = DateTime.UtcNow;
                if (!force && (now - _lastRevAckAt).TotalMilliseconds < 250.0) return;
                _lastRevAckAt = now;
                ProtocolMessage rv = new ProtocolMessage { Type = "REV" }
                    .Set("rev", _guest.Rev.ToString(CultureInfo.InvariantCulture))
                    .Set("ep", _hostEpoch ?? "");
                SendRv2(rv);
            }
            catch { }
        }

        private static void ResendPatchesTo(ulong peer, int sinceRev, string why)
        {
            try
            {
                if (IsGuest || _host == null || peer == 0) return;
                int rev = _host.Rev;
                if (sinceRev < 0) sinceRev = 0;
                if (sinceRev >= rev) return;
                List<AppliedOp> patches = _host.PatchesSince(sinceRev);
                if (patches == null)
                {
                    SendSnapshot("resend_" + why, peer);
                    GameBridge.Log("v2_patch_resend to=" + SnapP2P.Hash8(peer) + " since=" + sinceRev + " rev=" + rev + " n=snap why=" + why);
                    return;
                }
                if (patches.Count == 0) return;
                if (patches.Count > 8)
                {
                    // d325: never truncate a large backlog at 32 patches (host log 22:00:04..22:02:04 n=32+ while ack stayed 14).
                    SendSnapshot("resend_bulk_" + why, peer);
                    GameBridge.Log("v2_patch_resend to=" + SnapP2P.Hash8(peer) + " since=" + sinceRev + " rev=" + rev + " n=snap_bulk why=" + why);
                    return;
                }
                int n = 0;
                for (int i = 0; i < patches.Count && i < 8; i++) { SendPatchTo(patches[i], peer); n++; }
                GameBridge.Log("v2_patch_resend to=" + SnapP2P.Hash8(peer) + " since=" + sinceRev + " rev=" + rev + " n=" + n + " why=" + why);
            }
            catch { }
        }

        private static void PumpPatchResend()
        {
            try
            {
                if (IsGuest || _host == null || !_helloSeen) return;
                DateTime now = DateTime.UtcNow;
                if (now < _lastPatchResendAt.AddMilliseconds(2500)) return;
                _lastPatchResendAt = now;
                int rev = _host.Rev;
                if (rev <= 0) return;
                ulong[] peers = SnapP2P.PeerSnapshot();
                if (peers == null || peers.Length == 0) return;
                for (int i = 0; i < peers.Length; i++)
                {
                    ulong p = peers[i];
                    if (p == 0) continue;
                    string key = p.ToString();
                    int ack = AckRevOf(key);
                    if (rev <= ack) { _peerAckStall[key] = 0; _peerAckLast[key] = ack; continue; }
                    int lastAck, stall;
                    if (_peerAckLast.TryGetValue(key, out lastAck) && lastAck == ack)
                    {
                        _peerAckStall.TryGetValue(key, out stall);
                        stall++;
                    }
                    else { stall = 0; lastAck = ack; }
                    _peerAckLast[key] = ack;
                    _peerAckStall[key] = stall;
                    if (stall >= 3)
                    {
                        // d325: ack unchanged for 3 consecutive pumps -> per-patch retries are not getting through;
                        // send one full SNAP to realign rev, then reset the stall counter.
                        _peerAckStall[key] = 0;
                        SendSnapshot("resend_stall", p);
                        GameBridge.Log("v2_patch_resend to=" + SnapP2P.Hash8(p) + " since=" + ack + " rev=" + rev + " n=snap_stall why=pump");
                        continue;
                    }
                    ResendPatchesTo(p, ack, "pump");
                }
            }
            catch { }
        }

        // d287: backoff for the guest's HELLO retries (was fixed 900ms -> 18 HELLOs in 16s on a slow link,
        // each answered by the host with a full SNAP + avatar => 176KB burst, d286 channel collapse).
        private static int HelloIntervalMs()
        {
            int t = _helloTries;
            if (t <= 1) return 900;
            if (t == 2) return 1500;
            if (t == 3) return 2500;
            return 4000;
        }

        private static void SendHello()
        {
            try
            {
                _lastHelloAt = DateTime.UtcNow;
                _helloTries++;
                SendRv2(Protocol.Hello(BuildSha8, _token, IsGuest ? _clientId : "host", "v2"));
            }
            catch { }
        }

        private static void SendSnapshot(string why, ulong to = 0)
        {
            try
            {
                if (IsGuest || _host == null) return;
                DateTime now = DateTime.UtcNow;
                string key = to != 0 ? to.ToString() : "*";
                DateTime last;
                if (_lastSnapAtBy.TryGetValue(key, out last) && now - last < TimeSpan.FromMilliseconds(300)) return;
                _lastSnapAtBy[key] = now;
                    Snapshot s = _host.BuildSnapshot();
                ProtocolMessage sm = Protocol.Snapshot(s);
                sm.Set("ep", _epoch);
                // d328: manual refresh SNAP carries mf=1 -> guests force-apply it (even same rev+hash) and reconcile.
                if (!string.IsNullOrEmpty(why) && why.StartsWith("manual", StringComparison.Ordinal)) sm.Set("mf", "1");
                SendRv2(sm, to);
                GameBridge.Log("v2_snap_tx why=" + why + " rev=" + s.Rev + " count=" + s.Records.Count + " hash=" + s.Hash + " ep=" + _epoch + (to != 0 ? " to=" + SnapP2P.Hash8(to) : ""));
            }
            catch { }
        }

        private static bool RequestResync(string why)
        {
            try
            {
                if (!IsGuest || _guest == null) return false;
                if (DateTime.UtcNow - _lastResyncReqAt < TimeSpan.FromMilliseconds(350)) return false;
                _lastResyncReqAt = DateTime.UtcNow;
                GameBridge.Log("v2_resync_req rev=" + _guest.Rev + " why=" + why + " ep=" + _hostEpoch);
                ProtocolMessage rm = Protocol.Resync(_guest.Rev);
                rm.Set("ep", _hostEpoch ?? "");
                SendRv2(rm);
                return true;
            }
            catch { return false; }
        }


        // ---------------- d328: manual refresh (F9) + auto storm fallback ----------------

        private static void ManualRefreshTick()
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                if (now < _manualKeyAt) return;
                var kb = UnityEngine.InputSystem.Keyboard.current;
                if (kb == null) return;
                bool f9 = false;
                try { f9 = kb.f9Key.wasPressedThisFrame; } catch { }
                if (!f9) return;
                _manualKeyAt = now.AddMilliseconds(800);
                RequestManualRefresh("hotkey_f9", false);
            }
            catch { }
        }

        private static void NoteLocalUpdBurst(DateTime now)
        {
            try
            {
                if (_updBurstStart == DateTime.MinValue || (now - _updBurstStart).TotalSeconds > 10.0) { _updBurstStart = now; _updBurstN = 0; }
                _updBurstN++;
                if (_updBurstN < 240) return;
                _updBurstN = 0; _updBurstStart = DateTime.MinValue;
                int pend = _guest != null ? _guest.PendingCount : 0;
                if (pend > 96 && (now - _lastAutoRefreshAt).TotalSeconds > 20.0)
                {
                    GameBridge.Log("v2_auto_refresh why=upd_storm n=240 pend=" + pend);
                    RequestManualRefresh("upd_storm", true);
                }
            }
            catch { }
        }

        private static void RequestManualRefresh(string why, bool auto)
        {
            try
            {
                if (!SessionGate.Active) { GameBridge.Log("v2_manual_refresh skip reason=inactive why=" + (why ?? "-")); return; }
                DateTime now = DateTime.UtcNow;
                if (auto)
                {
                    if ((now - _lastAutoRefreshAt).TotalSeconds < 15.0) return;
                    _lastAutoRefreshAt = now;
                }
                if (IsGuest)
                {
                    if (_guest == null) { GameBridge.Log("v2_manual_refresh skip reason=no_guest why=" + (why ?? "-")); return; }
                    int dropped = 0;
                    try { dropped = _guest.ClearPendingUpdates(); } catch { }
                    try
                    {
                        List<string> ks = new List<string>(_localSubmitted.Keys);
                        for (int i = 0; i < ks.Count; i++)
                        {
                            string v;
                            if (_localSubmitted.TryGetValue(ks[i], out v) && v != "<del>") _localSubmitted.Remove(ks[i]);
                        }
                    }
                    catch { }
                    _opLastSent.Clear();
                    _opTries.Clear();
                    _opPumpAt = DateTime.MinValue;
                    _lastOpTimeoutResyncAt = DateTime.MinValue;
                    _forceSnapApply = true;
                    _forceSnapUntil = now.AddSeconds(6.0);
                    // RESYNC with rev=-1: host.PatchesSince(-1) == null -> SendSnapshot("resync") = full live SNAP
                    ProtocolMessage rm = Protocol.Resync(-1);
                    rm.Set("ep", _hostEpoch ?? "");
                    SendRv2(rm);
                    GameBridge.Log("v2_manual_refresh role=guest why=" + (why ?? "-") + " auto=" + (auto ? 1 : 0) +
                        " dropped_upd=" + dropped + " rev=" + _guest.Rev + " force_snap=1");
                }
                else
                {
                    try
                    {
                        List<string> keys = new List<string>(_peerAckRev.Keys);
                        for (int i = 0; i < keys.Count; i++) _peerAckRev[keys[i]] = 0;
                        _peerAckStall.Clear();
                        _peerAckLast.Clear();
                        _lastPatchResendAt = DateTime.MinValue;
                    }
                    catch { }
                    SendSnapshot("manual_refresh", 0);
                    GameBridge.Log("v2_manual_refresh role=host why=" + (why ?? "-") + " auto=" + (auto ? 1 : 0) +
                        " rev=" + (_host != null ? _host.Rev : -1) + " broadcast_snap=1");
                }
            }
            catch (Exception e) { GameBridge.Log("v2_manual_refresh fail err=" + e.GetType().Name); }
        }

        private static void PumpHandshake()
        {
            try
            {
                if (!SnapP2P.HasPeer) return;
                if (IsGuest)
                {
                    // keep asking until a snapshot arrives, then stay quiet (RESYNC handles later gaps)
                    // d287: back off on retries (0.9s -> 1.5s -> 2.5s -> 4s cap)
                    if (!_snapReceived && (DateTime.UtcNow - _lastHelloAt).TotalMilliseconds > HelloIntervalMs()) SendHello();
                }
                else
                {
                    // before the guest announces itself, push a few snapshots (covers the case where the guest
                    // engine initialized but its HELLO arrived before ours); after HELLO this timer stops.
                    if (!_helloSeen && SnapP2P.PeerCount > 0 && _timerSnaps < 4 && (DateTime.UtcNow - _lastTimerSnapAt).TotalMilliseconds > 2500)
                    {
                        _timerSnaps++;
                        _lastTimerSnapAt = DateTime.UtcNow;
                        SendSnapshot("timer" + _timerSnaps);
                    }
                    try { PumpPatchResend(); } catch { }
                }
                try { PumpIconRequests(); } catch { }
            }
            catch { }
        }

        // d320: if a peer's avatar never arrived (ICON chunk set lost on relay), ask for it periodically.
        // Works both ways: host asks each guest missing from _peerIcons; guest asks the host.
        private static void PumpIconRequests()
        {
            try
            {
                if (!HasRealPeer()) return;
                DateTime now = DateTime.UtcNow;
                if (now < _iconReqAt) return;
                if (IsGuest)
                {
                    ulong hp = SnapP2P.SyncPeer;
                    if (hp == 0) return;
                    string hh = SnapP2P.Hash8(hp);
                    if (_peerIcons.ContainsKey(hh)) return;
                    _iconReqAt = now.AddSeconds(4);
                    SendRv2(new ProtocolMessage { Type = "ICONQ" }, hp);
                    if (now >= _iconReqLogAt) { _iconReqLogAt = now.AddSeconds(4); GameBridge.Log("icon_req to=" + hh); }
                }
                else
                {
                    ulong[] peers = SnapP2P.PeerSnapshot();
                    for (int i = 0; i < peers.Length; i++)
                    {
                        ulong p = peers[i];
                        if (p == 0) continue;
                        string ph = SnapP2P.Hash8(p);
                        if (_peerIcons.ContainsKey(ph)) continue;
                        _iconReqAt = now.AddSeconds(4);
                        SendRv2(new ProtocolMessage { Type = "ICONQ" }, p);
                        if (now >= _iconReqLogAt) { _iconReqLogAt = now.AddSeconds(4); GameBridge.Log("icon_req to=" + ph); }
                        break;
                    }
                }
            }
            catch { }
        }

        // ---------------- local op submit ----------------

        private static void EmitLocal(OpKind kind, PlacementRecord rec, string id, string why, bool bypassHold = false)
        {
            try
            {
                _effectN++;
                if (!_engineInit) return;
                if (!bypassHold && GuestOpsHold())
                {
                    if (_heldOps.Count < 64)
                        _heldOps.Add(new HeldOp { Kind = kind, Rec = rec == null ? null : rec.Clone(), Id = id, Why = why });
                    if (DateTime.UtcNow >= _holdBufLogAt)
                    {
                        _holdBufLogAt = DateTime.UtcNow.AddMilliseconds(300);
                        GameBridge.Log("v2_hold_buf op=" + OpKinds.ToWire(kind) + " id=" + (id ?? "-") + " n=" + _heldOps.Count + " why=guest_dialog");
                    }
                    return;
                }
                if (IsGuest)
                {
                    if (_guest == null) return;
                    PlacementOp op = kind == OpKind.Delete ? _guest.SubmitDelete(id) : (kind == OpKind.Add ? _guest.SubmitAdd(rec) : _guest.SubmitUpdate(rec));
                    if (op == null) return;
                    _opLastSent[op.Seq] = DateTime.UtcNow;
                    _opTries[op.Seq] = 1;
                    SendRv2(Protocol.Op(op));
                    GameBridge.Log("v2_op_tx kind=" + OpKinds.ToWire(kind) + " seq=" + op.Seq + " id=" + op.Id + " why=" + why);
                }
                else
                {
                    if (_host == null) return;
                    AppliedOp a = kind == OpKind.Delete ? _host.ApplyLocalDelete(id) :
                                  (kind == OpKind.Add ? _host.ApplyLocalAdd(rec) : _host.ApplyLocalUpdate(rec));
                    if (a == null) return;
                    SendPatch(a);
                    ApplyPatchToGame(a, "host_local");
                    GameBridge.Log("v2_host_op kind=" + OpKinds.ToWire(kind) + " id=" + a.Id + " rev=" + a.Rev + " fixed=" + (a.ParentFixed ? 1 : 0) + " why=" + why);
                }
            }
            catch (Exception e) { GameBridge.Log("v2_emit_ex err=" + e.GetType().Name); }
        }

        private static bool SubmitLocalDelete(string id, string why)
        {
            try
            {
                id = PlacementRecord.SanitizeId(id);
                if (id.Length == 0) return false;
                if (!_engineInit)
                {
                    if (SessionGate.Active) _preInitDeletes.Add(id);
                    return true;
                }
                string preMark;
                if (_localSubmitted.TryGetValue(id, out preMark) && preMark == "<del>") return false;
                // The game's UI delete fires two hooked commands (CreateDeleteCommand + PlacedRoomItemDeleter.Delete).
                // DeleteInGame clears the "<del>" marker synchronously right after the first op, so a 1s window is
                // needed to suppress the duplicate second Delete op/patch. Cleared when a live patch revives the id.
                DateTime rdAt;
                if (_recentLocalDel.TryGetValue(id, out rdAt))
                {
                    if ((DateTime.UtcNow - rdAt).TotalMilliseconds < 1000)
                    {
                        if (DateTime.UtcNow >= _watchGuardLogAt)
                        {
                            _watchGuardLogAt = DateTime.UtcNow.AddSeconds(2);
                            GameBridge.Log("v2_local_del_dup id=" + id + " why=" + (why ?? "-"));
                        }
                        return false;
                    }
                    _recentLocalDel.Remove(id);
                }
                if (_recentLocalDel.Count > 96)
                {
                    List<string> oldKeys = null;
                    DateTime cut = DateTime.UtcNow.AddSeconds(-5);
                    foreach (var kv in _recentLocalDel) if (kv.Value < cut) (oldKeys ?? (oldKeys = new List<string>())).Add(kv.Key);
                    if (oldKeys != null) for (int i = 0; i < oldKeys.Count; i++) _recentLocalDel.Remove(oldKeys[i]);
                }
                RoomDocument d = Doc;
                if (d == null) return false;
                PlacementRecord cur = d.Get(id);
                if (cur == null)
                {
                    // could be a just-added item whose Add op is still in flight (user deleted it quickly):
                    // sending Delete anyway is safe because host delete is idempotent and ordered after Add.
                    _localSubmitted[id] = "<del>";
                    _recentLocalDel[id] = DateTime.UtcNow;
                    GameBridge.Log("v2_local_del_early id=" + id + " why=" + (why ?? "-"));
                    EmitLocal(OpKind.Delete, null, id, why ?? "del_early");
                    _missingSince.Remove(id);
                    return true;
                }
                GameBridge.Log("v2_local_del id=" + id + " why=" + (why ?? "-"));
                _localSubmitted[id] = "<del>";
                _recentLocalDel[id] = DateTime.UtcNow;
                EmitLocal(OpKind.Delete, null, id, why ?? "del");
                _missingSince.Remove(id);
                return true;
            }
            catch { return false; }
        }

        // ---------------- pending local adds captured from command events + handler data ----------------
        private static PlacementRecord ReadLocalAddRecord(object data, string expectId)
        {
            try
            {
                if (data == null) return null;
                string raw = IdOr(data);
                if (string.IsNullOrEmpty(raw)) { try { SetIdField(data, "RoomItemPlacementId", expectId); } catch { } raw = IdOr(data); }
                if (!string.Equals(raw, expectId, StringComparison.OrdinalIgnoreCase)) return null;
                PlacementRecord r = ReadUrdRecord(data, false);
                if (r == null) return null;
                r.Id = PlacementRecord.SanitizeId(expectId);
                if (r.Id.Length == 0) return null;
                return r;
            }
            catch { return null; }
        }

        private static bool AdoptHandlerDataIntoUrd(string id, object h, PlacementRecord r, string why)
        {
            try
            {
                object list = UrdList();
                if (list == null) return false;
                object pl = FindUrdDataInList(list, id);
                if (pl != null) return true;
                object hd = h != null ? GameBridge.Prop(h, "UserRoomItemPlacementData") : null;
                if (hd == null) return false;
                string hid = IdOr(hd);
                if (string.IsNullOrEmpty(hid)) { try { SetIdField(hd, "RoomItemPlacementId", id); } catch { } hid = IdOr(hd); }
                if (!string.Equals(hid, id, StringComparison.OrdinalIgnoreCase)) return false;
                if (r != null) WriteRecordToData(hd, r, true);
                bool added = ListAdd(list, hd);
                if (h != null) RelinkHandlerData(h, hd);
                GameBridge.Log("v2_adopt_urd id=" + id + " added=" + (added ? 1 : 0) + " via=" + (why ?? "-"));
                return true;
            }
            catch { return false; }
        }

        private static void PumpPendingLocalAdds()
        {
            if (_pendingLocalAddAt.Count == 0) return;
            if (_applying || Rebuilding) return;
            if (IsGuest && !_snapReceived && !_rp2SnapReady)
            {
                // d287: do NOT age out pending local adds while the first SNAP is still on its way.
                // d286: SNAP arrived 15.7s late -> the first 3 adds hit the 8s timeout and were dropped.
                if (!_addHoldLogged)
                {
                    _addHoldLogged = true;
                    GameBridge.Log("v2_add_hold n=" + _pendingLocalAddAt.Count + " why=wait_snap");
                }
                DateTime holdNow = DateTime.UtcNow;
                List<string> holdKeys = new List<string>(_pendingLocalAddAt.Keys);
                for (int i = 0; i < holdKeys.Count; i++) _pendingLocalAddAt[holdKeys[i]] = holdNow;
                return;
            }
            _addHoldLogged = false;
            RoomDocument doc = Doc;
            if (doc == null) return;
            DateTime now = DateTime.UtcNow;
            var keys = new List<string>(_pendingLocalAddAt.Keys);
            var recs = new Dictionary<string, PlacementRecord>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            for (int i = 0; i < keys.Count; i++)
            {
                string id = keys[i];
                DateTime first;
                if (!_pendingLocalAddAt.TryGetValue(id, out first)) continue;
                if (doc.Contains(id)) { _pendingLocalAddAt.Remove(id); continue; }
                if (_pendingCreates.ContainsKey(id)) { _pendingLocalAddAt.Remove(id); continue; }
                // d287: 8s -> 15s (slow link / deep parent chain can legitimately take longer; the watcher
                // still re-emits after a timeout, so this only reduces churn)
                if ((now - first).TotalSeconds > 15.0)
                {
                    // d320: never drop a local add just because its parent's confirmation is slow (relay stall: root op
                    // took 43s while children aged out at 15s and were never resent). Keep waiting while the item still
                    // exists locally; re-arm timer, log throttled.
                    object keepH = null; try { keepH = GetHandlerById(id); } catch { }
                    object keepD = keepH != null ? GameBridge.Prop(keepH, "UserRoomItemPlacementData") : null;
                    if (keepD == null) { try { keepD = FindUrdData(id); } catch { } }
                    if (keepD == null)
                    {
                        _pendingLocalAddAt.Remove(id);
                        GameBridge.Log("v2_add_timeout id=" + id + " why=gone");
                        continue;
                    }
                    _pendingLocalAddAt[id] = now;
                    if (now >= _addTimeoutLogAt) { _addTimeoutLogAt = now.AddSeconds(30); GameBridge.Log("v2_add_timeout id=" + id + " wait=1"); }
                    continue;
                }
                object h = GetHandlerForLocalAdd(id);
                object data = h != null ? GameBridge.Prop(h, "UserRoomItemPlacementData") : null;
                if (data == null) data = FindUrdData(id);
                PlacementRecord r = ReadLocalAddRecord(data, id);
                if (r == null)
                {
                    if ((now - first).TotalMilliseconds > 800 && _addWaitLogged.Add(id))
                    {
                        string why = h == null ? "no_handler" : (data == null ? "no_data" : (string.Equals(IdOr(data), id, StringComparison.OrdinalIgnoreCase) ? "bad_fields" : "id_mismatch"));
                        GameBridge.Log("v2_add_wait id=" + id + " reason=" + why + " handler=" + (h != null ? 1 : 0) + " data=" + (data != null ? 1 : 0));
                    }
                    continue;
                }
                _addWaitLogged.Remove(id);
                recs[id] = r; order.Add(id);
            }
            if (order.Count == 0) return;
            var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int pass = 0; pass < 8 && order.Count > 0; pass++)
            {
                var next = new List<string>();
                bool progressed = false;
                for (int i = 0; i < order.Count; i++)
                {
                    string id = order[i];
                    PlacementRecord r = recs[id];
                    string par = r.ParentId ?? "";
                    if (par.Length > 0 && !doc.Contains(par))
                    {
                        // never emit a child before its parent is confirmed by the host doc: ParentFixed would
                        // silently drop the parent link. Wait while the parent is in this batch, waiting in the
                        // pending-add queue, already submitted, or exists in the live URD data (watch will add it).
                        if (recs.ContainsKey(par) && !emitted.Contains(par)) { next.Add(id); continue; }
                        if (_pendingLocalAddAt.ContainsKey(par) || _localSubmitted.ContainsKey(par)) { next.Add(id); continue; }
                        object pdata = null; try { pdata = FindUrdData(par); } catch { }
                        if (pdata != null) { next.Add(id); continue; }
                    }
                    string cp = CustomPayloadOf(id);
                    r.CustomPayload = cp; r.CustomHash = HashPayload(cp);
                    string key = StructKey(r);
                    string pk; DateTime seenAt;
                    if (!_localNewKey.TryGetValue(id, out pk) || pk != key || !_localNewSeenAt.TryGetValue(id, out seenAt))
                    { _localNewKey[id] = key; _localNewSeenAt[id] = now; next.Add(id); continue; }
                    if ((now - seenAt).TotalMilliseconds < 180) { next.Add(id); continue; }
                    string sub;
                    // d326: an Add for this id is already in flight (host has not confirmed it yet); never emit a second Add.
                    if (_localSubmitted.TryGetValue(id, out sub)) { _pendingLocalAddAt.Remove(id); continue; }
                    object h = GetHandlerById(id);
                    AdoptHandlerDataIntoUrd(id, h, r, "local_add");
                    _customCache[id] = cp;
                    _localSubmitted[id] = key;
                    _pendingLocalAddAt.Remove(id);
                    _localNewKey.Remove(id); _localNewSeenAt.Remove(id);
                    GameBridge.Log("v2_local_add id=" + id + " item=" + r.ItemId + " parent=" + (string.IsNullOrEmpty(r.ParentId) ? "-" : r.ParentId) +
                        " pos=" + N(r.X) + "," + N(r.Y) + "," + N(r.Z) + " rot=" + N(r.Rot) + " via=handler");
                    EmitLocal(OpKind.Add, r, id, "queue_add");
                    emitted.Add(id);
                    progressed = true;
                }
                if (!progressed) break;
                order = next;
            }
        }

        // ---------------- watcher: local edits -> ops ----------------
        private static void WatchLocalEdits()
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                // NOTE: _watchAt is the Tick scheduler stamp (Tick sets it to now+100ms right before calling
                // this). Do NOT test now < _watchAt here: it is always true and disables every watcher pass.
                if (now < _watchSuppressUntil) return;
                if (_applying || Rebuilding) return;
                if (IsGuest && !_snapReceived && !_rp2SnapReady) return;
                if (GuestOpsHold()) return;
                RoomDocument doc = Doc;
                if (doc == null) return;
                object list = UrdList();
                int n = CountList(list);
                if (n < 0) return;
                if (_engineListObj != null && list != null && !SamePtr(list, _engineListObj))
                {
                    // the game replaced UserRoomItemPlacementDataList itself: diffing old doc ids against the new
                    // list would be meaningless (and could mass-delete/add). Rebuild the engine on the new list.
                    if (DateTime.UtcNow >= _watchGuardLogAt)
                    {
                        _watchGuardLogAt = DateTime.UtcNow.AddSeconds(2);
                        GameBridge.Log("v2_watch_list_changed old=" + Ptr6(_engineListObj) + " new=" + Ptr6(list) + " n=" + n + " action=engine_reset");
                    }
                    ResetEngineState("urd_list_changed");
                    return;
                }
                // normalise duplicate ids before diffing (game ApplyToUserRoomItem/Deleter both act on the FIRST
                // entry; our ListAdd + the game restorer's List.Add can append the same placement twice)
                int dups = 0;
                try { dups = DedupeUrdList(list); } catch { }
                if (dups > 0) { n = CountList(list); if (n < 0) return; }
                _watchCur.Clear(); Dictionary<string, PlacementRecord> cur = _watchCur;
                _watchCurList.Clear(); List<KeyValuePair<string, PlacementRecord>> curList = _watchCurList;
                _watchSeen.Clear(); HashSet<string> seenIds = _watchSeen;
                for (int i = 0; i < n; i++)
                {
                    object pl = ListItem(list, i);
                    string rawSeen = IdOr(pl);
                    if (!string.IsNullOrEmpty(rawSeen)) seenIds.Add(rawSeen);
                    PlacementRecord r = ReadUrdRecord(pl, false);
                    if (r == null) continue;
                    if (!cur.ContainsKey(r.Id)) curList.Add(new KeyValuePair<string, PlacementRecord>(r.Id, r));
                    cur[r.Id] = r;
                }
                // local adds (parents before children; never emit a child while its new parent is still unconfirmed)
                _watchNewSet.Clear(); HashSet<string> newSet = _watchNewSet;
                for (int i = 0; i < curList.Count; i++)
                {
                    string nid = curList[i].Key;
                    if (doc.Contains(nid) || _pendingCreates.ContainsKey(nid)) continue;
                    string delMark; if (_localSubmitted.TryGetValue(nid, out delMark) && delMark == "<del>") continue;
                    newSet.Add(nid);
                }
                if (newSet.Count > 0)
                {
                    var ordered = new List<string>();
                    var remaining = new List<string>(newSet);
                    for (int pass = 0; pass < 8 && remaining.Count > 0; pass++)
                    {
                        var next = new List<string>();
                        for (int i = 0; i < remaining.Count; i++)
                        {
                            string nid = remaining[i];
                            PlacementRecord nr = cur[nid];
                            string np = nr.ParentId ?? "";
                            if (np.Length > 0 && newSet.Contains(np) && !ordered.Contains(np)) { next.Add(nid); continue; }
                            ordered.Add(nid);
                        }
                        if (next.Count == remaining.Count) { ordered.AddRange(next); break; }
                        remaining = next;
                    }
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        string id = ordered[i];
                        PlacementRecord r = cur[id];
                        string par = r.ParentId ?? "";
                        if (par.Length > 0 && cur.ContainsKey(par) && !doc.Contains(par))
                        {
                            // parent is still a local-unconfirmed item; wait for its Add patch/reply first
                            continue;
                        }
                        string key = StructKey(r);
                        string prevKey; DateTime seenAt;
                        if (!_localNewKey.TryGetValue(id, out prevKey) || prevKey != key || !_localNewSeenAt.TryGetValue(id, out seenAt))
                        {
                            _localNewKey[id] = key; _localNewSeenAt[id] = now; continue;
                        }
                        if ((now - seenAt).TotalMilliseconds < 250) continue;
                        string subKey;
                        if (_localSubmitted.TryGetValue(id, out subKey))
                        {
                            // d326: Add already submitted and unconfirmed (doc has no id yet). Do not re-emit Add when the
                            // local item is moved (23:42 session: one item moved -> v2_local_add watch_add x7 seq=1..7);
                            // wait for the host confirmation, then the update loop below emits the latest transform.
                            continue;
                        }
                        // enrich custom & emit add
                        string cp = CustomPayloadOf(id);
                        _customCache[id] = cp;
                        r.CustomPayload = cp; r.CustomHash = HashPayload(cp);
                        _localSubmitted[id] = key;
                        _pendingLocalAddAt.Remove(id);
                        _gameRestoredAt[id] = now; // game-driven restore: defer mod-side handler/custom touches
                        // d297: watchdog for game-driven restores even if no Add PATCH echo ever reaches EnsureRecordInGame
                        if (!_pendingCreates.ContainsKey(id))
                        {
                            _pendingCreates[id] = now.AddMilliseconds(2650);
                            _restoreTries.Remove(id);
                        }
                        GameBridge.Log("v2_local_add id=" + id + " item=" + r.ItemId + " parent=" + (string.IsNullOrEmpty(r.ParentId) ? "-" : r.ParentId) +
                            " pos=" + N(r.X) + "," + N(r.Y) + "," + N(r.Z) + " rot=" + N(r.Rot));
                        EmitLocal(OpKind.Add, r, id, "watch_add");
                    }
                }
                // local updates (d327: cap new update ops per 100ms pass)
                int updSent = 0;
                for (int i = 0; i < curList.Count; i++)
                {
                    string id = curList[i].Key;
                    PlacementRecord r = curList[i].Value;
                    PlacementRecord dr = doc.Get(id);
                    if (dr == null) continue;
                    string mark; if (_localSubmitted.TryGetValue(id, out mark) && mark == "<del>") continue;
                    if (StructKeyEquals(r, dr)) continue;
                    DateTime last;
                    if (_localUpdAt.TryGetValue(id, out last) && (now - last).TotalMilliseconds < 130) continue;
                    string key = StructKey(r);
                    string subKey;
                    if (_localSubmitted.TryGetValue(id, out subKey) && subKey == key)
                    {
                        // d327: 1.5s -> 12s. When the host PATCH for this value was late/lost, the old 1.5s expiry minted a
                        // brand-new seq for the SAME value every 1.5s (23:59-00:13 session: 5080 update ops, 4594 pending,
                        // tx queue trims, host PATCH starved). Keep the existing pending seq; PumpPendingOps re-sends it.
                        if ((now - _localUpdAt.GetValueOrDefault(id, DateTime.MinValue)).TotalMilliseconds > 12000) _localSubmitted.Remove(id);
                        else continue;
                    }
                    if (updSent >= 6) continue;
                    _localUpdAt[id] = now;
                    _localSubmitted[id] = key;
                    // custom: doc value, unless a confirmed local custom change is pending for this id
                    string cp = dr.CustomPayload ?? "";
                    string cs;
                    if (_customInSync.TryGetValue(id, out cs) && !string.Equals(cs, cp, StringComparison.Ordinal)) cp = cs;
                    r.CustomPayload = cp; r.CustomHash = HashPayload(cp);
                    GameBridge.Log("v2_local_upd id=" + id + " from=" + StructKey(dr) + " to=" + key);
                    EmitLocal(OpKind.Update, r, id, "watch_upd");
                    updSent++;
                    try { NoteLocalUpdBurst(now); } catch { }
                }
                // local deletes (doc has id but URD no longer does)
                List<string> delNow = null;
                bool listEmptyWithDoc = n == 0 && doc.Count > 0;
                if (listEmptyWithDoc)
                {
                    // a transient empty list (room data swap / reload in progress) must never mass-delete the room
                    if (DateTime.UtcNow >= _watchGuardLogAt)
                    {
                        _watchGuardLogAt = DateTime.UtcNow.AddSeconds(2);
                        GameBridge.Log("v2_watch_empty_guard doc=" + doc.Count + " n=0 action=skip_deletes");
                    }
                }
                else
                {
                    foreach (PlacementRecord dr in doc.Records)
                    {
                        string id = dr.Id;
                        if (cur.ContainsKey(id)) { _missingSince.Remove(id); continue; }
                        // still present in URD but its data was temporarily unreadable -> not a delete
                        if (seenIds.Contains(id)) { _missingSince.Remove(id); continue; }
                        if (_pendingCreates.ContainsKey(id)) continue;
                        string mark; if (_localSubmitted.TryGetValue(id, out mark) && mark == "<del>") continue;
                        // a live handler means the item is still in the scene (e.g. URD list partially swapped or
                        // data unreadable): not a delete. Only items whose handler is gone count as local deletes.
                        object hchk = null; try { hchk = GetHandlerById(id); } catch { }
                        if (hchk != null) { _missingSince.Remove(id); continue; }
                        DateTime first;
                        if (!_missingSince.TryGetValue(id, out first)) { _missingSince[id] = now; continue; }
                        if ((now - first).TotalMilliseconds < 350) continue;
                        (delNow ?? (delNow = new List<string>())).Add(id);
                    }
                }
                if (delNow != null)
                {
                    if (delNow.Count >= 5 && delNow.Count * 2 >= doc.Count)
                    {
                        // defense in depth: mass disappearance without command events is treated as a game-side
                        // data transition, never as N deletes (d283 ghost sweep lesson)
                        if (DateTime.UtcNow >= _watchGuardLogAt)
                        {
                            _watchGuardLogAt = DateTime.UtcNow.AddSeconds(2);
                            GameBridge.Log("v2_watch_mass_guard missing=" + delNow.Count + " doc=" + doc.Count + " action=skip_deletes");
                        }
                        for (int i = 0; i < delNow.Count; i++) _missingSince.Remove(delNow[i]);
                        delNow = null;
                    }
                }
                if (delNow != null)
                {
                    for (int i = 0; i < delNow.Count; i++)
                    {
                        string id = delNow[i];
                        _missingSince.Remove(id);
                        // d296: keep the "<del>" marker until the host PATCH echo (DeleteInGame clears it):
                        // PollCustom must not slip a custom-clear Update in behind this Delete and leave a ghost.
                        _localSubmitted[id] = "<del>";
                        _recentLocalDel[id] = DateTime.UtcNow;
                        GameBridge.Log("v2_local_del_watch id=" + id);
                        EmitLocal(OpKind.Delete, null, id, "watch_del");
                    }
                }
                // cleanup submitted markers after confirmation
                if (_localSubmitted.Count > 0)
                {
                    List<string> clean = null;
                    foreach (var kv in _localSubmitted)
                    {
                        PlacementRecord dr = doc.Get(kv.Key);
                        if (dr == null) { if (!cur.ContainsKey(kv.Key)) (clean ?? (clean = new List<string>())).Add(kv.Key); continue; }
                        if (kv.Value != "<del>") { (clean ?? (clean = new List<string>())).Add(kv.Key); continue; }
                        if (StructKey(dr) == kv.Value) (clean ?? (clean = new List<string>())).Add(kv.Key);
                    }
                    if (clean != null) for (int i = 0; i < clean.Count; i++) _localSubmitted.Remove(clean[i]);
                }
            }
            catch (Exception e)
            {
                if (DateTime.UtcNow >= _logAt) { _logAt = DateTime.UtcNow.AddSeconds(2); GameBridge.Log("v2_watch_ex err=" + e.GetType().Name); }
            }
        }

        // custom poll: local custom materials -> update op
        private static void PollCustom()
        {
            try
            {
                if (!_engineInit || (IsGuest && !_snapReceived && !_rp2SnapReady)) return;
                if (_applying || Rebuilding) return;
                if (GuestOpsHold()) return;
                RoomDocument doc = Doc;
                if (doc == null) return;
                object urd = HostUrd ?? GetCurrentUrd();
                if (urd == null) return;
                DateTime now = DateTime.UtcNow;
                var todo = new List<KeyValuePair<string, PlacementRecord>>();
                foreach (PlacementRecord dr in doc.Records)
                {
                    string id = dr.Id;
                    // d296: a locally deleted item (del op sent / pending host echo) must never produce a
                    // custom-clear update op — that would arrive after the del and resurrect a ghost item.
                    string delMark;
                    if (_localSubmitted.TryGetValue(id, out delMark) && delMark == "<del>") continue;
                    string docP = dr.CustomPayload ?? "";
                    string cur = "";
                    object cust = FindCustomIn(urd, id);
                    if (cust != null && CustAnyCustomized(cust))
                    {
                        int nm, ns;
                        cur = BuildCustomFields(cust, out nm, out ns);
                    }
                    if (string.Equals(cur, docP, StringComparison.Ordinal))
                    {
                        _customCache[id] = cur;
                        _customInSync[id] = cur;
                        _customPending.Remove(id);
                        _customTarget.Remove(id);
                        _customRetryAt.Remove(id);
                        continue;
                    }
                    string tgt;
                    if (_customTarget.TryGetValue(id, out tgt) && string.Equals(tgt, docP, StringComparison.Ordinal))
                    {
                        // doc wants a payload this client has not managed to apply to its game yet:
                        // retry instead of misreading the stale local material as a local edit
                        DateTime rt;
                        if (!_customRetryAt.TryGetValue(id, out rt) || now >= rt)
                        {
                            _customRetryAt[id] = now.AddMilliseconds(800);
                            ApplyCustomIfNeeded(id, dr);
                            if (DateTime.UtcNow >= _customWarnAt)
                            {
                                _customWarnAt = DateTime.UtcNow.AddSeconds(5);
                                GameBridge.Log("v2_custom_retry id=" + id + " doc_len=" + docP.Length + " cur_len=" + cur.Length);
                            }
                        }
                        continue;
                    }
                    string sync, pend;
                    if (!_customInSync.TryGetValue(id, out sync))
                    {
                        // We have never applied this record's custom data to this game instance yet; don't
                        // mistake "not applied yet" for a local clear/edit.
                        if (DateTime.UtcNow >= _customWarnAt)
                        {
                            _customWarnAt = DateTime.UtcNow.AddSeconds(5);
                            GameBridge.Log("v2_custom_unsynced id=" + id + " cur_len=" + cur.Length + " doc_len=" + docP.Length);
                        }
                        continue;
                    }
                    if (_customPending.TryGetValue(id, out pend) && string.Equals(pend, cur, StringComparison.Ordinal)) continue;
                    if (now < _watchSuppressUntil) continue;
                    DateTime last;
                    if (_localUpdAt.TryGetValue(id, out last) && (now - last).TotalMilliseconds < 160) continue;
                    _customCache[id] = cur;
                    _customInSync[id] = cur;
                    _customPending[id] = cur;
                    PlacementRecord r = ReadUrdRecord(FindUrdData(id), false) ?? dr.Clone();
                    r.Id = id;
                    r.CustomPayload = cur;
                    r.CustomHash = HashPayload(cur);
                    todo.Add(new KeyValuePair<string, PlacementRecord>(id, r));
                }
                for (int i = 0; i < todo.Count; i++)
                {
                    string id = todo[i].Key;
                    _localUpdAt[id] = now;
                    GameBridge.Log("v2_local_custom id=" + id + " bytes=" + (todo[i].Value.CustomPayload ?? "").Length + " hash=" + todo[i].Value.CustomHash);
                    EmitLocal(OpKind.Update, todo[i].Value, id, "custom");
                }
            }
            catch (Exception e)
            {
                if (DateTime.UtcNow >= _logAt) { _logAt = DateTime.UtcNow.AddSeconds(2); GameBridge.Log("v2_custom_ex err=" + e.GetType().Name); }
            }
        }

        // ---------------- host/local hooks: move presenter ----------------
        private static void OnPresenterPostfix(object[] __args)
        {
            try
            {
                if (!_engineInit || !GameBridge.IsEditSceneLoaded()) return;
                if (__args == null || __args.Length == 0 || __args[0] == null) return;
                object req = __args[0];
                string id = null;
                try
                {
                    object handler = GameBridge.Field(req, "MovedRoomItemObjectInfo");
                    if (handler == null)
                    {
                        long rp = GameBridge.PtrOf(req);
                        if (rp != 0)
                        {
                            IntPtr hp = Marshal.ReadIntPtr((IntPtr)rp, 0x18);
                            if (hp != IntPtr.Zero) handler = RetypeOf("RoomItemObjectHandler", hp);
                        }
                    }
                    if (handler != null)
                    {
                        object d = null;
                        try { d = GameBridge.Prop(handler, "UserRoomItemPlacementData"); } catch { }
                        id = d == null ? null : IdOr(d);
                        if (string.IsNullOrEmpty(id))
                        {
                            object bd = GameBridge.Prop(req, "BeforeDragUserRoomItemPlacementData");
                            id = bd == null ? null : IdOr(bd);
                        }
                    }
                }
                catch { }
                if (string.IsNullOrEmpty(id)) return;
                // The game command updates URD asynchronously; watcher will pick it up. Just remember that the user moved.
                GameBridge.Log("v2_move_req id=" + id);
            }
            catch { }
        }

        // ---------------- apply patches to game (SceneBinder) ----------------
        private static void ApplyPatchToGame(AppliedOp a, string why)
        {
            if (a == null) return;
            try
            {
                if (a.Kind == OpKind.Delete)
                {
                    DeleteInGame(a.Id, why + ":" + a.ClientId);
                    if (a.CascadeIds != null)
                        for (int i = 0; i < a.CascadeIds.Count; i++) DeleteInGame(a.CascadeIds[i], why + ":cascade");
                }
                else if (a.Result != null)
                {
                    EnsureRecordInGame(a.Result, why + ":" + OpKinds.ToWire(a.Kind));
                }
            }
            catch (Exception e) { GameBridge.Log("v2_apply_ex id=" + (a == null ? "-" : a.Id) + " err=" + e.GetType().Name); }
        }

        private static void EnsureRecordInGame(PlacementRecord r, string why)
        {
            if (r == null || string.IsNullOrEmpty(r.Id)) return;
            string id = r.Id;
            // a live Add/Update patch for this id supersedes any pending late-restore cleanup from a delete
            _tombstones.Remove(id);
            _recentLocalDel.Remove(id);
            // The game's own restorer (native undo/redo/duplicate) is still initializing this item: its URD data
            // appears first, then the handler is added to the dictionary, then InitRoomItemObjectAsync runs
            // handler.Init -> SetParentAsync -> applier as awaits. Touching the handler / re-running the custom
            // applier here (which our own patch confirmation used to do ~100ms after the undo) races that
            // initializer. Defer to PumpPendingCreates once the restore window has settled.
            DateTime gRestored;
            if (_gameRestoredAt.TryGetValue(id, out gRestored))
            {
                double gSince = (DateTime.UtcNow - gRestored).TotalMilliseconds;
                bool gWait = gSince < 2500;
                if (!gWait && gSince < 8000)
                {
                    // restore window elapsed but the handler still has no _userRoomItem (Init not run yet): wait
                    object hNow = null;
                    try { hNow = GetHandlerById(id); } catch { }
                    if (hNow != null && !HandlerHasUserRoomItem(hNow)) gWait = true;
                }
                if (gWait)
                {
                    if (!_pendingCreates.ContainsKey(id))
                    {
                        _pendingCreates[id] = gSince < 2500 ? gRestored.AddMilliseconds(2650) : DateTime.UtcNow.AddMilliseconds(300);
                        _rendered.Remove(id);
                    }
                    GameBridge.Log("v2_restore_wait id=" + id + " why=" + (why ?? "-"));
                    return;
                }
            }
            object list = UrdList();
            if (list == null) { GameBridge.Log("v2_bind_wait id=" + id + " reason=no_list"); return; }
            object pl = FindUrdDataInList(list, id);
            object h = GetHandlerById(id);
            if (pl == null && h == null)
            {
                // A remote Update PATCH for an item this peer is deleting locally (or whose delete was just sent)
                // must not recreate the visual: the pending Delete op (or its PATCH) will remove it for good.
                string delMark;
                if (_localSubmitted.TryGetValue(id, out delMark) && delMark == "<del>")
                {
                    if (DateTime.UtcNow >= _watchGuardLogAt)
                    {
                        _watchGuardLogAt = DateTime.UtcNow.AddSeconds(2);
                        GameBridge.Log("v2_apply_skip id=" + id + " reason=local_del_pending why=" + (why ?? "-"));
                    }
                    return;
                }
            }
            if (pl == null && h != null)
            {
                // Local origin case: the game created the handler/visual for this id but never put its data into
                // our bound URD list (d283 logs: new local placements lived only on the handler). Adopt that
                // data object instead of creating a blank + restoring a duplicate visual.
                try
                {
                    object hd = GameBridge.Prop(h, "UserRoomItemPlacementData");
                    if (hd != null)
                    {
                        string hid = IdOr(hd);
                        if (string.IsNullOrEmpty(hid)) { try { SetIdField(hd, "RoomItemPlacementId", id); } catch { } hid = IdOr(hd); }
                        if (string.Equals(hid, id, StringComparison.OrdinalIgnoreCase))
                        {
                            bool added = ListAdd(list, hd);
                            pl = hd;
                            GameBridge.Log("v2_adopt_urd id=" + id + " added=" + (added ? 1 : 0) + " via=ensure");
                        }
                    }
                }
                catch { }
            }
            bool prevApply = _applying;
            _applying = true;
            Rebuilding = true;
            try
            {
                if (pl == null)
                {
                    if (h != null)
                    {
                        // handler exists but its placement data is not ready/readable yet: wait & adopt, never restore
                        GameBridge.Log("v2_adopt_wait id=" + id + " handler=1 data=0");
                        if (!_pendingCreates.ContainsKey(id)) _pendingCreates[id] = DateTime.UtcNow.AddMilliseconds(1500);
                        return;
                    }
                    string err;
                    pl = BuildBlank(id, r.ItemId.ToString(CultureInfo.InvariantCulture), r.ZoneId, r.ParentId, r.X, r.Y, r.Z, r.Rot, out err, r.VOff, r.Scale, r.RotSpeed);
                    if (pl == null) pl = BuildDeepCopy(null, id, r.ItemId.ToString(CultureInfo.InvariantCulture), r.X, r.Y, r.Z, r.Rot);
                    if (pl == null) { GameBridge.Log("v2_create_fail id=" + id + " reason=no_data_obj"); return; }
                    WriteRecordToData(pl, r, true);
                    // mirror the old proven order: start the official restorer first, then append to URD
                    bool rok = RestoreWorldAsync(pl, id);
                    ListAdd(list, pl);
                    _createdByUs.Add(id);
                    GameBridge.Log("v2_create_urd id=" + id + " item=" + r.ItemId + " parent=" + (string.IsNullOrEmpty(r.ParentId) ? "-" : r.ParentId) +
                        " pos=" + N(r.X) + "," + N(r.Y) + "," + N(r.Z) + " restore=" + (rok ? 1 : 0) + " why=" + why);
                    _pendingCreates[id] = DateTime.UtcNow.AddMilliseconds(2500);
                    _restoreTries[id] = 1;
                }
                else
                {
                    // write authoritative fields into URD data (local origin may already have the same data)
                    PlacementRecord cur = ReadUrdRecord(pl, false);
                    string zoneBefore = "";
                    try { zoneBefore = StrId(GameBridge.Prop(pl, "RoomPlaceZoneId")) ?? ""; } catch { }
                    if (cur == null || StructKey(cur) != StructKey(r))
                    {
                        bool wok = WriteRecordToData(pl, r, true);
                        if (!wok) GameBridge.Log("v2_write_verify_fail id=" + id);
                    }
                    if (h != null && !string.IsNullOrEmpty(r.ZoneId) &&
                        !string.Equals(zoneBefore, r.ZoneId, StringComparison.OrdinalIgnoreCase))
                    {
                        try { ApplyHandlerZoneInfo(h, r.ZoneId, r.ParentId); } catch { }
                    }
                }
            }
            finally { _applying = prevApply; Rebuilding = false; }

            // custom materials: apply only when payload changes (or cached not applied yet)
            ApplyCustomIfNeeded(id, r);

            // d320: parent handler not settled yet -> defer this child's refresh/attach so it never attaches to a
            // parent that has not been positioned/parented yet (transient wrong world position on the guest).
            bool parentPending = !string.IsNullOrEmpty(r.ParentId) && _pendingCreates.ContainsKey(r.ParentId) && !_rendered.ContainsKey(r.ParentId);
            if (h != null && IsLiveHandlerObj(h) && pl != null && !parentPending)
            {
                RefreshVisual(id, h, pl, r, why);
                // d294: native UpdatePosition / UpdateRotation / ApplyScale may clamp or rewrite the
                // placement data as a side effect (official scale range 0.5..2, zone/parent normalisation).
                // Re-assert the authoritative record into the URD right after, otherwise the next
                // WatchLocalEdits pass would read the clamped value as a "local edit" and bounce a revert
                // op back to the author (RITUI panel / transform looked like it snapped back on refresh).
                try
                {
                    PlacementRecord after = ReadUrdRecord(pl, false);
                    if (after != null && StructKey(after) != StructKey(r))
                    {
                        bool rok = WriteRecordToData(pl, r, true);
                        GameBridge.Log("v2_reassert id=" + id + " why=" + (why ?? "-") + " ok=" + (rok ? 1 : 0) +
                            " was=" + StructKey(after));
                    }
                }
                catch { }
                _rendered[id] = r.Clone();
                _pendingCreates.Remove(id);
                _restoreTries.Remove(id);
                _pendingAttach.Remove(id);
                _createdByUs.Remove(id);
            }
            else
            {
                // d297: pl!=null && h==null (URD record exists but no handler) needs a prompt retry, not 2.5s.
                if (!_pendingCreates.ContainsKey(id))
                    _pendingCreates[id] = DateTime.UtcNow.AddMilliseconds(pl != null && h == null ? 250 : (parentPending ? 250 : 2500));
            }
        }

        // For handlers we created via the restorer, wait until the game reports IsInitialized + data before
        // touching transforms (matches the old proven PumpVisualCheck wait; avoids racing the async init).
        // For adopted/original handlers we never wait on data (their data pointer may be empty until relinked).
        private static bool HandlerReadyForVisual(string id, object h)
        {
            if (h == null) return false;
            if (!_createdByUs.Contains(id)) return true;
            try
            {
                object iv = GameBridge.Prop(h, "IsInitialized");
                if (iv != null && !Convert.ToBoolean(iv)) return false;
            }
            catch { }
            try
            {
                object hd = GameBridge.Prop(h, "UserRoomItemPlacementData");
                if (hd == null) return false;
            }
            catch { }
            return true;
        }

        private static void RefreshVisual(string id, object h, object pl, PlacementRecord r, string why)
        {
            try
            {
                RelinkHandlerData(h, pl);
                if (!string.IsNullOrEmpty(r.ParentId))
                {
                    object ph = GetHandlerById(r.ParentId);
                    if (ph != null && !HandlerReadyForVisual(r.ParentId, ph)) ph = null;
                    UnityEngine.Transform pt = null;
                    if (ph != null)
                    {
                        string howTmp;
                        pt = ChildParentTransform(ph, h, pl, r.ZoneId, out howTmp);
                    }
                    var c = h as UnityEngine.Component;
                    var tr = c == null ? null : c.transform;
                    bool same = false;
                    try { var cur = tr == null ? null : tr.parent; same = cur != null && pt != null && PtrOf(cur) == PtrOf(pt); } catch { }
                    if (!same)
                    {
                        if (AttachChildToParent(h, r.ParentId, why ?? "refresh", id, r.ZoneId, pl))
                        {
                            if (DateTime.UtcNow >= _logAt) { _logAt = DateTime.UtcNow.AddMilliseconds(300); GameBridge.Log("attach_setparent id=" + id + " parent=" + r.ParentId + " via=" + (why ?? "-")); }
                            _pendingAttach.Remove(id);
                        }
                        else
                        {
                            if (!_pendingAttach.ContainsKey(id)) GameBridge.Log("attach_wait id=" + id + " parent=" + r.ParentId + " via=" + (why ?? "-"));
                            _pendingAttach[id] = r.ParentId;
                            _pendingAttachAt[id] = DateTime.UtcNow;
                        }
                    }
                }
                else
                {
                    bool was = _pendingAttach.Remove(id);
                    if (was) _pendingAttachAt.Remove(id);
                    TryReattachRootToZone(h, pl, r.ZoneId);
                }
                // d308: items restored by the game restorer (esp. children placed on furniture) can stay inactive
                // (d307 log host: v2_visual_ok active=0 parent=Floor_00_Constraint for child items -> invisible on host).
                try
                {
                    UnityEngine.Component actc = h as UnityEngine.Component;
                    if (actc != null)
                    {
                        UnityEngine.GameObject actgo = actc.gameObject;
                        if (actgo != null && !actgo.activeSelf)
                        {
                            actgo.SetActive(true);
                            GameBridge.Log("v2_visual_activate id=" + id + " why=" + (why ?? "-"));
                        }
                    }
                }
                catch { }
                Invoke(h, "UpdatePosition");
                Invoke(h, "UpdateRotation");
                try { MarkRotWatch(id, r.Rot); EnforceCanonicalRotation(id, h, r.Rot, why ?? "refresh", false); } catch { }
                Invoke(h, "ApplyScale");
                // d294: RITUI-style scale (大小 0.1..10, incl. overscale > 2 which the game's official range
                // 0.5..2 clamps) — enforce the document's exact uniform scale on the transform after the
                // native ApplyScale, so a refresh/patch never visually shrinks the item back.
                try { EnforceRecordScale(id, h, pl, r, why); } catch { }
                // d294 diagnostic: native UpdatePosition may derive a different localPosition than the
                // document's PlacedPosition (child items / zones). Only log (throttled) so a guest log shows
                // whether the native recompute is what visually "snaps back" after a RITUI edit.
                try
                {
                    var c2 = h as UnityEngine.Component;
                    var tr2 = c2 == null ? null : c2.transform;
                    if (tr2 != null && DateTime.UtcNow >= _posDiffLogAt)
                    {
                        Vector3 lp = tr2.localPosition;
                        if (Math.Abs(lp.x - r.X) > 0.02f || Math.Abs(lp.y - r.Y) > 0.02f || Math.Abs(lp.z - r.Z) > 0.02f)
                        {
                            _posDiffLogAt = DateTime.UtcNow.AddMilliseconds(300);
                            GameBridge.Log("pos_native_diff id=" + id + " data=" + N(r.X) + "," + N(r.Y) + "," + N(r.Z) +
                                " local=" + N(lp.x) + "," + N(lp.y) + "," + N(lp.z) +
                                " parent=" + (string.IsNullOrEmpty(r.ParentId) ? "-" : r.ParentId) + " why=" + (why ?? "-"));
                        }
                    }
                }
                catch { }
                if (r.RotSpeed.HasValue) Invoke(h, "SetRotationSpeed", r.RotSpeed.Value);
                else
                {
                    // stop a previously running rotator without leaving Some(0) in the URD data
                    try
                    {
                        Invoke(h, "SetRotationSpeed", 0f);
                        SetNullableF(pl, "RotationSpeed", null);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // ---------------- d285v: canonical rotation (mirror of native non-dragging UpdateRotation) ----------------
        // RoomItemObjectHandler.UpdateRotation() RVA 0x11F51F0, non-dragging branch:
        //   0x5304/0x5354: Vector3 static upVector (0x18) loaded twice -> LookRotation(up, up)
        //   0x53ba: rot * 0.017453292 (Deg2Rad) -> Internal_FromEulerRad(0, rad, 0) = Euler(0, rot, 0)
        //   0x53f7: Internal_FromEulerRad(PI/2, 0, 0) = Euler(90, 0, 0)
        //   0x53dd..0x5415..0x5436: qa = qPitch * qYaw, final = qBase * qa, set_localRotation(final)
        // Calling the same Unity managed API here yields the exact same quaternion the game itself would
        // produce in its canonical (non-dragging) state, independent of hidden handler flags/zone branches.
        private static Quaternion CanonicalLocalRotation(float rot)
        {
            Quaternion qb = Quaternion.LookRotation(Vector3.up, Vector3.up);
            Quaternion qp = Quaternion.Euler(90f, 0f, 0f);
            Quaternion qy = Quaternion.Euler(0f, PlacementRecord.NormDeg(rot), 0f);
            return qb * (qp * qy);
        }

        private static bool IsHandlerDragging(object h)
        {
            try
            {
                IntPtr p = PtrOf(h);
                if (p == IntPtr.Zero) return false;
                return Marshal.ReadByte(p, 0x99) != 0; // RoomItemObjectHandler._isDragging
            }
            catch { return false; }
        }

        private static int HandlerZoneType(object h)
        {
            try
            {
                object zi = GameBridge.Prop(h, "ParentPlaceZoneObjectInfo");
                if (zi != null)
                {
                    object tv = GameBridge.Prop(zi, "PlaceZoneType");
                    if (tv != null) return Convert.ToInt32(tv);
                }
            }
            catch { }
            try
            {
                IntPtr p = PtrOf(h);
                if (p != IntPtr.Zero)
                {
                    IntPtr zp = Marshal.ReadIntPtr(p, 0xd8); // _parentPlaceZoneObjectInfo
                    if (zp != IntPtr.Zero) return Marshal.ReadInt32(zp, 0x30); // _placeZoneType
                }
            }
            catch { }
            return -1;
        }

        private static void MarkRotWatch(string id, float rot)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (_rotWatch.Count > 512) _rotWatch.Clear();
            _rotWatch[id] = new RotWatch { Rot = PlacementRecord.NormDeg(rot), Until = DateTime.UtcNow.AddSeconds(2.0) };
        }

        private static void EnforceCanonicalRotation(string id, object h, float rot, string why, bool verify)
        {
            try
            {
                if (h == null) return;
                int zt = HandlerZoneType(h);
                // Door(7)/BGM(8)/Curtain(9): the game intentionally forces a fixed local rotation.
                if (zt >= 7 && zt <= 9) return;
                var comp = h as UnityEngine.Component;
                var tr = comp == null ? null : comp.transform;
                if (tr == null) return;
                Quaternion want = CanonicalLocalRotation(rot);
                Quaternion cur = tr.localRotation;
                float diff = Quaternion.Angle(cur, want);
                if (diff <= 0.5f) return;
                if (IsHandlerDragging(h))
                {
                    // Author is mid-drag: the native dragging branch orients by zone normal; never fight it.
                    if (DateTime.UtcNow >= _rotLogAt)
                    {
                        _rotLogAt = DateTime.UtcNow.AddMilliseconds(500);
                        GameBridge.Log("rot_native_drag id=" + id + " rot=" + N(rot) + " diff=" + diff.ToString("0.0", CultureInfo.InvariantCulture) +
                            " why=" + (why ?? "-") + (verify ? " via=verify" : "") + " zoneType=" + zt);
                    }
                    return;
                }
                tr.localRotation = want;
                if (DateTime.UtcNow >= _rotLogAt)
                {
                    _rotLogAt = DateTime.UtcNow.AddMilliseconds(500);
                    Vector3 ce = cur.eulerAngles, we = want.eulerAngles;
                    GameBridge.Log("rot_fix id=" + id + " rot=" + N(rot) + " diff=" + diff.ToString("0.0", CultureInfo.InvariantCulture) +
                        " native=" + N(ce.x) + "," + N(ce.y) + "," + N(ce.z) + " want=" + N(we.x) + "," + N(we.y) + "," + N(we.z) +
                        " why=" + (why ?? "-") + (verify ? " via=verify" : "") + " zoneType=" + zt);
                }
            }
            catch { }
        }

        private static void VerifyCanonicalRotations()
        {
            if (_rotWatch.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            if (now < _rotNextCheckAt) return;
            _rotNextCheckAt = now.AddMilliseconds(150);
            List<string> drop = null;
            foreach (var kv in _rotWatch)
            {
                string id = kv.Key;
                RotWatch rw = kv.Value;
                if (now > rw.Until) { (drop ?? (drop = new List<string>())).Add(id); continue; }
                try
                {
                    // d294 (RITUI compatibility): a local rotation edit was just emitted and the round trip
                    // (local op -> host -> echo PATCH) has not come back yet. Don't force the OLD doc angle
                    // over the transform while the author is still turning it (guest log showed
                    // rot_fix ... why=verify right after every RITUI rotate step = "一调就弹回").
                    DateTime lt;
                    if (_localUpdAt.TryGetValue(id, out lt) && (now - lt).TotalMilliseconds < 900.0)
                    {
                        if (now >= _rotHoldLogAt)
                        {
                            _rotHoldLogAt = now.AddMilliseconds(500);
                            GameBridge.Log("rot_verify_hold id=" + id + " age_ms=" + ((int)(now - lt).TotalMilliseconds));
                        }
                        continue;
                    }
                    object h = GetHandlerById(id);
                    if (h == null || !IsLiveHandlerObj(h)) continue;
                    EnforceCanonicalRotation(id, h, rw.Rot, "verify", true);
                }
                catch { }
            }
            if (drop != null) for (int i = 0; i < drop.Count; i++) _rotWatch.Remove(drop[i]);
        }

        // d294: keep RITUI's uniform 大小 (Scale 0.1..10) on the transform even when it is outside the
        // game's official scale range (0.5..2) that native ApplyScale / GetPlacementScale clamp to.
        private static void EnforceRecordScale(string id, object h, object pl, PlacementRecord r, string why)
        {
            try
            {
                if (h == null || r == null || !r.Scale.HasValue) return;
                int zt = HandlerZoneType(h);
                if (zt >= 7 && zt <= 9) return;             // Door / BGM / Curtain keep engine-fixed local scale
                if (IsHandlerDragging(h)) return;
                var comp = h as UnityEngine.Component;
                var tr = comp == null ? null : comp.transform;
                if (tr == null) return;
                float want = r.Scale.Value;
                if (float.IsNaN(want) || want < 0.05f) want = 0.05f;
                if (want > 20f) want = 20f;
                float cur = 0f;
                try { cur = tr.localScale.x; } catch { }
                if (Math.Abs(cur - want) > 0.01f)
                {
                    try { tr.localScale = new Vector3(want, want, want); } catch { }
                    if (DateTime.UtcNow >= _scaleLogAt)
                    {
                        _scaleLogAt = DateTime.UtcNow.AddMilliseconds(500);
                        GameBridge.Log("scale_fix id=" + id + " want=" + N(want) + " native=" + N(cur) +
                            " why=" + (why ?? "-"));
                    }
                }
            }
            catch { }
        }

        private static void ApplyCustomIfNeeded(string id, PlacementRecord r)
        {
            try
            {
                string payload = r.CustomPayload ?? "";
                string applied;
                bool has = _appliedCustom.TryGetValue(id, out applied);
                if (has && string.Equals(applied, payload, StringComparison.Ordinal)) { _customTarget.Remove(id); return; }
                // If the game state already carries exactly the payload the document wants (e.g. the game's own
                // restorer restored the same custom data during native undo), adopt it instead of invoking the
                // async custom applier again over a handler the game is still initializing.
                if (_gameRestoredAt.ContainsKey(id) && !string.IsNullOrEmpty(payload))
                {
                    string curPay = ""; try { curPay = CustomPayloadOf(id) ?? ""; } catch { }
                    if (string.Equals(curPay, payload, StringComparison.Ordinal))
                    {
                        _appliedCustom[id] = payload; _customInSync[id] = payload;
                        _customPending.Remove(id); _customTarget.Remove(id); _customRetryAt.Remove(id);
                        return;
                    }
                }
                // remember what the document wants applied to this item; PollCustom uses it to retry a failed
                // apply instead of mistaking the stale local material for a local edit and echoing it back
                _customTarget[id] = payload;
                if (string.IsNullOrEmpty(payload))
                {
                    // only clear when something was applied before or the game still carries customized data
                    bool curCust = false;
                    try { curCust = !string.IsNullOrEmpty(CustomPayloadOf(id)); } catch { }
                    if ((!has || string.IsNullOrEmpty(applied)) && !curCust)
                    {
                        _appliedCustom[id] = ""; _customInSync[id] = ""; _customPending.Remove(id); _customTarget.Remove(id); return;
                    }
                }
                object h = GetHandlerById(id);
                if (h == null)
                {
                    // will be retried from PumpPendingCreates / PollCustom once visual is ready
                    _appliedCustom.Remove(id);
                    _customInSync.Remove(id);
                    return;
                }
                bool ok = ApplyCustomPayload(id, payload);
                if (ok)
                {
                    _appliedCustom[id] = payload;
                    _customInSync[id] = payload;
                    _customPending.Remove(id);
                    _customTarget.Remove(id);
                }
            }
            catch { }
        }

        private static void DeleteInGame(string id, string why, bool armTombstone = true)
        {
            if (string.IsNullOrEmpty(id)) return;
            // only an in-flight restore started by US can produce an orphan handler without URD data after this
            // delete. Game-driven restores (native undo/redo, duplicate, auto-place) write URD data first and must
            // never be touched by the tombstone pump.
            bool wasCreating = _createdByUs.Contains(id) || _pendingCreates.ContainsKey(id);
            if (armTombstone && wasCreating) _tombstones[id] = DateTime.UtcNow.AddSeconds(6.5);
            object list = UrdList();
            object pl = FindUrdDataInList(list, id);
            object h = GetHandlerById(id);
            UnityEngine.GameObject capGo = null;
            try { var c = h as UnityEngine.Component; if (c != null) capGo = c.gameObject; } catch { }
            bool offOk = false, urdRemoved = false;
            bool prevApply = _applying;
            _applying = true;
            Rebuilding = true;
            try
            {
                if (pl != null || h != null)
                {
                    try { offOk = OfficialDelete(id); } catch { }
                }
                // guest stale path: official deleter may not remove our URD entry -> remove by id explicitly
                object l2 = UrdList();
                int n = CountList(l2);
                if (l2 != null && FindUrdDataInList(l2, id) != null)
                {
                    for (int i = CountList(l2) - 1; i >= 0; i--)
                    {
                        object it = ListItem(l2, i);
                        if (it == null) continue;
                        if (string.Equals(IdOr(it), id, StringComparison.OrdinalIgnoreCase)) { ListRemoveAt(l2, i); urdRemoved = true; }
                    }
                }
                ForgetPlacedDict(id);
            }
            catch { }
            finally { _applying = prevApply; Rebuilding = false; }
            if (capGo != null && GameBridge.IsUnityAlive(capGo))
            {
                // hide immediately; defer Destroy so the game's own delete-notify pipeline can finish first
                try { capGo.SetActive(false); } catch { }
                _deferredDestroy.Add(new KeyValuePair<UnityEngine.GameObject, DateTime>(capGo, DateTime.UtcNow.AddSeconds(1.5)));
            }
            RemoveCustomEntries(id);
            _rendered.Remove(id);
            _pendingCreates.Remove(id);
            _restoreTries.Remove(id);
            _createdByUs.Remove(id);
            _pendingAttach.Remove(id);
            _pendingAttachAt.Remove(id);
            _appliedCustom.Remove(id);
            _customCache.Remove(id);
            _customInSync.Remove(id);
            _customPending.Remove(id);
            _customTarget.Remove(id);
            _customRetryAt.Remove(id);
            _adoptLogAt.Remove(id);
            _gameRestoredAt.Remove(id);
            _localNewSeenAt.Remove(id);
            _localNewKey.Remove(id);
            _localSubmitted.Remove(id);
            _missingSince.Remove(id);
            _localUpdAt.Remove(id);
            GameBridge.Log("v2_delete id=" + id + " official=" + (offOk ? 1 : 0) + " urd_removed=" + (urdRemoved ? 1 : 0) +
                " go=" + (capGo != null ? 1 : 0) + " why=" + (why ?? "-"));
        }

        private static void RemoveCustomEntries(string id)
        {
            try
            {
                object urd = HostUrd ?? GetCurrentUrd();
                object cl = urd == null ? null : GameBridge.Prop(urd, "UserCustomRoomItemDataList");
                int n = CountList(cl);
                for (int i = n - 1; i >= 0; i--)
                {
                    object it = ListItem(cl, i);
                    if (it == null) continue;
                    if (string.Equals(IdOr2(it), id, StringComparison.OrdinalIgnoreCase)) ListRemoveAt(cl, i);
                }
            }
            catch { }
        }

        // ---------------- snapshot reconcile + pending pumps ----------------
        private static void ReconcileFromDoc(string why)
        {
            try
            {
                RoomDocument doc = Doc;
                if (doc == null) return;
                int created = 0, updated = 0, removed = 0;
                foreach (PlacementRecord dr in doc.SortedRecords())
                {
                    PlacementRecord rr;
                    if (!_rendered.TryGetValue(dr.Id, out rr))
                    {
                        EnsureRecordInGame(dr, why + ":new");
                        created++;
                    }
                    else if (!RoomDocument.SameFields(rr, dr))
                    {
                        EnsureRecordInGame(dr, why + ":upd");
                        updated++;
                    }
                }
                List<string> gone = null;
                foreach (var kv in _rendered) if (!doc.Contains(kv.Key)) (gone ?? (gone = new List<string>())).Add(kv.Key);
                if (gone != null)
                    for (int i = 0; i < gone.Count; i++) { DeleteInGame(gone[i], why + ":gone"); removed++; }
                GameBridge.Log("v2_reconcile why=" + why + " created=" + created + " updated=" + updated + " removed=" + removed + " rendered=" + _rendered.Count);
            }
            catch (Exception e) { GameBridge.Log("v2_reconcile_ex err=" + e.GetType().Name); }
        }

        private static void PumpPendingCreates()
        {
            if (_pendingCreates.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            List<string> ids = new List<string>(_pendingCreates.Keys);
            for (int i = 0; i < ids.Count; i++)
            {
                string id = ids[i];
                DateTime deadline;
                if (!_pendingCreates.TryGetValue(id, out deadline)) continue;
                PlacementRecord r = null;
                RoomDocument doc = Doc;
                if (doc != null) r = doc.Get(id);
                if (r == null)
                {
                    if (doc != null) { _pendingCreates.Remove(id); _gameRestoredAt.Remove(id); continue; }
                    continue;
                }
                // game-restored item (native undo/duplicate): wait for the restore window AND for handler.Init
                // (which writes _userRoomItem @0xD0) before refreshing / applying custom materials.
                DateTime gRestored;
                if (_gameRestoredAt.TryGetValue(id, out gRestored))
                {
                    double sinceMs = (now - gRestored).TotalMilliseconds;
                    // d297: the 2.5s hands-off window is only for the GAME's own restorer (native undo). A
                    // mod-initiated retry (_createdByUs) must not wait it out again: it only needs the
                    // Init-ready check below (HandlerHasUserRoomItem / HandlerReadyForVisual).
                    if (sinceMs < 2500 && !_createdByUs.Contains(id))
                    {
                        _pendingCreates[id] = gRestored.AddMilliseconds(2650);
                        continue;
                    }
                }
                object h = GetHandlerById(id);
                if (!IsLiveHandlerObj(h)) { try { h = FindHandlerByExactIdScan(id); } catch { } }
                if (_gameRestoredAt.ContainsKey(id) && h != null && !HandlerHasUserRoomItem(h) && (now - gRestored).TotalMilliseconds < 8000)
                {
                    // restorer has not run handler.Init yet: keep waiting a bit longer
                    _pendingCreates[id] = now.AddMilliseconds(300);
                    continue;
                }
                object pl = FindUrdData(id);
                if (pl == null && h != null)
                {
                    AdoptHandlerDataIntoUrd(id, h, r, "pump");
                    pl = FindUrdData(id);
                }
                if (h != null && pl == null)
                {
                    // handler exists, its data is still not readable: wait instead of restoring a duplicate
                    DateTime lgAt;
                    if (!_adoptLogAt.TryGetValue(id, out lgAt) || now >= lgAt)
                    {
                        _adoptLogAt[id] = now.AddSeconds(5);
                        GameBridge.Log("v2_adopt_wait_still id=" + id + " h=1 pl=0");
                    }
                    _pendingCreates[id] = now.AddMilliseconds(800);
                    continue;
                }
                if (!string.IsNullOrEmpty(r.ParentId) && _pendingCreates.ContainsKey(r.ParentId) && !_rendered.ContainsKey(r.ParentId))
                {
                    // d320: wait for the parent to be refreshed/attached first; otherwise the child is positioned relative
                    // to a parent handler that is still at its default transform (logged wpos matched local, not nested).
                    _pendingCreates[id] = now.AddMilliseconds(250);
                    continue;
                }
                if (h != null && IsLiveHandlerObj(h) && pl != null && HandlerReadyForVisual(id, h))
                {
                    if (DateTime.UtcNow >= _watchSuppressUntil)
                    {
                        PlacementRecord cur = ReadUrdRecord(pl, false);
                        if (cur == null || StructKey(cur) != StructKey(r))
                        {
                            bool prev = _applying; _applying = true;
                            try { WriteRecordToData(pl, r, true); } finally { _applying = prev; }
                        }
                    }
                    // the official restorer List.Adds the placement into URD itself while EnsureRecordInGame also
                    // added it synchronously: collapse the duplicate right when the visual is ready
                    try { DedupeUrdList(UrdList()); } catch { }
                    RefreshVisual(id, h, pl, r, "pump_create");
                    ApplyCustomIfNeeded(id, r);
                    _rendered[id] = r.Clone();
                    _pendingCreates.Remove(id);
                    _restoreTries.Remove(id);
                    _createdByUs.Remove(id);
                    _gameRestoredAt.Remove(id);
                    string visdiag = "";
                    try
                    {
                        UnityEngine.Component hc = h as UnityEngine.Component;
                        if (hc != null)
                        {
                            UnityEngine.GameObject hgo = hc.gameObject;
                            if (hgo != null)
                            {
                                UnityEngine.Transform ht = hc.transform;
                                UnityEngine.Vector3 wp = ht != null ? ht.position : UnityEngine.Vector3.zero;
                                visdiag = " active=" + (hgo.activeInHierarchy ? 1 : 0) + " layer=" + hgo.layer +
                                    " wpos=" + N(wp.x) + "," + N(wp.y) + "," + N(wp.z) +
                                    " parent=" + (ht != null && ht.parent != null ? ht.parent.name : "-") +
                                    " children=" + (ht != null ? ht.childCount : -1);
                            }
                        }
                    }
                    catch { }
                    GameBridge.Log("v2_visual_ok id=" + id + " item=" + r.ItemId + visdiag);
                    continue;
                }
                if (now >= deadline)
                {
                    int tries;
                    _restoreTries.TryGetValue(id, out tries);
                    if (pl != null && h == null && tries < 3)
                    {
                        // d297: a game-driven restore (native undo of a delete) is supposed to add the URD data
                        // and then create the handler within ~100ms. Log on 2026-12-17 02:29: show the guest's
                        // native undo added the URD entry (v2_local_add watch_add) but NO handler ever appeared
                        // (h=0 for 10s) while the game's UndoAsync stayed pending -> the game's edit request loop
                        // stopped consuming requests (could not click/move any furniture). The old code kept
                        // waiting 10s for the game's restorer, then gave up AND marked _rendered[id]=r (fake
                        // rendered with no object) -> the item stayed invisible until an unrelated host update
                        // patch arrived. Now: after the 2.5s hands-off window with still no handler, drive the
                        // official restorer ourselves (proven to create the handler in ~100ms, incl. on undo).
                        bool wasGameRestore = _gameRestoredAt.ContainsKey(id) && !_createdByUs.Contains(id);
                        if (wasGameRestore)
                        {
                            GameBridge.Log("v2_game_restore_stalled id=" + id + " age_ms=" + (int)(now - gRestored).TotalMilliseconds +
                                " pl=1 h=0 action=mod_restore");
                        }
                        tries++; _restoreTries[id] = tries;
                        _pendingCreates[id] = now.AddMilliseconds(2000);
                        bool prev = _applying; _applying = true;
                        bool rok = false;
                        try { rok = RestoreWorldAsync(pl, id); } finally { _applying = prev; }
                        // protect the restorer's own Init window: _createdByUs makes HandlerReadyForVisual wait
                        // for IsInitialized+data, and refreshing the stamp keeps RefreshCustom off pre-Init.
                        _createdByUs.Add(id);
                        _gameRestoredAt[id] = now;
                        GameBridge.Log("v2_visual_retry id=" + id + " try=" + tries + " ok=" + (rok ? 1 : 0) + " created=1 why=" +
                            (wasGameRestore ? "game_restore_stalled" : "retry"));
                    }
                    else if (pl != null && h != null && !HandlerReadyForVisual(id, h))
                    {
                        // handler exists but the game reports it not initialized yet: keep waiting
                        _pendingCreates[id] = now.AddMilliseconds(300);
                    }
                    else if (pl != null && h == null)
                    {
                        // retries exhausted: NEVER fake _rendered when no handler exists (that is what left the
                        // native-undo item invisible until an unrelated host update patch). Keep it pending and
                        // retry slowly until a visual exists or the edit scene/session ends.
                        _restoreTries[id] = 0;
                        _pendingCreates[id] = now.AddMilliseconds(5000);
                        if (DateTime.UtcNow >= _watchGuardLogAt)
                        {
                            _watchGuardLogAt = DateTime.UtcNow.AddSeconds(2);
                            GameBridge.Log("v2_visual_slow_retry id=" + id + " tries=" + tries + " pl=1 h=0 next_s=5");
                        }
                    }
                    else
                    {
                        _pendingCreates.Remove(id);
                        _restoreTries.Remove(id);
                        _createdByUs.Remove(id);
                        if (h != null && _rendered != null && !_rendered.ContainsKey(id)) _rendered[id] = r.Clone();
                        GameBridge.Log("v2_visual_giveup id=" + id + " tries=" + tries + " pl=" + (pl != null ? 1 : 0) + " h=" + (h != null ? 1 : 0));
                    }
                }
            }
        }

        // A restore started by the game's async restorer can finish after we already processed a Delete for the
        // same id (add then immediate delete / undo of a just-restored item). Such a late handler is not in the
        // doc anymore; clean it up once so it can never remain as a local-only ghost.
        private static void PumpTombstones()
        {
            if (_tombstones.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            List<string> expired = null, hit = null;
            foreach (var kv in _tombstones)
            {
                if (now >= kv.Value) { (expired ?? (expired = new List<string>())).Add(kv.Key); continue; }
                // give the normal delete pipeline 0.5s to finish before treating a live handler as a late restore
                if (now < kv.Value.AddSeconds(-5.9)) continue;
                string id = kv.Key;
                // An orphan handler (handler exists, NO placement data in live URD) = our restorer completed after
                // the delete. If URD data exists, the game itself restored the item (native undo/duplicate/place)
                // -> never clean it; the watcher will turn it into an Add op.
                object h = null; try { h = GetHandlerForLocalAdd(id); } catch { }
                if (h == null) continue;
                object pl = null; try { pl = FindUrdData(id); } catch { }
                if (pl == null) (hit ?? (hit = new List<string>())).Add(id);
            }
            if (expired != null) for (int i = 0; i < expired.Count; i++) _tombstones.Remove(expired[i]);
            if (hit != null)
                for (int i = 0; i < hit.Count; i++)
                {
                    string id = hit[i];
                    _tombstones.Remove(id);
                    GameBridge.Log("v2_late_restore_cleanup id=" + id);
                    DeleteInGame(id, "tombstone", false);
                }
        }

        private static void PumpDeferredDestroy()
        {
            if (_deferredDestroy.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            for (int i = _deferredDestroy.Count - 1; i >= 0; i--)
            {
                var kv = _deferredDestroy[i];
                if (now < kv.Value) continue;
                _deferredDestroy.RemoveAt(i);
                UnityEngine.GameObject go = kv.Key;
                if (go == null || !GameBridge.IsUnityAlive(go)) continue;
                // safety: if this GameObject became the live handler of a doc item again (undo restore / game
                // reuse), never destroy it
                try
                {
                    object hRun = HandlerFromGo(go);
                    if (hRun != null && IsLiveHandlerObj(hRun))
                    {
                        object d = GameBridge.Prop(hRun, "UserRoomItemPlacementData");
                        string hid = d == null ? null : IdOr(d);
                        RoomDocument docNow = Doc;
                        if (!string.IsNullOrEmpty(hid) && docNow != null && docNow.Contains(hid))
                        {
                            object cur = GetHandlerById(hid);
                            if (cur != null && SamePtr(cur, hRun))
                            {
                                GameBridge.Log("v2_deferred_destroy_skip id=" + hid + " reason=live_handler");
                                continue;
                            }
                        }
                    }
                }
                catch { }
                try { go.SetActive(false); } catch { }
                try { UnityEngine.Object.Destroy(go); } catch { }
                GameBridge.Log("v2_delete_go_destroyed go=" + (go.name ?? "-"));
            }
        }

        private static void PumpPendingAttach()
        {
            if (_pendingAttach.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            List<string> done = null;
            foreach (var kv in _pendingAttach)
            {
                string cid = kv.Key, pid = kv.Value;
                DateTime at;
                if (_pendingAttachAt.TryGetValue(cid, out at) && (now - at).TotalSeconds > 30.0) { (done ?? (done = new List<string>())).Add(cid); continue; }
                object ch = GetHandlerById(cid);
                object ph = GetHandlerById(pid);
                if (ch == null || ph == null) continue;
                if (!HandlerReadyForVisual(cid, ch) || !HandlerReadyForVisual(pid, ph)) continue;
                object pl = FindUrdData(cid);
                PlacementRecord r = Doc == null ? null : Doc.Get(cid);
                if (pl == null || r == null) continue;
                if (AttachChildToParent(ch, pid, "pending", cid, r.ZoneId, pl))
                {
                    RefreshVisual(cid, ch, pl, r, "attach");
                    _pendingAttach.Remove(cid); _pendingAttachAt.Remove(cid);
                    GameBridge.Log("v2_attach_ok id=" + cid + " parent=" + pid);
                    continue;
                }
            }
            if (done != null)
                for (int i = 0; i < done.Count; i++)
                {
                    string cid = done[i];
                    string pid; _pendingAttach.TryGetValue(cid, out pid);
                    _pendingAttach.Remove(cid); _pendingAttachAt.Remove(cid);
                    GameBridge.Log("v2_attach_giveup id=" + cid + " parent=" + (pid ?? "-") + " age_s=30");
                }
        }

        private static void ReconcilePendingAttach(string why)
        {
            try
            {
                RoomDocument doc = Doc;
                if (doc == null) return;
                foreach (PlacementRecord r in doc.Records)
                {
                    if (string.IsNullOrEmpty(r.ParentId)) continue;
                    object ch = GetHandlerById(r.Id);
                    if (ch == null) continue;
                    object pl = FindUrdData(r.Id);
                    object ph = GetHandlerById(r.ParentId);
                    var tr = HandlerTransform(ch); var pt = HandlerTransform(ph);
                    bool same = false;
                    try { var cur = tr == null ? null : tr.parent; same = cur != null && pt != null && PtrOf(cur) == PtrOf(pt); } catch { }
                    if (same) continue;
                    _pendingAttach[r.Id] = r.ParentId;
                    _pendingAttachAt[r.Id] = DateTime.UtcNow;
                }
            }
            catch { }
        }

        private static void PumpPendingOps()
        {
            try
            {
                if (!IsGuest || _guest == null) return;
                List<PlacementOp> pend = _guest.PendingOps();
                if (pend.Count == 0)
                {
                    // d306: all ops confirmed -> drop tracking entries (was: kept every seq ever sent until engine reset).
                    if (_opLastSent.Count > 0) { _opLastSent.Clear(); _opTries.Clear(); }
                    return;
                }
                // d327: collapse pending Update ops per id to the newest seq (Add/Delete are always considered) and
                // cap frames per pump. 00:09-00:13 session: 4594 pending seqs were all re-sent every 0.9s/3s -> tens of
                // thousands of OP frames, v2_tx_trim drop-outs, host PATCH starved (last host-origin patch 00:10:16).
                var newestUpd = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < pend.Count; i++)
                {
                    PlacementOp q = pend[i];
                    if (q == null || q.Kind != OpKind.Update) continue;
                    string qid = q.Id ?? "";
                    long cur;
                    if (!newestUpd.TryGetValue(qid, out cur) || q.Seq > cur) newestUpd[qid] = q.Seq;
                }
                DateTime now = DateTime.UtcNow;
                int sent = 0;
                for (int i = 0; i < pend.Count && sent < 12; i++)
                {
                    PlacementOp op = pend[i];
                    if (op == null) continue;
                    if (op.Kind == OpKind.Update)
                    {
                        long ns;
                        if (newestUpd.TryGetValue(op.Id ?? "", out ns) && ns != op.Seq) continue;
                    }
                    DateTime last; int tries;
                    if (!_opLastSent.TryGetValue(op.Seq, out last)) { _opLastSent[op.Seq] = now; _opTries[op.Seq] = 1; SendRv2(Protocol.Op(op)); sent++; continue; }
                    _opTries.TryGetValue(op.Seq, out tries);
                    if (tries < 1) tries = 1;
                    int waitMs = tries >= 8 ? 3000 : 900;
                    if ((now - last).TotalMilliseconds < waitMs) continue;
                    if (tries >= 8)
                    {
                        // d306: log once at 8, retry the op at 3s cadence, resync at most once per 8s.
                        if (tries == 8)
                        {
                            GameBridge.Log("v2_op_pending_timeout seq=" + op.Seq + " id=" + op.Id);
                            _opTries[op.Seq] = 9;
                        }
                        if ((now - _lastOpTimeoutResyncAt).TotalMilliseconds >= 8000)
                        {
                            _lastOpTimeoutResyncAt = now;
                            RequestResync("op_timeout");
                        }
                        _opLastSent[op.Seq] = now;
                        SendRv2(Protocol.Op(op));
                        sent++;
                        continue;
                    }
                    tries++; _opTries[op.Seq] = tries; _opLastSent[op.Seq] = now;
                    SendRv2(Protocol.Op(op));
                    sent++;
                }
                if (_opLastSent.Count > 256 || _opTries.Count > 256) PruneOpTrack(pend);
            }
            catch { }
        }

        // d306: drop _opLastSent/_opTries entries whose seq is no longer pending (bounded memory on long sessions).
        private static void PruneOpTrack(List<PlacementOp> pend)
        {
            try
            {
                var live = new HashSet<long>();
                for (int i = 0; i < pend.Count; i++) live.Add(pend[i].Seq);
                if (live.Count == 0) { _opLastSent.Clear(); _opTries.Clear(); return; }
                List<long> dead = null;
                foreach (long k in _opLastSent.Keys) if (!live.Contains(k)) (dead ?? (dead = new List<long>())).Add(k);
                if (dead != null) for (int i = 0; i < dead.Count; i++) _opLastSent.Remove(dead[i]);
                dead = null;
                foreach (long k in _opTries.Keys) if (!live.Contains(k)) (dead ?? (dead = new List<long>())).Add(k);
                if (dead != null) for (int i = 0; i < dead.Count; i++) _opTries.Remove(dead[i]);
            }
            catch { }
        }

        // ---------------- Tick ----------------
        // d295: watch the game's confirm dialog while guest is editing (see _guestDialogAt comment).
        private static void GuestDialogGuard(DateTime now)
        {
            try
            {
                if (!IsGuest) { _guestDialogAt = DateTime.MinValue; return; }
                bool dlg = false;
                try { dlg = GameBridge.IsSceneLoaded("S_DialogScene"); } catch { }
                if (!dlg) return;
                if (_guestDialogAt == DateTime.MinValue)
                    GameBridge.Log("v2_guest_dialog=1 why=S_DialogScene hold_ms=1500");
                _guestDialogAt = now;
            }
            catch { }
        }

        public static bool GuestOpsHold()
        {
            try
            {
                if (!IsGuest) return false;
                if (_guestDialogAt == DateTime.MinValue) return false;
                return (DateTime.UtcNow - _guestDialogAt).TotalMilliseconds < 1500.0;
            }
            catch { return false; }
        }

        // d296: decide what to do with buffered guest ops (see _heldOps comment). Called every Tick.
        private static void ResolveHeldOps(DateTime now)
        {
            try
            {
                if (_heldOps.Count == 0) return;
                bool editLoaded = false;
                try { editLoaded = GameBridge.IsEditSceneLoaded(); } catch { }
                if (!SessionGate.Active || !editLoaded)
                {
                    int n = _heldOps.Count;
                    _heldOps.Clear();
                    GameBridge.Log("v2_hold_drop n=" + n + " reason=exit");
                    return;
                }
                if (GuestOpsHold()) return;
                int cnt = _heldOps.Count;
                var ops = new List<HeldOp>(_heldOps);
                _heldOps.Clear();
                GameBridge.Log("v2_hold_flush n=" + cnt);
                for (int i = 0; i < ops.Count; i++)
                {
                    HeldOp op = ops[i];
                    if (op == null) continue;
                    try { EmitLocal(op.Kind, op.Rec, op.Id, op.Why, true); } catch { }
                }
            }
            catch { }
        }

        public static void Tick()
        {
            try
            {
                if (OldVersionLoaded())
                {
                    if (!_oldConflictLogged) { _oldConflictLogged = true; GameBridge.Log("v2_conflict old_roompreview_dll_loaded=1 action=disabled remove Mods/RoomPreview.dll"); }
                    return;
                }
                // d285u watchdog: no room being hosted/joined => do NOT run sync scanning/transmission at all
                // (no SaveFileGuard.GuardTick, no Ensure/hook reflection, no URD/furniture watch, no P2P pump).
                if (!RoomPreviewMod.WatchdogActive) return;
                SessionGate.Watchdog();
                try { SaveFileGuard.GuardTick(); } catch { }
                Ensure();
                if (!SessionGate.Active)
                {
                    _applying = false;
                    if (_heldOps.Count > 0)
                    {
                        int hn = _heldOps.Count;
                        _heldOps.Clear();
                        _guestDialogAt = DateTime.MinValue;
                        GameBridge.Log("v2_hold_drop n=" + hn + " reason=session_inactive");
                    }
                    // The session can become inactive BEFORE the edit scene finishes unloading (leave room /
                    // friend left). The early return above used to skip the edit_scene_lost cleanup, so the next
                    // session could inherit proxies/DI services of the dead scene. Poll cheaply while idle.
                    if (DateTime.UtcNow >= _idleSceneCheckAt)
                    {
                        _idleSceneCheckAt = DateTime.UtcNow.AddMilliseconds(250);
                        if (HostUrd != null || _engineUrd != null || _engineInit || _factory != null || _cmdFactory != null ||
                            _handlerGetter != null || _placedDict != null || _restorer != null || _container != null)
                        {
                            if (!GameBridge.IsEditSceneLoaded())
                            {
                                DropDeadSceneRefsIfUnloaded();
                                if (_engineInit) ResetEngineState("edit_scene_lost");
                            }
                        }
                    }
                    return;
                }
                if (_engineInit && !GameBridge.IsEditSceneLoaded())
                {
                    // the URD + every DI service captured for this edit scene are dead once the scene unloads:
                    // drop the proxies (HostUrd/caches) so a later re-entry cannot touch recycled pointers.
                    DropDeadSceneRefsIfUnloaded();
                    ResetEngineState("edit_scene_lost");
                    return;
                }
                DateTime now = DateTime.UtcNow;
                try { UndoProbeTick(now); } catch { }
                try { GuestDialogGuard(now); } catch { }
                try { ResolveHeldOps(now); } catch { }
                try { HostUrdTick(); } catch { }
                EnsureEngine();
                if (!_engineInit) return;
                try { ManualRefreshTick(); } catch { }
                try { PumpTx(); } catch { }
                try { PumpHandshake(); } catch { }
                try { PumpTx(); } catch { }
                // drain immediate queue (none currently; kept for safety)
                if (_inbox.Count > 0) _inbox.Clear();
                if (!GameBridge.IsEditSceneLoaded())
                {
                    if (DateTime.UtcNow >= _watchSuppressUntil) _watchSuppressUntil = DateTime.UtcNow.AddMilliseconds(500);
                    return;
                }
                // mod Ctrl+Z hotkey intentionally not polled: native game undo (Ctrl+Z / undo+redo buttons) is
                // the single undo authority; its effects are synced by the watcher.
                if (now >= _watchAt)
                {
                    _watchAt = now.AddMilliseconds(100);
                    PumpPendingLocalAdds();
                    if (now >= _watchSuppressUntil) WatchLocalEdits();
                    PumpPendingAttach();
                    PumpPendingCreates();
                    PumpTombstones();
                    PumpDeferredDestroy();
                    try { VerifyCanonicalRotations(); } catch { }
                }
                if (now >= _customAt && now >= _watchSuppressUntil)
                {
                    _customAt = now.AddMilliseconds(450);
                    PollCustom();
                }
                if (now >= _opPumpAt)
                {
                    _opPumpAt = now.AddMilliseconds(300);
                    PumpPendingOps();
                }
                if (IsGuest && (_snapReceived || _rp2SnapReady) && (now - _lastSyncCheckAt).TotalSeconds > 4.0)
                {
                    // d323: lightweight REV heartbeat instead of a full RESYNC every 4s (host answers with patches only
                    // when the reported rev is behind); RESYNC stays for op_timeout / gap / epoch mismatch.
                    _lastSyncCheckAt = now;
                    if (_guest != null) SendRevAck(true);
                }
            }
            catch (Exception e)
            {
                if (DateTime.UtcNow >= _logAt) { _logAt = DateTime.UtcNow.AddSeconds(2); GameBridge.Log("v2_tick_ex err=" + e.GetType().Name); }
            }
        }
    }
}
