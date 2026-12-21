using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RoomPreview
{
    /// <summary>
    /// T-158: host -> guest saved-room snapshot over Steam P2P (reliable channel 0).
    /// Header: RP1|&lt;hostSlot&gt;|&lt;len&gt;|&lt;crc32&gt;\n ; then 16 KB chunks ; empty packet ends.
    /// Guest verifies len+crc in memory and hands raw bytes to EnterRoom.BeginMemory (T-182, zero disk).
    /// All I/O and sends happen on the Unity main thread, at most 64 packets drained per frame.
    /// </summary>
    internal static class SnapP2P
    {
        private const int ChunkSize = 16384;
        private const int MaxSnapBytes = 4 * 1024 * 1024;   // d280: large rooms (JSON can exceed 1 MiB); 16 KiB chunks -> <=256 chunks
        private const int MaxPacketsPerFrame = 512;
        private const int SendIntervalMs = 20;
        private const int GuestTimeoutSec = 120;
        private const int GuestHelloMax = 60;          // d319: was 5; d321: 30 -> 60 (long relay blackouts)
        private const int GuestHelloIntervalSec = 3;   // d319: was 2s
        private const int GuestFailReqSec = 10;        // d319: periodic SNAP_FAIL while snapshot incomplete
        private const int MaxGuests = 3; // d314: host + up to 3 guests (Steam lobby MaxPlayers=4)

        private enum Role { None, Host, Guest }

        private static Role _role = Role.None;
        private static ulong _lobbyId;
        private static DateTime _nextTickSend = DateTime.MinValue;
        private static ulong _acceptRetryPeer;
        private static int _acceptRetryLeft;
        private static int _acceptRound;
        private static DateTime _nextAcceptRetry = DateTime.MinValue;

        // host send state
        private static byte[] _sendBuf;
        private static int _sendPos;
        private static int _sendChunks;
        private static int _sendSlot = -1;
        private static ulong _sendPeer;
        private static DateTime _nextChunkAt = DateTime.MinValue;
        // d314: host-side multi-peer table + per-peer snapshot send queue (one transfer active at a time).
        private static readonly HashSet<ulong> _peers = new HashSet<ulong>();
        // d316: per-peer last received packet time (any P2P packet). Used by the lobby-drop grace: Steam lobby
        // membership can vanish while the SteamNetworking P2P link keeps flowing heartbeats -> keep the peer.
        private static readonly Dictionary<ulong, DateTime> _peerRxAt = new Dictionary<ulong, DateTime>();
        // d322: recently-known host peers (TTL 120s) — accepted across Steam lobby member-view flaps even after HostRemovePeer.
        private static readonly Dictionary<ulong, DateTime> _recentPeers = new Dictionary<ulong, DateTime>();
        private static readonly Dictionary<ulong, DateTime> _lastSentDoneAt = new Dictionary<ulong, DateTime>();
        private static readonly HashSet<ulong> _ackPeers = new HashSet<ulong>();
        private static readonly HashSet<ulong> _resendArmed = new HashSet<ulong>();
        private sealed class SendReq { public ulong Peer; public string Trigger; public bool Force; }
        private static readonly List<SendReq> _sendQ = new List<SendReq>();
        private static DateTime _noPeerLogAt = DateTime.MinValue;

        // guest receive state
        private static bool _recvActive;
        private static bool _gotHeader;
        private static int _hostSlot = -1;
        private static int _hostRoomId = -1;
        private static ulong _ownerId;
        private static ulong _syncPeer;
        private static ulong _lastRecvPeer;

        public static string Hash8(ulong id)
        {
            try
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                byte[] h = sha.ComputeHash(BitConverter.GetBytes(id));
                return BitConverter.ToString(h, 0, 4).Replace("-", "");
            }
            catch { return "--------"; }
        }

        public static string SelfHash8 { get { try { return Hash8(ManagedSteam.SelfId()); } catch { return "--------"; } } }
        public static ulong SyncPeer => _syncPeer;
        public static DateTime LastRxAt = DateTime.MinValue;
        public static int Rt2Count => _rt2N;
        public static int PeerCount
        {
            get
            {
                try
                {
                    ulong self = ManagedSteam.SelfId();
                    int n = 0;
                    foreach (ulong p in _peers) if (p != 0 && p != self) n++;
                    return n;
                }
                catch { return 0; }
            }
        }
        public static bool HasPeer => _syncPeer != 0 || PeerCount > 0;
        public static void SetSyncPeer(ulong p) { if (p != 0) _syncPeer = p; }
        public static ulong[] PeerSnapshot()
        {
            try { return new List<ulong>(_peers).ToArray(); } catch { return new ulong[0]; }
        }
        // d316: P2P liveness helpers for the Steam-lobby-drop grace.
        public static bool IsKnownPeer(ulong peer) { try { return peer != 0 && _peers.Contains(peer); } catch { return false; } }
        public static double PeerRxAgeSec(ulong peer)
        {
            try
            {
                DateTime t;
                if (peer != 0 && _peerRxAt.TryGetValue(peer, out t)) return (DateTime.UtcNow - t).TotalSeconds;
            }
            catch { }
            return 9999.0;
        }
        public static int AlivePeerCount(double maxAgeSec)
        {
            try
            {
                int n = 0;
                foreach (ulong p in _peers) if (PeerRxAgeSec(p) <= maxAgeSec) n++;
                return n;
            }
            catch { return 0; }
        }
        private static bool _awaitResend;
        private static ulong _resendOwner;
        private static int _rearmLeft = 2;
        private static DateTime _awaitUntil = DateTime.MinValue;
        private static int _helloTries;
        private static bool _helloOk;
        private static DateTime _nextHelloAt = DateTime.MinValue;
        private static DateTime _nextFailReqAt = DateTime.MinValue;
        private static int _bytesRecv;
        private static int _chunkPos = -1;
        private static int _missingChunks;
        private static readonly HashSet<int> _gotChunks = new HashSet<int>();
        private static int _sendDiag;
        private static int _recvDiag;
        private static int _appendN;
        private static int _rt2N;
        private static int _txRt;
        private static DateTime _linkAt = DateTime.MinValue;
        private static string _drainSig = "-";
        private static DateTime _rt2LogAt = DateTime.MinValue;
        private static DateTime _tickSkipAt = DateTime.MinValue;
        private static bool _helloMismatch;
        public static void ResetHelloMismatch()
        {
            try { if (_helloMismatch) { _helloMismatch = false; GameBridge.Log("hello_mismatch_reset=1"); } } catch { }
        }
        private static int _hbTx, _hbRx;
        private static DateTime _hbAt = DateTime.MinValue, _hbLogAt = DateTime.MinValue, _hbSentAt = DateTime.MinValue;
        private static long _hbRtt;
        private static DateTime _appendAt = DateTime.MinValue;
        private static int _pktDiag;
        private static string _lastHead = "-";
        private static int _resendLeft;
        private static int _resendTotal;
        private static DateTime _resendAt = DateTime.MaxValue;
        private static ulong _resendPeer;
        // d290: SNAP_OK received for the transfer currently being pumped. The guest often ACKs right after
        // the last chunk, BEFORE PumpSend reaches its "end" step; that completion used to arm the 5s resend
        // timer unconditionally -> host resent an already-acked SNAP twice (00:51:53/58) -> guest popped the
        // "接收房主房间数据失败" fail overlay over a live session.
        private static int _expectedLen = -1;
        private static uint _expectedCrc;
        private static byte[] _recvBuf;
        private static int _recvLen;
        private static DateTime _deadline = DateTime.MaxValue;

        private static DateTime _toastUntil = DateTime.MinValue;
        private static bool _paused;

        public static void Pause(bool on, string why)
        {
            _paused = on;
            Log(on ? ("p2p_pause=" + why) : ("p2p_resume=" + why));
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        public static bool Active => _role != Role.None || _recvActive;

        public static void HostEnable(ulong lobbyId)
        {
            Log("p2p_path=host inject=0");
            Reset();
            _lobbyId = lobbyId;
            if (!ManagedSteam.TryInitP2P(out string perr))
                Log("snap_p2p_cb_fail p2p_cb_fail err=" + perr);
            bool relay = ManagedSteam.P2PAllowRelay(true);
            Log("p2p_relay=" + (relay ? 1 : 0));
            _role = Role.Host;
            Log("snap_host=ready callback=" + (ManagedSteam.P2PCallbackReady ? 1 : 0));
        }

        public static void GuestBegin(ulong lobbyId)
        {
            if (_recvActive && _role == Role.Guest) return;
            Reset();
            if (!ManagedSteam.TryInitP2P(out string perr))
                Log("snap_p2p_cb_fail p2p_cb_fail err=" + perr);
            _role = Role.Guest;

            ulong owner = ManagedSteam.Owner(lobbyId);
            if (owner == 0)
            {
                Log("snap_fail reason=no_session");
                _role = Role.None;
                Toast("房间数据没传过来");
                P3Link.OnGuestFail("no_session");
                _toastUntil = DateTime.MinValue;
                return;
            }
            _ownerId = owner;
            _syncPeer = owner;
            _lobbyId = lobbyId;

            bool accept = ManagedSteam.P2PAccept(owner);
            Log("p2p_req peer=" + ManagedSteam.Mask(owner) + " accepted=" + (accept ? 1 : 0) + " via=owner");
            bool relay = ManagedSteam.P2PAllowRelay(true);
            Log("p2p_relay=" + (relay ? 1 : 0));
            Log("snap_hello peer=" + ManagedSteam.Mask(owner) + " accept=" + accept);

            _recvActive = true;
            _gotHeader = false;
            _expectedLen = -1;
            _expectedCrc = 0;
            _recvLen = 0;
            _recvBuf = null;
            _bytesRecv = 0;
            _helloTries = 0;
            _helloOk = false;
            _resendLeft = 0;
            _resendTotal = 0;
            _deadline = DateTime.UtcNow.AddSeconds(GuestTimeoutSec);
            _nextFailReqAt = DateTime.UtcNow.AddSeconds(8);
            P3Link.NoteGuestBegin(lobbyId);

            SendHello();
        }

        /// <summary>T-167: HELLO may be dropped before the host accepts; resend every 2s, max 5.</summary>
        private static void SendHello()
        {
            _helloTries++;
            AcceptTry("hello", _ownerId, out _);
            bool ok = SendLogged(_ownerId, Encoding.ASCII.GetBytes(
                "HELLO|" + FurnitureSync.Token + "|dv=1|mod=1|sha=" + FurnitureSync.BuildSha8), "hello");
            if (ok) _helloOk = true;
            Log("hello_send n=" + _helloTries + " ok=" + (ok ? 1 : 0));
            _nextHelloAt = DateTime.UtcNow.AddSeconds(GuestHelloIntervalSec);
            if (_helloTries >= GuestHelloMax && !_helloOk) Fail("hello_send_fail");
        }

        public static void Tick()
        {
            try
            {
                if (_paused) return;
                if (_toastUntil != DateTime.MinValue && DateTime.UtcNow >= _toastUntil)
                {
                    _toastUntil = DateTime.MinValue;
                    EnterOverlay.Hide();
                }

                if (_awaitResend && _awaitUntil != DateTime.MinValue && DateTime.UtcNow > _awaitUntil)
                {
                    _awaitResend = false;
                    _awaitUntil = DateTime.MinValue;
                    Log("snap_rearm_expire owner=" + Hash8(_resendOwner) + " left=" + _rearmLeft);
                    // d322: resend wait after snap_timeout expired -> report failure now.
                    try { Toast("房间数据没传过来"); } catch { }
                    try { P3Link.OnGuestFail("timeout"); } catch { }
                    _toastUntil = DateTime.MinValue;
                    return;
                }
                bool needDrain = _role != Role.None || _recvActive || SessionGate.Active || _awaitResend;
            if (!needDrain) return;
            string dr = "role=" + _role + " session=" + SessionGate.Name;
            if (dr != _drainSig)
            {
                _drainSig = dr;
                Log("drain_role=" + _role + " session=" + SessionGate.Name);
            }

                if (_role == Role.Host)
                {
                    ulong accepted;
                    for (int ai = 0; ai < 8 && ManagedSteam.ConsumeAccepted(out accepted); ai++)
                        StartSend(accepted, "session");
                }

                if (_role == Role.Host && ManagedSteam.ConsumeAcceptFailure(out ulong badPeer))
                {
                    _acceptRetryPeer = badPeer;
                    _acceptRetryLeft = 10;
                    _acceptRound = 0;
                    _nextAcceptRetry = DateTime.UtcNow;
                }

                if (_role == Role.Host && _acceptRetryLeft > 0 && DateTime.UtcNow >= _nextAcceptRetry)
                {
                    _nextAcceptRetry = DateTime.UtcNow.AddSeconds(1);
                    RetryAccept();
                }

                if (_role == Role.Host && _sendBuf == null && _resendLeft > 0 &&
                    DateTime.UtcNow >= _resendAt)
                {
                    _resendLeft--;
                    _resendTotal++;
                    _resendAt = DateTime.UtcNow.AddSeconds(5);
                    Log("snap_resend n=" + _resendLeft + " peer=" + ManagedSteam.Mask(_resendPeer));
                    StartSend(_resendPeer, "resend", true);
                    if (_resendLeft == 0) Log("snap_resend_done n=" + _resendTotal);
                }

                ManagedSteam.P2PDrain(OnPacket, MaxPacketsPerFrame);
            if (DateTime.UtcNow >= _rt2LogAt)
            {
                _rt2LogAt = DateTime.UtcNow.AddSeconds(10);
                Log("rt2_rx_total=" + _rt2N + " role=" + _role + " session=" + SessionGate.Name);
            }
            if (SessionGate.Active && HasPeer && DateTime.UtcNow >= _hbAt)
            {
                _hbAt = DateTime.UtcNow.AddSeconds(2);
                try
                {
                    byte[] ping = Encoding.ASCII.GetBytes("RT2PING");
                    if (_role == Role.Host)
                    {
                        // d321: even if the peer table is empty (HELLO lost, only SNAP_FAIL/SNAP_OK seen), keep the last
                        // known remote alive with heartbeats so its peer_silent watchdog never fires on a live session.
                        if (_peers.Count == 0)
                        {
                            ulong lr = _lastRecvPeer;
                            ulong selfp = 0; try { selfp = ManagedSteam.SelfId(); } catch { }
                            if (lr != 0 && lr != selfp && SendLogged(lr, ping, "ping")) _hbTx++;
                        }
                        foreach (ulong hp in _peers)
                        {
                            if (hp == 0) continue;
                            if (SendLogged(hp, ping, "ping")) _hbTx++;
                        }
                    }
                    else
                    {
                        if (SendLogged(_syncPeer != 0 ? _syncPeer : _lastRecvPeer, ping, "ping")) _hbTx++;
                    }
                    _hbSentAt = DateTime.UtcNow;
                }
                catch { }
            }
            if (DateTime.UtcNow >= _hbLogAt)
            {
                _hbLogAt = DateTime.UtcNow.AddSeconds(30);
                if (_hbTx > 0 || _hbRx > 0)
                    Log("hb tx=" + _hbTx + " rx=" + _hbRx + " rtt_ms=" + _hbRtt + " session=" + SessionGate.Name + " role=" + _role);
            }
            if (DateTime.UtcNow >= _linkAt)
            {
                _linkAt = DateTime.UtcNow.AddSeconds(30);
                ulong tp = _syncPeer != 0 ? _syncPeer : (_lastRecvPeer != 0 ? _lastRecvPeer : _ownerId);
                Log("link_stat tx_peer=" + Hash8(tp) + " rx_from=" + Hash8(_lastRecvPeer) +
                    " self=" + SelfHash8 + " rx=" + _rt2N + " tx=" + _txRt + " peers=" + (_role == Role.Host ? PeerCount : (_syncPeer != 0 ? 1 : 0)));
                if (tp != 0 && Hash8(tp) == SelfHash8) Log("link_bad reason=self_target");
            }

                if (_role == Role.Guest && _recvActive && !_gotHeader &&
                    _helloTries < GuestHelloMax && DateTime.UtcNow >= _nextHelloAt)
                {
                    SendHello();
                    if (!_recvActive) return;
                }

                // d319: header arrived but body/incomplete snapshot stalled (Steam relay), periodically poke the
                // host with SNAP_FAIL so it force-resends instead of both sides waiting for the 120s timeout.
                if (_role == Role.Guest && _recvActive &&
                    (!_gotHeader || _expectedLen < 0 || _recvLen < _expectedLen) &&
                    DateTime.UtcNow >= _nextFailReqAt)
                {
                    _nextFailReqAt = DateTime.UtcNow.AddSeconds(GuestFailReqSec);
                    ulong rq = _ownerId != 0 ? _ownerId : _syncPeer;
                    if (rq != 0)
                    {
                        SendText(rq, "SNAP_FAIL");
                        Log("snap_fail_req owner=" + Hash8(rq) + " recv=" + _recvLen + "/" +
                            (_expectedLen < 0 ? "-" : _expectedLen.ToString()));
                    }
                }

                if (_role == Role.Host && !ManagedSteam.P2PCallbackReady &&
                    DateTime.UtcNow >= _nextTickSend)
                {
                    _nextTickSend = DateTime.UtcNow.AddSeconds(2);
                    TickHostFallback();
                }

                if (_recvActive && DateTime.UtcNow > _deadline &&
                    (_expectedLen < 0 || _recvLen < _expectedLen))
                {
                    int total = _bytesRecv;
                    Log("snap_timeout recv=" + _recvLen + "/" + (_expectedLen < 0 ? "-" : _expectedLen.ToString()) +
                        " bytes=" + total);
                    bool waitResend = false;
                    try
                    {
                        _resendOwner = _ownerId != 0 ? _ownerId : _lastRecvPeer;
                        _awaitResend = _resendOwner != 0 && _rearmLeft > 0 && _lobbyId != 0;
                        if (_awaitResend) { _rearmLeft--; _awaitUntil = DateTime.UtcNow.AddSeconds(20); SendText(_resendOwner, "SNAP_FAIL"); waitResend = true; }
                        Log("snap_rearm_arm via=timeout owner=" + Hash8(_resendOwner) + " left=" + _rearmLeft);
                    }
                    catch { waitResend = false; }
                    CleanupRecv(true);
                    _role = Role.None;
                    if (waitResend)
                    {
                        // d322: don't fail/leave immediately. The old code armed _awaitResend and then called OnGuestFail
                        // right away, which reset the wait state and left the lobby before the host's resend could land
                        // (21:51:38.876 timeout vs host resend 21:51:44; previous rounds had the same hole).
                        Log("snap_timeout_wait owner=" + Hash8(_resendOwner) + " ms=20000");
                        return;
                    }
                    if (total == 0) Log("snap_fail reason=recv_zero");
                    Toast("房间数据没传过来");
                    P3Link.OnGuestFail(total == 0 ? "recv_zero" : "timeout");
                    _toastUntil = DateTime.MinValue;
                    return;
                }

                if (_sendBuf != null) PumpSend();
            }
            catch (Exception e)
            {
                Log("snap_tick_fail " + e.GetType().Name);
                AbortSend("tick_" + e.GetType().Name);
            }
        }


        /// <summary>d314/d315: host-side peer table (up to 3 guests). HELLO -> HostAddPeer; per-peer leave ->
        /// HostPeerLeft(peer); HostPeerLeft(why) clears all. Host role/listen stays alive for the next HELLO.</summary>
        private static bool HostAddPeer(ulong peer)
        {
            if (peer == 0) return false;
            ulong self = 0;
            try { self = ManagedSteam.SelfId(); } catch { }
            if (self != 0 && peer == self) return false;
            if (_peers.Contains(peer)) return true;
            if (_peers.Count >= MaxGuests)
            {
                Log("p2p_peer_full n=" + _peers.Count + " peer=" + ManagedSteam.Mask(peer));
                return false;
            }
            _peers.Add(peer);
            TouchRecentPeer(peer);
            if (_syncPeer == 0 || (self != 0 && _syncPeer == self) || !_peers.Contains(_syncPeer)) _syncPeer = peer;
            Log("p2p_peer_add n=" + _peers.Count + " peer=" + ManagedSteam.Mask(peer) + " hash=" + Hash8(peer));
            return true;
        }

        private static bool IsRecentPeer(ulong peer, double maxAgeSec = 120.0)
        {
            try
            {
                DateTime at;
                if (peer == 0 || !_recentPeers.TryGetValue(peer, out at)) return false;
                return (DateTime.UtcNow - at).TotalSeconds <= maxAgeSec;
            }
            catch { return false; }
        }

        private static void TouchRecentPeer(ulong peer)
        {
            try
            {
                if (peer == 0) return;
                _recentPeers[peer] = DateTime.UtcNow;
                if (_recentPeers.Count > 16)
                {
                    DateTime cut = DateTime.UtcNow.AddSeconds(-300);
                    var old = new List<ulong>();
                    foreach (var kv in _recentPeers) if (kv.Value < cut) old.Add(kv.Key);
                    for (int i = 0; i < old.Count; i++) _recentPeers.Remove(old[i]);
                }
            }
            catch { }
        }

        private static void HostRemovePeer(ulong peer, string why)
        {
            if (peer == 0) return;
            bool had = _peers.Remove(peer);
            _ackPeers.Remove(peer);
            _resendArmed.Remove(peer);
            _lastSentDoneAt.Remove(peer);
            _peerRxAt.Remove(peer);
            for (int i = _sendQ.Count - 1; i >= 0; i--) if (_sendQ[i].Peer == peer) _sendQ.RemoveAt(i);
            if (_sendBuf != null && _sendPeer == peer) AbortSend("peer_left");
            if (_syncPeer == peer)
            {
                _syncPeer = 0;
                foreach (ulong p in _peers) { _syncPeer = p; break; }
            }
            if (had) Log("p2p_peer_remove n=" + _peers.Count + " peer=" + ManagedSteam.Mask(peer) + " hash=" + Hash8(peer) + " why=" + (why ?? "-"));
        }

        public static void HostPeerLeft(ulong peer, string why = "lobby")
        {
            try { HostRemovePeer(peer, why); } catch { }
        }

        public static void HostPeerLeft(string why = "lobby")
        {
            try
            {
                if (_role != Role.Host) return;
                ulong old = _syncPeer != 0 ? _syncPeer : _lastRecvPeer;
                _syncPeer = 0;
                _lastRecvPeer = 0;
                _peers.Clear();
                _sendQ.Clear();
                _ackPeers.Clear();
                _resendArmed.Clear();
                _lastSentDoneAt.Clear();
                _peerRxAt.Clear();
                _recentPeers.Clear();
                _resendLeft = 0;
                _sendBuf = null;
                _sendPos = 0;
                _sendPeer = 0;
                        Log("host_peer_clear=1 old=" + Hash8(old) + " why=" + (why ?? "-"));
            }
            catch { }
        }

        public static void Reset()
        {
            CleanupRecv(true);
            int dropChunks = _sendBuf == null ? 0 : (_sendBuf.Length + ChunkSize - 1) / ChunkSize;
            _sendBuf = null;
            Log("snap_send chunks=" + Math.Max(1, dropChunks));
            _sendPos = 0;
            _sendChunks = 0;
            _sendPeer = 0;
            _nextChunkAt = DateTime.MinValue;
            _lobbyId = 0;
            _syncPeer = 0;
            _peers.Clear();
            _sendQ.Clear();
            _ackPeers.Clear();
            _resendArmed.Clear();
            _lastSentDoneAt.Clear();
            _peerRxAt.Clear();
            _recentPeers.Clear();
            _nextTickSend = DateTime.MinValue;
            _acceptRetryPeer = 0;
            _acceptRetryLeft = 0;
            _acceptRound = 0;
            _nextAcceptRetry = DateTime.MinValue;
            _helloTries = 0;
            _helloOk = false;
            _resendLeft = 0;
            _resendTotal = 0;
            _nextHelloAt = DateTime.MinValue;
            _nextFailReqAt = DateTime.MinValue;
            _bytesRecv = 0;
            _sendDiag = 0;
            _recvDiag = 0;
            if (_helloMismatch) { _helloMismatch = false; GameBridge.Log("hello_mismatch_reset=1"); }
            _awaitResend = false;
            _resendOwner = 0;
            _rearmLeft = 2;
            _awaitUntil = DateTime.MinValue;
            _role = Role.None;
        }

        /// <summary>T-167: no 1202 callback — accept and send to each lobby peer from tick.</summary>
        private static void TickHostFallback()
        {
            if (_lobbyId == 0) return;
            // d315: fallback must cover every lobby peer (up to 3 guests). Old early-return on _lastSentPeer != 0
            // stopped after the first completed transfer, so 2nd/3rd guests in a callback-less session never got
            // accepted/pushed. StartSend has per-peer 10s throttle (_lastSentDoneAt) + queue, so repeats are bounded.
            ulong self = ManagedSteam.SelfId();
            for (int i = 0; i < 8; i++)
            {
                ulong peer = ManagedSteam.MemberAt(_lobbyId, i);
                if (peer == 0) break;
                if (peer == self) continue;
                AcceptTry("member", peer, out _);
                StartSend(peer, "tick");
            }
        }

        /// <summary>T-167: callback peer may be malformed; try callback/member/owner, 1s x10.</summary>
        private static void RetryAccept()
        {
            _acceptRound++;
            Log("accept_retry n=" + _acceptRound);

            ulong good = 0;
            bool ok = AcceptTry("cb", _acceptRetryPeer, out good);

            if (!ok)
            {
                ulong self = ManagedSteam.SelfId();
                for (int i = 0; i < 8; i++)
                {
                    ulong m = ManagedSteam.MemberAt(_lobbyId, i);
                    if (m == 0) break;
                    if (m == self) continue;
                    if (AcceptTry("member", m, out good)) { ok = true; break; }
                }
            }

            if (!ok && _lobbyId != 0)
            {
                ulong owner = ManagedSteam.Owner(_lobbyId);
                ulong self = ManagedSteam.SelfId();
                if (owner != 0 && owner != self) ok = AcceptTry("owner", owner, out good);
            }

            _acceptRetryLeft--;
            if (ok)
            {
                _acceptRetryLeft = 0;
                Log("snap_host wait_hello=1 peer=" + ManagedSteam.Mask(good != 0 ? good : _acceptRetryPeer));
                return;
            }
            if (_acceptRetryLeft > 0) return;

            IntPtr iface = IntPtr.Zero;
            try { iface = SteamInterop.SteamAPI_SteamNetworking_v006(); } catch { }
            Log("p2p_accept_unsupported err=all_false iface=v006 handle=0x" + iface.ToString("X"));

            ulong me = ManagedSteam.SelfId();
            for (int i = 0; i < 8; i++)
            {
                ulong m = ManagedSteam.MemberAt(_lobbyId, i);
                if (m == 0) break;
                if (m == me) continue;
                StartSend(m, "tick");
            }
        }

        private static bool AcceptTry(string src, ulong peer, out ulong good)
        {
            good = 0;
            if (peer == 0) return false;
            bool ok = ManagedSteam.P2PAccept(peer);
            Log("accept_try src=" + src + " peer=" + ManagedSteam.Mask(peer) + " peer_hash=" + Hash8(peer) + " ok=" + ok);
            if (ok) good = peer;
            return ok;
        }

        private static void OnPacket(byte[] buf, int n, ulong remote)
        {
            _lastRecvPeer = remote;
            LastRxAt = DateTime.UtcNow;
            if (remote != 0) { try { _peerRxAt[remote] = LastRxAt; } catch { } }
            if (n < 0) return;
            if (_paused) return;

            if (n > 4)
            {
                if (HasPrefix(buf, n, "RV2|") || HasPrefix(buf, n, "RV2C|"))
                {
                    if (_helloMismatch) { Log("snap_skip=rv2_hello_mismatch"); return; }
                    _rt2N++;
                    LastRxAt = DateTime.UtcNow;
                    string rv2Body = Encoding.UTF8.GetString(buf, 0, n);
                    FurnitureSync.OnRv2Packet(rv2Body, remote.ToString());
                    return;
                }
                if (HasPrefix(buf, n, "RT2C|"))
                {
                    if (_helloMismatch) { Log("snap_skip=rt2c_hello_mismatch"); return; }
                    string body = Encoding.UTF8.GetString(buf, 0, n);
                    int c1 = body.IndexOf('|');
                    int c2 = c1 >= 0 ? body.IndexOf('|', c1 + 1) : -1;
                    if (c2 > c1)
                    {
                        string cid = body.Substring(c1 + 1, c2 - c1 - 1);
                        string cb64 = body.Substring(c2 + 1);
                        FurnitureSync.OnRt2Custom(cid, cb64);
                    }
                    return;
                }
                if (HasPrefix(buf, n, "RT2B|"))
                {
                    string body = Encoding.UTF8.GetString(buf, 0, n);
                    int b1 = body.IndexOf('|');
                    int b2 = b1 >= 0 ? body.IndexOf('|', b1 + 1) : -1;
                    if (b2 > b1)
                    {
                        string rest = body.Substring(b2 + 1);
                        string[] lines = rest.Split(';');
                        _rt2N++;
                        LastRxAt = DateTime.UtcNow;
                        Log("rt2_rx from=" + BodyCheck(remote) + " bytes=" + n + " batch=" + lines.Length);
                        int applied = 0;
                        for (int bi = 0; bi < lines.Length; bi++)
                        {
                            if (string.IsNullOrEmpty(lines[bi])) continue;
                            FurnitureSync.OnRt2Received(lines[bi], remote.ToString());
                            applied++;
                        }
                        Log("rt2b_rx n=" + lines.Length + " applied=" + applied);
                    }
                    return;
                }
                if (HasPrefix(buf, n, "RT2H|") || HasPrefix(buf, n, "RT2Q|") || HasPrefix(buf, n, "RT2M|") ||
                    HasPrefix(buf, n, "RT2S|") || HasPrefix(buf, n, "RT2R|"))
                {
                    if (_helloMismatch) { Log("snap_skip=rt2_msg_hello_mismatch"); return; }
                    if (n > 420) { Log("rt2_msg_drop n=" + n); return; }
                    string mbody = Encoding.UTF8.GetString(buf, 0, n);
                    if (HasPrefix(buf, n, "RT2H|")) FurnitureSync.OnRt2Digest(mbody);
                    else if (HasPrefix(buf, n, "RT2Q|")) FurnitureSync.OnRt2Query(mbody);
                    else if (HasPrefix(buf, n, "RT2M|")) FurnitureSync.OnRt2Mismatch(mbody);
                    else if (HasPrefix(buf, n, "RT2S|")) FurnitureSync.OnRt2State(mbody);
                    else FurnitureSync.OnRt2CustomReq(mbody);
                    return;
                }
                if (HasPrefix(buf, n, "RT2PING"))
                {
                    try { SendLogged(remote, Encoding.ASCII.GetBytes("RT2PONG"), "pong"); _hbRx++; } catch { }
                    return;
                }
                if (HasPrefix(buf, n, "RT2PONG"))
                {
                    _hbRx++;
                    if (_hbSentAt != DateTime.MinValue) _hbRtt = (long)(DateTime.UtcNow - _hbSentAt).TotalMilliseconds;
                    return;
                }
                if (HasPrefix(buf, n, "RT1|") || HasPrefix(buf, n, "RT2"))
                {
                    _lastRecvPeer = remote;
                _rt2N++;
                LastRxAt = DateTime.UtcNow;
                Log("rt2_rx from=" + BodyCheck(remote) + " bytes=" + n + " from_hash=" + Hash8(remote));
                    if (n <= 400) FurnitureSync.OnRt2Received(Encoding.UTF8.GetString(buf, 0, n), remote.ToString());
                    else FurnitureSync.NoteUnknownPrefix(Encoding.UTF8.GetString(buf, 0, Math.Min(n, 96)));
                    return;
                }
                if (HasPrefix(buf, n, "SNAP_NACK|"))
                {
                    string body = Encoding.ASCII.GetString(buf, 10, n - 10);
                    string[] ids = body.Split(',');
                    for (int ci = 0; ci < ids.Length; ci++)
                    {
                        int idx;
                        if (!int.TryParse(ids[ci], out idx)) continue;
                        if (_sendBuf == null || remote != _sendPeer)
                        {
                            Log("snap_resend fail chunk=" + idx);
                            continue;
                        }
                        int off = idx * ChunkSize;
                        if (off < 0 || off >= _sendBuf.Length)
                        {
                            Log("snap_resend fail chunk=" + idx);
                            continue;
                        }
                        int len = Math.Min(ChunkSize, _sendBuf.Length - off);
                        byte[] chunk = new byte[len];
                        Buffer.BlockCopy(_sendBuf, off, chunk, 0, len);
                        bool ok = SendLogged(remote, chunk, "chunk");
                        Log("snap_resend chunk=" + idx + " bytes=" + len + " ok=" + (ok ? 1 : 0));
                    }
                    return;
                }
                if (HasPrefix(buf, n, "HELLO|"))
                {
                    if (_helloMismatch) { Log("snap_skip=hello_mismatch"); return; }
                    string hs = Encoding.UTF8.GetString(buf, 0, n);
                    string[] hp = hs.Split('|');
                    if (hp.Length >= 4)
                    {
                        string dv = hp[2] ?? "-";
                        string mod = hp[3] ?? "-";
                        try
                        {
                            string psha = "-";
                            for (int hi = 4; hi < hp.Length; hi++)
                                if (hp[hi] != null && hp[hi].StartsWith("sha=", StringComparison.Ordinal)) psha = hp[hi].Substring(4);
                            bool shaPresent = !string.IsNullOrEmpty(psha) && psha != "-";
                            bool shaOk = shaPresent && psha == FurnitureSync.BuildSha8;
                            GameBridge.Log("handshake sha=" + FurnitureSync.BuildSha8 + " peer=" + psha + " ok=" + (shaOk ? 1 : 0));
                            if (!shaPresent)
                            {
                                _helloMismatch = true;
                                GameBridge.Log("hello_abort reason=sha_absent self=" + FurnitureSync.BuildSha8);
                                GameBridge.Log("handshake_fail reason=sha_absent own=" + FurnitureSync.BuildSha8);
                                return;
                            }
                            if (!shaOk)
                            {
                                _helloMismatch = true;
                                GameBridge.Log("hello_abort reason=sha self=" + FurnitureSync.BuildSha8 + " peer=" + psha);
                                GameBridge.Log("handshake_fail reason=sha own=" + FurnitureSync.BuildSha8 + " peer=" + psha);
                                try { EnterOverlay.ShowToast("模组版本不一致，请同步更新"); } catch { }
                                return;
                            }
                        }
                        catch { }
                        try
                        {
                            if (FurnitureSync.NeedPeerToken && hp.Length >= 2 && !string.IsNullOrEmpty(hp[1]))
                            {
                                FurnitureSync.SetPeerToken(hp[1]);
                                GameBridge.Log("peer_tok_set via=hello tok=" + FurnitureSync.PeerToken4);
                            }
                        }
                        catch { }
                        bool dvFlag = !string.IsNullOrEmpty(dv) && dv.StartsWith("dv=", StringComparison.Ordinal);
                        bool modFlag = !string.IsNullOrEmpty(mod) && mod.StartsWith("mod=", StringComparison.Ordinal);
                        if (dvFlag && dv != "dv=1")
                        {
                            _helloMismatch = true;
                            Log("hello_abort reason=dv dv=" + dv + " mod=" + mod);
                            try { EnterOverlay.ShowToast("模组数据版本不一致，请同步更新"); } catch { }
                            return;
                        }
                        if (modFlag && mod != "mod=1")
                        {
                            _helloMismatch = true;
                            Log("hello_abort reason=mod dv=" + dv + " mod=" + mod);
                            try { EnterOverlay.ShowToast("模组数据版本不一致，请同步更新"); } catch { }
                            return;
                        }
                        if (dvFlag || modFlag) Log("hello_ver=present dv=" + dv + " mod=" + mod);
                        else Log("hello_ver=absent dv=" + (dv ?? "-") + " mod=" + (mod ?? "-"));
                    }
                }
                if (HasPrefix(buf, n, "TOK|"))
                {
                    string tk = Encoding.UTF8.GetString(buf, 4, n - 4).Trim();
                    if (tk.Length > 0) FurnitureSync.SetPeerToken(tk);
                    return;
                }
                if (!HasPrefix(buf, n, "CHUNK ") && !HasPrefix(buf, n, "RP1|") &&
                    !HasPrefix(buf, n, "RP2|") && !HasPrefix(buf, n, "HELLO") &&
                    !HasPrefix(buf, n, "SNAP_FAIL"))
                    FurnitureSync.NoteUnknownPrefix(Encoding.UTF8.GetString(buf, 0, Math.Min(n, 96)));
            }

            if (_recvDiag < 10)
            {
                _recvDiag++;
                _lastHead = HexHead(buf, n, 32);
                Log("p2p_recv bytes=" + n + " from=" + ManagedSteam.Mask(remote) +
                    " head32=" + _lastHead);
            }

            // T-194/T-195: first 10 packets — show exactly which guard would drop them.
            if (_pktDiag < 10)
            {
                _pktDiag++;
                bool ownerMatch = _ownerId == 0 || remote == _ownerId;
                Log("on_packet role=" + _role + " recvActive=" + (_recvActive ? 1 : 0) +
                    " owner_match=" + (ownerMatch ? 1 : 0) + " n=" + n +
                    " hdr=" + (_gotHeader ? 1 : 0) + " exp=" + _expectedLen +
                    " head=" + HexHead(buf, n, 16));
            }

            // T-195: packet visible while guest not armed -> re-arm instead of dropping.
            if (_role == Role.Guest && !_recvActive && n > 0)
            {
                _recvActive = true;
                _gotHeader = false;
                _expectedLen = -1;
                _expectedCrc = 0;
                _recvLen = 0;
                _recvBuf = null;
                _deadline = DateTime.UtcNow.AddSeconds(GuestTimeoutSec);
                Log("watchdog_rearm n=" + n);
            }

            if (_role == Role.None && _awaitResend && n > 0 && remote == _resendOwner &&
                (HasPrefix(buf, n, "RP1|") || HasPrefix(buf, n, "RP2|") || HasPrefix(buf, n, "CHUNK ")))
            {
                _awaitResend = false;
                _awaitUntil = DateTime.MinValue;
                _role = Role.Guest;
                _recvActive = true;
                _ownerId = _resendOwner;
                _syncPeer = _resendOwner;
                _gotHeader = false;
                _expectedLen = -1;
                _expectedCrc = 0;
                _recvLen = 0;
                _recvBuf = null;
                _chunkPos = -1;
                _deadline = DateTime.UtcNow.AddSeconds(GuestTimeoutSec);
                if (_lobbyId != 0) { try { P3Link.NoteGuestBegin(_lobbyId); } catch { } }
                try { EnterOverlay.Hide(); EnterOverlay.SetKeep(false); } catch { }
                Log("snap_rearm via=resend peer=" + ManagedSteam.Mask(remote));
            }

            if (_role == Role.Host)
            {
                // d316: known P2P peers stay accepted even if Steam lobby membership view dropped (lobby blip).
                // d322: also allow recently-known peers (120s) — after a lobby-view flap removed them from _peers the
                // IsLobbyMember gate used to return first, so d321's HostAddPeer-on-any-packet never ran.
                if (_lobbyId != 0 && !ManagedSteam.IsLobbyMember(_lobbyId, remote) && !_peers.Contains(remote) && !IsRecentPeer(remote)) return;
                TouchRecentPeer(remote);
                // d321: register the peer on ANY packet from a lobby member, not only P2P HELLO. A stalled relay can
                // swallow every HELLO while SNAP_FAIL/SNAP_OK still arrive; without a _peers entry the host sent no
                // heartbeats (hb tx=0) and HasRealPeer() stayed false, so the guest's 15s peer_silent watchdog kicked a
                // perfectly healthy session 7s after it entered edit (2026-12-19 21:40:23->30).
                if (!_peers.Contains(remote))
                {
                    if (!HostAddPeer(remote)) return;
                    try { ManagedSteam.P2PAccept(remote); } catch { }
                }
                if (IsText(buf, n, "SNAP_OK"))
                {
                    _ackPeers.Add(remote);
                    if (_resendPeer == 0 || _resendPeer == remote)
                    {
                        _resendLeft = 0;
                    }
                    Log("snap_ack=1 peer=" + ManagedSteam.Mask(remote));
                }
                else if (HasPrefix(buf, n, "HELLO"))
                {
                    if (!HostAddPeer(remote))
                    {
                        SendLogged(remote, Encoding.ASCII.GetBytes("SNAP_FAIL"), "full");
                        return;
                    }
                    string htxt = n > 0 ? Encoding.UTF8.GetString(buf, 0, Math.Min(n, 256)) : "";
                    string[] hp = htxt.Split('|');
                    string tk = hp.Length > 1 && !string.IsNullOrEmpty(hp[1]) ? hp[1].Trim() : "0";
                    FurnitureSync.SetPeerToken(string.IsNullOrEmpty(tk) ? "0" : tk);
                    if (_syncPeer == 0) _syncPeer = remote;
                    SendLogged(remote, Encoding.ASCII.GetBytes("TOK|" + FurnitureSync.Token), "tok");
                    ManagedSteam.P2PAccept(remote);
                    StartSend(remote, "hello");
                }
                else if (IsText(buf, n, "SNAP_FAIL"))
                {
                    Log("snap_host resend_on_fail=1");
                    StartSend(remote, "resend_req", true);
                }
                else
            {
                if (DateTime.UtcNow >= _tickSkipAt)
                {
                    _tickSkipAt = DateTime.UtcNow.AddSeconds(10);
                    Log("snap_tick_skip=1 bytes=" + n);
                }
            }
                return;
            }

            if (_helloMismatch && (HasPrefix(buf, n, "RP1|") || HasPrefix(buf, n, "RP2|") || HasPrefix(buf, n, "CHUNK ")))
        {
            Log("snap_ignore=hello_mismatch");
            return;
        }
        if (_role != Role.Guest || !_recvActive) return;
            if (_ownerId != 0 && remote != _ownerId) return;

            _bytesRecv += n;
            if (n > 0) _deadline = DateTime.UtcNow.AddSeconds(GuestTimeoutSec);

            // T-195: duplicate full transfer -> ignore by CRC/complete state.
            if (n > 0 && _gotHeader && _expectedLen > 0 && _recvLen >= _expectedLen)
            {
                Log("dup_packet n=" + n + " head=" + HexHead(buf, n, 8));
                return;
            }

            if (n == 0)
            {
                if (_gotHeader && _recvLen >= _expectedLen) Log("snap_end=after_complete");
                if (_gotHeader) Finish();
                else
                {
                    Log("watchdog_empty_no_hdr bytesRecv=" + _bytesRecv + " last=" + _lastHead);
                    _deadline = DateTime.UtcNow.AddSeconds(5);
                }
                return;
            }

            int payloadOff = 0;
            if (!_gotHeader)
            {
                int hs = FindMagic(buf, n);
                if (hs < 0)
                {
                    string s = Text(buf, n);
                    Log("magic_miss n=" + n + " head32=" + HexHead(buf, n, 32));
                    if (n > 32) Log("orphan_chunk n=" + n + " head=" + HexHead(buf, n, 8));
                    if (s == "SNAP_FAIL") Fail("host_fail");
                    else
                    {
                        // T-195: tell host to resend the header instead of dying silently.
                        SendText(_ownerId != 0 ? _ownerId : remote, "SNAP_FAIL");
                        Log("hdr_resend_req n=" + n);
                    }
                    return;
                }
                int nl = FindByte(buf, n, hs, (byte)'\n');
                int hdrEnd = nl >= 0 ? nl : n;
                string hdr = Encoding.ASCII.GetString(buf, hs, hdrEnd - hs);
                Log("hdr_raw nl=" + (nl >= 0 ? 1 : 0) + " hdr=" + Trim64(hdr) +
                    " hdr_magic=" + (hdr.StartsWith("RP2", StringComparison.Ordinal) ? "RP2" : "RP1"));
                if (!ParseHeader(hdr)) return;
                payloadOff = nl >= 0 ? nl + 1 : n;
                Log("snap_hdr magic=1 slot=" + _hostSlot + " len=" + _expectedLen +
                    " crc=" + _expectedCrc + " consumed=" + (payloadOff - hs));
            }

            int len2 = n - payloadOff;
            if (len2 <= 0) return;

            if (_gotHeader && len2 <= 32)
            {
                string t = TextAt(buf, payloadOff, len2);
                if (t == "SNAP_END")
                {
                    if (_recvLen >= _expectedLen) Log("snap_end=after_complete");
                    Finish();
                    return;
                }
                if (TryChunkHeader(t, out int chunkIndex))
                {
                    _chunkPos = chunkIndex * ChunkSize;
                    Log("snap_chunk i=" + chunkIndex + " pos=" + _chunkPos);
                    return;
                }
            }

            AppendPayload(buf, payloadOff, len2);
        }

        private static void AppendPayload(byte[] buf, int off, int len)
        {
            if (_recvBuf == null || _expectedLen < 0 || len <= 0) return;

            int pos = _chunkPos >= 0 ? _chunkPos : _recvLen;
            _chunkPos = -1;
            if (pos < 0 || pos + len > _expectedLen)
            {
                Fail("overflow");
                return;
            }

            Buffer.BlockCopy(buf, off, _recvBuf, pos, len);
            if (DateTime.UtcNow >= _appendAt)
            {
                _appendAt = DateTime.UtcNow.AddSeconds(1);
                GameBridge.Log("snap_append i=" + _appendN + " n=" + len + " pos=" + pos + " total=" + _expectedLen);
            }
            _appendN++;

            if (pos + len > _recvLen) _recvLen = pos + len;
            if (_recvLen >= _expectedLen) Finish();
        }

        private static int FindMagic(byte[] buf, int n)
        {
            int max = Math.Min(n, 64) - 4;
            for (int i = 0; i <= max; i++)
            {
                if (buf[i] == (byte)'R' && buf[i + 1] == (byte)'P' &&
                    (buf[i + 2] == (byte)'1' || buf[i + 2] == (byte)'2') &&
                    buf[i + 3] == (byte)'|')
                    return i;
            }
            return -1;
        }

        private static int FindByte(byte[] buf, int n, int from, byte value)
        {
            for (int i = from; i < n; i++)
                if (buf[i] == value) return i;
            return -1;
        }

        private static bool TryChunkHeader(string s, out int index)
        {
            index = -1;
            if (s == null || !s.StartsWith("CHUNK ", StringComparison.Ordinal)) return false;
            try
            {
                int sp = s.IndexOf(' ');
                int ep = s.IndexOf(' ', sp + 1);
                int idx;
                if (ep > sp && int.TryParse(s.Substring(sp + 1, ep - sp - 1), out idx))
                {
                    _gotChunks.Add(idx);
                }
            }
            catch { }
            int slash = s.IndexOf('/');
            if (slash <= 6) return false;
            string num = s.Substring(6, slash - 6).Trim();
            return int.TryParse(num, out index) && index >= 0 && index < 4096;
        }

        private static bool ParseHeader(string s)
        {
            string[] p = s.TrimEnd('\r', '\n').Split('|');
            for (int i = 0; i < p.Length; i++) p[i] = p[i].Trim();
            int slot, len, roomId = -1;
            uint crc;
            bool plain = false;
            if (p.Length == 5 && p[0] == "RP2")
            {
                if (!int.TryParse(p[1], out slot) ||
                    !int.TryParse(p[2], out roomId) ||
                    !int.TryParse(p[3], out len) ||
                    !uint.TryParse(p[4], out crc))
                {
                    Log("hdr_fail at=parse hdr=" + Trim64(s));
                    Fail("header_parse");
                    return false;
                }
                plain = true;
            }
            else if (p.Length == 4 && p[0] == "RP1")
            {
                if (!int.TryParse(p[1], out slot) ||
                    !int.TryParse(p[2], out len) ||
                    !uint.TryParse(p[3], out crc))
                {
                    Log("hdr_fail at=parse hdr=" + Trim64(s));
                    Fail("header_parse");
                    return false;
                }
            }
            else
            {
                Log("hdr_fail at=fields hdr=" + Trim64(s));
                Fail("header_fields");
                return false;
            }
            if (slot < 0 || len <= 0 || len > MaxSnapBytes)
            {
                Log("hdr_fail at=range hdr=" + Trim64(s));
                Fail("header_range");
                return false;
            }

            _hostSlot = slot;
            _hostRoomId = roomId;
            _expectedLen = len;
            _expectedCrc = crc;
            _recvBuf = new byte[len];
            _recvLen = 0;
            _chunkPos = -1;
            _gotHeader = true;
            Log("snap_header slot=" + slot + " bytes=" + len + " crc=" + crc +
                " hdr_room=" + roomId + " magic=" + (plain ? "RP2" : "RP1"));
            Log("snap_recv_start bytes=" + len + " crc=" + crc);
            return true;
        }

        private static void Finish()
        {
            if (!_recvActive || !_gotHeader) return;


            if (!P3Link.GuestActive && EnterRoom.Busy)
            {
                Log("snap_enter=skip_busy");
                CleanupRecv(true);
                _role = Role.None;
                return;
            }

            int len = _recvLen;
            int srcHint = _hostSlot;

            bool lenOk = len == _expectedLen;
            uint crc = Crc32(_recvBuf, len);
            bool crcOk = crc == _expectedCrc;

            // d181: CRC + length agreement IS completeness. Chunk counters are only a hint
            // (RP2 payloads arrive without CHUNK headers, so the set stays empty).
            int expChunks = Math.Max(1, (_expectedLen + ChunkSize - 1) / ChunkSize);
            int gotChunks = _gotChunks.Count;
            bool complete = lenOk && crcOk;
            _missingChunks = complete ? 0 : Math.Max(0, expChunks - gotChunks);

            if (!complete)
            {
                var miss = new List<int>();
                for (int ci = 0; ci < expChunks; ci++)
                    if (!_gotChunks.Contains(ci)) miss.Add(ci);
                if (miss.Count > 0)
                {
                    string nack = "SNAP_NACK|" + string.Join(",", miss.ConvertAll(x => x.ToString()).ToArray());
                    try { SendLogged(_syncPeer == 0 ? _ownerId : _syncPeer,
                                     Encoding.ASCII.GetBytes(nack), "nack"); } catch { }
                    Log("SNAP_NACK miss=" + miss.Count);
                }
                else
                {
                    Log("SNAP_NACK miss=0 reason=" + (crcOk ? "len" : "crc"));
                }
            }

            Log("snap_recv missing=" + _missingChunks + " total=" + len +
                " chunks=" + gotChunks + "/" + expChunks +
                " len_ok=" + (lenOk ? 1 : 0) + " crc_ok=" + (crcOk ? 1 : 0) + " memory=1");

            if (!complete)
            {
                Fail(!lenOk ? "len" : (!crcOk ? "crc" : "snap_incomplete"));
                return;
            }

            if (_ownerId != 0)
            {
                SendLogged(_ownerId, Encoding.ASCII.GetBytes("SNAP_OK"), "ack");
                Log("snap_ok_sent");
            }

            uint crcReal = _expectedCrc;
            byte[] outBuf = new byte[len];
            Buffer.BlockCopy(_recvBuf, 0, outBuf, 0, len);
            CleanupRecv(false);
            Log("snap_mem=ok total=" + len + " crc_real=" + crcReal.ToString("x8"));
            Log("snap_done keep_role=" + _role.ToString().ToLower());
            P3Link.OnGuestSnapshot(outBuf, srcHint, _hostRoomId, crcReal);
        }

        private static void Fail(string reason)
        {

            int got = _recvLen;
            int exp = _expectedLen;
            try
            {
                _resendOwner = _ownerId != 0 ? _ownerId : _lastRecvPeer;
                _awaitResend = _resendOwner != 0 && _rearmLeft > 0 && _lobbyId != 0;
                if (_awaitResend) { _rearmLeft--; _awaitUntil = DateTime.UtcNow.AddSeconds(15); SendText(_resendOwner, "SNAP_FAIL"); }
                Log("snap_rearm_arm via=fail owner=" + Hash8(_resendOwner) + " left=" + _rearmLeft);
            }
            catch { }
            CleanupRecv(true);
            _role = Role.None;
            Log("snap_fail reason=" + reason + " recv=" + got + "/" + (exp < 0 ? "-" : exp.ToString()));
            Toast("房间数据没传过来");
            P3Link.OnGuestFail(reason);
            _toastUntil = DateTime.MinValue;
        }

        private static void Toast(string text)
        {
            EnterOverlay.ShowToast(text);
            _toastUntil = DateTime.UtcNow.AddSeconds(3);
        }

        private static void StartSend(ulong peer, string trigger, bool force = false)
        {
            if (peer == 0) return;
            if (_sendBuf != null)
            {
                if (_sendPeer == peer) return;
                for (int i = 0; i < _sendQ.Count; i++)
                {
                    if (_sendQ[i].Peer != peer) continue;
                    if (!force) return;
                    _sendQ.RemoveAt(i);
                    break;
                }
                if (_sendQ.Count >= 8) return;
                _sendQ.Add(new SendReq { Peer = peer, Trigger = trigger ?? "-", Force = force });
                return;
            }
            BeginSendNow(peer, trigger, force);
        }

        private static void NextSend()
        {
            while (_sendBuf == null && _sendQ.Count > 0)
            {
                SendReq r = _sendQ[0];
                _sendQ.RemoveAt(0);
                if (r.Peer == 0) continue;
                ulong self = 0; try { self = ManagedSteam.SelfId(); } catch { }
                if (self != 0 && r.Peer == self) continue;
                BeginSendNow(r.Peer, r.Trigger, true);
            }
        }

        private static void BeginSendNow(ulong peer, string trigger, bool force = false)
        {
            if (peer == 0) return;
            if (_sendBuf != null) return;
            DateTime doneAt;
            if (!force && _lastSentDoneAt.TryGetValue(peer, out doneAt) && (DateTime.UtcNow - doneAt).TotalSeconds < 10) return;

            Log("snap_host=send_begin trigger=" + trigger + " peer=" + ManagedSteam.Mask(peer));

            if (trigger == "hello")
            {
                _resendLeft = 0;
                _resendArmed.Remove(peer);
                _ackPeers.Remove(peer);
            }
            AcceptTry("send", peer, out _);

            int slot = -1, roomId = -1;
            string via = "-";
            try
            {
                int cur = -1;
                if (GameBridge.TryReadCurrentSelectUserRoomId(out cur) && cur >= 0)
                {
                    for (int s = 0; s <= 26; s++)
                    {
                        if (SlotInjector.RoomIdOfSlot(s) != cur) continue;
                        if (!File.Exists(Path.Combine(SaveStore.DefaultDir(),
                                "RoomSaveDataV2_" + s + ".bin"))) continue;
                        slot = s;
                        roomId = cur;
                        via = "current";
                        break;
                    }
                }
            }
            catch { }
            if (slot < 0)
            {
                int probe = RoomProbe.ResolveCurrentSlot();
                if (probe >= 0 &&
                    File.Exists(Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + probe + ".bin")))
                {
                    slot = probe;
                    roomId = SlotInjector.RoomIdOfSlot(probe);
                    via = "scan";
                }
            }
            if (slot < 0 || roomId < 0)
            {
                GameBridge.Log("p3_host_fail reason=no_select");
                NextSend();
                return;
            }

            string path = Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + slot + ".bin");
            if (!File.Exists(path))
            {
                GameBridge.Log("p3_host_fail reason=no_file slot=" + slot + " roomid=" + roomId);
                NextSend();
                return;
            }

            byte[] raw = null;
            try { raw = File.ReadAllBytes(path); } catch { }
            byte[] payload = null;
            if (raw != null)
            {
                if (!SaveStore.TryDecrypt(raw, slot, out payload, out _))
                {
                    for (int s = 0; s <= 999; s++)
                        if (SaveStore.TryDecrypt(raw, s, out payload, out _)) break;
                }
            }
            string hsrc = "file";
            if (payload == null)
            {
                payload = P3Link.TryMemorySnapshot(slot, out string msrc);
                if (payload != null) hsrc = msrc;
            }
            if (payload == null)
            {
                GameBridge.Log("p3_host_fail reason=decrypt slot=" + slot + " roomid=" + roomId);
                NextSend();
                return;
            }
            if (payload.Length < 2 || payload.Length > MaxSnapBytes)
            {
                GameBridge.Log("p3_host_fail reason=size len=" + payload.Length);
                NextSend();
                return;
            }

            uint crc = Crc32(payload, payload.Length);
            GameBridge.Log("p3_host_slot via=" + via + " slot=" + slot + " roomid=" + roomId +
                " bytes=" + payload.Length + " crc=" + crc.ToString("x8") + " src=" + hsrc);
            _sendChunks = (payload.Length + ChunkSize - 1) / ChunkSize;
            string header = "RP2|" + slot + "|" + roomId + "|" + payload.Length + "|" + crc + "\n";
            if (!SendLogged(peer, Encoding.ASCII.GetBytes(header), "header"))
            {
                Log("snap_send_fail reason=send_fail slot=" + slot + " phase=header");
                NextSend();
                return;
            }

            // d314: do NOT ArmSync() here anymore: it called ResetEpochs() (clears tx queues / chunk tables) on
            // every guest HELLO, which with multiple guests would drop another guest's pending SNAP/patches.
            // Host->guest icon delivery is now explicit per HELLO in FurnitureSync.HandleRv2.
            try
            {
                object hu = FurnitureSync.HostUrd;
                object hb = hu == null ? null : GameBridge.Prop(hu, "RoomBaseId");
                string hbId = hb == null ? "-" : (GameBridge.Prop(hb, "Id")?.ToString() ?? "-");
                string curBase = "-";
                try { object cu = GameBridge.GetCurrentUserRoomData(null, out _, out _); object cb = cu == null ? null : GameBridge.Prop(cu, "RoomBaseId"); curBase = cb == null ? "-" : (GameBridge.Prop(cb, "Id")?.ToString() ?? "-"); } catch { }
                if (hbId != curBase) GameBridge.Log("base_mismatch host=" + hbId + " cur=" + curBase);
            }
            catch { }
            GameBridge.Log("p3_host_send bytes=" + payload.Length + " slot=" + slot +
                " roomid=" + roomId + " crc=" + crc.ToString("x8"));

            _sendBuf = payload;
            _sendPos = 0;
            _sendSlot = slot;
            _sendPeer = peer;
            _nextChunkAt = DateTime.UtcNow;
            Log("snap_host trigger=" + trigger + " slot=" + slot +
                " bytes=" + payload.Length + " chunks=" + _sendChunks +
                " crc=" + crc + " peer=" + ManagedSteam.Mask(peer));
        }

        private static void PumpSend()
        {
            if (_sendBuf == null) return;
            if (DateTime.UtcNow < _nextChunkAt) return;

            int remain = _sendBuf.Length - _sendPos;
            if (remain > 0)
            {
                int n = Math.Min(ChunkSize, remain);
                byte[] chunk = new byte[n];
                Buffer.BlockCopy(_sendBuf, _sendPos, chunk, 0, n);
                if (!SendLogged(_sendPeer, chunk, "chunk"))
                {
                    AbortSend("send_fail");
                    return;
                }
                _sendPos += n;
                _nextChunkAt = DateTime.UtcNow.AddMilliseconds(SendIntervalMs);
                return;
            }

            ulong donePeer = _sendPeer;
            bool empty = SendLogged(donePeer, Array.Empty<byte>(), "end");
            bool endOk = empty || SendLogged(donePeer, Encoding.ASCII.GetBytes("SNAP_END"), "end");
            if (!endOk) Log("snap_send_fail reason=send_fail phase=end");
            else Log("snap_end=" + (empty ? "empty" : "marker") + " slot=" + _sendSlot +
                     " bytes=" + _sendBuf.Length + " chunks=" + _sendChunks);
            _lastSentDoneAt[donePeer] = DateTime.UtcNow;
            _resendPeer = donePeer;
            if (_resendArmed.Add(donePeer))
            {
                if (_ackPeers.Contains(donePeer))
                {
                    // d290: guest already ACKed this transfer while PumpSend was finishing -> never resend.
                    _resendLeft = 0;
                    Log("snap_resend_skip reason=acked");
                }
                else
                {
                    // d319: was 2 resends (5s/10s). In a Steam-relay stall the guest got the header but not the
                    // body for ~112s while the host had stopped resending. Keep resending every 5s until SNAP_OK
                    // or peer removal (covers the guest's 120s wait window).
                    _resendLeft = 24;
                    _resendAt = DateTime.UtcNow.AddSeconds(5);
                }
            }
            _sendBuf = null;
            _sendPos = 0;
            _sendPeer = 0;
            NextSend();
        }

        private static void AbortSend(string reason)
        {
            if (_sendBuf != null)
                Log("snap_send_fail reason=" + reason + " sent=" + _sendPos + "/" + (_sendBuf == null ? 0 : _sendBuf.Length));
            _sendBuf = null;
            _sendPos = 0;
            _sendPeer = 0;
            NextSend();
        }

        private static void CleanupRecv(bool deleteTmp)
        {
            _recvActive = false;
            _gotHeader = false;
            _expectedLen = -1;
            _expectedCrc = 0;
            _recvBuf = null;
            _recvLen = 0;
            _chunkPos = -1;
            _hostSlot = -1;
            _ownerId = 0;
            _deadline = DateTime.MaxValue;
        }

        private static bool SendLogged(ulong peer, byte[] data, string tag)
        {
            bool ok = false;
            try { ok = ManagedSteam.P2PSend(peer, data, 2); }
            catch { ok = false; }
            if (_sendDiag < 3)
            {
                _sendDiag++;
                int len = data == null ? 0 : data.Length;
                Log("p2p_send ok=" + (ok ? 1 : 0) + " bytes=" + len +
                    " err=" + (ok ? "-" : "send_false") + " tag=" + tag +
                    " head=" + HexHead(data, len, 16));
            }
            return ok;
        }


        public static bool SendRt(string text) { return SendRt(text, 0); }

        // d314: to != 0 -> unicast (host replies / targeted SNAP/ICON); to == 0 -> host broadcasts to every guest,
        // guest sends to the host (owner).
        public static bool SendRt(string text, ulong to)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return false;
                byte[] data = Encoding.UTF8.GetBytes(text);
                if (to != 0)
                {
                    bool okOne = SendLogged(to, data, "rt");
                    if (okOne) { _txRt++; Log("rt2_tx peer_hash=" + Hash8(to) + " self_hash=" + SelfHash8 + " bytes=" + data.Length + " accepted=1"); }
                    else Log("rt2_tx_fail peer=" + BodyCheck(to) + " err=sendlogged");
                    return okOne;
                }
                if (_role == Role.Host)
                {
                    ulong self = 0; try { self = ManagedSteam.SelfId(); } catch { }
                    var targets = new List<ulong>();
                    foreach (ulong p in _peers) if (p != 0 && p != self) targets.Add(p);
                    if (targets.Count == 0)
                    {
                        if (DateTime.UtcNow >= _noPeerLogAt)
                        {
                            _noPeerLogAt = DateTime.UtcNow.AddSeconds(1);
                            Log("rt2_tx_fail peer=- err=nopeer");
                        }
                        return false;
                    }
                    int okN = 0;
                    for (int i = 0; i < targets.Count; i++)
                    {
                        if (SendLogged(targets[i], data, "rt")) { okN++; _txRt++; }
                    }
                    if (okN > 0)
                    {
                        Log("rt2_tx peers=" + targets.Count + " ok=" + okN + " bytes=" + data.Length + " self_hash=" + SelfHash8 + " accepted=1");
                        return true;
                    }
                    Log("rt2_tx_fail peers=" + targets.Count + " err=sendlogged");
                    return false;
                }
                ulong peer = _syncPeer != 0 ? _syncPeer : (_lastRecvPeer != 0 ? _lastRecvPeer : _ownerId);
                if (peer == 0) { Log("rt2_tx_fail peer=- err=nopeer"); return false; }
                bool ok = SendLogged(peer, data, "rt");
                string mk = BodyCheck(peer);
                if (ok) { _txRt++; Log("rt2_tx peer_hash=" + Hash8(peer) + " self_hash=" + SelfHash8 + " bytes=" + data.Length + " accepted=1"); }
                else Log("rt2_tx_fail peer=" + mk + " err=sendlogged");
                return ok;
            }
            catch { Log("rt2_tx_fail peer=- err=ex"); return false; }
        }

        private static string BodyCheck(ulong id)
        {
            try { string hx = id.ToString("x"); return hx.Length > 6 ? hx.Substring(0, 6) : hx; } catch { return "?"; }
        }

        private static bool HasPrefix(byte[] buf, int n, string prefix)
        {
            if (buf == null || prefix == null || n < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (buf[i] != (byte)prefix[i]) return false;
            return true;
        }

        private static bool SendText(ulong peer, string text)
        {
            return SendLogged(peer, Encoding.ASCII.GetBytes(text), "text");
        }

        private static bool IsText(byte[] buf, int n, string expect)
        {
            if (n <= 0 || n > 64) return false;
            return Text(buf, n) == expect;
        }

        private static string HexHead(byte[] buf, int n, int max)
        {
            try
            {
                if (buf == null || n <= 0) return "-";
                int len = Math.Min(Math.Min(max, n), buf.Length);
                var sb = new System.Text.StringBuilder(len * 2);
                for (int i = 0; i < len; i++) sb.Append(buf[i].ToString("X2"));
                return sb.ToString();
            }
            catch { return "-"; }
        }

        private static string Trim64(string s)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            return s.Length <= 64 ? s : s.Substring(0, 64);
        }

        private static string Text(byte[] buf, int n)
        {
            return TextAt(buf, 0, n);
        }

        private static string TextAt(byte[] buf, int off, int n)
        {
            try
            {
                if (buf == null || off < 0 || off >= buf.Length) return "";
                int len = Math.Min(n, Math.Min(96, buf.Length - off));
                return Encoding.ASCII.GetString(buf, off, len).Trim('\r', '\n', '\0', ' ');
            }
            catch { return ""; }
        }

        private static void Log(string s)
        {
            try { GameBridge.Log(s); } catch { }
        }

        private static uint[] BuildCrcTable()
        {
            uint[] t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        private static uint Crc32(byte[] data, int len)
        {
            uint c = 0xFFFFFFFFu;
            for (int i = 0; i < len; i++)
                c = CrcTable[(c ^ data[i]) & 0xFF] ^ (c >> 8);
            return ~c;
        }
    }
}
