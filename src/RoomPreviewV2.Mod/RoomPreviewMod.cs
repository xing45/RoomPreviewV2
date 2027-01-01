using System;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(RoomPreview.RoomPreviewMod), "RoomPreviewV2", "2.0.0-v2", "XingMang")]
[assembly: MelonGame("gogh Japan", "gogh")]

namespace RoomPreview
{
    /// <summary>
    /// d285x cleanup: legacy hidden panel / badge / list / inject / probe / P2P-ping dead code removed.
    /// Live surface: watchdog gating (d285u), host lobby lifecycle, guest join handshake, native UI entry
    /// (RoomPreviewMod.NativeUi.cs) and room-scene right-menu join entry (RoomPreviewMod.RoomUi.cs).
    /// V2 furniture sync lives in Sync2/FurnitureSync*.cs; guest room materialize/enter lives in P20/P3Link/ConfigHook.
    /// </summary>
    public partial class RoomPreviewMod : MelonMod
    {
        private Font _font;
        private bool _joinSyncPending;
        private int _joinTries;
        private DateTime _nextJoinTry = DateTime.MinValue;
        private ulong _joinedLobbyId = 0;
        private bool _joinFailed;
        private string _joinReason = "";
        private string _hostCodeRaw = "------";

        private IntPtr _mm;
        private ulong _lobbyId;
        private DateTime _lobbyDeadline = DateTime.MinValue;
        private bool _lobbyPending;
        private bool _steamOk;
        private bool _p2pActive = false;
        private static bool _lobbyDisabledLogged;
        private int _steamAttempts;
        private float _nextMemberPoll;
        private int _members = 1;
        private bool _leaveNotified;
        private int _lowStreak;
        private int _lastPollN = -1;
        // d314: host side member set (non-self lobby members) for up to 3 guests; per-peer join/leave diff.
        private readonly System.Collections.Generic.HashSet<ulong> _hostPeers = new System.Collections.Generic.HashSet<ulong>();
        private bool _hostPeersInit;
        // d316: Steam lobby membership may drop while the SteamNetworking P2P link is still alive (owner-side
        // Steam blip / lobby invalidation). Only evict a peer after its P2P rx has been silent this long.
        private const double LobbyKeepRxSec = 8.0;
        private DateTime _memberKeepLogAt = DateTime.MinValue;
        private DateTime _joinedKeepLogAt = DateTime.MinValue;
        private bool _confirmPending;
        private float _confirmAt;
        private bool _chatOffLogged;
        private DateTime _enterBusySince = DateTime.MinValue;
        public static RoomPreviewMod Instance;
        public static bool LobbyBusy => Instance != null && (Instance._lobbyPending || Instance._joinSyncPending);

        private string _sceneName = "?";
        private string _lastScene = "?";
        private float _nextPoll;
        private float _nextPatchTry;
        private bool _v2ConflictBlocked;
        private bool _watchdogPrev;
        private bool _enterBusy;
        private bool _diagBlockLogged;
        private bool _saveIntentPrev;
        private bool _selectSceneActive;
        // d329: title-screen "click the mouse to continue" hint (non-blocking).
        private float _titleHintAt;
        private float _titleHintSeenAt;

        // d285u: single mod watchdog. Furniture scanning / sync / P2P transmission only run while a room is
        // being hosted or joined/connected (or the session is exiting). Idle (no room) => nothing runs.
        public static bool WatchdogActive
        {
            get
            {
                try
                {
                    RoomPreviewMod m = Instance;
                    if (m == null) return false;
                    if (SessionGate.Active) return true;
                    try { if (SessionGate.Name == "exiting") return true; } catch { }
                    if (m._lobbyPending || m._joinSyncPending) return true;
                    if (m._lobbyId != 0 || m._joinedLobbyId != 0 || m._p2pActive) return true;
                    if (GuestSession.Guest || P3Link.GuestActive) return true;
                    return false;
                }
                catch { return false; }
            }
        }

        public override void OnInitializeMelon()
        {
            if (FurnitureSync.OldVersionLoaded())
            {
                _v2ConflictBlocked = true;
                try { MelonLogger.Error("RoomPreviewV2 disabled: old RoomPreview.dll is still in Mods. Remove it and restart the game."); } catch { }
                try { GameBridge.Log("v2_conflict old_roompreview_dll_loaded=1 mod_init=blocked"); } catch { }
                return;
            }
            try
            {
                if (SessionDirty.Exists())
                {
                    SessionDirty.Clear();
                    GameBridge.Log("startup_dirty handled=1 guest=0");
                    GameBridge.Log("guest_session=0 why=startup_dirty");
                }
                else
                {
                    GameBridge.Log("guest_session=0 why=startup_clean");
                }
            }
            catch { }
            try
            {
                Instance = this;
                try { SelectGuardPatch.Ensure(); } catch { }
                _font = CreateFont();
                if (_font == null) MLog("font_fail name=NotoSansSC-Regular");
                MLog("badge_removed=1 entry=native_avatar_edit_only");
                try { EnterOverlay.SetFont(_font); } catch { }
                try { VarsPatch.Ensure(); } catch (Exception ve) { MLog("vars_patch_init_fail " + ve.GetType().Name); }
                try { FurnitureSync.CtorProbe(); } catch { }
                try { CommandPatch.Ensure(); } catch { }
                try { SaveFileGuard.Install(); } catch (Exception sge) { MLog("save_guard_init_fail " + sge.GetType().Name); }
                try { ConfigHook.Ensure(); } catch (Exception ce) { MLog("config_hook_init_fail " + ce.GetType().Name); }
                try { GraffitiGate.Ensure(); } catch (Exception ge) { MLog("graffiti_init_fail " + ge.GetType().Name); }
            }
            catch (Exception e)
            {
                MLog("init_fail " + e.GetType().Name + ": " + e.Message);
            }
        }

        private bool EnsureSteam()
        {
            if (_steamOk) return true;

            _steamAttempts++;

            try
            {
                SteamInterop.InstallResolver(out _, out _);
                SteamInterop.ResolveModule();
                MLog("steam_lookup attempt=" + _steamAttempts + " hmod=0x" +
                     SteamInterop.ModuleHandle.ToString("X") + " path=" + (SteamInterop.ModulePath ?? "-"));

                bool okIface = SteamInterop.TryAcquireIfaces(out IntPtr mm, out IntPtr user, out IntPtr net, out string ierr);
                _mm = mm;
                MLog("steam_iface mm=0x" + mm.ToString("X") + " user=0x" + user.ToString("X") +
                     " net=0x" + net.ToString("X") + (ierr != null ? " err=" + ierr : ""));

                if (!okIface)
                {
                    MLog("steam_iface_null module=" + (SteamInterop.ModulePath ?? "-") +
                         " loaded=" + SteamInterop.LoadedByUs + " attempt=" + _steamAttempts);
                    if (_steamAttempts >= 4) MLog("steam_alt=Il2CppSteamworks");
                    return false;
                }

                _steamOk = true;
                if (!_lobbyDisabledLogged)
                {
                    _lobbyDisabledLogged = true;
                    MLog("lobby_mode=managed paircode_mode=lobbyid p2p=0");
                }
                MLog("steam_module name=steam_api64 path=" + (SteamInterop.ModulePath ?? "-") +
                     " hmod=0x" + SteamInterop.ModuleHandle.ToString("X") +
                     " iface=mm:0x" + mm.ToString("X") + "/user:0x" + user.ToString("X") +
                     "/net:0x" + net.ToString("X"));
                MLog("steam_ok steamid=*** dll=" + (SteamInterop.LoadedFrom ?? "?") +
                     " attempt=" + _steamAttempts);

                // T-153: lobby/dispatch line frozen — never Init/RunFrame/RegisterCallback.
                return true;
            }
            catch (Exception e)
            {
                MLog("steam_lookup_fail attempt=" + _steamAttempts + " err=" + e.GetType().Name + ": " + e.Message);
                if (_steamAttempts >= 4) MLog("steam_alt=Il2CppSteamworks");
                return false;
            }
        }

        private void OnHostClicked()
        {
            EnsureNotStuck();
            if (EnterRoom.Busy) { MLog("enter_busy action=host"); return; }
            if (_lobbyId != 0 || _lobbyPending)
            {
                MLog("host_block reason=" + (_lobbyId != 0 ? "hosting" : "pending") + " lobby=" + _lobbyId + " pending=" + (_lobbyPending ? 1 : 0));
                return;
            }

            if (!EnsureSteam())
            {
                MLog("steam_unready action=host attempt=" + _steamAttempts);
                return;
            }

            if (!ManagedSteam.TryInit(out string merr))
            {
                MLog("managed_unavailable api=CreateLobby sig=" + ManagedSteam.Signature() + " err=" + merr);
                return;
            }

            ulong call;
            try { call = ManagedSteam.CreateLobby(); }
            catch (Exception e)
            {
                MLog("lobby_create managed err=" + e.GetType().Name + ": " + e.Message);
                return;
            }
            if (call == 0)
            {
                MLog("lobby_create call=0 fail");
                return;
            }

            _lobbyPending = true;
            _lobbyDeadline = DateTime.UtcNow.AddSeconds(60);
            _members = 0;
            MLog("lobby_create managed call=0x" + call.ToString("X16") + " pending=1");
        }

        private void CompleteManaged(ulong id)
        {
            _lobbyId = id;
            _members = 1;
            MatchRoomIdentity();

            SnapP2P.HostEnable(_lobbyId);
            _p2pActive = true;
            try { ManagedSteam.ClearAcceptQueues(); } catch { }
            MLog("p2p_active=1 role=host sync_peer=" + (SnapP2P.SyncPeer == 0 ? "0" : MaskId(SnapP2P.SyncPeer)));
            BindP2P("host", _lobbyId);
            try { FurnitureSync.ArmSync(); } catch { }

            _lowStreak = 0;
            _lastPollN = -1;
            _hostPeers.Clear();
            _hostPeersInit = false;
            _confirmPending = false;
            _leaveNotified = false;

            if (ManagedSteam.TryInitChat(out string cherr)) MLog("chat_update=on");
            else if (!_chatOffLogged) { _chatOffLogged = true; MLog("chat_update=off err=" + cherr); }

            if (!LobbyCode.TryEncode(id, out string code, out string cerr))
            {
                MLog("lobby_code_fail err=" + cerr);
                return;
            }
            if (!LobbyCode.TryDecode(code, out ulong back, out string derr) || back != id)
            {
                MLog("code_roundtrip fail err=" + (derr ?? "mismatch"));
                return;
            }

            _hostCodeRaw = code;
            MLog("lobby_created id=" + id + " code=" + LobbyCode.Format(code));
            MLog("code_roundtrip ok=1");
        }

        private void PumpManagedLobby()
        {
            if (ManagedSteam.Fired)
            {
                _lobbyPending = false;
                if (!ManagedSteam.Matched) return;

                if (ManagedSteam.Result != 1 || ManagedSteam.LobbyId == 0)
                {
                    MLog("lobby_cb err=" + ManagedSteam.Result);
                    _members = 0;
                    return;
                }

                CompleteManaged(ManagedSteam.LobbyId);
                return;
            }

            if (DateTime.UtcNow > _lobbyDeadline)
            {
                _lobbyPending = false;
                MLog("lobby_timeout 60s");
                _members = 0;
                ManagedSteam.Dispose();
            }
        }

        private void MatchRoomIdentity()
        {
            // d285w: no SaveData scan here. Identify the room by the game's selected slot and bind the live URD.
            int rid = -1;
            try { GameBridge.TryReadCurrentSelectUserRoomId(out rid); } catch { }
            MLog("host_room slot=" + rid);
            try
            {
                object cur = GameBridge.GetCurrentUserRoomData(null, out string hv, out string he);
                int n = 0;
                string bsrc = FurnitureSync.BindHostUrd(cur, out n);
                if (n > 0) MLog("hosturd_bind src=" + bsrc + " n=" + n + " id=" + rid + " via=" + (hv ?? "-") + " ok=1");
                else MLog("hosturd_fail reason=" + (cur == null ? "null:" + (he ?? "-") : bsrc) + " n=" + n + " id=" + rid + " ok=0");
            }
            catch (Exception he2) { MLog("hosturd_fail reason=ex:" + he2.GetType().Name + " ok=0"); }
        }

        /// <summary>T-164/d314: host-only, managed source, 2s; one 0.5s confirm read after the first low value.
        /// d314: host + up to 3 guests -> diff the Steam lobby member set per poll; notify per leaving peer.</summary>
        private void PollMembers()
        {
            if (_lobbyId == 0) return;

            int n;
            try { n = ManagedSteam.Members(_lobbyId); }
            catch { n = -1; }
            if (n < 0) n = 0;

            if (_lastPollN < 0) MLog("members_poll init=" + n);
            else if (n != _lastPollN) MLog("members_poll members=" + _lastPollN + "→" + n);
            _lastPollN = n;

            ulong me = 0;
            try { me = ManagedSteam.SelfId(); } catch { me = 0; }
            var cur = new System.Collections.Generic.HashSet<ulong>();
            for (int i = 0; i < n && i < 64; i++)
            {
                ulong m = 0;
                try { m = ManagedSteam.MemberAt(_lobbyId, i); } catch { m = 0; }
                if (m != 0 && m != me) cur.Add(m);
            }
            if (!_hostPeersInit)
            {
                _hostPeersInit = true;
                _hostPeers.Clear();
                foreach (ulong p in cur) _hostPeers.Add(p);
                if (cur.Count > 0) MLog("members_init peers=" + cur.Count);
            }
            else
            {
                foreach (ulong p in cur)
                {
                    if (_hostPeers.Contains(p)) continue;
                    _hostPeers.Add(p);
                    MLog("member_join peers=" + _hostPeers.Count + " peer_hash=" + SnapP2P.Hash8(p));
                }
                // d316: every poll, check peers no longer listed by Steam; keep them while their P2P rx is fresh
                // (lobby blip), evict only after silent > LobbyKeepRxSec (real leave / crash).
                var gone = new System.Collections.Generic.List<ulong>();
                foreach (ulong p in _hostPeers) if (!cur.Contains(p)) gone.Add(p);
                for (int gi = 0; gi < gone.Count; gi++)
                {
                    ulong p = gone[gi];
                    bool known = false; double age = 9999.0;
                    try { known = SnapP2P.IsKnownPeer(p); age = SnapP2P.PeerRxAgeSec(p); } catch { }
                    if (known && age <= LobbyKeepRxSec)
                    {
                        if (DateTime.UtcNow >= _memberKeepLogAt)
                        {
                            _memberKeepLogAt = DateTime.UtcNow.AddSeconds(5);
                            MLog("member_left_keep=1 peer_hash=" + SnapP2P.Hash8(p) + " lobby_members=" + n + " rx_age_ms=" + ((int)(age * 1000)).ToString());
                        }
                        continue; // still in _hostPeers; P2P session kept alive
                    }
                    _hostPeers.Remove(p);
                    MLog("member_left peers=" + _hostPeers.Count + " peer_hash=" + SnapP2P.Hash8(p) + " rx_age_ms=" + ((int)(age * 1000)).ToString());
                    try { HostPeerLeftOne(p, "members_left"); } catch { }
                }
            }

            int alive = 0;
            try { alive = SnapP2P.AlivePeerCount(LobbyKeepRxSec); } catch { }
            int disp = n < (1 + alive) ? (1 + alive) : n;
            if (n >= 2)
            {
                _lowStreak = 0;
                _confirmPending = false;
                if (_leaveNotified)
                {
                    _leaveNotified = false;
                    MLog("members_back=1 members=" + n);
                }
            }
            else
            {
                _lowStreak++;
                if (_lowStreak == 1)
                {
                    _confirmPending = true;
                    _confirmAt = Time.unscaledTime + 0.5f;
                }
                if (_lowStreak >= 2 && !_leaveNotified)
                {
                    _leaveNotified = true;
                    if (alive > 0 || _hostPeers.Count > 0)
                    {
                        if (DateTime.UtcNow >= _memberKeepLogAt)
                        {
                            _memberKeepLogAt = DateTime.UtcNow.AddSeconds(5);
                            MLog("members_left_keep=1 members=" + n + " alive=" + alive + " kept_peers=" + _hostPeers.Count);
                        }
                    }
                    else
                    {
                        MLog("members_left=1 members=" + n);
                        // d291/d314: all guests left the lobby (and no live P2P peer) -> drop every peer link/icon.
                        try { HostPeerLeft("members_left"); } catch { }
                    }
                }
            }
            if (_members != disp) _members = disp;
        }

        private void HostPeerLeft(string why)
        {
            try
            {
                _hostPeers.Clear();
                bool hadPeer = false;
                try { hadPeer = FurnitureSync.HasRealPeer(); } catch { }
                MLog("host_peer_left=1 reason=" + (why ?? "-") + " had_peer=" + (hadPeer ? 1 : 0));
                // d295: right after opening a room members=1 is just the host itself (syncPeer=self, had_peer=0);
                // clearing then killed the initial V2 peer target (rt2_tx_fail nopeer). Only clear a real peer.
                if (!hadPeer) { MLog("host_peer_left_skip=1 reason=no_real_peer"); return; }
                try { SnapP2P.HostPeerLeft(why); } catch { }
                try { FurnitureSync.OnPeerLeft(why ?? "lobby"); } catch { }
            }
            catch (Exception e) { MLog("host_peer_left err=" + e.GetType().Name); }
        }

        // d314: one of several guests left; other guests stay connected.
        private void HostPeerLeftOne(ulong peer, string why)
        {
            try
            {
                MLog("host_peer_left=1 reason=" + (why ?? "-") + " peer_hash=" + SnapP2P.Hash8(peer));
                try { SnapP2P.HostPeerLeft(peer, why); } catch { }
                try { FurnitureSync.OnPeerLeft(peer, why ?? "lobby"); } catch { }
            }
            catch (Exception e) { MLog("host_peer_left err=" + e.GetType().Name); }
        }

        private void OnCopyClicked()
        {
            try { GUIUtility.systemCopyBuffer = _hostCodeRaw ?? ""; } catch { }
            MLog("host_copy len=" + (_hostCodeRaw == null ? 0 : _hostCodeRaw.Length));
        }

        private void OnCloseHostClicked()
        {
            EnsureNotStuck();
            try { SessionGate.SetExiting("close_room"); } catch { }
            ResetRoomState("close_room ok lobby=0 busy=0 overlay=hidden");
        }

        private void OnManualReset()
        {
            EnsureNotStuck();
            bool wasGuest = false;
            bool wasHosting = false;
            try { wasGuest = P3Link.GuestActive || GuestSession.Guest || SessionGate.Name == "guesting"; } catch { }
            try { wasHosting = _lobbyId != 0 || _lobbyPending; } catch { }
            try { P20.Restore("manual_reset"); } catch { }
            ResetRoomState("manual_reset");
            // d304: manual 断开联机/重置 from the injected host room must also return the guest to their own room
            // (before this it only reset mod state -> guest stayed in the host room scene and could save over own slot).
            if (wasGuest || (!wasHosting && P20.HasReturnSlot))
            {
                try { P20.ReturnToOwnRoom("manual_reset"); } catch { }
            }
        }

        private void ClearJoinedLobby(string why)
        {
            ulong j = _joinedLobbyId;
            _joinedLobbyId = 0;
            if (j == 0) return;
            try
            {
                if (_mm != IntPtr.Zero) SteamInterop.LeaveLobby(_mm, j);
                MLog("lobby_leave joined=1 why=" + (why ?? "-"));
            }
            catch (Exception e) { MLog("lobby_leave joined err=" + e.GetType().Name); }
        }

        /// <summary>T-166: idempotent full reset; safe to call in any order / repeatedly.</summary>
        private void ResetRoomState(string tag)
        {
            ulong oldLobby = _lobbyId;
            ulong oldJoined = _joinedLobbyId;
            if (oldLobby != 0)
            {
                try
                {
                    if (_mm != IntPtr.Zero) SteamInterop.LeaveLobby(_mm, oldLobby);
                    MLog("lobby_leave=1");
                }
                catch (Exception e) { MLog("lobby_leave err=" + e.GetType().Name); }
                _lobbyId = 0;
            }
            if (oldJoined != 0 && oldJoined != oldLobby)
            {
                try
                {
                    if (_mm != IntPtr.Zero) SteamInterop.LeaveLobby(_mm, oldJoined);
                    MLog("lobby_leave joined=1");
                }
                catch (Exception e) { MLog("lobby_leave joined err=" + e.GetType().Name); }
            }
            _joinedLobbyId = 0;

            ManagedSteam.Pending = false;
            ManagedSteam.Joined = false;
            ManagedSteam.EnterResponse = -1;
            _lobbyPending = false;
            _lobbyDeadline = DateTime.MinValue;
            _joinSyncPending = false;
            _joinFailed = false;
            _joinReason = "";
            _joinTries = 0;
            _nextJoinTry = DateTime.MinValue;
            _p2pActive = false;
            try { ManagedSteam.ClearAcceptQueues(); } catch { }
            _members = 1;
            _leaveNotified = false;
            _lowStreak = 0;
            _lastPollN = -1;
            _hostPeers.Clear();
            _hostPeersInit = false;
            _confirmPending = false;
            _enterBusySince = DateTime.MinValue;
            _hostCodeRaw = "";

            try { SessionGate.SetIdle("close_room"); } catch { }
            try { GuestSession.Clear(true, "room_reset"); } catch { }
            try { P3Link.ClearGuest(); } catch { }
            ClearP2PKept();
            EnterRoom.Abort();
            SnapP2P.Reset();
            // d307: full exit teardown - stop every session-only subsystem and reset all mod-side state.
            try { SaveFileGuard.ShieldOff("room_reset"); } catch { }
            try { ConfigHook.Suspended = false; } catch { }
            try { EditForce.ResetForce("room_reset"); } catch { }
            try { CommandPatch.ResetSeen(); } catch { }
            try { EnterOverlay.SetKeep(false); } catch { }
            try { if (P20.Armed) P20.RequestRuntimeReset(tag); else P20.ResetRuntimeState(tag); } catch { }
            EnterOverlay.Hide();
            // d289: capture the edit input gate right after any reset (host close-room in S_RoomEditScene).
            try { EditProbeKick(); } catch { }

            MLog(tag);
        }

        // d285x: called from SessionGate.Watchdog() ForceIdle — full teardown so no lobby/guest/joined state survives.
        // d288: a guest whose host went silent/left gets the same teardown as the manual 断开联机 button +
        // a toast, so the UI refreshes to 未联机 and the player is told why.
        public void ResetFromWatchdog(string tag)
        {
            string t = tag ?? "watchdog";
            bool wasGuest = false;
            try { wasGuest = P3Link.GuestActive || GuestSession.Guest; } catch { }
            // d288: use the same reason as the manual 断开联机 button ("manual_reset") so P20 restores the
            // guest's own room immediately even while S_RoomScene is still loaded (otherwise Restore defers
            // 5s and re-enters with bypass). Sequence mirrors OnManualReset().
            if (wasGuest) { try { P20.Restore("manual_reset"); } catch { } }
            try { P20.AbortForWatchdog(t); } catch { }
            ResetRoomState(t);
            if (wasGuest)
            {
                // d304: full return-to-own-room flow (close edit/dialog -> title -> home -> own slot -> own room);
                // replaces the d303 bare title push (which did not handle the edit scene or the confirm dialog).
                try { P20.ReturnToOwnRoom("watchdog:" + t); } catch { }
                try { EnterOverlay.ShowToast("房主已关闭房间或掉线，已断开联机"); } catch { }
            }
        }

        // d288: guest-side lobby watch. The host closing the room leaves our Steam lobby (owner leaves /
        // members drop). The mod never polled the joined lobby before, so the guest sat in the host's room
        // until they manually left (d286: 3m29s later, no toast, no UI refresh).
        private float _nextJoinedPoll;
        private int _joinedPollMiss;

        private void PollJoinedMembers()
        {
            try
            {
                if (_joinedLobbyId == 0) return;
                bool guestActive = false;
                try { guestActive = GuestSession.Guest || P3Link.GuestActive; } catch { }
                if (!guestActive) return;
                int n = -1;
                try { n = ManagedSteam.Members(_joinedLobbyId); } catch { n = -1; }
                ulong owner = 0;
                try { owner = ManagedSteam.Owner(_joinedLobbyId); } catch { owner = 0; }
                ulong self = 0;
                try { self = ManagedSteam.SelfId(); } catch { self = 0; }
                bool hostHere = owner != 0 && owner != self;
                if (hostHere)
                {
                    try { hostHere = ManagedSteam.IsLobbyMember(_joinedLobbyId, owner); } catch { hostHere = false; }
                }
                if (n >= 2 && hostHere) { _joinedPollMiss = 0; return; }
                // d316: Steam lobby membership can drop (owner-side Steam blip / lobby invalidation) while the
                // SteamNetworking P2P session keeps flowing heartbeats. Trust fresh P2P rx and keep the session.
                bool rxFresh = false; double rxAge = 9999.0;
                try
                {
                    if (SnapP2P.LastRxAt != DateTime.MinValue)
                    {
                        rxAge = (DateTime.UtcNow - SnapP2P.LastRxAt).TotalSeconds;
                        rxFresh = rxAge <= LobbyKeepRxSec;
                    }
                }
                catch { }
                if (rxFresh)
                {
                    _joinedPollMiss = 0;
                    if (DateTime.UtcNow >= _joinedKeepLogAt)
                    {
                        _joinedKeepLogAt = DateTime.UtcNow.AddSeconds(5);
                        MLog("lobby_lost_keep=1 members=" + n + " owner_self=" + ((owner != 0 && owner == self) ? 1 : 0) +
                             " rx_age_ms=" + ((int)(rxAge * 1000)).ToString() + " lobby=" + _joinedLobbyId);
                    }
                    return;
                }
                _joinedPollMiss++;
                if (_joinedPollMiss < 2) return;   // debounce: Steam lobby state takes a beat to settle
                MLog("host_left members=" + n + " owner_self=" + ((owner != 0 && owner == self) ? 1 : 0) +
                     " lobby=" + _joinedLobbyId);
                _joinedPollMiss = 0;
                PeerLost("host_left");
            }
            catch { }
        }

        private void PeerLost(string why)
        {
            MLog("peer_lost reason=" + (why ?? "-"));
            try { P20.Restore("manual_reset"); } catch { }
            ResetRoomState("peer_lost:" + (why ?? "-"));
            // d304: host closed / left -> leave the injected host room scene and go back to own room
            // (d303: this path did not push title; guest stayed in host room scene, 06:06:47 saved over own slot 2).
            try { P20.ReturnToOwnRoom("peer_lost:" + (why ?? "-")); } catch { }
            try { EnterOverlay.ShowToast("房主已关闭房间或掉线，已断开联机"); } catch { }
        }

        private ulong _orphanLobbyCleaned = 0;
        private DateTime _nextJoinSanityAt = DateTime.MinValue;

        // Periodic self-healing for lobby/join state:
        // 1) a CreateLobby callback arriving after we cancelled (left edit / reset) is an orphan -> leave it;
        // 2) a join attempt that entered a lobby but never got a guest session (SNAP_FAIL / timeout / self-join)
        //    must not leave _joinedLobbyId dangling (UI showed "已加入/人数 1/2" forever and close did nothing).
        // d329: S_TitleScene = the "gogh" logo screen. Its timing sequence waits on a full-screen click layer
        // (TitleSequenceNextRequest): nothing moves until the player clicks the mouse once. After our flows
        // push the game to the title scene (own_return title_push) players who don't know that just stare at
        // the logo, so show a non-blocking hint "点一下鼠标继续" while the title scene is active.
        private void TitleClickHintTick(string scene)
        {
            if (scene != "S_TitleScene") { _titleHintSeenAt = 0f; return; }
            _titleHintSeenAt = Time.unscaledTime;
            if (Time.unscaledTime < _titleHintAt) return;
            _titleHintAt = Time.unscaledTime + 2f;
            if (EnterOverlay.Visible) return;   // never clobber a full/keep overlay of the return flow
            MLog("title_click_hint");
            EnterOverlay.ShowClickHint("点一下鼠标继续");
        }

        private void JoinStateSanity()
        {
            if (DateTime.UtcNow < _nextJoinSanityAt) return;
            _nextJoinSanityAt = DateTime.UtcNow.AddMilliseconds(200);
            try
            {
                if (!_lobbyPending && _lobbyId == 0 && _joinedLobbyId == 0 &&
                    ManagedSteam.Fired && ManagedSteam.Matched && ManagedSteam.Result == 1 &&
                    ManagedSteam.LobbyId != 0 && ManagedSteam.LobbyId != _orphanLobbyCleaned)
                {
                    ulong orphan = ManagedSteam.LobbyId;
                    _orphanLobbyCleaned = orphan;
                    try { if (_mm != IntPtr.Zero) SteamInterop.LeaveLobby(_mm, orphan); } catch { }
                    MLog("orphan_lobby_leave id=" + orphan);
                }
                if (_joinedLobbyId != 0 && !_joinSyncPending)
                {
                    bool guestActive = false;
                    try { guestActive = GuestSession.Guest || P3Link.GuestActive; } catch { }
                    if (!guestActive)
                    {
                        ulong j = _joinedLobbyId;
                        MLog("join_state_cleanup lobby=" + j + " failed=" + (_joinFailed ? 1 : 0) + " reason=" + (_joinReason ?? "-"));
                        ClearJoinedLobby("state_cleanup");
                        if (_lobbyId == 0) _p2pActive = false;
                        if (!_joinFailed) { _joinFailed = true; _joinReason = "join"; }
                    }
                }
            }
            catch { }
        }

        private void EnsureNotStuck()
        {
            if (!EnterRoom.Busy)
            {
                _enterBusySince = DateTime.MinValue;
                return;
            }
            if (EnterRoom.InWait) return;   // T-180: let the 3s/30s deadlines run
            if (_enterBusySince == DateTime.MinValue)
            {
                _enterBusySince = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - _enterBusySince).TotalSeconds <= 15) return;

            MLog("busy_reset timeout=1");
            EnterRoom.BusyReset();
            _enterBusySince = DateTime.MinValue;
            _enterBusy = false;
        }

        private void SubmitJoinCode(string raw)
        {
            EnsureNotStuck();
            if (EnterRoom.Busy) { MLog("enter_busy action=join_submit"); return; }
            string sceneNow = "";
            try { sceneNow = GameBridge.ActiveSceneName() ?? ""; } catch { }
            if (GameBridge.IsEditSceneLoaded() || sceneNow != "S_RoomScene")
            {
                _joinFailed = true;
                _joinReason = "need_room";
                MLog("join_block scene=" + sceneNow + " reason=need_room");
                return;
            }
            if (_lobbyId != 0 || _lobbyPending)
            {
                _joinFailed = true;
                _joinReason = "hosting";
                MLog("join_block reason=hosting lobby=" + _lobbyId + " pending=" + (_lobbyPending ? 1 : 0));
                return;
            }
            if (_joinedLobbyId != 0 || _joinSyncPending)
            {
                _joinFailed = true;
                _joinReason = "already_joined";
                MLog("join_block reason=already_joined lobby=" + _joinedLobbyId + " pending=" + (_joinSyncPending ? 1 : 0));
                return;
            }
            raw = raw ?? "";
            if (!LobbyCode.TryDecode(raw, out ulong lobbyId, out string cerr))
            {
                _joinFailed = true;
                _joinReason = "code";
                MLog("join_code_fail err=" + cerr);
                return;
            }

            if (!ManagedSteam.TryInitEnter(out string eerr))
            {
                _joinFailed = true;
                _joinReason = "managed";
                MLog("managed_unavailable api=Callback<LobbyEnter_t> err=" + eerr);
                return;
            }
            if (!ManagedSteam.TryJoin(lobbyId, out string jerr))
            {
                _joinFailed = true;
                _joinReason = "join";
                MLog("join_fail err=" + jerr);
                return;
            }

            ManagedSteam.Joined = false;
            ManagedSteam.EnterResponse = -1;
            _joinedLobbyId = lobbyId;
            _joinFailed = false;
            _joinReason = "";
            _joinSyncPending = true;
            _joinTries = 0;
            _nextJoinTry = DateTime.UtcNow;
            MLog("join_sent id=" + lobbyId);
        }

        private DateTime _p2pWaitAt = DateTime.MinValue;

        /// <summary>d180: bind/accept P2P right when the lobby callback lands (no waiting for a request).</summary>
        private void BindP2P(string role, ulong lobby)
        {
            try
            {
                ulong owner = ManagedSteam.Owner(lobby);
                ulong self = ManagedSteam.SelfId();
                ulong peer = role == "guest" ? owner : self;
                bool acc = ManagedSteam.P2PAccept(peer);
                bool relay = ManagedSteam.P2PAllowRelay(true);
                _p2pActive = true;
                ulong sp = 0;
                if (role == "guest") sp = owner;
                else
                {
                    sp = SnapP2P.SyncPeer != 0 ? SnapP2P.SyncPeer : ManagedSteam.LastAcceptedPeer;
                    if (sp == 0) sp = owner;
                }
                if (sp != 0) SnapP2P.SetSyncPeer(sp);
                MLog("p2p_bind=1 role=" + role + " owner=" + MaskId(owner) +
                     " relay=" + (relay ? 1 : 0) + " accept=" + (acc ? 1 : 0));
                MLog("sync_peer=1 role=" + role + " peer=" + (sp == 0 ? "0" : MaskId(sp)) +
                     " peer_hash=" + SnapP2P.Hash8(sp) + " self_hash=" + SnapP2P.SelfHash8);
                if (role == "host") { try { SessionGate.SetHosting("open_room"); } catch { } }
            }
            catch (Exception e) { MLog("p2p_bind=0 err=" + e.GetType().Name); }
        }

        private void P2PWaitTick()
        {
            try
            {
                if (_lobbyId == 0) return;
                if (_p2pActive && _members >= 2) return;
                if (DateTime.UtcNow < _p2pWaitAt) return;
                _p2pWaitAt = DateTime.UtcNow.AddSeconds(2);
                ulong owner = ManagedSteam.Owner(_lobbyId);
                MLog("p2p_wait owner=" + MaskId(owner) + " members=" + _members +
                     " active=" + (_p2pActive ? 1 : 0));
            }
            catch { }
        }

        private static void ClearP2PKept()
        {
            MLog("p2p_kept_clear=1");
        }

        private static string MaskId(ulong id)
        {
            string s = id.ToString();
            if (s.Length <= 8) return "****";
            return s.Substring(0, 4) + "****" + s.Substring(s.Length - 4);
        }

        private void PumpJoinManaged()
        {
            if (!_joinSyncPending) return;
            if (DateTime.UtcNow < _nextJoinTry) return;

            if (!ManagedSteam.Joined)
            {
                int resp = ManagedSteam.EnterResponse;
                if (resp == 2) // k_EChatRoomEnterResponseFull (d314: lobby max 4)
                {
                    _joinSyncPending = false;
                    _joinFailed = true;
                    _joinReason = "full";
                    MLog("join_fail response=2 full members=" + ManagedSteam.Members(_joinedLobbyId));
                    _p2pActive = false;
                    ClearJoinedLobby("full");
                    ClearP2PKept();
                    return;
                }
                if (resp == 4)
                {
                    int mem4 = ManagedSteam.Members(_joinedLobbyId);
                    ulong own4 = ManagedSteam.Owner(_joinedLobbyId);
                    ulong self4 = ManagedSteam.SelfId();
                    if (mem4 >= 2 && own4 != 0 && own4 != self4)
                    {
                        _joinSyncPending = false;
                        MLog("join_p2p_override response=4 members=2");
                        SnapP2P.GuestBegin(_joinedLobbyId);
                        _p2pActive = true;
                        MLog("p2p_active=1 role=guest override=1 sync_peer=" + (SnapP2P.SyncPeer == 0 ? "0" : MaskId(SnapP2P.SyncPeer)));
                        BindP2P("guest", _joinedLobbyId);
                        return;
                    }
                    _joinSyncPending = false;
                    _joinFailed = true;
                    _joinReason = "response4";
                    MLog("join_fail response=4 members=" + mem4);
                    _p2pActive = false;
                    ClearJoinedLobby("response4");
                    ClearP2PKept();
                    return;
                }
                _joinTries++;
                if (_joinTries > 10)
                {
                    _joinSyncPending = false;
                    _joinFailed = true;
                    _joinReason = "timeout";
                    MLog("join_enter_timeout lobbyId=" + _joinedLobbyId);
                    _p2pActive = false;
                    ClearJoinedLobby("enter_timeout");
                    ClearP2PKept();
                }
                else _nextJoinTry = DateTime.UtcNow.AddSeconds(1);
                return;
            }

            int members = ManagedSteam.Members(_joinedLobbyId);
            if (members >= 1)
            {
                _joinSyncPending = false;
                _members = members;
                ulong owner = ManagedSteam.Owner(_joinedLobbyId);
                bool self = ManagedSteam.IsSelfMember(_joinedLobbyId);
                MLog("join_probe lobbyId=" + _joinedLobbyId + " members=" + members +
                     " owner=" + MaskId(owner) + " me_is_member=" + self);

                SnapP2P.GuestBegin(_joinedLobbyId);
                _p2pActive = true;
                MLog("p2p_active=1 role=guest sync_peer=" + (SnapP2P.SyncPeer == 0 ? "0" : MaskId(SnapP2P.SyncPeer)));
                BindP2P("guest", _joinedLobbyId);
                return;
            }

            _joinTries++;
            if (_joinTries >= 10)
            {
                _joinSyncPending = false;
                _joinFailed = true;
                _joinReason = "join";
                MLog("join_members_zero lobbyId=" + _joinedLobbyId + " members=0");
                _p2pActive = false;
                ClearJoinedLobby("members_zero");
            }
            else
            {
                _nextJoinTry = DateTime.UtcNow.AddSeconds(1);
            }
        }

        // Used by NativeUi.NuCreateInput (legacy InputField needs UnityEngine.UI.Text components).
        private GameObject AddText(Transform parent, string name, string text, int size, FontStyle style,
                                   TextAnchor anchor, Vector2 pos, Vector2 rect, Color color)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = rect;

            UnityEngine.UI.Text t = go.AddComponent<UnityEngine.UI.Text>();
            t.font = _font;
            t.text = text ?? "";
            t.fontSize = size;
            t.fontStyle = style;
            t.alignment = anchor;
            t.color = color;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = false;
            return go;
        }

        private static Font CreateFont()
        {
            try
            {
                Font[] arr = Resources.FindObjectsOfTypeAll<Font>();
                if (arr != null)
                    foreach (Font f in arr)
                        if (f != null && f.name != null &&
                            f.name.IndexOf("NotoSansSC-Regular", StringComparison.OrdinalIgnoreCase) >= 0)
                            return f;
            }
            catch { }
            try
            {
                return Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans SC" }, 16);
            }
            catch { }
            return null;
        }

        private static bool _cursorHideLogged;

        public override void OnGUI()
        {
            OnGuiInner();
        }

        private void OnGuiInner()
        {
            try
            {
                if (!EnterRoom.CursorGuiEnabled) return;
                Event e = Event.current;
                if (e == null || e.type != EventType.Repaint) return;
                int old = GUI.depth;
                GUI.depth = -1000;
                Texture2D tex = EnterRoom.CursorTexture();
                if (tex != null)
                    GUI.DrawTexture(new Rect(e.mousePosition.x, e.mousePosition.y, 12f, 18f), tex);
                else
                    GUI.DrawTexture(new Rect(e.mousePosition.x - 12f, e.mousePosition.y - 12f, 24f, 24f), Texture2D.whiteTexture);
                EnterRoom.MarkCursorGuiDrawn();
                try
                {
                    Cursor.visible = false;
                    Cursor.lockState = CursorLockMode.None;
                    if (!_cursorHideLogged)
                    {
                        _cursorHideLogged = true;
                        MLog("cursor_hide=frame");
                    }
                }
                catch { }
                GUI.depth = old;
            }
            catch { }
        }

        public override void OnUpdate()
        {
            if (_v2ConflictBlocked) return;
            try
            {
                bool wdNow = WatchdogActive;
                if (wdNow != _watchdogPrev)
                {
                    _watchdogPrev = wdNow;
                    MLog("watchdog=" + (wdNow ? "on" : "off") + " role=" + SessionGate.Name + " lobby=" + _lobbyId +
                         " joinedLobby=" + _joinedLobbyId + " pending=" + ((_lobbyPending || _joinSyncPending) ? 1 : 0) +
                         " p2p=" + (_p2pActive ? 1 : 0));
                }
                if (!_diagBlockLogged && SaveBlockPatch.BlockedCount > 0)
                {
                    _diagBlockLogged = true;
                    MLog("diag_save_blocked source=" + (SaveBlockPatch.LastSource ?? "-") +
                         " tag=" + (SaveBlockPatch.LastTag ?? "-") +
                         " n=" + SaveBlockPatch.BlockedCount);
                }
                bool saveFresh = SaveIntent.Fresh;
                if (saveFresh && !_saveIntentPrev)
                {
                    // d311: was GameBridge.KillUiTweens() = DOTween.KillAll(false, null) -> TweenManager.DespawnAll()
                    // + killall:NullReferenceException (d289 root cause of dead 保存/取消/selection UI). Saves are no
                    // longer blocked (SaveBlockPatch is a stub), so a 保存 click must not touch DOTween at all.
                    MLog("save_path click=1 intent=1 block=" + (SaveBlockPatch.Installed ? 1 : 0) + " tween_kill=skip reason=save_no_kill");
                }
                _saveIntentPrev = saveFresh;
                bool wantInputLock = EnterRoom.NeedsInputLock;
                if (!wantInputLock && EnterRoom.InputLocked)
                {
                    EnterRoom.UnlockInput("foreign_scene");
                    try { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; } catch { }
                    MLog("input_sync phase=" + EnterRoom.PhaseName + " armed=0 scenes=" + EnterRoom.ForeignScenes);
                }
                string sceneNow = "";
                try { sceneNow = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name ?? ""; } catch { }
                bool inSelect = sceneNow == "S_SelectRoomSlotScene";
                if (inSelect != _selectSceneActive)
                {
                    _selectSceneActive = inSelect;
                    if (inSelect)
                    {
                        try { EnterRoom.UnlockInput("select_scene"); } catch { }
                        try { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; } catch { }
                        try { EnterOverlay.Hide(); } catch { }
                        MLog("select_scene=1 blocker_off=1 overlay=0");
                    }
                    else MLog("select_scene=0");
                }
                bool foreignNow = EnterRoom.InForeignScene;
                if (foreignNow) EnterRoom.OnForeignTick();
                else EnterRoom.Tick();
                EnterOverlay.Tick();

                bool enterBusy = EnterRoom.Busy;
                if (enterBusy != _enterBusy)
                {
                    _enterBusy = enterBusy;
                    MLog("enter_busy=" + (enterBusy ? 1 : 0));
                }

                try { NativeUiTick(); } catch { }
                try { RoomUiTick(); } catch { }
                try { TitleClickHintTick(sceneNow); } catch { }
                try { JoinStateSanity(); } catch { }

                EnsureNotStuck();

                if (Time.unscaledTime >= _nextPatchTry)
                {
                    _nextPatchTry = Time.unscaledTime + 2f;
                    try { VarsPatch.Ensure(); } catch { }
                }

                if (_lobbyId != 0 && ManagedSteam.ConsumeChatEvent(out ulong chatLobby, out _))
                {
                    if (chatLobby == _lobbyId) _nextMemberPoll = 0f;
                }

                if (_lobbyPending)
                {
                    PumpManagedLobby();
                }
                else if (_lobbyId != 0 && Time.unscaledTime >= _nextMemberPoll)
                {
                    _nextMemberPoll = Time.unscaledTime + 2f;
                    PollMembers();
                }
                else if (_confirmPending && Time.unscaledTime >= _confirmAt)
                {
                    _confirmPending = false;
                    PollMembers();
                }
                else if (_joinedLobbyId != 0 && !_joinSyncPending && Time.unscaledTime >= _nextJoinedPoll)
                {
                    _nextJoinedPoll = Time.unscaledTime + 2f;
                    PollJoinedMembers();
                }

                if (wdNow) { try { SnapP2P.Tick(); } catch { } }
                P20.Tick();
                try { EditForce.Tick(); } catch { }

                if (_joinSyncPending)
                {
                    PumpJoinManaged();
                    P2PWaitTick();
                }

                if (Time.unscaledTime >= _nextPoll)
                {
                    _nextPoll = Time.unscaledTime + 1f;
                    _sceneName = GameBridge.ActiveSceneName();
                    if (_sceneName == "S_RoomScene" && _lastScene != "S_RoomScene" && !_steamOk)
                        EnsureSteam();
                    _lastScene = _sceneName;
                }
            }
            catch (Exception e)
            {
                MLog("update_fail " + e.GetType().Name);
            }
        }

        public override void OnApplicationQuit()
        {
            try { SaveFileGuard.VerifySlots(); } catch { }
            try { P3Link.ClearGuest(); } catch { }
            try { SnapP2P.Reset(); } catch { }
            try { ManagedSteam.Dispose(); } catch { }
            try { SlotInjector.Cleanup(); } catch { }
            try
            {
                if (_lobbyId != 0 && _mm != IntPtr.Zero)
                {
                    try { SteamInterop.LeaveLobby(_mm, _lobbyId); } catch { }
                    _lobbyId = 0;
                }
            }
            catch { }
        }

        private static void MLog(string s)
        {
            try { if (!GameBridge.VerboseLog) return; MelonLogger.Msg("[PV] " + s); } catch { }
        }
    }
}
