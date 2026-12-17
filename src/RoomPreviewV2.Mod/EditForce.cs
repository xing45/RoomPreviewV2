using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace RoomPreview
{
    /// <summary>SP9-d22: Ctrl+Shift+F8 probe + multi-path forced edit open (read-only, no save writes).</summary>
    internal static class EditForce
    {
        private static bool _active;
        private static int _stage;          // 0=probe/done, 1=A, 2=B, 3=C, 4=D
        private static DateTime _stageAt = DateTime.MinValue;
        private static string _stageVia;
        private static bool _uiClosed;
        private static DateTime _rawUntil = DateTime.MinValue;
        private static bool _loaderFieldMissing;
        private static bool _rawActivated;
        private static int _skippedDev;
        private static int _actTries;
        private static string _lastLabel;
        private static DateTime _uiWaitUntil = DateTime.MinValue;
        private static string _uiWaitVia;
        private static bool _uiTriedClick;
        private static DateTime _actAt = DateTime.MinValue;
        private static DateTime _tickAt = DateTime.MinValue;

        private static bool _allowRaw;

        public static void Run()
        {
            Run(false);
        }

        public static void Run(bool allowRaw)
        {
            try
            {
                bool inRoom = GameBridge.IsActiveScene("S_RoomScene");
                bool edit = GameBridge.IsEditSceneLoaded();
                if (!inRoom || edit)
                {
                    GameBridge.Log("edit_force skip in_room=" + (inRoom ? 1 : 0) +
                        " edit=" + (edit ? 1 : 0));
                    return;
                }
                _allowRaw = allowRaw;
                // d26b: per-run state reset (a second F8 must replay the full chain)
                _uiClosed = false;
                _rawActivated = false;
                _rawUntil = DateTime.MinValue;
                _actTries = 0;
                _actAt = DateTime.MinValue;
                _loaderFieldMissing = false;
                _skippedDev = 0;
                ProbeUe();
                Probe();
                _active = true;
                _stage = 1;
                _stageVia = "button";
                _stageAt = DateTime.UtcNow.AddSeconds(1.0);
                GameBridge.Log("edit_force begin stage=A");
            }
            catch (Exception e)
            {
                GameBridge.Log("edit_force fail reason=" + e.GetType().Name);
            }
        }

        // d307: session-exit reset - no forced-edit state may survive into the next session.
        public static void ResetForce(string why)
        {
            try
            {
                bool was = _active;
                _active = false;
                _stage = 0;
                _stageVia = null;
                _uiWaitUntil = DateTime.MinValue;
                _uiWaitVia = null;
                _uiTriedClick = false;
                _uiClosed = false;
                _rawActivated = false;
                _rawUntil = DateTime.MinValue;
                _actTries = 0;
                _actAt = DateTime.MinValue;
                _stageAt = DateTime.MinValue;
                _tickAt = DateTime.MinValue;
                _lastLabel = null;
                _loaderFieldMissing = false;
                _skippedDev = 0;
                _allowRaw = false;
                if (was) GameBridge.Log("edit_force reset why=" + (why ?? "-"));
            }
            catch { }
        }

        /// <summary>SP9-d23: success needs IsEditSceneLoaded AND a loaded S_RoomEditScene.</summary>
        private static bool IsEditReady()
        {
            try
            {
                if (!GameBridge.IsEditSceneLoaded()) return false;
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneByName("S_RoomEditScene");
                return sc.IsValid() && sc.isLoaded;
            }
            catch { return false; }
        }

        private static bool RawTakeover()
        {
            try
            {
                var an = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                if (!an.IsValid()) return false;
                return an.name == "S_RoomEditScene";
            }
            catch { return false; }
        }

        /// <summary>SP9-d28: game edit state = scene loaded, edit active, or P20 edit progress.</summary>
        private static bool IsEditSuccess()
        {
            try { if (GameBridge.IsEditSceneLoaded()) return true; } catch { }
            try
            {
                bool? v = GameBridge.ReadIsRoomEditSceneActive();
                if (v.HasValue && v.Value) return true;
            }
            catch { }
            try { if (P20.EditUiSeen) return true; } catch { }
            return false;
        }

        private static int CountEditScenes()
        {
            int n = 0;
            try
            {
                int c = UnityEngine.SceneManagement.SceneManager.sceneCount;
                for (int i = 0; i < c; i++)
                {
                    var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                    if (!sc.IsValid() || !sc.isLoaded) continue;
                    if (sc.name == "S_RoomEditScene") n++;
                }
            }
            catch { }
            return n;
        }

        public static void Tick()
        {
            if (!_active) return;
            try
            {
                var now = DateTime.UtcNow;
                if (now < _tickAt) return;
                _tickAt = now.AddMilliseconds(100);
                bool edit = IsEditSuccess();
                if (edit)
                {
                    if (_stageVia == "raw_scene" && !RawTakeover())
                    {
                        GameBridge.Log("raw_no_takeover=1");
                        if (now >= _rawUntil)
                        {
                            _active = false;
                            GameBridge.Log("edit_force fail reason=raw_no_takeover");
                        }
                        return;
                    }
                    _active = false;
                    if (_stageVia == "bypath")
                        GameBridge.Log("edit_ok via=bypath label=" + (_lastLabel ?? "-"));
                    if (_stageVia == "button" || _stageVia == "button_force" ||
                        _stageVia == "execute" || _stageVia == "eventtrigger")
                        GameBridge.Log("edit_ok via=button label=" + (_lastLabel ?? "-"));
                    if (_uiWaitUntil != DateTime.MinValue)
                        GameBridge.Log("ui_click path=- via=" + (_stageVia ?? "-") + " eff_late=1");
                    _uiWaitUntil = DateTime.MinValue;
                    if (_stageVia == "execute")
                        GameBridge.Log("edit_ok via=execute label=" + (_lastLabel ?? "-"));
                    if (_stageVia == "eventtrigger")
                        GameBridge.Log("edit_ok via=eventtrigger label=" + (_lastLabel ?? "-"));
                    GameBridge.Log("edit_ok via=" + (_stageVia ?? "-") + " label=" +
                        (_lastLabel ?? "-"));
                    if (_stageVia == "raw_scene")
                        GameBridge.Log("edit_force ok via=raw_scene");
                    GameBridge.Log("edit_force_ok via=" + (_stageVia ?? "-") +
                        " waited=" + _stage);
                    int extra = CountEditScenes();
                    if (extra > 1)
                    {
                        var keep = UnityEngine.SceneManagement.SceneManager.GetSceneByName("S_RoomEditScene");
                        int c = UnityEngine.SceneManagement.SceneManager.sceneCount;
                        for (int i = 0; i < c; i++)
                        {
                            var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                            if (!sc.IsValid() || !sc.isLoaded) continue;
                            if (sc.name != "S_RoomEditScene") continue;
                            if (keep.IsValid() && sc.handle == keep.handle) continue;
                            GameBridge.Log("edit_scene_extra=" + sc.handle);
                        }
                    }
                    return;
                }
                if (now < _stageAt) return;

                bool pushed = false;
                string via = _stageVia;
                switch (_stage)
                {
                    case 1:
                        if (_uiWaitUntil != DateTime.MinValue)
                        {
                            if (now >= _uiWaitUntil)
                            {
                                _uiWaitUntil = DateTime.MinValue;
                                GameBridge.Log("ui_wait ok=0 waited=3");
                                via = _uiWaitVia ?? "button";
                                _stageVia = via;
                                _stage = 2;
                                _stageAt = now.AddSeconds(1.0);
                            }
                            return;   // success is decided by the top-of-tick check
                        }
                        via = "consumer";
                        bool pusherOk = false;
                        string pvia = null, pdetail = null;
                        string uvia = null;
                        string ulabel = null;
                        object pusher = null;
                        try { pusher = GameBridge.ResolveMoveEditPusher(out pvia); } catch { }
                        if (pusher != null)
                        {
                            try { pusherOk = GameBridge.PushMoveEditOnce(pusher, out pdetail); }
                            catch { }
                        }
                        bool pEff = IsEditSuccess();
                        GameBridge.Log("edit_auto via=legacy pvia=" + (pvia ?? "-") + " ok=" +
                            (pusherOk ? 1 : 0) + " eff=" + (pEff ? 1 : 0) + " detail=" +
                            (pdetail ?? "-"));
                        if (pEff)
                        {
                            GameBridge.Log("edit_auto ok=1 via=legacy pvia=" + (pvia ?? "-") +
                                " detail=" + (pdetail ?? "-"));
                            pushed = true;
                        }
                        else
                        {
                            if (pusherOk) _uiTriedClick = true;
                            via = "bypath";
                            bool bpOk = false;
                            string bpPath = null;
                            try { bpOk = GameBridge.ClickEditByPath(true, out bpPath); } catch { }
                            bool bpEff = IsEditSuccess();
                            GameBridge.Log("ui_click path=" + (bpPath ?? "-") + " via=bypath ok=" +
                                (bpOk ? 1 : 0) + " eff=" + (bpEff ? 1 : 0));
                            if (bpEff)
                            {
                                pushed = true;
                            }
                            else
                            {
                            if (bpOk) _uiTriedClick = true;
                            via = "button";
                            pushed = UiClick(null, out uvia, out ulabel);
                            if (pushed && !string.IsNullOrEmpty(uvia)) via = uvia;
                            if (!string.IsNullOrEmpty(ulabel)) _lastLabel = ulabel;
                            if (!pushed)
                            {
                                bool treeOk = UiTreeTry(out string tvia);
                                if (treeOk)
                                {
                                    pushed = true;
                                    via = tvia ?? "button";
                                }
                            }
                            }
                        }
                        if (!pushed && _uiTriedClick)
                        {
                            _uiWaitUntil = now.AddSeconds(3.0);
                            _uiWaitVia = uvia ?? "button";
                            _stageVia = _uiWaitVia;
                            GameBridge.Log("ui_wait start waited=0");
                            return;
                        }
                        break;
                    case 2:
                        via = "consumer_di";
                        pushed = TryConsumerDi();
                        break;
                    case 3:
                        if (!_allowRaw)
                        {
                            _active = false;
                            GameBridge.Log("loader_skipped=1 reason=auto");
                            GameBridge.Log("edit_force fail reason=soft");
                            return;
                        }
                        via = "loader";
                        pushed = TryLoader();
                        break;
                    case 4:
                        if (!_allowRaw)
                        {
                            _active = false;
                            GameBridge.Log("raw_skipped=1 reason=auto");
                            GameBridge.Log("edit_force fail reason=soft");
                            return;
                        }
                        via = "raw_scene";
                        pushed = TryRawScene();
                        _rawUntil = now.AddSeconds(5.0);
                        break;
                    case 5:
                        {
                            var sc5 = UnityEngine.SceneManagement.SceneManager
                                .GetSceneByName("S_RoomEditScene");
                            bool scOk5 = false;
                            try { scOk5 = sc5.IsValid() && sc5.isLoaded; } catch { }
                            if (!scOk5)
                            {
                                if (now >= _rawUntil)
                                {
                                    _active = false;
                                    GameBridge.Log("edit_scene_active ok=0 reason=no_scene");
                                    GameBridge.Log("edit_force fail reason=raw_timeout");
                                }
                                return;
                            }
                            if (_rawActivated) return;
                            if (_actTries == 0)
                            {
                                string an0 = "-";
                                try { an0 = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name; } catch { }
                                GameBridge.Log("room_active=" + an0);
                            }
                            if (now < _actAt) return;
                            _actAt = now.AddMilliseconds(200);
                            _actTries++;
                            string an = "-";
                            try
                            {
                                UnityEngine.SceneManagement.SceneManager.SetActiveScene(sc5);
                                an = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                            }
                            catch { }
                            if (an == "S_RoomEditScene")
                            {
                                _rawActivated = true;
                                GameBridge.Log("edit_scene_active ok=1 handle=" + sc5.handle +
                                    " tries=" + _actTries);
                                try
                                {
                                    int c = UnityEngine.SceneManagement.SceneManager.sceneCount;
                                    for (int i = 0; i < c; i++)
                                    {
                                        var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                                        if (!sc.IsValid() || !sc.isLoaded) continue;
                                        if (sc.name != "S_RoomEditScene") continue;
                                        if (sc.handle == sc5.handle) continue;
                                        GameBridge.Log("edit_scene_extra=" + sc.handle);
                                    }
                                }
                                catch { }
                                return;
                            }
                            if (_actTries >= 25)
                            {
                                _rawActivated = true;
                                _active = false;
                                GameBridge.Log("edit_scene_active ok=0 handle=" + sc5.handle +
                                    " tries=" + _actTries);
                                GameBridge.Log("edit_force fail reason=game_owns");
                            }
                            return;
                        }
                    default:
                        _active = false;
                        GameBridge.Log("edit_force fail reason=exhausted");
                        return;
                }
                if (pushed && (via == "button" || via == "button_force") &&
                    !IsEditReady())
                {
                    GameBridge.Log("edit_force via=" + via + " ok=1 ui_only=1");
                    bool loadedNow = false;
                    try { loadedNow = GameBridge.IsEditSceneLoaded(); } catch { }
                    if (loadedNow)
                    {
                        GameBridge.Log("edit_ui_close skip=loaded");
                    }
                    else if (!_uiClosed)
                    {
                        _uiClosed = true;
                        try { GameBridge.PushCloseRequest(out _, out _); } catch { }
                        GameBridge.Log("edit_ui_close=1");
                    }
                    _stageVia = via;
                    _stage++;
                    _stageAt = now.AddSeconds(1.0);
                    return;
                }
                GameBridge.Log("edit_force via=" + via + " ok=" + (pushed ? 1 : 0) +
                    " waited=" + _stage);
                _stageVia = via;
                _stage++;
                _stageAt = now.AddSeconds(1.0);
                if (_stage > 5)
                {
                    _active = false;
                    GameBridge.Log("edit_force fail reason=all");
                }
            }
            catch (Exception e)
            {
                _active = false;
                GameBridge.Log("edit_force fail reason=" + e.GetType().Name);
            }
        }

        // ---------------- probes ----------------

        private static void ProbeUe()
        {
            bool present = false;
            try
            {
                int c = UnityEngine.SceneManagement.SceneManager.sceneCount;
                for (int i = 0; i < c; i++)
                {
                    var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                    if (!sc.IsValid()) continue;
                    string n = sc.name ?? "";
                    if (n.IndexOf("UniverseLibCanvas", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        present = true;
                        break;
                    }
                }
            }
            catch { }
            if (!present)
            {
                try
                {
                    GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
                    for (int i = 0; all != null && i < all.Length; i++)
                    {
                        GameObject go = all[i];
                        if (go == null) continue;
                        string n = go.name ?? "";
                        if (n.IndexOf("UniverseLibCanvas", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            n.IndexOf("com.sinai.unityexplorer", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            present = true;
                            break;
                        }
                    }
                }
                catch { }
            }
            GameBridge.Log("ue_present=" + (present ? 1 : 0) +
                (present ? " hint=close_ue_before_probe" : ""));
        }

        private static void Probe()
        {
            try { SeqFields(); } catch (Exception e) { GameBridge.Log("seq_fields err=" + e.GetType().Name); }
            try
            {
                object seq = GameBridge.ResolveSceneSequence(out string via);
                GameBridge.Log("seq_probe ok=" + (seq != null ? 1 : 0) + " via=" + (via ?? "-"));
            }
            catch { }
            try { Candidates(); } catch (Exception e) { GameBridge.Log("edit_candidates err=" + e.GetType().Name); }
            try { Views(); } catch (Exception e) { GameBridge.Log("edit_views err=" + e.GetType().Name); }
            try { Loaders(); } catch (Exception e) { GameBridge.Log("edit_loaders err=" + e.GetType().Name); }
        }

        private static void SeqFields()
        {
            Type st = GameBridge.T("RoomSceneSequence");
            if (st == null) { GameBridge.Log("seq_fields n=0 type=missing"); return; }
            var list = new List<string>();
            try
            {
                FieldInfo[] fs = st.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                              BindingFlags.Instance);
                for (int i = 0; fs != null && i < fs.Length; i++)
                {
                    FieldInfo f = fs[i];
                    if (f == null || f.IsStatic) continue;
                    string tn = "";
                    try { tn = f.FieldType == null ? "?" : (f.FieldType.Name ?? "?"); } catch { }
                    string mark = (f.Name.IndexOf("Loader", StringComparison.Ordinal) >= 0 ||
                                   f.Name.IndexOf("Canvas", StringComparison.Ordinal) >= 0 ||
                                   f.Name.IndexOf("Sequence", StringComparison.Ordinal) >= 0 ||
                                   tn.IndexOf("Loader", StringComparison.Ordinal) >= 0 ||
                                   tn.IndexOf("Canvas", StringComparison.Ordinal) >= 0 ||
                                   tn.IndexOf("Sequence", StringComparison.Ordinal) >= 0) ? "*" : "";
                    list.Add(f.Name + ":" + tn + mark);
                }
            }
            catch { }
            GameBridge.Log("seq_fields n=" + list.Count + " " + string.Join(",", list.ToArray()));
        }

        private static readonly string[] LabelTypes =
            { "Text", "TMP_Text", "TextMeshProUGUI" };

        private static string FirstText(GameObject go, string typeName)
        {
            try
            {
                Type t = GameBridge.T(typeName);
                if (t == null) return null;
                var arr = go.GetComponentsInChildren(
                    Il2CppInterop.Runtime.Il2CppType.From(t), true);
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    var c = arr[i] as Component;
                    if (c == null) continue;
                    object tx = null;
                    try { tx = GameBridge.Prop(c, "text"); } catch { }
                    string sv = tx as string;
                    if (string.IsNullOrEmpty(sv)) continue;
                    sv = sv.Trim();
                    if (sv.Length == 0) continue;
                    return sv;
                }
            }
            catch { }
            return null;
        }

        private static string CleanLabel(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = s.Trim();
            try
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]*>", "").Trim();
            }
            catch { }
            return s;
        }

        private static string ReadLabel(GameObject go)
        {
            if (go == null) return null;
            for (int i = 0; i < LabelTypes.Length; i++)
            {
                string v = FirstText(go, LabelTypes[i]);
                if (string.IsNullOrEmpty(v)) continue;
                v = CleanLabel(v);
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return null;
        }

        private static string LabelComponentTypes(GameObject go)
        {
            var names = new List<string>();
            try
            {
                Type ct = typeof(UnityEngine.Component);
                var arr = go.GetComponentsInChildren(
                    Il2CppInterop.Runtime.Il2CppType.From(ct), true);
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    var c = arr[i] as Component;
                    if (c == null) continue;
                    string tn = "";
                    try { tn = c.GetType().Name ?? ""; } catch { }
                    if (tn.IndexOf("Text", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!names.Contains(tn)) names.Add(tn);
                }
            }
            catch { }
            return names.Count == 0 ? null : string.Join(",", names.ToArray());
        }

        private static bool IsEditKeyword(string hay)
        {
            return hay.Contains("roomedit") || hay.Contains("editbutton") ||
                   hay.Contains("edit") || hay.Contains("編集") ||
                   hay.Contains("カスタム") || hay.Contains("decorate") ||
                   hay.Contains("模様替え");
        }

        private static bool IsDevPath(string hay)
        {
            return hay.IndexOf("UniverseLibCanvas", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hay.IndexOf("MultiHairUI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hay.IndexOf("com.sinai.unityexplorer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hay.IndexOf("UnityExplorer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hay.IndexOf("RoomPreview", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsExcludedScene(string scn)
        {
            try
            {
                if (string.IsNullOrEmpty(scn)) return false;
                if (scn == "S_RoomEditScene") return true;
                if (scn == "UniverseLibCanvas") return true;
                if (scn.StartsWith("RoomPreview", StringComparison.Ordinal)) return true;
            }
            catch { }
            return false;
        }

        private static void Candidates()
        {
            Type bt = GameBridge.T("Button");
            if (bt == null) { GameBridge.Log("edit_candidates n=0 type=missing"); return; }
            var arr = Resources.FindObjectsOfTypeAll(
                Il2CppInterop.Runtime.Il2CppType.From(bt));
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            int all = 0, hits = 0, shown = 0, room = 0, labelPrinted = 0;
            var hitLines = new List<string>();
            for (int i = 0; arr != null && i < arr.Length; i++)
            {
                UnityEngine.Object o = null;
                try { o = arr[i]; } catch { continue; }
                if (o == null) continue;
                var comp = o as Component;
                var go = comp == null ? null : comp.gameObject;
                if (go == null) continue;
                string scn = "-";
                try
                {
                    var sc = go.scene;
                    if (sc.IsValid() && sc.isLoaded) scn = sc.name;
                }
                catch { }
                string nm0 = go.name ?? "";
                string path0 = PathOf(comp);
                if (IsDevPath(path0 + "|" + nm0))
                {
                    _skippedDev++;
                    continue;
                }
                if (IsExcludedScene(scn)) continue;
                all++;
                if (scn == "S_RoomScene") room++;
                int cnt;
                counts.TryGetValue(scn, out cnt);
                counts[scn] = cnt + 1;
                string nm = go.name ?? "";
                string path = PathOf(comp);
                string label = ReadLabel(go);
                bool printedTypes = false;
                if (label == null)
                {
                    string lt = LabelComponentTypes(go);
                    if (!string.IsNullOrEmpty(lt))
                    {
                        printedTypes = true;
                        GameBridge.Log("label_types=" + lt + " path=" + path);
                    }
                }
                string lbl = string.IsNullOrEmpty(label) ? "-" : label;
                string hay = (path + "|" + nm).ToLowerInvariant();
                string labelHay = string.IsNullOrEmpty(label) ? "" : label.ToLowerInvariant();
                bool hitLbl = IsEditKeyword(labelHay);
                bool hitAny = IsEditKeyword(hay) || hitLbl;
                bool roomish = scn == "S_RoomScene" ||
                               path.IndexOf("Room", StringComparison.OrdinalIgnoreCase) >= 0;
                if ((roomish || hitAny || printedTypes) && labelPrinted < 40)
                {
                    labelPrinted++;
                    GameBridge.Log("btn_label path=" + path + " label=" + lbl +
                        " active=" + (go.activeInHierarchy ? 1 : 0) + " scene=" + scn);
                }
                string line = path + "|" + lbl + "|" + (go.activeInHierarchy ? 1 : 0) +
                              "|scene=" + scn;
                if (shown < 40 && (shown < 20 || IsEditKeyword(hay)))
                {
                    shown++;
                    GameBridge.Log("btn_all " + line);
                }
                if (hitAny)
                {
                    hits++;
                    hitLines.Add(line);
                    GameBridge.Log("btn_hit " + line + (hitLbl ? " by=label" : " by=path"));
                    if (scn == "S_RoomScene") GameBridge.Log("edit_cand_hit " + line);
                }
            }
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> kv in counts) parts.Add(kv.Key + ":" + kv.Value);
            GameBridge.Log("btn_skip_dev n=" + _skippedDev);
            GameBridge.Log("buttons_room n=" + room);
            GameBridge.Log("buttons_all n=" + all + " scenes=" + string.Join(",", parts.ToArray()));
            GameBridge.Log("edit_candidates n=" + all + " hits=" + hits);
            for (int i = 0; i < hitLines.Count && i < 40; i++)
                GameBridge.Log("btn_hit2 " + hitLines[i]);
        }

        private static void Views()
        {
            int views = 0, viewsActive = 0, presenters = 0, presActive = 0, stale = 0;
            var lines = new List<string>();
            try
            {
                Type vt = GameBridge.T("RoomEditButtonObjectView");
                if (vt != null)
                {
                    var arr = Resources.FindObjectsOfTypeAll(
                        Il2CppInterop.Runtime.Il2CppType.From(vt));
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        UnityEngine.Object o = null;
                        try { o = arr[i]; } catch { continue; }
                        if (o == null) continue;
                        var comp = o as Component;
                        var go = comp == null ? null : comp.gameObject;
                        if (go == null) { stale++; continue; }
                        views++;
                        bool a = go.activeInHierarchy;
                        if (a) viewsActive++;
                        string chain = "";
                        try
                        {
                            Transform t = go == null ? null : go.transform;
                            int g = 0;
                            while (t != null && g++ < 16)
                            {
                                chain += (t.gameObject.activeSelf ? "1" : "0");
                                t = t.parent;
                            }
                        }
                        catch { }
                        bool btn = false;
                        try
                        {
                            if (comp != null)
                            {
                                object cbb = GameBridge.Prop(o, "_roomEditButton");
                                object b = cbb == null ? null : GameBridge.Prop(cbb, "_button");
                                btn = b != null;
                            }
                        }
                        catch { }
                        if (lines.Count < 30)
                            lines.Add("view name=" + (go == null ? "-" : go.name) +
                                      " path=" + PathOf(comp) + " a=" + (a ? 1 : 0) +
                                      " chain=" + chain + " button=" + (btn ? 1 : 0));
                    }
                }
                Type pt = GameBridge.T("RoomEditButtonObjectPresenter");
                if (pt != null)
                {
                    var arr = Resources.FindObjectsOfTypeAll(
                        Il2CppInterop.Runtime.Il2CppType.From(pt));
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        UnityEngine.Object o = null;
                        try { o = arr[i]; } catch { continue; }
                        if (o == null) continue;
                        presenters++;
                        var comp = o as Component;
                        if (comp != null && comp.gameObject != null && comp.gameObject.activeInHierarchy)
                            presActive++;
                    }
                }
            }
            catch { }
            GameBridge.Log("edit_views n=" + views + " active=" + viewsActive +
                " presenters=" + presenters + " pres_active=" + presActive +
                " stale_views=" + stale);
            for (int i = 0; i < lines.Count; i++) GameBridge.Log(lines[i]);
        }

        private static void Loaders()
        {
            Type it = GameBridge.T("IRoomEditSceneLoader");
            int n = 0;
            var lines = new List<string>();
            if (it != null)
            {
                try
                {
                    object di = GameBridge.Resolve(it);
                    if (di != null)
                    {
                        n++;
                        lines.Add("loader type=" + di.GetType().Name + "|via=di|scene=" +
                                  SceneOf(di));
                    }
                }
                catch { }
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] ts = null;
                    try { ts = a.GetTypes(); }
                    catch (ReflectionTypeLoadException ex) { ts = ex.Types; }
                    catch { continue; }
                    for (int i = 0; ts != null && i < ts.Length; i++)
                    {
                        Type t = ts[i];
                        if (t == null || t.IsInterface || t.IsAbstract) continue;
                        bool impl = false;
                        try { impl = it.IsAssignableFrom(t); } catch { }
                        if (!impl) continue;
                        try
                        {
                            var arr = Resources.FindObjectsOfTypeAll(
                                Il2CppInterop.Runtime.Il2CppType.From(t));
                            for (int k = 0; arr != null && k < arr.Length && k < 8; k++)
                            {
                                UnityEngine.Object o = null;
                                try { o = arr[k]; } catch { continue; }
                                if (o == null) continue;
                                n++;
                                lines.Add("loader type=" + t.Name + "|via=scan|scene=" +
                                          SceneOf(o));
                            }
                        }
                        catch { }
                    }
                }
            }
            GameBridge.Log("edit_loaders n=" + n);
            for (int i = 0; i < lines.Count && i < 20; i++) GameBridge.Log(lines[i]);
        }

        private static string SceneOf(object o)
        {
            try
            {
                var c = o as Component;
                var go = c == null ? null : c.gameObject;
                if (go != null)
                {
                    var sc = go.scene;
                    if (sc.IsValid() && sc.isLoaded) return sc.name;
                }
            }
            catch { }
            return "-";
        }

        private static string PathOf(Component c)
        {
            try
            {
                if (c == null) return "-";
                var parts = new List<string>();
                Transform t = c.transform;
                int g = 0;
                while (t != null && g++ < 16)
                {
                    parts.Insert(0, t.gameObject.name);
                    t = t.parent;
                }
                return string.Join("/", parts.ToArray());
            }
            catch { return "-"; }
        }

        // ---------------- force paths ----------------


        private static object EventSystemCurrent()
        {
            try
            {
                Type es = GameBridge.T("EventSystem");
                if (es == null) return null;
                PropertyInfo pi = es.GetProperty("current",
                    BindingFlags.Public | BindingFlags.Static);
                return pi == null ? null : pi.GetValue(null);
            }
            catch { return null; }
        }

        private static object NewPointerEventData(object eventSystem)
        {
            try
            {
                Type ped = GameBridge.T("PointerEventData");
                if (ped == null) return null;
                return Activator.CreateInstance(ped, new[] { eventSystem });
            }
            catch { return null; }
        }

        private static bool TryEventTrigger(GameObject go, object ped)
        {
            try
            {
                Type et = GameBridge.T("EventTrigger");
                if (et == null) return false;
                var c = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.From(et));
                if (c == null) return false;
                object del = GameBridge.Prop(c, "delegates");
                if (del == null) del = GameBridge.Prop(c, "m_Delegates");
                if (del == null) return false;
                var list = del as IList;
                int n = list == null ? -1 : list.Count;
                if (n < 0)
                {
                    try { n = Convert.ToInt32(GameBridge.Prop(del, "Count")); } catch { n = 0; }
                }
                for (int i = 0; i < n; i++)
                {
                    object e = list == null ? null : list[i];
                    if (e == null)
                    {
                        try
                        {
                            MethodInfo gi = del.GetType().GetMethod("get_Item");
                            if (gi != null) e = gi.Invoke(del, new object[] { i });
                        }
                        catch { }
                    }
                    if (e == null) continue;
                    object idv = GameBridge.Prop(e, "eventID");
                    int id = -1;
                    try { id = Convert.ToInt32(idv); } catch { }
                    if (id != 4) continue;   // PointerClick
                    object cb = GameBridge.Prop(e, "callback");
                    if (cb == null) continue;
                    MethodInfo inv = cb.GetType().GetMethod("Invoke", Type.EmptyTypes);
                    if (inv == null) continue;
                    try { inv.Invoke(cb, null); return true; } catch { }
                }
            }
            catch { }
            return false;
        }

        private static bool TryExecutePointerClick(GameObject go, object ped)
        {
            try
            {
                Type ee = GameBridge.T("ExecuteEvents");
                Type handler = GameBridge.T("IPointerClickHandler");
                if (ee == null || handler == null) return false;
                MethodInfo ex = null;
                foreach (MethodInfo m in ee.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != "Execute" || !m.IsGenericMethodDefinition) continue;
                    if (m.GetGenericArguments().Length != 1) continue;
                    if (m.GetParameters().Length != 3) continue;
                    ex = m;
                    break;
                }
                if (ex == null) return false;
                PropertyInfo hp = ee.GetProperty("pointerClickHandler",
                    BindingFlags.Public | BindingFlags.Static);
                object fn = hp == null ? null : hp.GetValue(null);
                if (fn == null) return false;
                MethodInfo g = ex.MakeGenericMethod(handler);
                object r = g.Invoke(null, new[] { go, ped, fn });
                return r is bool b && b;
            }
            catch { return false; }
        }

        private static bool UiClick(string wantLabel, out string via, out string label)
        {
            via = null;
            label = null;
            _uiTriedClick = false;
            int scanned = 0, roomN = 0, hits = 0;
            var hitRows = new List<object[]>();
            var roomRows = new List<string>();
            var rootKeys = new List<string>();
            for (int ti = 0; ti < LabelTypes.Length; ti++)
            {
                Type t = GameBridge.T(LabelTypes[ti]);
                if (t == null) continue;
                var arr = Resources.FindObjectsOfTypeAll(
                    Il2CppInterop.Runtime.Il2CppType.From(t));
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    UnityEngine.Object o = null;
                    try { o = arr[i]; } catch { continue; }
                    if (o == null) continue;
                    var c = o as Component;
                    var go = c == null ? null : c.gameObject;
                    if (go == null) continue;
                    string scn = "-";
                    try
                    {
                        var sc = go.scene;
                        if (sc.IsValid() && sc.isLoaded) scn = sc.name;
                    }
                    catch { }
                    if (IsExcludedScene(scn)) continue;
                    string tx = null;
                    try { tx = GameBridge.Prop(o, "text") as string; } catch { }
                    tx = CleanLabel(tx);
                    if (string.IsNullOrEmpty(tx)) continue;
                    string path = PathOf(c);
                    if (IsDevPath(path + "|" + (go.name ?? ""))) continue;
                    scanned++;

                    // collect root hints (first 3 path segments + scene)
                    try
                    {
                        string[] seg = path.Split('/');
                        int take = Math.Min(3, seg.Length);
                        string root = string.Join("/", seg, 0, take) + "|" + scn;
                        if (!rootKeys.Contains(root)) rootKeys.Add(root);
                    }
                    catch { }

                    bool inRoomUi = path.IndexOf("SceneContext/CommonCanvas",
                                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    path.IndexOf("P_Room",
                                        StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!inRoomUi) continue;
                    roomN++;
                    string hay = tx.ToLowerInvariant();
                    if (roomRows.Count < 200)
                    {
                        roomRows.Add(path + "|" + tx + "|" + scn);
                    }
                    if (IsEditKeyword(hay))
                    {
                        hits++;
                        GameBridge.Log("label_hit path=" + path + " label=" + tx + " scene=" + scn);
                        if (hitRows.Count < 40) hitRows.Add(new object[] { c, tx, path });
                    }
                }
            }
            GameBridge.Log("label_scan n=" + scanned);
            GameBridge.Log("label_room n=" + roomN);
            if (roomN == 0)
            {
                GameBridge.Log("label_roots n=" + rootKeys.Count);
                for (int i = 0; i < rootKeys.Count && i < 20; i++)
                    GameBridge.Log("label_root " + rootKeys[i]);
                // legacy fallback output kept, but only when there is no room text at all
                GameBridge.Log("label_all n=" + roomRows.Count);
                for (int i = 0; i < roomRows.Count && i < 30; i++)
                    GameBridge.Log("label_all " + roomRows[i]);
                return false;
            }
            for (int i = 0; i < roomRows.Count; i++)
                GameBridge.Log("label_room_all " + roomRows[i]);
            if (hits == 0) return false;

            object es = EventSystemCurrent();
            object ped = es == null ? null : NewPointerEventData(es);
            int tries = 0;
            for (int hi = 0; hi < hitRows.Count; hi++)
            {
                var c = hitRows[hi][0] as Component;
                string tx = hitRows[hi][1] as string;
                if (c == null) continue;
                Transform tr = c.transform;
                for (int lv = 0; tr != null && lv < 6; lv++, tr = tr.parent)
                {
                    GameObject go = tr.gameObject;
                    if (go == null) continue;
                    tries++;
                    string p = PathOf(tr);
                    if (!go.activeInHierarchy)
                    {
                        try
                        {
                            Transform tp = go.transform;
                            int g = 0;
                            while (tp != null && g++ < 16)
                            {
                                var tg = tp.gameObject;
                                if (tg != null && !tg.activeSelf) tg.SetActive(true);
                                tp = tp.parent;
                            }
                        }
                        catch { }
                    }

                    Type bt = GameBridge.T("Button");
                    if (bt != null)
                    {
                        var bc = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.From(bt));
                        if (bc != null)
                        {
                            object oc = null;
                            try { oc = GameBridge.Prop(bc, "onClick"); } catch { }
                            if (oc != null)
                            {
                                MethodInfo inv = oc.GetType().GetMethod("Invoke", Type.EmptyTypes);
                                if (inv != null)
                                {
                                    bool ok = false;
                                    try { inv.Invoke(oc, null); ok = true; } catch { }
                                    if (ok) _uiTriedClick = true;
                                    bool eff = IsEditSuccess();
                                    GameBridge.Log("ui_click path=" + p + " via=button ok=" +
                                        (ok ? 1 : 0) + " eff=" + (eff ? 1 : 0));
                                    if (eff)
                                    {
                                        via = "button"; label = tx; _lastLabel = tx;
                                        return true;
                                    }
                                }
                            }
                        }
                    }

                    {
                        bool ok = TryEventTrigger(go, ped);
                        if (ok) _uiTriedClick = true;
                        bool eff = IsEditSuccess();
                        if (ok)
                            GameBridge.Log("ui_click path=" + p + " via=eventtrigger ok=1 eff=" +
                                (eff ? 1 : 0));
                        if (eff)
                        {
                            via = "eventtrigger"; label = tx; _lastLabel = tx;
                            return true;
                        }
                    }

                    if (ped != null)
                    {
                        bool ok = TryExecutePointerClick(go, ped);
                        if (ok) _uiTriedClick = true;
                        bool eff = IsEditSuccess();
                        GameBridge.Log("ui_click path=" + p + " via=execute ok=" +
                            (ok ? 1 : 0) + " eff=" + (eff ? 1 : 0));
                        if (eff)
                        {
                            via = "execute"; label = tx; _lastLabel = tx;
                            return true;
                        }
                    }
                    else
                    {
                        GameBridge.Log("ui_click path=" + p + " via=none ok=0 eff=0");
                    }
                }
            }
            GameBridge.Log("ui_click none=1 tries=" + tries);
            return false;
        }

        private static readonly string[] CompProbe =
            { "Button", "EventTrigger", "Graphic", "Image", "TMP_Text", "Text",
              "RawImage", "ScrollRect", "Mask", "RectMask2D" };

        private static string CompsOf(GameObject go)
        {
            var names = new List<string>();
            for (int i = 0; i < CompProbe.Length; i++)
            {
                try
                {
                    Type t = GameBridge.T(CompProbe[i]);
                    if (t == null) continue;
                    var c = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.From(t));
                    if (c != null) names.Add(CompProbe[i]);
                }
                catch { }
            }
            return names.Count == 0 ? "-" : string.Join(",", names.ToArray());
        }

        private static bool HasComp(GameObject go, string typeName)
        {
            try
            {
                Type t = GameBridge.T(typeName);
                if (t == null) return false;
                return go.GetComponent(Il2CppInterop.Runtime.Il2CppType.From(t)) != null;
            }
            catch { return false; }
        }

        private static GameObject FindUiRoot(out string chosen)
        {
            chosen = "none";
            GameObject common = null, byName = null, largest = null;
            string nameTag = null;
            int largestKids = -1;
            try
            {
                Type ct = GameBridge.T("Canvas");
                if (ct != null)
                {
                    var arr = Resources.FindObjectsOfTypeAll(
                        Il2CppInterop.Runtime.Il2CppType.From(ct));
                    var lines = new List<string>();
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        UnityEngine.Object o = null;
                        try { o = arr[i]; } catch { continue; }
                        if (o == null) continue;
                        var comp = o as Component;
                        var go = comp == null ? null : comp.gameObject;
                        if (go == null) continue;
                        string scn = "-";
                        try
                        {
                            var sc = go.scene;
                            if (sc.IsValid() && sc.isLoaded) scn = sc.name;
                        }
                        catch { }
                        string path = PathOf(go.transform);
                        if (IsDevPath(path + "|" + (go.name ?? ""))) continue;
                        if (lines.Count < 20)
                            lines.Add(path + "|" + scn + "|" + go.transform.childCount);
                        string nm = go.name ?? "";
                        if (path.IndexOf("SceneContext/CommonCanvas",
                                StringComparison.OrdinalIgnoreCase) >= 0 && common == null)
                            common = go;
                        if (byName == null)
                        {
                            if (nm.IndexOf("RoomUI", StringComparison.OrdinalIgnoreCase) >= 0)
                            { byName = go; nameTag = "RoomUI"; }
                            else if (nm.IndexOf("Room", StringComparison.OrdinalIgnoreCase) >= 0)
                            { byName = go; nameTag = "Room"; }
                            else if (nm.IndexOf("MainCanvas", StringComparison.OrdinalIgnoreCase) >= 0)
                            { byName = go; nameTag = "MainCanvas"; }
                        }
                        if (scn == "S_RoomScene" && go.transform.childCount > largestKids)
                        {
                            largestKids = go.transform.childCount;
                            largest = go;
                        }
                    }
                    GameBridge.Log("canvas_roots n=" + lines.Count);
                    for (int i = 0; i < lines.Count; i++)
                        GameBridge.Log("canvas_root " + lines[i]);
                }
            }
            catch { }

            GameObject root = null;
            if (common != null) { root = common; chosen = "commoncanvas"; }
            else if (byName != null) { root = byName; chosen = "name:" + (nameTag ?? "Room"); }
            else if (largest != null) { root = largest; chosen = "largest"; }
            GameBridge.Log("ui_root=" + (root == null ? "none" :
                (PathOf(root.transform) + "|" + chosen)));
            return root;
        }

        private static string ParentNames(Transform tr, int depth)
        {
            var parts = new List<string>();
            Transform t = tr == null ? null : tr.parent;
            int g = 0;
            while (t != null && g++ < depth)
            {
                parts.Add(t.gameObject.name);
                t = t.parent;
            }
            return parts.Count == 0 ? "-" : string.Join("/", parts.ToArray());
        }

        private static bool TryClickLevel(GameObject go, object ped, out string via, out bool anyOk)
        {
            via = null;
            anyOk = false;
            Type bt = GameBridge.T("Button");
            if (bt != null)
            {
                var bc = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.From(bt));
                if (bc != null)
                {
                    object oc = null;
                    try { oc = GameBridge.Prop(bc, "onClick"); } catch { }
                    if (oc != null)
                    {
                        MethodInfo inv = oc.GetType().GetMethod("Invoke", Type.EmptyTypes);
                        if (inv != null)
                        {
                            bool ok = false;
                            try { inv.Invoke(oc, null); ok = true; } catch { }
                            if (ok) anyOk = true;
                        }
                    }
                }
            }
            if (TryEventTrigger(go, ped)) { anyOk = true; via = "eventtrigger"; return true; }
            if (ped != null && TryExecutePointerClick(go, ped)) { anyOk = true; via = "execute"; return true; }
            return false;
        }

        private static bool UiTreeTry(out string outVia)
        {
            outVia = null;
            var hit = new List<Transform>();
            var clickable = new List<Transform>();
            int skip = 0, nodes = 0;
            GameObject root = FindUiRoot(out string uiChosen);
            if (root == null) { GameBridge.Log("ui_node_skip n=0 root=missing"); return false; }
            var stack = new List<Transform>();
            stack.Add(root.transform);
            while (stack.Count > 0 && nodes < 400)
            {
                Transform tr = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                if (tr == null) continue;
                GameObject go = tr.gameObject;
                if (go == null) continue;
                nodes++;
                string p = PathOf(tr);
                string nm = go.name ?? "";
                string comps = CompsOf(go);
                string scn = "-";
                try
                {
                    var sc = go.scene;
                    if (sc.IsValid() && sc.isLoaded) scn = sc.name;
                }
                catch { }
                bool interesting = nm.IndexOf("Room", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   p.IndexOf("Room", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   p.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Menu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Right", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Center", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Header", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Layout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Button", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Toggle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   nm.IndexOf("Object", StringComparison.OrdinalIgnoreCase) >= 0;
                if (interesting)
                {
                    GameBridge.Log("ui_node " + p + "|" + nm + "|" +
                        (go.activeInHierarchy ? 1 : 0) + "|comps=" + comps + "|scene=" + scn);
                }
                else skip++;

                bool isHit = nm.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             p.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             nm.IndexOf("Decorate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             p.IndexOf("Decorate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             nm.IndexOf("編集", StringComparison.Ordinal) >= 0 ||
                             nm.IndexOf("编辑", StringComparison.Ordinal) >= 0 ||
                             nm.IndexOf("カスタム", StringComparison.Ordinal) >= 0;
                if (isHit)
                {
                    GameBridge.Log("ui_hit path=" + p + " name=" + nm + " comps=" + comps +
                        " parent=" + ParentNames(tr, 3));
                    hit.Add(tr);
                }
                if (HasComp(go, "Button") || HasComp(go, "EventTrigger"))
                    clickable.Add(tr);

                if (tr.childCount > 0 && DepthOf(tr, root.transform) < 8)
                {
                    for (int i = tr.childCount - 1; i >= 0; i--)
                        stack.Add(tr.GetChild(i));
                }
            }
            GameBridge.Log("ui_node_skip n=" + skip);

            var order = new List<Transform>();
            if (hit.Count > 0)
            {
                hit.Sort((a, b) => PathOf(b).Length.CompareTo(PathOf(a).Length));
                order.AddRange(hit);
            }
            if (clickable.Count > 0)
            {
                GameBridge.Log("ui_clickable n=" + clickable.Count);
                for (int i = 0; i < clickable.Count && i < 60; i++)
                {
                    Transform tr = clickable[i];
                    GameBridge.Log("ui_clickable " + PathOf(tr) + "|" +
                        (tr == null ? "-" : tr.gameObject.name) + "|comps=" + CompsOf(tr.gameObject));
                }
                if (hit.Count == 0)
                {
                    clickable.Sort((a, b) => PathOf(b).Length.CompareTo(PathOf(a).Length));
                    order.AddRange(clickable);
                }
            }
            if (order.Count == 0) return false;

            object es = EventSystemCurrent();
            object ped = es == null ? null : NewPointerEventData(es);
            var done = new List<string>();
            int tried = 0;
            for (int i = 0; i < order.Count && tried < 60; i++)
            {
                Transform cand = order[i];
                if (cand == null) continue;
                Transform tr = cand;
                for (int lv = 0; tr != null && lv < 6; lv++, tr = tr.parent)
                {
                    GameObject go = tr.gameObject;
                    if (go == null) continue;
                    string p = PathOf(tr);
                    if (done.Contains(p)) continue;
                    done.Add(p);
                    tried++;
                    if (!go.activeInHierarchy)
                    {
                        try
                        {
                            Transform tp = go.transform;
                            int g = 0;
                            while (tp != null && g++ < 16)
                            {
                                var tg = tp.gameObject;
                                if (tg != null && !tg.activeSelf) tg.SetActive(true);
                                tp = tp.parent;
                            }
                        }
                        catch { }
                    }
                    string comps = CompsOf(go);
                    string cvia;
                    bool anyOk;
                    bool ok = TryClickLevel(go, ped, out cvia, out anyOk);
                    if (anyOk) _uiTriedClick = true;
                    bool eff = IsEditSuccess();
                    GameBridge.Log("ui_try path=" + p + " comps=" + comps + " via=" +
                        (cvia ?? "none") + " ok=" + (ok ? 1 : 0) + " eff=" + (eff ? 1 : 0));
                    if (eff)
                    {
                        outVia = cvia ?? "execute";
                        _lastLabel = "-";
                        return true;
                    }
                    if (tried >= 60) break;
                }
            }
            return false;
        }

        private static int DepthOf(Transform tr, Transform root)
        {
            int d = 0;
            Transform t = tr;
            while (t != null && t != root && d < 32) { d++; t = t.parent; }
            return d;
        }


        private static bool TryConsumerDi()
        {
            try
            {
                Type req = GameBridge.T("MoveRoomEditRequest");
                Type open = GameBridge.T("IRequestConsumer`1");
                if (req == null) return false;
                object consumer = null;
                if (open != null)
                {
                    try
                    {
                        Type ct = open.MakeGenericType(req);
                        consumer = GameBridge.Resolve(ct);
                    }
                    catch { }
                }
                if (consumer == null)
                {
                    try { consumer = GameBridge.Resolve(req); } catch { }
                }
                if (consumer == null) return false;
                object request = null;
                try { request = Activator.CreateInstance(req); } catch { }
                foreach (MethodInfo m in consumer.GetType().GetMethods(
                             BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "Consume" && m.Name != "Invoke" && m.Name != "Push") continue;
                    ParameterInfo[] ps = m.GetParameters();
                    try
                    {
                        if (ps.Length == 0) { m.Invoke(consumer, null); return true; }
                        if (ps.Length == 1 && request != null)
                        {
                            object a = request;
                            if (!ps[0].ParameterType.IsInstanceOfType(a))
                                a = GameBridge.TryCastTo(request, ps[0].ParameterType) ?? request;
                            m.Invoke(consumer, new[] { a });
                            return true;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        private static bool TryLoader()
        {
            try
            {
                Type it = GameBridge.T("IRoomEditSceneLoader");
                Type ucs = GameBridge.T("UniTaskCompletionSource");
                Type tSave = GameBridge.T("SaveRoomRequest");
                Type tPlace = GameBridge.T("PlaceRoomItemNotify");
                Type tDel = GameBridge.T("DeleteRoomItemNotify");
                if (it == null || ucs == null)
                {
                    GameBridge.Log("edit_force via=loader ok=0 err=type_missing");
                    return false;
                }

                object seq = GameBridge.ResolveSceneSequence(out string sv);
                if (seq == null)
                {
                    GameBridge.Log("loader_resolve decl=- name=- params=0 ok=0 err=seq_" + (sv ?? "-"));
                    GameBridge.Log("edit_force via=loader ok=0 err=seq_missing");
                    return false;
                }
                string lfield = null;
                object loaderRaw = null;
                try
                {
                    Type st = GameBridge.T("RoomSceneSequence");
                    if (st != null)
                    {
                        FieldInfo[] sfs = st.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                                       BindingFlags.Instance);
                        for (int i = 0; sfs != null && i < sfs.Length; i++)
                        {
                            FieldInfo f = sfs[i];
                            if (f == null || f.IsStatic) continue;
                            bool named = f.Name.IndexOf("RoomEditSceneLoader", StringComparison.Ordinal) >= 0;
                            string ftn = "";
                            try { ftn = f.FieldType == null ? "" : (f.FieldType.Name ?? ""); } catch { }
                            bool typed = ftn.IndexOf("RoomEditSceneLoader", StringComparison.Ordinal) >= 0;
                            if (!named && !typed) continue;
                            object v = null;
                            try { v = f.GetValue(seq); } catch { }
                            if (v == null) { try { v = GameBridge.Prop(seq, f.Name); } catch { } }
                            if (v == null) continue;
                            loaderRaw = v;
                            lfield = f.Name;
                            break;
                        }
                    }
                }
                catch { }
                if (loaderRaw == null)
                {
                    if (!_loaderFieldMissing)
                    {
                        _loaderFieldMissing = true;
                        GameBridge.Log("loader_resolve decl=- name=- params=0 ok=0 err=field_missing");
                        GameBridge.Log("edit_force via=loader ok=0 err=loader_field_missing");
                    }
                    return false;
                }
                Type lt = GameBridge.T("RoomEditSceneLoader");
                object loader = null;
                try { loader = lt == null ? loaderRaw : GameBridge.Retype(loaderRaw, lt); } catch { }
                if (loader == null)
                {
                    GameBridge.Log("loader_resolve decl=- name=- params=0 ok=0 err=retype");
                    GameBridge.Log("edit_force via=loader ok=0 err=loader_null");
                    return false;
                }
                GameBridge.Log("loader_field=" + lfield + " decl=" + loader.GetType().Name);

                MethodInfo m = null;
                string decl = "-";
                try { decl = loader.GetType().Name; } catch { }
                try
                {
                    var map = loader.GetType().GetInterfaceMap(it);
                    for (int i = 0; map.InterfaceMethods != null && i < map.InterfaceMethods.Length; i++)
                    {
                        MethodInfo im = map.InterfaceMethods[i];
                        if (im == null) continue;
                        if (im.Name.IndexOf("LoadRoomEditSceneAsync", StringComparison.Ordinal) < 0) continue;
                        if (im.GetParameters().Length != 6) continue;
                        m = map.TargetMethods[i];
                        break;
                    }
                }
                catch (Exception e)
                {
                    GameBridge.Log("loader_resolve map_err=" + e.GetType().Name);
                }
                if (m == null)
                {
                    foreach (MethodInfo x in loader.GetType().GetMethods(
                                 BindingFlags.Public | BindingFlags.NonPublic |
                                 BindingFlags.Instance))
                    {
                        if (x.Name.IndexOf("LoadRoomEditSceneAsync", StringComparison.Ordinal) < 0) continue;
                        if (x.GetParameters().Length != 6) continue;
                        m = x;
                        break;
                    }
                }
                GameBridge.Log("loader_resolve decl=" + decl + " name=" +
                    (m == null ? "-" : m.Name) + " params=" +
                    (m == null ? 0 : m.GetParameters().Length) + " ok=" + (m != null ? 1 : 0));
                if (m == null)
                {
                    GameBridge.Log("edit_force via=loader ok=0 err=method_missing");
                    return false;
                }

                object onClose = null;
                try { onClose = Activator.CreateInstance(ucs); } catch { }
                if (onClose == null)
                {
                    GameBridge.Log("edit_force via=loader ok=0 err=onclose_null");
                    return false;
                }
                object wSave = Channel(tSave, "SaveRoomRequest");
                object wPlace = Channel(tPlace, "PlaceRoomItemNotify");
                object wDel = Channel(tDel, "DeleteRoomItemNotify");
                if (wSave == null || wPlace == null || wDel == null)
                {
                    GameBridge.Log("edit_force via=loader ok=0 err=channel_missing");
                    return false;
                }
                object canvas = PickCanvas();
                if (canvas == null)
                {
                    GameBridge.Log("edit_force via=loader ok=0 err=canvas_missing");
                    return false;
                }
                object ct = GameBridge.NewInteropCt();
                if (ct == null) ct = Il2CppSystem.Threading.CancellationToken.None;

                try
                {
                    m.Invoke(loader, new object[] { onClose, wSave, wPlace, wDel, canvas, ct });
                    return true;
                }
                catch (Exception e)
                {
                    Exception ie = e.InnerException ?? e;
                    GameBridge.Log("edit_force via=loader ok=0 err=" + ie.GetType().Name + ":" + ie.Message);
                    return false;
                }
            }
            catch (Exception e)
            {
                GameBridge.Log("edit_force via=loader ok=0 err=" + e.GetType().Name + ":" + e.Message);
                return false;
            }
        }

        private static object Channel(Type elementType, string tag)
        {
            if (elementType == null)
            {
                GameBridge.Log("channel_missing=" + tag);
                return null;
            }
            try
            {
                object w = GameBridge.ChannelWriterFor(elementType, out string how);
                if (w != null) return w;
                GameBridge.Log("channel_missing=" + tag + " how=" + (how ?? "-"));
            }
            catch (Exception e)
            {
                GameBridge.Log("channel_missing=" + tag + " err=" + e.GetType().Name);
            }
            return null;
        }

        private static object PickCanvas()
        {
            // 1) sequence/installer field
            try
            {
                Type it = GameBridge.T("RoomSceneInstaller");
                if (it != null)
                {
                    var arr = Resources.FindObjectsOfTypeAll(
                        Il2CppInterop.Runtime.Il2CppType.From(it));
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        UnityEngine.Object o = null;
                        try { o = arr[i]; } catch { continue; }
                        if (o == null) continue;
                        object canvas = GameBridge.Prop(o, "roomSceneCanvasObject");
                        if (canvas == null)
                        {
                            FieldInfo fi = it.GetField("roomSceneCanvasObject",
                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            if (fi != null) { try { canvas = fi.GetValue(o); } catch { } }
                        }
                        var go = canvas as GameObject;
                        if (go != null) return LogCanvas(go, "field");
                        object comp = canvas;
                        var c2 = comp as Component;
                        if (c2 != null && c2.gameObject != null) return LogCanvas(c2.gameObject, "field");
                    }
                }
            }
            catch { }

            // 2) Canvas root whose name contains RoomSceneCanvas
            GameObject best = FindCanvasRoot("RoomSceneCanvas", false);
            if (best != null) return LogCanvas(best, "root");

            // 3) any S_RoomScene canvas root except known UI canvases
            best = FindCanvasRoot(null, true);
            if (best != null) return LogCanvas(best, "fallback");
            return null;
        }

        private static GameObject LogCanvas(GameObject go, string via)
        {
            try
            {
                string nm = go == null ? "-" : go.name;
                if (via == "root")
                    GameBridge.Log("canvas_pick=" + nm + " via=root");
                else if (via == "field")
                    GameBridge.Log("canvas_pick=" + nm + " via=field");
                else
                    GameBridge.Log("canvas_pick=" + nm + " via=fallback");
            }
            catch { }
            return go;
        }

        private static GameObject FindCanvasRoot(string namePart, bool excludeUi)
        {
            try
            {
                Type ct = GameBridge.T("Canvas");
                if (ct == null) return null;
                var arr = Resources.FindObjectsOfTypeAll(
                    Il2CppInterop.Runtime.Il2CppType.From(ct));
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    UnityEngine.Object o = null;
                    try { o = arr[i]; } catch { continue; }
                    if (o == null) continue;
                    var comp = o as Component;
                    var go = comp == null ? null : comp.gameObject;
                    if (go == null) continue;
                    var sc = go.scene;
                    if (!sc.IsValid() || !sc.isLoaded || sc.name != "S_RoomScene") continue;
                    try
                    {
                        if (comp.transform.parent != null)
                        {
                            var pc = comp.transform.parent.GetComponentInParent(
                                Il2CppInterop.Runtime.Il2CppType.From(ct));
                            if (pc != null) continue;
                        }
                    }
                    catch { }
                    string nm = go.name ?? "";
                    if (!string.IsNullOrEmpty(namePart) &&
                        nm.IndexOf(namePart, StringComparison.Ordinal) < 0) continue;
                    if (excludeUi &&
                        (nm.IndexOf("BillboardCanvas", StringComparison.Ordinal) >= 0 ||
                         nm.IndexOf("Global", StringComparison.Ordinal) >= 0 ||
                         nm.IndexOf("Overlay", StringComparison.Ordinal) >= 0)) continue;
                    return go;
                }
            }
            catch { }
            return null;
        }

        private static bool TryRawScene()
        {
            try
            {
                var op = UnityEngine.SceneManagement.SceneManager.LoadSceneAsync(
                    "S_RoomEditScene",
                    UnityEngine.SceneManagement.LoadSceneMode.Additive);
                GameBridge.Log("edit_force_raw=1 op=" + (op == null ? 0 : 1));
                // activation happens in stage 5 once the scene reports isLoaded
                return op != null;
            }
            catch (Exception e)
            {
                GameBridge.Log("edit_force_raw=1 err=" + e.GetType().Name);
                return false;
            }
        }
    }
}
