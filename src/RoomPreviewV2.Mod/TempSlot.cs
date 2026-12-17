using System;

namespace RoomPreview
{
    /// <summary>SP9-d10: temp-slot feature removed; compile-only stub (always off). d299: unused members removed.</summary>
    internal static class TempSlot
    {
        public static bool Active { get { return false; } }
        public static int Slot { get { return -1; } }
        public static bool HoldSave { get { return false; } }
        public static int GetSlotsCalls { get { return 0; } }
        public static bool SelectDone { get { return true; } }
        public static bool SelectOk { get { return true; } }
        public static string SelectVia { get { return "off"; } }

        public static void Tick() { }
        public static void Cleanup(string why) { }
        public static void AbortEnter(string why) { }
        public static void RollbackSelect() { }
    }
}
