using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RoomPreview
{
    /// <summary>
    /// T-157/T-165: own canvas (sortingOrder=32760) for the room-switch transition.
    /// Full mode = opaque black + one line, raycastTarget=true to block input.
    /// Hint mode = bottom bar + "继续" button; game UI stays clickable.
    /// </summary>
    internal static class EnterOverlay
    {
        private const int Order = 32760;
        private const int ReorderEveryFrame = 2;

        private static GameObject _root;
        private static CanvasGroup _group;
        private static Image _full;
        private static Text _fullText;
        private static GameObject _hint;
        private static Image _hintBg;
        private static Text _hintText;
        private static Button _continueBtn;
        private static Button _stayBtn;
        private static Text _continueLabel;
        private static Text _stayLabel;
        private static Font _font;
        private static GameObject _stall;
        private static Text _stallText;
        private static bool _stallActive;

        public static Action ContinueClicked = null;
        public static Action StayClicked = null;
        public static Action WaitClicked = null;
        public static Action BrowseClicked = null;
        public static Action LeaveClicked = null;

        private static DateTime _hideAt = DateTime.MinValue;
        private static bool _keep;
        private static DateTime _lastFire = DateTime.MinValue;
        private static DateTime _idleSince = DateTime.MinValue;
        private static bool _esLogged;
        private static bool _esCreated;
        private static int _siblingTick;

        private static readonly Color32 Black = new Color32(0, 0, 0, 250);
        private static readonly Color32 PanelBg = new Color32(18, 20, 24, 242);
        private static readonly Color32 BtnBlue = new Color32(85, 140, 230, 255);

        public static bool Visible => _root != null && _root.activeSelf;
        public static bool ToastPending => _hideAt != DateTime.MinValue;

        public static void SetFont(Font f) { _font = f; }

        /// <summary>T-238-412-C27: hold the full overlay through the return flow (no auto-hide).</summary>
        public static bool Keep => _keep;
        public static void SetKeep(bool keep) { _keep = keep; }

        public static void ShowFull(string text)
        {
            Ensure();
            if (_root == null) return;
            _hideAt = DateTime.MinValue;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            if (_group != null) _group.blocksRaycasts = true;
            if (_full != null)
            {
                _full.gameObject.SetActive(true);
                _full.raycastTarget = true;
            }
            if (_fullText != null) _fullText.text = text ?? "";
            if (_hint != null) _hint.SetActive(false);
            EnsureEventSystem();
        }

        public static void ShowHint(string text)
        {
            Ensure();
            if (_root == null) return;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            if (_group != null) _group.blocksRaycasts = true;
            if (_full != null)
            {
                _full.raycastTarget = false;
                _full.gameObject.SetActive(false);
            }
            if (_hint != null) _hint.SetActive(true);
            if (_hintBg != null) _hintBg.raycastTarget = true;
            if (_hintText != null) _hintText.text = text ?? "";
            if (_continueBtn != null)
            {
                _continueBtn.gameObject.SetActive(true);
                _continueBtn.interactable = true;
            }
            if (_stayBtn != null) _stayBtn.gameObject.SetActive(false);
            EnsureEventSystem();
        }

        /// <summary>C47: exit failure bar with two actions — retry / stay in the current room.</summary>
        public static void ShowExitFailure(string text, string retryLabel = "重试", string stayLabel = "留在房间")
        {
            ShowHint(text);
            if (_continueLabel != null) _continueLabel.text = retryLabel ?? "重试";
            if (_stayBtn != null)
            {
                _stayBtn.gameObject.SetActive(true);
                _stayBtn.interactable = true;
            }
            if (_stayLabel != null) _stayLabel.text = stayLabel ?? "留在房间";
            if (_hintText != null) _hintText.text = text ?? "";
        }


        /// <summary>T-175: persistent bottom banner without the "继续" button; does not block input.</summary>
        public static void ShowBanner(string text)
        {
            ShowHint(text);
            if (_continueBtn != null) _continueBtn.gameObject.SetActive(false);
            _hideAt = DateTime.MinValue;
        }

        /// <summary>Bottom hint without the manual-home "继续" button (snapshot/import failure toast).</summary>
        public static void ShowToast(string text)
        {
            ShowHint(text);
            if (_continueBtn != null) _continueBtn.gameObject.SetActive(false);
            _hideAt = DateTime.UtcNow.AddSeconds(3);
        }

        /// <summary>d329: bottom hint that does NOT eat mouse clicks (no raycast at all, no buttons).
        /// Used on S_TitleScene (the "gogh" logo screen) to tell the player to click once to continue;
        /// the title's own full-screen click layer (TitleSequenceNextRequest) must receive that click.</summary>
        public static void ShowClickHint(string text)
        {
            Ensure();
            if (_root == null) return;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            if (_group != null) _group.blocksRaycasts = false;
            if (_full != null) { _full.raycastTarget = false; _full.gameObject.SetActive(false); }
            if (_hint != null) _hint.SetActive(true);
            if (_hintBg != null) _hintBg.raycastTarget = false;
            if (_hintText != null) _hintText.text = text ?? "";
            if (_continueBtn != null) _continueBtn.gameObject.SetActive(false);
            if (_stayBtn != null) _stayBtn.gameObject.SetActive(false);
            _keep = false;
            _hideAt = DateTime.UtcNow.AddSeconds(4);
        }

        public static void Tick()
        {
            if (_hideAt != DateTime.MinValue && DateTime.UtcNow >= _hideAt)
            {
                if (!_keep)
                {
                    _hideAt = DateTime.MinValue;
                    Hide();
                    return;
                }
                _hideAt = DateTime.MinValue;
            }

            if (!Visible) { _idleSince = DateTime.MinValue; return; }

            // T-165: keep the overlay above any canvas the game creates later.
            _siblingTick++;
            if (_siblingTick % ReorderEveryFrame == 0 && _root != null)
                _root.transform.SetAsLastSibling();

            // T-166: hard backstop — overlay left on screen with no active enter phase and no toast.
            // T-195: never force-hide while P2P is still receiving; overlay state must not lie.
            if (!_keep && !_stallActive && EnterRoom.PhaseIdle && !SnapP2P.Active && !ToastPending)
            {
                if (_idleSince == DateTime.MinValue) _idleSince = DateTime.UtcNow;
                else if ((DateTime.UtcNow - _idleSince).TotalSeconds >= 2)
                {
                    _idleSince = DateTime.MinValue;
                    GameBridge.Log("overlay_force_hide=1");
                    Hide();
                }
            }
            else
            {
                _idleSince = DateTime.MinValue;
            }
        }

        public static void ShowStall(string title, string body, string waitLabel = "继续等待",
                                     string browseLabel = "仅浏览房间", string leaveLabel = "返回大厅")
        {
            Ensure();
            if (_root == null) return;
            _hideAt = DateTime.MinValue;
            _keep = true;
            _stallActive = true;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            if (_group != null) _group.blocksRaycasts = true;
            if (_full != null) { _full.raycastTarget = false; _full.gameObject.SetActive(false); }
            if (_hint != null) _hint.SetActive(false);
            if (_stall == null) BuildStall(waitLabel, browseLabel, leaveLabel);
            if (_stall == null) return;
            _stall.SetActive(true);
            GameBridge.Log("stall_keep=1");
            if (_stallText != null)
                _stallText.text = (title ?? "") + "\n" + (body ?? "");
            EnsureEventSystem();
        }

        private static void BuildStall(string waitLabel, string browseLabel, string leaveLabel)
        {
            _stall = new GameObject("Stall");
            _stall.transform.SetParent(_root.transform, false);
            RectTransform rt = _stall.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Image bg = _stall.AddComponent<Image>();
            bg.color = new Color32(0, 0, 0, 220);
            bg.raycastTarget = true;

            GameObject panel = new GameObject("Panel");
            panel.transform.SetParent(_stall.transform, false);
            RectTransform prt = panel.AddComponent<RectTransform>();
            prt.anchorMin = new Vector2(0.5f, 0.5f);
            prt.anchorMax = new Vector2(0.5f, 0.5f);
            prt.pivot = new Vector2(0.5f, 0.5f);
            prt.sizeDelta = new Vector2(760f, 300f);
            Image pbg = panel.AddComponent<Image>();
            pbg.color = PanelBg;
            pbg.raycastTarget = true;

            GameObject txt = TextGo(panel.transform, "StallText", "", 22, TextAnchor.MiddleCenter);
            RectTransform trt = txt.GetComponent<RectTransform>();
            trt.anchorMin = new Vector2(0f, 1f);
            trt.anchorMax = new Vector2(1f, 1f);
            trt.pivot = new Vector2(0.5f, 1f);
            trt.offsetMin = new Vector2(20f, -220f);
            trt.offsetMax = new Vector2(-20f, -20f);
            _stallText = txt.GetComponent<Text>();

            MakeStallButton(panel.transform, "Wait", waitLabel, new Vector2(-250f, -110f), () =>
            {
                _stallActive = false; _keep = false; GameBridge.Log("stall_keep=0");
                WaitClicked?.Invoke();
            });
            MakeStallButton(panel.transform, "Browse", browseLabel, new Vector2(0f, -110f), () =>
            {
                _stallActive = false; _keep = false; GameBridge.Log("stall_keep=0");
                BrowseClicked?.Invoke();
            });
            MakeStallButton(panel.transform, "Leave", leaveLabel, new Vector2(250f, -110f), () =>
            {
                _stallActive = false; _keep = false; GameBridge.Log("stall_keep=0");
                LeaveClicked?.Invoke();
            });
        }

        private static void MakeStallButton(Transform parent, string name, string label,
                                            Vector2 pos, Action fire)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(200f, 52f);
            Image img = go.AddComponent<Image>();
            img.color = BtnBlue;
            img.raycastTarget = true;
            Button b = go.AddComponent<Button>();
            b.targetGraphic = img;
            b.transition = Selectable.Transition.None;
            Navigation nav = b.navigation;
            nav.mode = Navigation.Mode.None;
            b.navigation = nav;
            b.onClick.AddListener((UnityAction)(() => { try { fire(); } catch { } }));
            GameObject lg = TextGo(go.transform, "Label", label, 18, TextAnchor.MiddleCenter);
            RectTransform lrt = lg.GetComponent<RectTransform>();
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = Vector2.zero;
            lrt.offsetMax = Vector2.zero;
        }

        public static void Hide()
        {
            _hideAt = DateTime.MinValue;
            _idleSince = DateTime.MinValue;
            _keep = false;
            if (_group != null) _group.blocksRaycasts = false;
            if (_full != null) { _full.raycastTarget = false; _full.gameObject.SetActive(false); }
            if (_stall != null) _stall.SetActive(false);
            _stallActive = false;
            if (_root != null) _root.SetActive(false);
        }

        private static void Ensure()
        {
            if (_root != null) return;
            try
            {
                _root = new GameObject("RoomPreviewEnterOverlay");
                UnityEngine.Object.DontDestroyOnLoad(_root);

                Canvas c = _root.AddComponent<Canvas>();
                c.renderMode = RenderMode.ScreenSpaceOverlay;
                c.sortingOrder = Order;

                CanvasScaler sc = _root.AddComponent<CanvasScaler>();
                sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                sc.referenceResolution = new Vector2(1920f, 1080f);
                sc.matchWidthOrHeight = 0.5f;

                _root.AddComponent<GraphicRaycaster>();

                _group = _root.AddComponent<CanvasGroup>();
                _group.blocksRaycasts = true;
                _group.interactable = true;
                _group.ignoreParentGroups = true;

                GameObject full = new GameObject("Full");
                full.transform.SetParent(_root.transform, false);
                RectTransform frt = full.AddComponent<RectTransform>();
                frt.anchorMin = Vector2.zero;
                frt.anchorMax = Vector2.one;
                frt.offsetMin = Vector2.zero;
                frt.offsetMax = Vector2.zero;
                _full = full.AddComponent<Image>();
                _full.color = Black;
                _full.raycastTarget = true;

                GameObject ft = TextGo(full.transform, "FullText", "正在切换到房主的房间…", 26, TextAnchor.MiddleCenter);
                RectTransform trt = ft.GetComponent<RectTransform>();
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero;
                trt.offsetMax = Vector2.zero;
                _fullText = ft.GetComponent<Text>();

                _hint = new GameObject("Hint");
                _hint.transform.SetParent(_root.transform, false);
                RectTransform hrt = _hint.AddComponent<RectTransform>();
                hrt.anchorMin = new Vector2(0.5f, 0f);
                hrt.anchorMax = new Vector2(0.5f, 0f);
                hrt.pivot = new Vector2(0.5f, 0f);
                hrt.anchoredPosition = new Vector2(0f, 96f);
                hrt.sizeDelta = new Vector2(780f, 72f);
                Image hbg = _hint.AddComponent<Image>();
                hbg.color = PanelBg;
                hbg.raycastTarget = true;
                _hintBg = hbg;

                GameObject ht = TextGo(_hint.transform, "HintText", "请先返回主界面，然后点这里继续", 18, TextAnchor.MiddleLeft);
                RectTransform htrt = ht.GetComponent<RectTransform>();
                htrt.anchorMin = new Vector2(0f, 0f);
                htrt.anchorMax = new Vector2(1f, 1f);
                htrt.offsetMin = new Vector2(20f, 0f);
                htrt.offsetMax = new Vector2(-160f, 0f);
                _hintText = ht.GetComponent<Text>();

                GameObject btn = new GameObject("Continue");
                btn.transform.SetParent(_hint.transform, false);
                RectTransform brt = btn.AddComponent<RectTransform>();
                brt.anchorMin = new Vector2(1f, 0.5f);
                brt.anchorMax = new Vector2(1f, 0.5f);
                brt.pivot = new Vector2(1f, 0.5f);
                brt.anchoredPosition = new Vector2(-16f, 0f);
                brt.sizeDelta = new Vector2(120f, 44f);
                Image bimg = btn.AddComponent<Image>();
                bimg.color = BtnBlue;
                bimg.raycastTarget = true;
                _continueBtn = btn.AddComponent<Button>();
                _continueBtn.targetGraphic = bimg;
                _continueBtn.transition = Selectable.Transition.None;
                _continueBtn.interactable = true;
                Navigation nav = _continueBtn.navigation;
                nav.mode = Navigation.Mode.None;
                _continueBtn.navigation = nav;
                _continueBtn.onClick.AddListener((UnityAction)(() => Fire("button")));

                EventTrigger et = btn.AddComponent<EventTrigger>();
                et.triggers = new Il2CppSystem.Collections.Generic.List<EventTrigger.Entry>();
                EventTrigger.Entry click = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
                click.callback.AddListener((UnityAction<BaseEventData>)(_ => Fire("pointer")));
                et.triggers.Add(click);

                GameObject bl = TextGo(btn.transform, "Label", "继续", 16, TextAnchor.MiddleCenter);
                RectTransform blrt = bl.GetComponent<RectTransform>();
                blrt.anchorMin = Vector2.zero;
                blrt.anchorMax = Vector2.one;
                blrt.offsetMin = Vector2.zero;
                blrt.offsetMax = Vector2.zero;
                _continueLabel = bl.GetComponent<Text>();

                // C47: secondary action — stay in the current room (exit failure only).
                GameObject sbtn = new GameObject("Stay");
                sbtn.transform.SetParent(_hint.transform, false);
                RectTransform srt = sbtn.AddComponent<RectTransform>();
                srt.anchorMin = new Vector2(1f, 0.5f);
                srt.anchorMax = new Vector2(1f, 0.5f);
                srt.pivot = new Vector2(1f, 0.5f);
                srt.anchoredPosition = new Vector2(-150f, 0f);
                srt.sizeDelta = new Vector2(128f, 44f);
                Image simg = sbtn.AddComponent<Image>();
                simg.color = new Color32(90, 96, 108, 255);
                simg.raycastTarget = true;
                _stayBtn = sbtn.AddComponent<Button>();
                _stayBtn.targetGraphic = simg;
                _stayBtn.transition = Selectable.Transition.None;
                _stayBtn.interactable = true;
                Navigation snav = _stayBtn.navigation;
                snav.mode = Navigation.Mode.None;
                _stayBtn.navigation = snav;
                _stayBtn.onClick.AddListener((UnityAction)(() => FireStay("button")));

                GameObject sl = TextGo(sbtn.transform, "Label", "留在房间", 16, TextAnchor.MiddleCenter);
                RectTransform slrt = sl.GetComponent<RectTransform>();
                slrt.anchorMin = Vector2.zero;
                slrt.anchorMax = Vector2.one;
                slrt.offsetMin = Vector2.zero;
                slrt.offsetMax = Vector2.zero;
                _stayLabel = sl.GetComponent<Text>();
                sbtn.SetActive(false);

                _root.SetActive(false);
                _group.blocksRaycasts = false;
                GameBridge.Log("enter_overlay order=" + Order);
            }
            catch (Exception e)
            {
                GameBridge.Log("enter_overlay_fail " + e.GetType().Name + ": " + e.Message);
                _root = null;
            }
        }

        private static void Fire(string via)
        {
            if ((DateTime.UtcNow - _lastFire).TotalMilliseconds < 300) return;
            _lastFire = DateTime.UtcNow;
            if (via == "pointer") GameBridge.Log("enter_continue via=pointer");
            try { ContinueClicked?.Invoke(); } catch { }
        }

        private static void FireStay(string via)
        {
            if ((DateTime.UtcNow - _lastFire).TotalMilliseconds < 300) return;
            _lastFire = DateTime.UtcNow;
            GameBridge.Log("exit_stay via=" + via);
            try { StayClicked?.Invoke(); } catch { }
        }

        private static void EnsureEventSystem()
        {
            try
            {
                EventSystem es = EventSystem.current;
                if (es != null)
                {
                    if (!_esLogged)
                    {
                        _esLogged = true;
                        string module = es.currentInputModule != null
                            ? es.currentInputModule.GetType().Name : "none";
                        GameBridge.Log("enter_ui eventsystem=1 module=" + module);
                    }
                    return;
                }

                if (!_esLogged)
                {
                    _esLogged = true;
                    GameBridge.Log("enter_ui eventsystem=0 module=none");
                }
                if (_esCreated) return;   // create at most once; never duplicate an EventSystem
                _esCreated = true;

                GameObject go = new GameObject("RoomPreviewEventSystem");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<EventSystem>();

                bool added = false;
                Type t = GameBridge.T("InputSystemUIInputModule");
                if (t != null) added = AddComponentByType(go, t);
                if (!added) added = AddComponentByType(go, typeof(StandaloneInputModule));
                GameBridge.Log("enter_ui created=1 module=" + (added ? "ok" : "fail"));
            }
            catch (Exception e)
            {
                GameBridge.Log("enter_ui fail " + e.GetType().Name);
            }
        }

        private static bool AddComponentByType(GameObject go, Type t)
        {
            if (go == null || t == null) return false;
            try
            {
                foreach (MethodInfo m in typeof(GameObject).GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.Name != "AddComponent" || !m.IsGenericMethodDefinition) continue;
                    if (m.GetParameters().Length != 0) continue;
                    try
                    {
                        m.MakeGenericMethod(t).Invoke(go, null);
                        return true;
                    }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        private static GameObject TextGo(Transform parent, string name, string text, int size, TextAnchor anchor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            Text t = go.AddComponent<Text>();
            t.font = _font != null ? _font : FallbackFont();
            t.text = text ?? "";
            t.fontSize = size;
            t.alignment = anchor;
            t.color = Color.white;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = false;
            return go;
        }

        private static Font FallbackFont()
        {
            try
            {
                Font[] arr = Resources.FindObjectsOfTypeAll<Font>();
                if (arr != null)
                    foreach (Font f in arr)
                        if (f != null && f.name != null &&
                            f.name.IndexOf("NotoSansSC-Regular", StringComparison.OrdinalIgnoreCase) >= 0)
                            return f;
            }
            catch { }
            try
            {
                return Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans SC" }, 16);
            }
            catch { return null; }
        }
    }
}
