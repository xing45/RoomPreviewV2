using System;

namespace RoomPreview
{
    /// <summary>
    /// d179: the save-chain Harmony patch was removed — the game's native save runs untouched.
    /// d299: all dead blocking machinery (FakeSaveOk/BlockSaver/PrefixSaver*/PostfixAuto/Log*) removed;
    /// only the diagnostic surface still read by P20/EnterRoom/RoomPreviewMod is kept (always off/zero).
    /// </summary>
    internal static class SaveBlockPatch
    {
        public static int GateHits;
        private static bool _logged;

        public static bool Installed => false;
        public static int BlockedCount => 0;
        public static string LastSource => null;
        public static string LastTag => null;
        public static string LastStack => null;

        public static void Ensure()
        {
            if (_logged) return;
            _logged = true;
            try { GameBridge.Log("save_block stage=off target=-"); } catch { }
        }
    }
}
