using System;
using System.Reflection;
using HarmonyLib;

namespace RoomPreview
{
    /// <summary>SP9-d17: graffiti/applier/gif throttles while a guest session is live.</summary>
    internal static class GraffitiGate
    {
        private static bool _installed;
        private static int _tries;
        private static DateTime _nextTry = DateTime.MinValue;

        private static int _skipApplier;
        private static int _limitRt;
        private static int _totalRt;
        private static int _skipGif;
        private static int _frame = -1;
        private static int _frameN;
        private static DateTime _rtLogAt = DateTime.MinValue;

        private static Type _gifResultType;
        private static MethodInfo _fromResult;

        public static void Ensure()
        {
            if (_installed || _tries >= 10 || DateTime.UtcNow < _nextTry) return;
            _nextTry = DateTime.UtcNow.AddSeconds(3);
            _tries++;
            var harmony = new HarmonyLib.Harmony("RoomPreview.graffiti");
            int ok = 0;

            try
            {
                Type t = GameBridge.T("RoomItemObjectGraffityApplier");
                MethodInfo m = t == null ? null : t.GetMethod("Start",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (m != null && PatchGate.IsAsync(m)) { GameBridge.Log("graffiti_patch applier=skip reason=async"); }
                else if (m != null)
                {
                    var pre = typeof(GraffitiGate).GetMethod(nameof(PrefixApplierStart),
                        BindingFlags.Static | BindingFlags.NonPublic);
                    harmony.Patch(m, prefix: new HarmonyMethod(pre));
                    ok++;
                    GameBridge.Log("graffiti_patch applier=ok target=" + t.Name + ".Start");
                }
                else
                {
                    GameBridge.Log("graffiti_patch applier=fail t=" + (t == null ? "null" : t.Name));
                }
            }
            catch (Exception e)
            {
                GameBridge.Log("graffiti_patch applier=err " + e.GetType().Name);
            }

            try
            {
                Type t = GameBridge.T("RoomItemGraffitiRenderTextureManager");
                MethodInfo m = t == null ? null : t.GetMethod("CreateOrResizeCanvasRT",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (m != null && PatchGate.IsAsync(m)) { GameBridge.Log("graffiti_patch rt=skip reason=async"); }
                else if (m != null)
                {
                    var pre = typeof(GraffitiGate).GetMethod(nameof(PrefixCreateRt),
                        BindingFlags.Static | BindingFlags.NonPublic);
                    harmony.Patch(m, prefix: new HarmonyMethod(pre));
                    ok++;
                    GameBridge.Log("graffiti_patch rt=ok target=" + t.Name + ".CreateOrResizeCanvasRT");
                }
                else
                {
                    GameBridge.Log("graffiti_patch rt=fail t=" + (t == null ? "null" : t.Name));
                }
            }
            catch (Exception e)
            {
                GameBridge.Log("graffiti_patch rt=err " + e.GetType().Name);
            }

            try
            {
                Type t = GameBridge.T("StickerGifFileFacade");
                MethodInfo m = t == null ? null : t.GetMethod("LoadGifDataAsync",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (m != null && PatchGate.IsAsync(m)) { GameBridge.Log("graffiti_patch gif=skip reason=async"); }
                else if (m != null)
                {
                    var pre = typeof(GraffitiGate).GetMethod(nameof(PrefixLoadGif),
                        BindingFlags.Static | BindingFlags.NonPublic);
                    harmony.Patch(m, prefix: new HarmonyMethod(pre));
                    ok++;
                    GameBridge.Log("graffiti_patch gif=ok target=" + t.Name + ".LoadGifDataAsync");
                }
                else
                {
                    GameBridge.Log("graffiti_patch gif=fail t=" + (t == null ? "null" : t.Name));
                }
            }
            catch (Exception e)
            {
                GameBridge.Log("graffiti_patch gif=err " + e.GetType().Name);
            }

            _installed = ok > 0;
            GameBridge.Log("graffiti_patch installed=" + (_installed ? 1 : 0) +
                " ok=" + ok + "/3 tries=" + _tries);
        }

        /// <summary>P0-a: skip graffiti applier Start while the guest session is unstable.</summary>
        private static bool PrefixApplierStart()
        {
            try
            {
                if (!GuestSession.Guest || GuestSession.Stable) return true;
                _skipApplier++;
                if (_skipApplier % 20 == 1)
                    GameBridge.Log("graffiti_skip reason=guest n=" + _skipApplier);
                return false;
            }
            catch { return true; }
        }

        /// <summary>P0-b: at most 2 RT creates per frame inside a guest session.</summary>
        private static bool PrefixCreateRt()
        {
            try
            {
                if (!GuestSession.Guest) return true;
                if (GuestSession.RtOpen) return true;
                int f = UnityEngine.Time.frameCount;
                if (f != _frame) { _frame = f; _frameN = 0; }
                _frameN++;
                _totalRt++;
                if (_frameN > 2)
                {
                    _limitRt++;
                    if (DateTime.UtcNow >= _rtLogAt)
                    {
                        _rtLogAt = DateTime.UtcNow.AddSeconds(5);
                        GameBridge.Log("graffiti_rt limit n=" + _limitRt + " total=" + _totalRt +
                            " frame=" + f + " used=" + _frameN);
                    }
                    return false;
                }
                if (_totalRt % 50 == 0)
                    GameBridge.Log("graffiti_rt total=" + _totalRt + " frame=" + f);
                return true;
            }
            catch { return true; }
        }

        /// <summary>P0-c: gif loads short-circuit to a completed UniTask while the room is unstable.</summary>
        private static bool PrefixLoadGif(ref object __result)
        {
            try
            {
                if (!GuestSession.Guest || GuestSession.GifOpen) return true;
                _skipGif++;
                if (_skipGif % 20 == 1)
                    GameBridge.Log("gif_skip reason=guest n=" + _skipGif);
                object done = MakeGifDone();
                if (done == null)
                {
                    GameBridge.Log("gif_skip result=fallback n=" + _skipGif);
                    return true;
                }
                __result = done;
                return false;
            }
            catch { return true; }
        }

        private static object MakeGifDone()
        {
            try
            {
                if (_fromResult == null)
                {
                    Type runner = GameBridge.T("UniTask");
                    if (runner == null)
                    {
                        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                        {
                            Type t0 = null;
                            try { t0 = asm.GetType("Cysharp.Threading.Tasks.UniTask", false); } catch { }
                            if (t0 != null) { runner = t0; break; }
                        }
                    }
                    if (runner == null) return null;
                    foreach (MethodInfo m in runner.GetMethods(
                                 BindingFlags.Public | BindingFlags.Static))
                    {
                        if (m.Name != "FromResult") continue;
                        if (!m.IsGenericMethodDefinition) continue;
                        if (m.GetGenericArguments().Length != 1) continue;
                        if (m.GetParameters().Length != 1) continue;
                        _fromResult = m;
                        break;
                    }
                }
                if (_fromResult == null) return null;
                if (_gifResultType == null) _gifResultType = GameBridge.T("StickerGifDataLoadResult");
                if (_gifResultType == null) return null;
                object val = Activator.CreateInstance(_gifResultType);
                return _fromResult.MakeGenericMethod(_gifResultType).Invoke(null, new[] { val });
            }
            catch { return null; }
        }
    }
}
