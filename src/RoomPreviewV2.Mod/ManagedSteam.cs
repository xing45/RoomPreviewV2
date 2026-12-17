using System;
using Il2CppInterop.Runtime;
using Il2CppSteamworks;

namespace RoomPreview
{
    /// <summary>
    /// T-154: managed Steamworks lobby. The game's SteamManager pumps RunCallbacks every frame,
    /// so we never call SteamAPI.RunCallbacks / ManualDispatch / Init / Shutdown ourselves.
    /// </summary>
    internal static class ManagedSteam
    {
        private const string ModVer = "2.0.0";
        public const int MaxPlayers = 4; // d314: host + up to 3 guests

        public static bool Available;
        public static bool Pending;
        public static bool Fired;
        public static bool Matched;
        public static bool Tagged;
        public static string TagFail;
        public static int Result = -1;
        public static ulong LobbyId;

        private static bool _cbRetried;
        private static readonly System.Collections.Generic.HashSet<ulong> _cbSeen = new System.Collections.Generic.HashSet<ulong>();

        /// <summary>d180: short opaque hash - never print a full SteamID.</summary>
        private static string H8(ulong id)
        {
            try
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                byte[] h = sha.ComputeHash(System.BitConverter.GetBytes(id));
                return System.BitConverter.ToString(h, 0, 4).Replace("-", "");
            }
            catch { return "--------"; }
        }
        private static Callback<LobbyCreated_t> _cb;
        private static Callback<LobbyEnter_t> _enterCb;
        private static Callback<P2PSessionRequest_t> _p2pReqCb;
        private static Callback<LobbyChatUpdate_t> _chatCb;
        private static volatile bool _chatFired;
        private static ulong _chatLobby;
        private static uint _chatChange;
        public static bool ChatReady;
        public static bool P2PCallbackReady;
        // d314: multiple guests can complete the P2P session request callback in the same frame -> FIFO queues
        // instead of the old single-slot flags (second accept overwrote the first).
        private static readonly System.Collections.Generic.Queue<ulong> _acceptedQ = new System.Collections.Generic.Queue<ulong>();
        private static readonly System.Collections.Generic.Queue<ulong> _acceptFailQ = new System.Collections.Generic.Queue<ulong>();

        public static bool Joined;
        public static int EnterResponse = -1;
        public static ulong EnterLobbyId;

        public static bool TryInitEnter(out string err)
        {
            err = null;
            try
            {
                if (_enterCb == null)
                {
                    Action<LobbyEnter_t> action = OnEnter;
                    var del = DelegateSupport.ConvertDelegate<Callback<LobbyEnter_t>.DispatchDelegate>(action);
                    _enterCb = Callback<LobbyEnter_t>.Create(del);
                }
                return true;
            }
            catch (Exception e)
            {
                err = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        private static void OnEnter(LobbyEnter_t r)
        {
            EnterLobbyId = r.m_ulSteamIDLobby;
            EnterResponse = (int)r.m_EChatRoomEnterResponse;
            Joined = EnterResponse == 1;
            GameBridge.Log("lobby_enter id=" + EnterLobbyId + " response=" + EnterResponse);
        }

        public static bool IsSelfMember(ulong lobbyId)
        {
            try
            {
                ulong me = SteamUser.GetSteamID().m_SteamID;
                int n = SteamMatchmaking.GetNumLobbyMembers(new CSteamID(lobbyId));
                for (int i = 0; i < n; i++)
                {
                    if (SteamMatchmaking.GetLobbyMemberByIndex(new CSteamID(lobbyId), i).m_SteamID == me)
                        return true;
                }
            }
            catch { }
            return false;
        }

        public static int Members(ulong lobbyId)
        {
            try { return SteamMatchmaking.GetNumLobbyMembers(new CSteamID(lobbyId)); }
            catch { return -1; }
        }

        public static ulong Owner(ulong lobbyId)
        {
            try { return SteamMatchmaking.GetLobbyOwner(new CSteamID(lobbyId)).m_SteamID; }
            catch { return 0; }
        }


        /// <summary>T-159: 506 LobbyChatUpdate_t -> force an immediate member poll; optional (poll-only fallback).</summary>
        public static bool TryInitChat(out string err)
        {
            err = null;
            try
            {
                if (_chatCb == null)
                {
                    Action<LobbyChatUpdate_t> action = OnChatUpdate;
                    var del = DelegateSupport.ConvertDelegate<Callback<LobbyChatUpdate_t>.DispatchDelegate>(action);
                    _chatCb = Callback<LobbyChatUpdate_t>.Create(del);
                }
                ChatReady = true;
                return true;
            }
            catch (Exception e)
            {
                ChatReady = false;
                err = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        private static void OnChatUpdate(LobbyChatUpdate_t r)
        {
            _chatLobby = r.m_ulSteamIDLobby;
            _chatChange = r.m_rgfChatMemberStateChange;
            _chatFired = true;
        }

        public static bool ConsumeChatEvent(out ulong lobby, out uint change)
        {
            lobby = _chatLobby;
            change = _chatChange;
            if (!_chatFired) return false;
            _chatFired = false;
            return true;
        }

        /// <summary>T-158: 1202 P2PSessionRequest_t -> accept; the game pumps RunCallbacks.</summary>
        public static bool TryInitP2P(out string err)
        {
            err = null;
            try
            {
                if (_p2pReqCb == null)
                {
                    Action<P2PSessionRequest_t> action = OnP2PRequest;
                    var del = DelegateSupport.ConvertDelegate<Callback<P2PSessionRequest_t>.DispatchDelegate>(action);
                    _p2pReqCb = Callback<P2PSessionRequest_t>.Create(del);
                }
                P2PCallbackReady = true;
                return true;
            }
            catch (Exception e)
            {
                P2PCallbackReady = false;
                err = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        private static void OnP2PRequest(P2PSessionRequest_t r)
        {
            ulong peer = 0;
            bool valid = false;
            string err = null;
            try
            {
                peer = r.m_steamIDRemote.m_SteamID;
                valid = r.m_steamIDRemote.IsValid();
            }
            catch (Exception e) { err = e.GetType().Name; }

            bool ok = P2PAccept(peer);
            GameBridge.Log("p2p_request raw=" + MaskHex(peer) + " csteamid=" + Mask(peer) +
                           " valid=" + valid + " nonzero=" + (peer != 0) +
                           " accept=" + ok + " err=" + (err ?? "-"));
            if (ok)
            {
                lock (_acceptedQ) { _acceptedQ.Enqueue(peer); while (_acceptedQ.Count > 16) _acceptedQ.Dequeue(); }
                LastAcceptedPeer = peer;
            }
            else
            {
                lock (_acceptFailQ) { _acceptFailQ.Enqueue(peer); while (_acceptFailQ.Count > 16) _acceptFailQ.Dequeue(); }
            }
        }

        public static bool ConsumeAccepted(out ulong peer)
        {
            peer = 0;
            lock (_acceptedQ) { if (_acceptedQ.Count == 0) return false; peer = _acceptedQ.Dequeue(); return true; }
        }

        public static bool ConsumeAcceptFailure(out ulong peer)
        {
            peer = 0;
            lock (_acceptFailQ) { if (_acceptFailQ.Count == 0) return false; peer = _acceptFailQ.Dequeue(); return true; }
        }

        public static ulong LastAcceptedPeer;
        // d315: drop queued P2P accept events + last accepted peer at session reset/open so a previous session's
        // guest id can never leak into BindP2P (sp=LastAcceptedPeer) or trigger a stale StartSend.
        public static void ClearAcceptQueues()
        {
            try { lock (_acceptedQ) _acceptedQ.Clear(); } catch { }
            try { lock (_acceptFailQ) _acceptFailQ.Clear(); } catch { }
            LastAcceptedPeer = 0;
        }
        public static bool P2PAccept(ulong peer)
        {
            if (peer == 0) return false;
            try { return SteamNetworking.AcceptP2PSessionWithUser(new CSteamID(peer)); }
            catch { return false; }
        }

        public static bool P2PAllowRelay(bool allow)
        {
            try { return SteamNetworking.AllowP2PPacketRelay(allow); }
            catch { return false; }
        }

        public static ulong SelfId()
        {
            try { return SteamUser.GetSteamID().m_SteamID; }
            catch { return 0; }
        }

        public static ulong MemberAt(ulong lobbyId, int index)
        {
            try { return SteamMatchmaking.GetLobbyMemberByIndex(new CSteamID(lobbyId), index).m_SteamID; }
            catch { return 0; }
        }

        public static bool IsLobbyMember(ulong lobbyId, ulong peer)
        {
            if (lobbyId == 0 || peer == 0) return false;
            try
            {
                int n = SteamMatchmaking.GetNumLobbyMembers(new CSteamID(lobbyId));
                for (int i = 0; i < n; i++)
                    if (MemberAt(lobbyId, i) == peer) return true;
            }
            catch { }
            return false;
        }

        public static bool P2PSend(ulong peer, byte[] data, int sendType)
        {
            if (peer == 0) return false;
            try
            {
                if (_netIface == IntPtr.Zero)
                {
                    _netIface = SteamInterop.NetIface();
                    GameBridge.Log("p2p_raw_send=1 iface=" + (_netIface != IntPtr.Zero ? "ok" : "zero"));
                }
                byte[] buf = data ?? Array.Empty<byte>();
                return SteamInterop.RawSendP2P(_netIface, peer, buf, sendType, 0);
            }
            catch { return false; }
        }

        /// <summary>T-196: Il2Cpp byte[] marshaling does not copy the native payload back;
        /// read through a native buffer and Marshal.Copy instead.</summary>
        public static int P2PDrain(Action<byte[], int, ulong> handler, int max)
        {
            if (handler == null) return 0;
            if (_netIface == IntPtr.Zero)
            {
                _netIface = SteamInterop.NetIface();
                GameBridge.Log("p2p_raw_read=1 iface=" + (_netIface != IntPtr.Zero ? "ok" : "zero"));            }
            int n = 0;
            try
            {
                for (; n < max; n++)
                {
                    if (!SteamInterop.RawReadP2P(_netIface, out byte[] buf, out int got, out ulong remote))
                        break;
                    if (_readDiag < 10)
                    {
                        _readDiag++;
                        GameBridge.Log("p2p_read got=" + got + " head=" + Hex(buf, got, 16));
                    }
                    handler(buf, got, remote);
                }
            }
            catch { }
            return n;
        }

        private static IntPtr _netIface;
        private static int _readDiag;

        private static string Hex(byte[] b, int n, int max)
        {
            try
            {
                if (b == null || n <= 0) return "-";
                int len = Math.Min(Math.Min(max, n), b.Length);
                var sb = new System.Text.StringBuilder(len * 2);
                for (int i = 0; i < len; i++) sb.Append(b[i].ToString("X2"));
                return sb.ToString();
            }
            catch { return "-"; }
        }

        public static string Mask(ulong id)
        {
            string s = id.ToString();
            if (s.Length <= 8) return "****";
            return s.Substring(0, 4) + "****" + s.Substring(s.Length - 4);
        }

        private static string MaskHex(ulong id)
        {
            string h = id.ToString("X16");
            return "0x" + h.Substring(0, 4) + "…" + h.Substring(12);
        }

        public static bool TryInit(out string err)
        {
            err = null;
            try
            {
                if (_cb == null)
                {
                    Action<LobbyCreated_t> action = OnCreated;
                    var del = DelegateSupport.ConvertDelegate<Callback<LobbyCreated_t>.DispatchDelegate>(action);
                    _cb = Callback<LobbyCreated_t>.Create(del);
                }
                Available = true;
                return true;
            }
            catch (Exception e)
            {
                Available = false;
                err = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        public static ulong CreateLobby()
        {
            Pending = true;
            Fired = false;
            Matched = false;
            Tagged = false;
            TagFail = null;
            SteamAPICall_t call = SteamMatchmaking.CreateLobby((ELobbyType)0, MaxPlayers);
            return call.m_SteamAPICall;
        }

        public static bool TryJoin(ulong lobbyId, out string err)
        {
            err = null;
            try
            {
                SteamMatchmaking.JoinLobby(new CSteamID(lobbyId));
                return true;
            }
            catch (Exception e)
            {
                err = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        private static void OnCreated(LobbyCreated_t r)
        {
            ulong got = r.m_ulSteamIDLobby;
            if (!Pending)
            {
                if (got != 0 && _cbSeen.Contains(got))
                {
                    GameBridge.Log("lobby_cb ignored=1 reason=dup want=" + H8(LobbyId) + " got=" + H8(got));
                    return;
                }
                string reason;
                if (!Fired && LobbyId == 0) reason = "stale";
                else if (got != 0 && LobbyId != 0 && got != LobbyId) reason = "owner_mismatch";
                else reason = "unknown";
                GameBridge.Log("lobby_cb ignored=1 reason=" + reason + " want=" + H8(LobbyId) + " got=" + H8(got));
                if (reason == "stale" && got != 0 && !_cbRetried)
                {
                    _cbRetried = true;
                    GameBridge.Log("lobby_retry=1 got=" + H8(got));
                }
                else return;
            }

            Pending = false;
            Matched = true;
            Result = (int)r.m_eResult;
            LobbyId = got;
            Fired = true;
            if (got != 0) _cbSeen.Add(got);
            GameBridge.Log("lobby_cb matched=1 result=" + Result + " lobby=" + H8(got));

            if (Result != 1) return; // k_EResultOK

            try
            {
                var id = new CSteamID(LobbyId);
                bool setMod = SteamMatchmaking.SetLobbyData(id, "mod", "goghcoop");
                bool setVer = SteamMatchmaking.SetLobbyData(id, "ver", ModVer);
                string mod = SteamMatchmaking.GetLobbyData(id, "mod");
                string ver = SteamMatchmaking.GetLobbyData(id, "ver");
                Tagged = !string.IsNullOrEmpty(mod) && !string.IsNullOrEmpty(ver);
                if (!Tagged) TagFail = string.IsNullOrEmpty(mod) ? "mod" : "ver";
                GameBridge.Log("lobby_tagged=" + (Tagged ? 1 : 0) + " set=" + setMod + "/" + setVer);
            }
            catch (Exception e)
            {
                TagFail = e.GetType().Name;
                GameBridge.Log("lobby_tag_fail key=" + TagFail);
            }
        }

        public static void Dispose()
        {
            try
            {
                if (_cb != null) { _cb.Dispose(); _cb = null; }
                if (_enterCb != null) { _enterCb.Dispose(); _enterCb = null; }
                if (_p2pReqCb != null) { _p2pReqCb.Dispose(); _p2pReqCb = null; }
                if (_chatCb != null) { _chatCb.Dispose(); _chatCb = null; }
                ChatReady = false;
                P2PCallbackReady = false;
                lock (_acceptedQ) _acceptedQ.Clear();
                lock (_acceptFailQ) _acceptFailQ.Clear();
                Available = false;
                GameBridge.Log("cb_disposed=1");
            GameBridge.Log("p2p_kept_clear=1");
            }
            catch { }
        }

        public static string Signature()
        {
            try
            {
                var m = typeof(SteamMatchmaking).GetMethod("CreateLobby");
                return m == null ? "null" : m.ToString();
            }
            catch { return "reflect_fail"; }
        }
    }
}
