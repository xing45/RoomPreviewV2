using System;

namespace RoomPreview
{
    /// <summary>P3: online snapshot handoff. Host streams room bytes (SnapP2P RP1), guest arms them
    /// into its own slot via P20.ArmBytes. No disk writes, no SteamID/path in logs.</summary>
    internal static class P3Link
    {
        private static bool _guest;
        private static ulong _guestLobby;
        private static byte[] _lastSnap;
        private static int _lastSnapSlot = -1;
        private static int _lastSnapRoom = -1;
        // d290: crc of the snapshot this guest session already armed. Duplicate SNAP deliveries (host resend /
        // second HELLO-triggered send) must be ignored while P20 is armed; re-running ArmBytes mid-transition
        // fails its ArmPrecheck (slot_empty / not_home in S_RoomScene) and used to call RecvFail("arm_fail"),
        // showing "接收房主房间数据失败" over a session that was already entering/succeeding.
        private static uint _armedCrc;
        private static bool _armedHas;

        public static bool GuestActive => _guest;

        public static void NoteGuestBegin(ulong lobbyId)
        {
            _guest = true;
            _guestLobby = lobbyId;
            P20.NoteRecvStart();
            try { SaveFileGuard.SnapshotSlotsIfEmpty(); } catch { }
        }

        public static void GuestRetry()
        {
            P20.NoteRecvStart();
            if (_guestLobby != 0)
            {
                SnapP2P.GuestBegin(_guestLobby);
                GameBridge.Log("reconnect ok=1 lobby=1");
            }
            else
            {
                GameBridge.Log("p3_retry lobby=0");
                P20.RecvFail("no_lobby");
            }
        }

        public static bool OnGuestSnapshot(byte[] buf, int slot, int hostRoomId, uint crc)
        {
            if (!_guest)
            {
                GameBridge.Log("p3_guest_recv ignored reason=no_session");
                P20.RecvFail("no_session");
                return true;
            }
            int len = buf == null ? 0 : buf.Length;
            GameBridge.Log("p3_guest_recv bytes=" + len + " crc=" + crc.ToString("x8") +
                " ok=1 slot=" + slot);
            if (P20.Armed && _armedHas)
            {
                GameBridge.Log("p3_snap_dup ignored=1 same=" + (_armedCrc == crc ? 1 : 0) +
                    " crc=" + crc.ToString("x8") + " old=" + _armedCrc.ToString("x8"));
                return true;
            }
            if (!P20.ResolveGuestSlot(out int gslot, out int roomId, out string via))
            {
                GameBridge.Log("p2p_path_gap stage=snap");
                GameBridge.Log("p3_arm fail reason=no_slot");
                P20.RecvFail("no_select");
                return true;
            }
            // d182: the host slot is just where the snapshot was taken from - it says nothing
            // about which local slot the guest should use. Informational only.
            GameBridge.Log("arm_slot_info snap=" + slot + " guest=" + gslot + " use=" + gslot);
            if (!P20.ArmBytes(buf, gslot, roomId, "p2p", slot))
            {
                GameBridge.Log("p2p_path_gap stage=arm");
                GameBridge.Log("p3_arm fail reason=arm slot=" + gslot + " roomid=" + roomId);
                P20.RecvFail("arm_fail");
                return true;
            }
            _armedCrc = crc;
            _armedHas = true;
            try { GuestSession.BeginGuest("arm_bytes"); } catch { }
            try { SessionGate.SetGuesting("arm_bytes"); } catch { }
            try { FurnitureSync.ArmSync(); } catch { }
            try { SaveFileGuard.MarkArmed(); SaveFileGuard.SnapshotSlots(); } catch { }
            if (hostRoomId >= 0 && hostRoomId != roomId)
                GameBridge.Log("p3_room_mismatch host=" + hostRoomId + " guest=" + roomId);
            try { FurnitureSync.ResetEpochs(); } catch { }
            try
            {
                _lastSnap = (byte[])buf.Clone();
                _lastSnapSlot = gslot;
                _lastSnapRoom = roomId;
            }
            catch { }
            GameBridge.Log("p3_arm slot=" + gslot + " room=" + roomId + " snap=" + slot + " via=p2p");
            GameBridge.Log("p2p_path=guest inject=1 stage=arm");
            P20.EnterFlow("p2p");
            GameBridge.Log("p3_enter ok=" + (P20.Armed ? 1 : 0) + " via=p2p");
            GameBridge.Log("p2p_path=guest inject=1 stage=enter");
            return true;
        }

        public static void OnGuestFail(string reason)
        {
            // d285x: restore guest saves while GuestSession.Guest is still true, then clear the guest session
            // flags so JoinStateSanity can drop _joinedLobbyId/_p2pActive and WatchdogActive turns off.
            try { SaveFileGuard.VerifySlots(); } catch { }
            try { SessionGate.SetIdle("error"); } catch { }
            try { GuestSession.Clear(false, "guest_fail"); } catch { }
            if (!_guest) return;
            ResetGuest();
            P20.RecvFail(reason ?? "recv");
        }

        public static byte[] TryMemorySnapshot(int slot, out string src)
        {
            string why = "-";
            byte[] b = null;
            try { b = P20.MemorySnapshot(slot, out why); } catch { }
            src = b != null ? "memory" : "none";
            if (b != null)
                GameBridge.Log("p3_host_src src=memory slot=" + slot + " bytes=" + b.Length);
            else
                GameBridge.Log("p3_host_src src=none slot=" + slot + " why=" + (why ?? "-"));
            return b;
        }


        public static bool GetLastSnapshot(out byte[] buf, out int slot, out int roomId)
        {
            buf = _lastSnap;
            slot = _lastSnapSlot;
            roomId = _lastSnapRoom;
            return buf != null && buf.Length > 0 && slot >= 0 && roomId >= 0;
        }

        public static void ResetGuest()
        {
            _guest = false;   // keep _guestLobby so retry can re-run GuestBegin
            _armedHas = false;
            _armedCrc = 0;
        }

        public static void ClearGuest()
        {
            try { SaveFileGuard.VerifySlots(); } catch { }
            try { SessionGate.SetIdle("disconnect"); } catch { }
            _guest = false;
            _guestLobby = 0;
            _armedHas = false;
            _armedCrc = 0;
            try { FurnitureSync.OnLinkEnd(); } catch { }
        }
    }
}
