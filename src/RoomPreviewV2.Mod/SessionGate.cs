using System;

namespace RoomPreview
{
    /// <summary>d199: single session gate - online subsystems run only while hosting or guesting.</summary>
    internal static class SessionGate
    {
        public enum Mode { Idle, Hosting, Guesting, Exiting }

        private static Mode _mode = Mode.Idle;
        private static DateTime _since = DateTime.MinValue;
        private static DateTime _tickAt = DateTime.MinValue;
        private static DateTime _idleLogAt = DateTime.MinValue;
        private static DateTime _slowLogAt = DateTime.MinValue;

        public static bool Active => _mode == Mode.Hosting || _mode == Mode.Guesting;
        public static string Name
        {
            get
            {
                switch (_mode)
                {
                    case Mode.Hosting: return "hosting";
                    case Mode.Guesting: return "guesting";
                    case Mode.Exiting: return "exiting";
                    default: return "idle";
                }
            }
        }

        private static void Move(Mode m, string why)
        {
            string from = Name;
            bool wasActiveM = _mode == Mode.Hosting || _mode == Mode.Guesting;
            _mode = m;
            _since = DateTime.UtcNow;
            if ((m == Mode.Hosting || m == Mode.Guesting) && !wasActiveM)
            {
                try { FurnitureSync.SessionReset(); } catch { }
            }
            bool g = false; try { g = P3Link.GuestActive; } catch { }
            bool hp = false; try { hp = SnapP2P.HasPeer; } catch { }
            bool ownerSelf = false;
            try
            {
                ulong lid = ManagedSteam.LobbyId;
                ulong self = ManagedSteam.SelfId();
                ulong own = lid != 0 ? ManagedSteam.Owner(lid) : 0;
                ownerSelf = own != 0 && own == self;
                GameBridge.Log("owner=" + (ownerSelf ? "self" : "other") + " owner_id=" + SnapP2P.Hash8(own) + " self_id=" + SnapP2P.Hash8(self));
            }
            catch { }
            string roleSrc = g ? "conn" : (ownerSelf ? "solo" : (hp ? "conn" : "solo"));
            GameBridge.Log("session=" + Name + " why=" + (why ?? "-") + " from=" + from +
                " role=" + (g ? "guest" : "host") + " role_src=" + roleSrc + " peer=" + (hp ? 1 : 0));
            if (!g && roleSrc == "solo")
            {
                try { GuestSession.BeginHost("solo"); } catch { }
            }
        }

        /// <summary>d221: only truly disconnected idle sessions gate incoming applies.</summary>

        public static void SetHosting(string why) { Move(Mode.Hosting, why); try { FurnitureSync.DumpZoneListOnce(); } catch { } }
        public static void SetGuesting(string why) { Move(Mode.Guesting, why); try { FurnitureSync.DumpZoneListOnce(); } catch { } }
        public static void SetExiting(string why) { Move(Mode.Exiting, why); }

        public static void SetIdle(string why)
        {
            bool wasActive = _mode != Mode.Idle;
            // d285w: verify/restore BEFORE Move(Idle). Move() may call GuestSession.BeginHost("solo") when
            // no peer/guest link is visible, which clears GuestSession.Guest; SaveFileGuard.GuardAllowed()
            // would then reject the baseline snapshot ("not_guest") and skip the disk rollback.
            if (wasActive) { try { SaveFileGuard.VerifySlots(); } catch { } }
            Move(Mode.Idle, why);
            try { P20.ResetP222Log(); } catch { }
            try { SaveFileGuard.Disarm(); } catch { }
            try { FurnitureSync.OnLinkEnd(); } catch { }
            if (!wasActive) return;
        }

        private static void ForceIdle(string reason, ulong lobby, bool peer, double el)
        {
            GameBridge.Log("watchdog_reset=1 reason=" + reason + " mode=" + Name +
                " lobby=" + lobby + " peer=" + (peer ? 1 : 0) + " el=" + (int)el);
            GameBridge.Log("force_idle reason=" + reason + " role=" + (P3Link.GuestActive ? "guest" : "host"));
            // d285x: full teardown (leave lobbies, clear _lobbyId/_joinedLobbyId/_p2pActive/GuestSession/P3Link).
            // SetIdle alone left GuestSession.Guest / _joinedLobbyId behind, keeping WatchdogActive true forever.
            try
            {
                RoomPreviewMod m = RoomPreviewMod.Instance;
                if (m != null) { m.ResetFromWatchdog("watchdog:" + reason); return; }
            }
            catch { }
            SetIdle("watchdog");
        }

        /// <summary>Call every frame from FurnitureSync.Tick; internally 2s, and only when not idle.</summary>
        public static void Watchdog()
        {
            var now = DateTime.UtcNow;
            if (_mode == Mode.Idle)
            {
                if (now >= _idleLogAt)
                {
                    _idleLogAt = now.AddSeconds(60);
                    GameBridge.Log("session=idle alive=1");
                }
                return;
            }
            if (now < _tickAt) return;
            _tickAt = now.AddSeconds(2);
            double el = _since == DateTime.MinValue ? 0 : (now - _since).TotalSeconds;
            ulong lobbyId = 0;
            try { lobbyId = ManagedSteam.LobbyId; } catch { }
            bool hasPeer = false;
            try { hasPeer = SnapP2P.HasPeer; } catch { }
            bool lobbyBusy = false;
            try { lobbyBusy = RoomPreviewMod.LobbyBusy; } catch { }
            if (_mode == Mode.Hosting)
            {
                if (lobbyId == 0 && !lobbyBusy && el > 30.0) ForceIdle("no_lobby", lobbyId, hasPeer, el);
            }
            else if (_mode == Mode.Guesting)
            {
                // d288: the host can close the room / drop without clearing our _syncPeer, so `hasPeer` stays
                // true and the old `!hasPeer` gate never fired -> the guest sat in the host's room forever
                // (d286 log: 3m29s after host closed, no toast, no refresh). Peer silence is the reliable
                // signal: heartbeats flow both ways every ~2s while the link is alive.
                double rxAge = -1;
                bool hasRx = false;
                try
                {
                    hasRx = SnapP2P.LastRxAt != DateTime.MinValue;
                    if (hasRx) rxAge = (DateTime.UtcNow - SnapP2P.LastRxAt).TotalSeconds;
                }
                catch { }
                // d323: 15s -> 40s. 2026-12-19 21:58 session: host->guest RV2 frames stopped for 16s while the host was
                // still alive and guest->host packets kept arriving (host rx_age_ms=250 at 22:01:09); the old 15s
                // kick dropped the guest seconds before the next PATCH resend arrived.
                double silentAfter = 40.0;
                bool silent = el > silentAfter && (hasRx ? rxAge > silentAfter : true);
                if (silent)
                {
                    GameBridge.Log("peer_silent=1 rx_age=" + ((int)Math.Max(0.0, rxAge)).ToString() +
                        " el=" + ((int)el).ToString() + " has_peer=" + (hasPeer ? 1 : 0));
                    ForceIdle("peer_silent", lobbyId, hasPeer, el);
                }
                else if (!hasPeer && el > 30.0)
                {
                    bool rxRecent = hasRx && rxAge >= 0.0 && rxAge < 10.0;
                    if (rxRecent) GameBridge.Log("watchdog_skip reason=rx_recent rt2_rx=" + SnapP2P.Rt2Count);
                    else ForceIdle("no_peer", lobbyId, hasPeer, el);
                }
                else if (hasPeer && hasRx && rxAge > 12.0 && DateTime.UtcNow >= _slowLogAt)
                {
                    _slowLogAt = DateTime.UtcNow.AddSeconds(5);
                    GameBridge.Log("peer_slow rx_age=" + ((int)Math.Max(0.0, rxAge)).ToString() +
                        " el=" + ((int)el).ToString() + " has_peer=" + (hasPeer ? 1 : 0));
                }
            }
            else if (_mode == Mode.Exiting && el > 12.0) ForceIdle("exit_timeout", lobbyId, hasPeer, el);
        }
    }
}
