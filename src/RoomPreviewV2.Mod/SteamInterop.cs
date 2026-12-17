using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using MelonLoader;

namespace RoomPreview
{
    /// <summary>
    /// Flat Steamworks API only (no Init/Shutdown; game owns the Steam context).
    /// T-142: resolver maps steam_api64 to the game plugin absolute path.
    /// </summary>
    internal static class SteamInterop
    {
        private const string Dll = "steam_api64";
        private const CallingConvention CC = CallingConvention.Cdecl;

        internal static string LoadedFrom;

        private static readonly string[] CandidateSuffixes =
        {
            Path.Combine("gogh_Data", "Plugins", "x86_64", "steam_api64.dll")
        };

        private static bool _resolverInstalled;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetModuleFileName(IntPtr hModule, System.Text.StringBuilder lpFilename, uint nSize);

        static SteamInterop()
        {
            InstallResolver(out _, out _);
        }

        internal static bool InstallResolver(out string path, out string error)
        {
            path = null;
            error = null;
            if (!_resolverInstalled)
            {
                try
                {
                    System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
                        typeof(SteamInterop).Assembly, Resolve);
                    _resolverInstalled = true;
                }
                catch (Exception e)
                {
                    error = "resolver_setup:" + e.GetType().Name;
                    return false;
                }
            }

            int candidates = 0;
            foreach (string candidate in Candidates())
            {
                candidates++;
                try
                {
                    bool exists = !string.IsNullOrEmpty(candidate) && File.Exists(candidate);
                    Log("steam_api_path=" + candidate + " exists=" + exists);
                    if (!exists) continue;
                    path = candidate;
                    return true;
                }
                catch { }
            }

            error = "path_missing";
            Log("steam_api_missing candidates=" + candidates);
            return false;
        }

        private static IEnumerable<string> Candidates()
        {
            // a) already-loaded module (game loads it from its plugin dir)
            string loaded = LoadedModulePath();
            if (!string.IsNullOrEmpty(loaded)) yield return loaded;

            // b) game root from AppDomain base directory
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            foreach (string suffix in CandidateSuffixes)
                yield return Path.Combine(baseDir, suffix);

            // c) current working directory
            string cwd = Environment.CurrentDirectory;
            foreach (string suffix in CandidateSuffixes)
                yield return Path.Combine(cwd, suffix);

            // d) explicit env override
            string env = Environment.GetEnvironmentVariable("STEAM_API64_PATH");
            if (!string.IsNullOrEmpty(env)) yield return env;
        }

        private static string LoadedModulePath()
        {
            try
            {
                IntPtr h = GetModuleHandle("steam_api64.dll");
                if (h == IntPtr.Zero) h = GetModuleHandle("steam_api64");
                if (h == IntPtr.Zero) return null;

                var sb = new System.Text.StringBuilder(1024);
                uint n = GetModuleFileName(h, sb, (uint)sb.Capacity);
                if (n == 0 || n >= sb.Capacity) return null;
                string p = sb.ToString();
                return string.IsNullOrEmpty(p) ? null : p;
            }
            catch { return null; }
        }

        private static void Log(string s)
        {
            try { if (!GameBridge.VerboseLog) return; MelonLogger.Msg("[PV] " + s); } catch { }
        }

        private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)        {
            if (!string.Equals(libraryName, Dll, StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
            foreach (string path in Candidates())
            {
                try
                {
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                    IntPtr h = System.Runtime.InteropServices.NativeLibrary.Load(path);
                    if (h != IntPtr.Zero)
                    {
                        LoadedFrom = path;
                        return h;
                    }
                }
                catch { }
            }
            return IntPtr.Zero;
        }

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamMatchmaking_v009")]
        internal static extern IntPtr SteamAPI_SteamMatchmaking_v009();

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUser_v023")]
        internal static extern IntPtr SteamAPI_SteamUser_v023();

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamNetworking_v006")]
        internal static extern IntPtr SteamAPI_SteamNetworking_v006();

        internal static IntPtr ModuleHandle;
        internal static string ModulePath;
        internal static bool LoadedByUs;

        internal static void ResolveModule()
        {
            IntPtr h = GetModuleHandle("steam_api64.dll");
            Log("steam_module_lookup name=steam_api64.dll hmod=0x" + h.ToString("X"));
            if (h == IntPtr.Zero)
            {
                h = GetModuleHandle("steam_api64");
                Log("steam_module_lookup name=steam_api64 hmod=0x" + h.ToString("X"));
            }

            if (h != IntPtr.Zero)
            {
                ModuleHandle = h;
                ModulePath = PathOf(h);
            }
            else
            {
                string path = FindLoadedModulePath();
                if (!string.IsNullOrEmpty(path))
                {
                    try
                    {
                        IntPtr lh = System.Runtime.InteropServices.NativeLibrary.Load(path);
                        if (lh != IntPtr.Zero)
                        {
                            ModuleHandle = lh;
                            ModulePath = path;
                            LoadedByUs = true;
                        }
                    }
                    catch { }
                }
            }

            Log("steam_module name=steam_api64 path=" + (ModulePath ?? "-") +
                " hmod=0x" + ModuleHandle.ToString("X") + " loaded=" + LoadedByUs);
        }

        private static string PathOf(IntPtr h)
        {
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                uint n = GetModuleFileName(h, sb, (uint)sb.Capacity);
                if (n == 0 || n >= sb.Capacity) return null;
                return sb.ToString();
            }
            catch { return null; }
        }

        private static string FindLoadedModulePath()
        {
            var candidates = new System.Collections.Generic.List<string>();
            try
            {
                string hit = null;
                foreach (System.Diagnostics.ProcessModule m in System.Diagnostics.Process.GetCurrentProcess().Modules)
                {
                    string f = m.FileName;
                    if (string.IsNullOrEmpty(f)) continue;
                    string name = Path.GetFileName(f);
                    if (name.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0) candidates.Add(name);
                    if (hit == null && name.EndsWith("steam_api64.dll", StringComparison.OrdinalIgnoreCase)) hit = f;
                }
                Log("steam_module_candidates=" + (candidates.Count == 0 ? "none" : string.Join(",", candidates)));
                return hit;
            }
            catch (Exception e)
            {
                Log("modules_enum_fail err=" + e.GetType().Name + ": " + e.Message +
                    " candidates=" + (candidates.Count == 0 ? "none" : string.Join(",", candidates)));
            }
            return null;
        }

        /// <summary>T-196: raw P2P read with a native buffer (Il2Cpp byte[] marshal does not copy back).</summary>
        internal static IntPtr NetIface()
        {
            try { return SteamAPI_SteamNetworking_v006(); } catch { return IntPtr.Zero; }
        }

        /// <summary>T-196: returns false when no packet; copies payload into a managed array via Marshal.</summary>
        internal static bool RawReadP2P(IntPtr net, out byte[] data, out int length, out ulong remote)
        {
            data = null;
            length = 0;
            remote = 0;
            if (net == IntPtr.Zero) return false;
            try
            {
                if (!IsP2PPacketAvailable(net, out uint size, 0)) return false;
                if (size > 1048576u + 4096u) return false;

                IntPtr buf = Marshal.AllocHGlobal((int)Math.Max(size, 1u));
                try
                {
                    if (!ReadP2PPacket(net, buf, size, out uint got, out ulong r, 0)) return false;
                    if (got > size) got = size;
                    byte[] outBuf = new byte[(int)got];
                    if (got > 0) Marshal.Copy(buf, outBuf, 0, (int)got);
                    data = outBuf;
                    length = (int)got;
                    remote = r;
                    return true;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { return false; }
        }

        /// <summary>T-196b: raw P2P send — managed byte[] into a native buffer (Il2Cpp wrapper sends zeros).</summary>
        internal static bool RawSendP2P(IntPtr net, ulong remote, byte[] data, int sendType, int channel)
        {
            if (net == IntPtr.Zero || remote == 0) return false;
            int len = data == null ? 0 : data.Length;
            IntPtr ptr = IntPtr.Zero;
            try
            {
                ptr = Marshal.AllocHGlobal(Math.Max(len, 1));
                if (len > 0) Marshal.Copy(data, 0, ptr, len);
                return SendP2PPacket(net, remote, ptr, (uint)len, sendType, channel);
            }
            catch { return false; }
            finally { if (ptr != IntPtr.Zero) Marshal.FreeHGlobal(ptr); }
        }

        internal static bool TryAcquireIfaces(out IntPtr mm, out IntPtr user, out IntPtr net, out string err)        {
            mm = IntPtr.Zero;
            user = IntPtr.Zero;
            net = IntPtr.Zero;
            err = null;
            try
            {
                mm = SteamAPI_SteamMatchmaking_v009();
                user = SteamAPI_SteamUser_v023();
                net = SteamAPI_SteamNetworking_v006();
            }
            catch (Exception e)
            {
                err = e.GetType().Name + ": " + e.Message;
                return false;
            }
            return mm != IntPtr.Zero && user != IntPtr.Zero;
        }

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_CreateLobby")]
        internal static extern ulong CreateLobby(IntPtr self, int eLobbyType, int cMaxMembers);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_LeaveLobby")]
        internal static extern void LeaveLobby(IntPtr self, ulong steamIdLobby);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_JoinLobby")]
        internal static extern ulong JoinLobby(IntPtr self, ulong steamIdLobby);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_GetLobbyData")]
        internal static extern IntPtr GetLobbyData(IntPtr self, ulong steamIdLobby,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string key);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_GetLobbyOwner")]
        internal static extern ulong GetLobbyOwner(IntPtr self, ulong steamIdLobby);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_SetLobbyData")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SetLobbyData(IntPtr self, ulong steamIdLobby,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_GetNumLobbyMembers")]
        internal static extern int GetNumLobbyMembers(IntPtr self, ulong steamIdLobby);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamUser_GetSteamID")]
        internal static extern ulong GetSteamID(IntPtr self);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool AcceptP2PSessionWithUser(IntPtr self, ulong steamIdRemote);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworking_AllowP2PPacketRelay")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool AllowP2PPacketRelay(IntPtr self, [MarshalAs(UnmanagedType.I1)] bool allow);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworking_IsP2PPacketAvailable")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool IsP2PPacketAvailable(IntPtr self, out uint msgSize, int channel);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworking_ReadP2PPacket")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool ReadP2PPacket(IntPtr self, IntPtr dest, uint destSize,
            out uint msgSize, out ulong remote, int channel);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworking_SendP2PPacket")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SendP2PPacket(IntPtr self, ulong remote, IntPtr data, uint size,
            int sendType, int channel);

    }

    /// <summary>Minimal CCallbackBase (x64) for LobbyCreated_t.</summary>
    internal sealed class SteamCallResult : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void RunResultFn(IntPtr self, IntPtr pvParam, byte ioFailure, ulong apiCall);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void RunVoidFn(IntPtr self, IntPtr pvParam);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int GetSizeFn(IntPtr self);

        private static RunVoidFn _runVoidKeep;
        private static RunResultFn _runResultKeep;
        private static GetSizeFn _getSizeKeep;

        private IntPtr _self;
        private IntPtr _vtable;
        private readonly int _sizeBytes;
        private bool _disposed;

        public volatile bool Fired;
        public int Result = -1;
        public ulong LobbyId;

        public SteamCallResult(int callbackId, int sizeBytes)
        {
            _sizeBytes = sizeBytes;
            _runVoidKeep = RunVoidImpl;
            _runResultKeep = RunResultImpl;
            _getSizeKeep = GetSizeImpl;
            _vtable = Marshal.AllocHGlobal(IntPtr.Size * 3);
            Marshal.WriteIntPtr(_vtable, 0, Marshal.GetFunctionPointerForDelegate(_runVoidKeep));
            Marshal.WriteIntPtr(_vtable, IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_runResultKeep));
            Marshal.WriteIntPtr(_vtable, IntPtr.Size * 2, Marshal.GetFunctionPointerForDelegate(_getSizeKeep));

            _self = Marshal.AllocHGlobal(16);
            Marshal.WriteIntPtr(_self, 0, _vtable);
            Marshal.WriteByte(_self, 8, 0);
            Marshal.WriteInt32(_self, 12, callbackId);
            Current = this;
        }

        private static SteamCallResult Current;


        private static void RunVoidImpl(IntPtr self, IntPtr pvParam)
        {
            SteamCallResult cb = Current;
            if (cb == null || pvParam == IntPtr.Zero) return;
            cb.Result = Marshal.ReadInt32(pvParam, 0);
            cb.LobbyId = (ulong)Marshal.ReadInt64(pvParam, 8);
            cb.Fired = true;
        }

        private static void RunResultImpl(IntPtr self, IntPtr pvParam, byte ioFailure, ulong apiCall)
        {
            SteamCallResult cb = Current;
            if (cb == null || pvParam == IntPtr.Zero) return;
            cb.Result = ioFailure != 0 ? -100 : Marshal.ReadInt32(pvParam, 0);
            cb.LobbyId = (ulong)Marshal.ReadInt64(pvParam, 8);
            cb.Fired = true;
        }

        private static int GetSizeImpl(IntPtr self)
        {
            return Current != null ? Current._sizeBytes : 16;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Current == this) Current = null;
            if (_self != IntPtr.Zero) { Marshal.FreeHGlobal(_self); _self = IntPtr.Zero; }
            if (_vtable != IntPtr.Zero) { Marshal.FreeHGlobal(_vtable); _vtable = IntPtr.Zero; }
        }
    }
}
