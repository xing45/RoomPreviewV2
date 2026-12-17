using System;

namespace RoomPreview
{
    /// <summary>SP9-d12/d177: one gate for the config-injected session. Host never blocks save/select.</summary>
    internal static class GuestSession
    {
        public static bool Active;
        /// <summary>d177: hosting our own room - never treated as guest.</summary>
        public static bool HostMode;
        public static bool UrDPending;
        /// <summary>SP9-d17: true once placed==expect && handlers==expect+4 held 3 ticks.</summary>
        public static bool Stable;
        public static DateTime StableAt = DateTime.MinValue;

        /// <summary>d177: the only condition gates may use. Active alone is NOT guest.</summary>
        public static bool Guest => Active && !HostMode;

        /// <summary>SP9-d17: gif loads open as soon as the room is stable.</summary>
        public static bool GifOpen => Stable;

        /// <summary>SP9-d17: RT creation stays at 2/frame for 5s after stable, then opens.</summary>
        public static bool RtOpen =>
            Stable && StableAt != DateTime.MinValue &&
            (DateTime.UtcNow - StableAt).TotalSeconds >= 5.0;

        /// <summary>d177: hosting own room - clear guest flags, never block writes.</summary>
        public static void BeginHost(string why)
        {
            HostMode = true;
            Active = false;
            UrDPending = false;
            Stable = false;
            StableAt = DateTime.MinValue;
            GameBridge.Log("guest_session=0 why=" + (why ?? "-") + " host=1");
        }

        /// <summary>d177: real guest (arm from peer bytes).</summary>
        public static void BeginGuest(string why)
        {
            HostMode = false;
            Active = true;
            UrDPending = false;
            Stable = false;
            StableAt = DateTime.MinValue;
            GameBridge.Log("guest_session=1 why=" + (why ?? "-"));
        }

        public static void Begin(string why) { BeginGuest(why); }

        public static void SetStable(string why)
        {
            if (Stable) return;
            Stable = true;
            StableAt = DateTime.UtcNow;
            GameBridge.Log("guest_stable=1 why=" + (why ?? "-") + " stage=gif");
            GameBridge.Log("graffiti_resume=1");
        }

        public static void Clear(bool urdRestored, string why)
        {
            bool had = Active || UrDPending;
            if (!Active && !UrDPending && !HostMode) return;
            if (had) { try { SaveFileGuard.VerifySlots(); } catch { } }
            Active = false;
            HostMode = false;
            UrDPending = false;
            Stable = false;
            StableAt = DateTime.MinValue;
            if (had && urdRestored) { try { SessionDirty.Clear(); } catch { } }
            try { SaveFileGuard.Disarm(); } catch { }
            GameBridge.Log("guest_session=0 why=" + (why ?? "-") +
                " urd_restored=" + (urdRestored ? 1 : 0) + " was=" + (had ? 1 : 0));
        }
    }
}
