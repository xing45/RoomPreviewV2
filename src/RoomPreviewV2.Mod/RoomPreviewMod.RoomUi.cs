// Room-scene (S_RoomScene) native UI: "联机" entry in the native right-side menu
// (P_RoomCenterRightMenuObject/Body/Layout_Room, inserted directly above RoomEditButtonLayout),
// cloned from the native Edit button layout (native icon button + TMP label) with the native
// "other users" icon (T_Icon_OtherUsersAvatar). Clicking opens a join-only native-styled panel:
// pairing-code input + 加入 + 关闭, no host/open-room button. Uses the same native sprites/fonts
// as the edit-scene panel (embedded ShapeEditorBG / T_Button_Primary / T_Button_Secondary).
using System;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace RoomPreview
{
    public partial class RoomPreviewMod
    {
        private const string RuEntryName = "RPV2_RoomMultiEntry";
        private const string RuPanelName = "RPV2_RoomJoinPanel";

        private GameObject _ruEntryRoot;
        private GameObject _ruPanel;
        private InputField _ruInput;
        private Button _ruJoinBtn;
        private Button _ruCloseBtn;
        private TextMeshProUGUI _ruStatusTmp;
        private TextMeshProUGUI _ruTmpTpl;
        private RectTransform _ruLayoutRt;
        private float _ruLayoutBaseH;
        private float _ruLayoutAddedH;
        private bool _ruOpen;
        private bool _ruActiveLogged;
        private float _ruActivateAt;
        private float _ruNextAlignAt;
        private float _ruLastAlignY = float.NaN;
        private float _ruNextScanAt;
        private float _ruNextWarnAt;
        private string _ruTplName = "";

        // d292: typing into the 联机 panel's pairing-code box stopped working: the legacy InputField is a
        // runtime-created field and in this game only the game's own input pipeline delivers keys to its
        // fields (same finding as ManualRoomId: "a field created at runtime never sees those events").
        // Fix: auto-focus on open, explicit click-to-focus via EventTrigger, and a Keyboard.current key feed
        // (letters/digits/backspace/Ctrl+V/Enter) that stops itself if the native InputField turns out to
        // fire onValueChanged on its own.
        private bool _ruLegacyWorks;
        private bool _ruFeedWriting;
        private bool _ruInputHooked;
        private float _ruFeedLogAt;
        // d293: EventSystem.currentSelectedGameObject comparison returned false right after SetSelectedGameObject
        // (d292 log: input_focus why=click sel=0 focus=1), so FeedJoinKeys() never armed. Feed keys while the
        // panel is open/armed instead of depending on EventSystem selection at all.
        private bool _ruKeyArmed;
        // d295/d296: wait-and-see key fallback — native legacy InputField works once EventSystem focus
        // sticks (d293 log: input_native len=1..14 native typing). Feeding keys ourselves at the same time
        // made the first Ctrl+V paste the clipboard TWICE (our feed 14 chars + native paste 14 chars = 28
        // chars, "一大堆长长的配对码"). Now a key observed via Keyboard.current only sets a pending entry;
        // if the text changes natively (onValueChanged or next poll) native OK -> fallback stays off forever.
        // d296: d293 log showed the native paste landing 44ms AFTER Keyboard.current saw Ctrl+V, so a
        // 1-frame wait was too short while the field is focused: when _ruInput.isFocused give native a grace
        // window (paste 0.40s, keys 0.15s) before feeding; when NOT focused (sel=0, native dead) feed at once.
        private int _ruPendKind;        // 0 none, 1 char, 2 backspace, 3 paste
        private char _ruPendChar;
        private string _ruPendBase = "";
        private float _ruPendAt;
        private float _ruNativeLogAt;

        private static Sprite _ruMultiSprite;
        private static Sprite _ruBtnPrimarySprite;
        private static Sprite _ruBtnSecondarySprite;
        private static Sprite _ruPanelBgSprite;
        private static bool _ruAssetsLogged;

        private void RuLog(string s)
        {
            try { MLog("room_ui " + s); } catch { }
        }

        private void RuWarn(string s)
        {
            try
            {
                if (Time.unscaledTime < _ruNextWarnAt) return;
                _ruNextWarnAt = Time.unscaledTime + 2f;
                GameBridge.Log("room_ui_warn " + s);
            }
            catch { }
        }

        private void RuEnsureSprites()
        {
            try
            {
                if (_ruMultiSprite == null) _ruMultiSprite = NuEmbeddedSprite("RoomPreviewV2.Assets.T_Icon_OtherUsersAvatar.png", Vector4.zero);
                if (_ruBtnPrimarySprite == null) _ruBtnPrimarySprite = NuEmbeddedSprite("RoomPreviewV2.Assets.T_Button_Primary.png", new Vector4(80f, 0f, 80f, 0f));
                if (_ruBtnSecondarySprite == null) _ruBtnSecondarySprite = NuEmbeddedSprite("RoomPreviewV2.Assets.T_Button_Secondary.png", new Vector4(80f, 0f, 80f, 0f));
                if (_ruPanelBgSprite == null) _ruPanelBgSprite = NuEmbeddedSprite("RoomPreviewV2.Assets.ShapeEditorBG.png", new Vector4(64f, 64f, 64f, 64f));
                if (!_ruAssetsLogged)
                {
                    _ruAssetsLogged = true;
                    RuLog("sprites multi=" + (_ruMultiSprite != null ? 1 : 0) + " primary=" + (_ruBtnPrimarySprite != null ? 1 : 0) +
                          " secondary=" + (_ruBtnSecondarySprite != null ? 1 : 0) + " bg=" + (_ruPanelBgSprite != null ? 1 : 0));
                }
            }
            catch { }
        }

        // Called every frame from RoomPreviewMod.OnUpdate (after NativeUiTick).
        private void RoomUiTick()
        {
            try
            {
                if (_v2ConflictBlocked) return;
                string scene = "";
                try { scene = GameBridge.ActiveSceneName() ?? ""; } catch { }
                bool edit = false;
                try { edit = GameBridge.IsEditSceneLoaded(); } catch { }
                bool inRoom = !edit && scene == "S_RoomScene";
                if (!inRoom)
                {
                    if (_ruEntryRoot != null && _ruEntryRoot.activeSelf) { try { _ruEntryRoot.SetActive(false); } catch { } }
                    if (_ruPanel != null && _ruPanel.activeSelf) { try { _ruPanel.SetActive(false); } catch { } }
                    _ruOpen = false;
                    _ruKeyArmed = false;
                    return;
                }

                if (_ruEntryRoot == null)
                {
                    if (Time.unscaledTime < _ruNextScanAt) return;
                    _ruNextScanAt = Time.unscaledTime + 0.5f;
                    RuEnsureEntry();
                    return;
                }
                if (!_ruEntryRoot.activeSelf && Time.unscaledTime >= _ruActivateAt)
                {
                    try { _ruEntryRoot.SetActive(true); } catch { }
                    RuEnsureLayoutHeight();
                    if (!_ruActiveLogged)
                    {
                        _ruActiveLogged = true;
                        RuLog("entry_active=1 text=联机");
                    }
                }
                if (_ruPanel != null)
                {
                    bool want = _ruOpen;
                    if (_ruPanel.activeSelf != want)
                    {
                        try { _ruPanel.SetActive(want); } catch { }
                        if (want)
                        {
                            try { _ruPanel.transform.SetAsLastSibling(); } catch { }
                            RuAlignPanelToRoom();
                            RuUpdatePanel();
                            RuFocusJoinInput("tick_open");
                        }
                    }
                    else if (want)
                    {
                        if (Time.unscaledTime >= _ruNextAlignAt)
                        {
                            _ruNextAlignAt = Time.unscaledTime + 0.3f;
                            RuAlignPanelToRoom();
                        }
                        RuUpdatePanel();
                        try { FeedJoinKeys(); } catch { }
                    }
                }
            }
            catch (Exception e) { RuWarn("tick_err " + e.GetType().Name + ":" + NuTrim(e.Message, 100)); }
        }

        private static Transform RuFindRightMenu()
        {
            try
            {
                GameObject g = GameObject.Find("SceneContext/CommonCanvas/UIPartsGroup/Body/P_RoomCenterRightMenuObject");
                if (g != null && g.activeInHierarchy) return g.transform;
            }
            catch { }
            try
            {
                GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (int i = 0; all != null && i < all.Length; i++)
                {
                    GameObject go = all[i];
                    if (go == null || go.name != "P_RoomCenterRightMenuObject") continue;
                    if (!go.activeInHierarchy) continue;
                    try { var sc = go.scene; if (!sc.IsValid() || !sc.isLoaded) continue; } catch { }
                    return go.transform;
                }
            }
            catch { }
            return null;
        }

        private static Transform RuFindDeepName(Transform root, string name)
        {
            if (root == null) return null;
            try
            {
                if (root.name == name) return root;
                int n = root.childCount;
                for (int i = 0; i < n; i++)
                {
                    Transform c = null; try { c = root.GetChild(i); } catch { }
                    if (c == null) continue;
                    Transform r = RuFindDeepName(c, name);
                    if (r != null) return r;
                }
            }
            catch { }
            return null;
        }

        // Grow the grey Sidebar_BG container (Layout_Room, native 80x212) by the height of our extra button
        // (56) + VLG spacing (5), otherwise the last native child (SelectRoomSlotButtonLayout / 摆位) overflows
        // below the grey background. Body's VLG (MiddleCenter) re-centers the whole right menu automatically.
        private void RuGrowLayoutForEntry(Transform layoutParent, GameObject clone)
        {
            try
            {
                // NOTE: in IL2CPP interop `transform as RectTransform` can return null for a Transform-typed
                // wrapper even when the native object is a RectTransform -> always resolve via GetComponent.
                RectTransform layoutRt = layoutParent != null ? layoutParent.GetComponent<RectTransform>() : null;
                if (layoutRt == null) { RuWarn("layout_grow_no_rt parent=" + (layoutParent != null ? layoutParent.name : "null")); return; }
                float cloneH = 56f;
                try
                {
                    RectTransform crt = clone != null ? clone.GetComponent<RectTransform>() : null;
                    if (crt != null && crt.sizeDelta.y > 1f) cloneH = crt.sizeDelta.y;
                }
                catch { }
                float spacing = 5f;
                try
                {
                    VerticalLayoutGroup vlg = layoutParent.GetComponent<VerticalLayoutGroup>();
                    if (vlg != null && vlg.spacing > 0f) spacing = vlg.spacing;
                }
                catch { }
                // Native Layout_Avatar sibling uses the same Sidebar_BG sprite as Sliced + ppuMult=3.0
                // (caps = 120.75 / (80.42*3) * 100 ≈ 50px). Layout_Room is Simple+ppuMult=1 -> stretching 212→273
                // scaled both rounded ends into pointy ellipses. Switch to the native Sliced settings so ONLY the
                // middle section stretches and both end caps stay round (50px top / 50px bottom).
                try
                {
                    Image bg = layoutParent.GetComponent<Image>();
                    if (bg != null)
                    {
                        bg.type = Image.Type.Sliced;
                        bg.pixelsPerUnitMultiplier = 3.0f;
                        RuLog("bg_slice type=Sliced ppuMult=3 sprite=" + (bg.sprite != null ? bg.sprite.name : "-"));
                    }
                    else RuWarn("bg_slice missing_image");
                }
                catch (Exception e) { RuWarn("bg_slice_err " + e.GetType().Name); }

                Vector2 sz = layoutRt.sizeDelta;
                float addH = cloneH + spacing;
                bool sameAsBefore = false;
                try { sameAsBefore = _ruLayoutRt != null && _ruLayoutRt == layoutRt && _ruLayoutAddedH > 0f; } catch { }
                float oldH = sameAsBefore ? _ruLayoutBaseH : sz.y;
                float newH = oldH + addH;
                if (sz.y < newH - 0.5f) sz.y = newH;
                layoutRt.sizeDelta = sz;
                _ruLayoutRt = layoutRt;
                _ruLayoutBaseH = oldH;
                _ruLayoutAddedH = addH;
                try { LayoutRebuilder.MarkLayoutForRebuild(layoutRt); } catch { }
                if (layoutRt.parent != null)
                {
                    try
                    {
                        RectTransform bodyRt = layoutRt.parent.GetComponent<RectTransform>();
                        if (bodyRt != null) LayoutRebuilder.MarkLayoutForRebuild(bodyRt);
                    }
                    catch { }
                }
                RuLog("layout_grow from=" + oldH.ToString("0.#") + " to=" + sz.y.ToString("0.#") + " add=" + addH.ToString("0.#") +
                      " cloneH=" + cloneH.ToString("0.#") + " spacing=" + spacing.ToString("0.#") + " same=" + (sameAsBefore ? 1 : 0));
            }
            catch (Exception e) { RuWarn("layout_grow_err " + e.GetType().Name); }
        }

        private void RuEnsureLayoutHeight()
        {
            try
            {
                if (_ruLayoutRt == null || _ruLayoutAddedH <= 0f) return;
                Vector2 sz = _ruLayoutRt.sizeDelta;
                float want = _ruLayoutBaseH + _ruLayoutAddedH;
                if (sz.y >= want - 0.5f) return;
                sz.y = want;
                _ruLayoutRt.sizeDelta = sz;
                try { LayoutRebuilder.MarkLayoutForRebuild(_ruLayoutRt); } catch { }
                if (_ruLayoutRt.parent != null)
                {
                    try
                    {
                        RectTransform bodyRt = _ruLayoutRt.parent.GetComponent<RectTransform>();
                        if (bodyRt != null) LayoutRebuilder.MarkLayoutForRebuild(bodyRt);
                    }
                    catch { }
                }
                RuLog("layout_regrow h=" + want.ToString("0.#"));
            }
            catch { }
        }

        private void RuEnsureEntry()
        {
            try
            {
                Transform menu = RuFindRightMenu();
                if (menu == null) return;
                Transform editLayout = null;
                try { editLayout = menu.Find("Body/Layout_Room/RoomEditButtonLayout"); } catch { }
                if (editLayout == null) editLayout = RuFindDeepName(menu, "RoomEditButtonLayout");
                if (editLayout == null) { RuWarn("wait reason=no_edit_layout menu=" + menu.name); return; }
                Transform parent = editLayout.parent;
                if (parent == null) return;
                if (_ruEntryRoot != null) return;

                _ruOpen = false;
                _ruActiveLogged = false;
                if (_ruPanel != null) { try { UnityEngine.Object.Destroy(_ruPanel); } catch { } _ruPanel = null; }
                RuEnsureSprites();
                GameObject clone = NuCloneInactive(editLayout, parent, RuEntryName);
                if (clone == null) { RuWarn("entry_clone_fail"); return; }
                NuStripLogic(clone);
                try { clone.transform.SetSiblingIndex(editLayout.GetSiblingIndex()); } catch { }
                RuGrowLayoutForEntry(parent, clone);

                // native icon sprite swap: Icon_Edit -> native multi-user icon (T_Icon_OtherUsersAvatar)
                int iconCount = 0;
                try
                {
                    Image[] imgs = clone.GetComponentsInChildren<Image>(true);
                    for (int i = 0; imgs != null && i < imgs.Length; i++)
                    {
                        Image im = imgs[i];
                        if (im == null) continue;
                        Sprite sp = null; try { sp = im.sprite; } catch { }
                        if (sp == null) continue;
                        string sn = sp.name ?? "";
                        if (sn != "Icon_Edit" && sn != "Icon_Room_Slot") continue;
                        if (_ruMultiSprite != null)
                        {
                            im.sprite = _ruMultiSprite;
                            im.type = Image.Type.Simple;
                            im.preserveAspect = false;
                        }
                        im.color = Color.white;
                        im.raycastTarget = true;
                        iconCount++;
                    }
                }
                catch { }

                // native TMP label: 编辑 -> 联机 (localization component stripped by NuStripLogic)
                TextMeshProUGUI tmpTpl = null;
                try
                {
                    TextMeshProUGUI[] tmps = clone.GetComponentsInChildren<TextMeshProUGUI>(true);
                    for (int i = 0; tmps != null && i < tmps.Length; i++)
                    {
                        TextMeshProUGUI tmp = tmps[i];
                        if (tmp == null) continue;
                        if (tmpTpl == null) tmpTpl = tmp;
                        try { tmp.text = "联机"; tmp.color = Color.white; tmp.raycastTarget = false; } catch { }
                    }
                }
                catch { }

                Button btn = null;
                try { btn = clone.GetComponentInChildren<Button>(true); } catch { }
                if (btn != null)
                {
                    try
                    {
                        btn.onClick.RemoveAllListeners();
                        btn.onClick.AddListener((UnityAction)(() => RuTogglePanel()));
                        btn.interactable = true;
                    }
                    catch { }
                }

                _ruEntryRoot = clone;
                _ruTmpTpl = tmpTpl;
                _ruTplName = editLayout.name;
                _ruActivateAt = Time.unscaledTime + 0.1f;
                try { clone.SetActive(false); } catch { }

                Transform panelParent = menu.transform.parent;
                if (panelParent == null) panelParent = menu.transform;
                RuBuildPanel(panelParent);

                RuLog("built entry=1 icon=" + iconCount + " btn=" + (btn != null ? 1 : 0) + " tmp=" + (tmpTpl != null ? 1 : 0) +
                      " panel=" + (_ruPanel != null ? 1 : 0) + " template=" + _ruTplName);
            }
            catch (Exception e) { RuWarn("entry_err " + e.GetType().Name + ":" + NuTrim(e.Message, 100)); }
        }

        private void RuBuildPanel(Transform parent)
        {
            try
            {
                if (parent == null) return;
                RuEnsureSprites();
                if (_ruTmpTpl != null)
                {
                    _nuFontSrc = _ruTmpTpl;
                    try { if (_ruTmpTpl.font != null) _nuFontAsset = _ruTmpTpl.font; } catch { }
                }
                if (_font == null) { try { _font = CreateFont(); } catch { } }

                GameObject panel = new GameObject(RuPanelName);
                RectTransform prt = panel.AddComponent<RectTransform>();
                panel.transform.SetParent(parent, false);
                // top-right anchored; RuAlignPanelToRoom aligns panel top with Layout_Room top ("房间")
                prt.anchorMin = new Vector2(1f, 1f);
                prt.anchorMax = new Vector2(1f, 1f);
                prt.pivot = new Vector2(1f, 1f);
                prt.anchoredPosition = new Vector2(-104f, -80f);
                prt.sizeDelta = new Vector2(500f, 320f);
                try { prt.SetAsLastSibling(); } catch { }
                Image pbg = panel.AddComponent<Image>();
                if (_ruPanelBgSprite != null)
                {
                    pbg.sprite = _ruPanelBgSprite;
                    pbg.type = Image.Type.Sliced;
                    pbg.pixelsPerUnitMultiplier = 2f;
                    pbg.color = Color.white;
                }
                else pbg.color = new Color(0.05f, 0.085f, 0.12f, 0.97f);
                pbg.raycastTarget = true;

                // brighter text colors so nothing blends into the translucent native panel background
                Color colDim = new Color(0.90f, 0.93f, 0.97f, 1f);
                Color colSmall = new Color(0.86f, 0.90f, 0.95f, 1f);
                RuStyleTmp(NuCloneLabel(panel.transform, "Title", "联机", 30f, -18f, 280f, 32f, 22f, Color.white, TextAlignmentOptions.MidlineLeft),
                    22f, Color.white, TextAlignmentOptions.MidlineLeft);
                RuStyleTmp(NuCloneLabel(panel.transform, "Hint", "输入房主分享的配对码加入房间（此入口仅用于加入，不能开房）", 30f, -54f, 440f, 24f, 13.5f, colDim, TextAlignmentOptions.MidlineLeft),
                    13.5f, colDim, TextAlignmentOptions.MidlineLeft);
                RuStyleTmp(NuCloneLabel(panel.transform, "CodeLabel", "配对码", 30f, -98f, 140f, 24f, 15f, Color.white, TextAlignmentOptions.MidlineLeft),
                    15f, Color.white, TextAlignmentOptions.MidlineLeft);
                _ruInput = NuCreateInput(panel.transform, _ruBtnSecondarySprite, 30f, -126f, 270f, 48f);
                _ruInputHooked = false;
                _ruLegacyWorks = false;
                _ruFeedWriting = false;
                _ruPendKind = 0;
                _ruPendBase = "";
                RuHookJoinInput();
                TextMeshProUGUI joinLabel = null;
                _ruJoinBtn = RuMakeButton(panel.transform, _ruBtnPrimarySprite, "RPV2_RoomJoinBtn", "加入", true,
                    320f, -126f, 150f, 48f, (UnityAction)(() => RuOnJoinClicked()), out joinLabel);
                _ruStatusTmp = NuCloneLabel(panel.transform, "Status", "", 30f, -190f, 440f, 54f, 13.5f, colSmall, TextAlignmentOptions.TopLeft);
                RuStyleTmp(_ruStatusTmp, 13.5f, colSmall, TextAlignmentOptions.TopLeft);
                TextMeshProUGUI closeLabel = null;
                _ruCloseBtn = RuMakeButton(panel.transform, _ruBtnSecondarySprite, "RPV2_RoomCloseBtn", "关闭", false,
                    30f, -256f, 150f, 44f, (UnityAction)(() => RuClosePanel()), out closeLabel);
                panel.SetActive(false);
                _ruPanel = panel;
                _ruLastAlignY = float.NaN;
                RuAlignPanelToRoom();
                RuUpdatePanel();
                RuLog("panel_built bg=" + (_ruPanelBgSprite != null ? 1 : 0) + " font=" + (_ruFontOk() ? 1 : 0) +
                      " input=" + (_ruInput != null ? 1 : 0) + " join=" + (_ruJoinBtn != null ? 1 : 0) + " close=" + (_ruCloseBtn != null ? 1 : 0));
            }
            catch (Exception e) { RuWarn("panel_err " + e.GetType().Name + ":" + NuTrim(e.Message, 100)); }
        }

        private bool _ruFontOk()
        {
            try { return _ruTmpTpl != null && _ruTmpTpl.font != null; } catch { return false; }
        }

        // The right-menu label TMP is a single-line 12px template (wrap off, big lineSpacing, autoSize off).
        // Normalize every cloned panel label so glyphs are not clipped / spaced oddly ("字少一半").
        private static void RuStyleTmp(TextMeshProUGUI tmp, float size, Color color, TextAlignmentOptions align)
        {
            if (tmp == null) return;
            try { tmp.enableAutoSizing = false; } catch { }
            try { tmp.fontSize = size; } catch { }
            try { tmp.enableWordWrapping = true; } catch { }
            try { tmp.overflowMode = TextOverflowModes.Overflow; } catch { }
            try { tmp.lineSpacing = 0f; } catch { }
            try { tmp.paragraphSpacing = 0f; } catch { }
            try { tmp.characterSpacing = 0f; } catch { }
            try { tmp.wordSpacing = 0f; } catch { }
            try { tmp.margin = Vector4.zero; } catch { }
            try { tmp.alignment = align; } catch { }
            try { tmp.color = color; } catch { }
            try { tmp.alpha = 1f; } catch { }
            try { tmp.raycastTarget = false; } catch { }
        }

        // Align the join panel's top-right pivot with the top-left of Layout_Room (the grey "房间" capsule),
        // 24px to its left. Uses world positions (TransformPoint + prt.position) so it is independent of the
        // panel parent's rect/pivot/anchor quirks (d285r computed y=-790 via parent rect.yMax -> panel off-screen).
        // d329: the game's UI side-swap setting (UiSettingsData.SideSwapMode) mirrors the room UI and moves
        // Layout_Room (the grey "房间" capsule) to the LEFT edge of the screen. The panel used to always open
        // to the capsule's LEFT, so in swapped mode its 500-wide body sat completely off-screen and only the
        // right border peeked out at the screen edge. Detect which half the capsule is in and mirror.
        private static bool RuMenuOnLeft(RectTransform layoutRt)
        {
            try
            {
                if (layoutRt == null) return false;
                Vector3 wp = layoutRt.TransformPoint(layoutRt.rect.center);
                Canvas c = null;
                try { c = layoutRt.GetComponentInParent<Canvas>(); } catch { }
                Camera cam = null;
                try { if (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay) cam = c.worldCamera; } catch { }
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, wp);
                return sp.x < Screen.width * 0.5f;
            }
            catch { return false; }
        }

        private void RuAlignPanelToRoom()
        {
            try
            {
                if (_ruPanel == null) return;
                RectTransform prt = _ruPanel.GetComponent<RectTransform>();
                if (prt == null) return;
                RectTransform layoutRt = _ruLayoutRt;
                if (layoutRt == null)
                {
                    try
                    {
                        Transform menu = RuFindRightMenu();
                        if (menu != null)
                        {
                            Transform lay = menu.Find("Body/Layout_Room");
                            if (lay == null) lay = RuFindDeepName(menu, "Layout_Room");
                            if (lay != null) layoutRt = lay.GetComponent<RectTransform>();
                        }
                    }
                    catch { }
                }
                if (layoutRt == null)
                {
                    prt.anchorMin = new Vector2(1f, 1f);
                    prt.anchorMax = new Vector2(1f, 1f);
                    prt.pivot = new Vector2(1f, 1f);
                    prt.anchoredPosition = new Vector2(-104f, -80f);
                    return;
                }
                // pivot/anchor on the capsule side: right edge when the menu is on the right, left edge when swapped
                bool onLeft = RuMenuOnLeft(layoutRt);
                float px = onLeft ? 0f : 1f;
                prt.anchorMin = new Vector2(px, 1f);
                prt.anchorMax = new Vector2(px, 1f);
                prt.pivot = new Vector2(px, 1f);
                Vector3 target = onLeft
                    ? layoutRt.TransformPoint(new Vector3(layoutRt.rect.xMax + 24f, layoutRt.rect.yMax, 0f))
                    : layoutRt.TransformPoint(new Vector3(layoutRt.rect.xMin - 24f, layoutRt.rect.yMax, 0f));
                Vector3 cur = prt.position;
                prt.position = new Vector3(target.x, target.y, cur.z);
                Vector2 ap = prt.anchoredPosition;
                if (float.IsNaN(_ruLastAlignY) || Math.Abs(_ruLastAlignY - ap.y) > 0.5f)
                {
                    _ruLastAlignY = ap.y;
                    RuLog("panel_align side=" + (onLeft ? "left" : "right") + " y=" + ap.y.ToString("0.#") + " x=" + ap.x.ToString("0.#") +
                          " top=Layout_Room_top world=(" + target.x.ToString("0") + "," + target.y.ToString("0") + ")");
                }
            }
            catch (Exception e) { RuWarn("panel_align_err " + e.GetType().Name); }
        }

        private Button RuMakeButton(Transform parent, Sprite sprite, string name, string text, bool primary,
                                    float x, float y, float w, float h, UnityAction onClick, out TextMeshProUGUI label)
        {
            label = null;
            try
            {
                GameObject go = new GameObject(name);
                RectTransform rt = go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                NuRect(go, x, y, w, h);
                Image img = go.AddComponent<Image>();
                if (sprite != null)
                {
                    // 9-slice with natural cap size (ppuMult = spriteHeight / rectHeight): the star/diamond
                    // decorations at both ends keep their original aspect; only the middle section stretches.
                    img.sprite = sprite;
                    img.type = Image.Type.Sliced;
                    float mult = 1f;
                    try { float sh = sprite.rect.height; if (sh > 1f && h > 1f) mult = sh / h; } catch { }
                    img.pixelsPerUnitMultiplier = mult;
                    img.color = Color.white;
                }
                else
                {
                    img.color = primary ? new Color(0.9f, 0.93f, 0.96f, 1f) : new Color(0.12f, 0.18f, 0.24f, 0.95f);
                }
                img.raycastTarget = true;
                Button btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                btn.transition = Selectable.Transition.ColorTint;
                try
                {
                    ColorBlock cb = btn.colors;
                    cb.normalColor = Color.white;
                    cb.highlightedColor = new Color(0.95f, 0.97f, 1f, 1f);
                    cb.pressedColor = new Color(0.82f, 0.86f, 0.9f, 1f);
                    cb.selectedColor = Color.white;
                    cb.disabledColor = new Color(1f, 1f, 1f, 0.5f);
                    cb.colorMultiplier = 1f;
                    cb.fadeDuration = 0.08f;
                    btn.colors = cb;
                }
                catch { }
                btn.onClick.RemoveAllListeners();
                if (onClick != null) btn.onClick.AddListener(onClick);
                label = NuCloneLabel(go.transform, "Label", text, 0f, 0f, w, h, primary ? 16f : 15f,
                    primary ? new Color32(12, 12, 12, 255) : Color.white, TextAlignmentOptions.Center);
                if (label != null)
                {
                    try
                    {
                        RuStyleTmp(label, primary ? 16f : 15f, primary ? new Color32(12, 12, 12, 255) : Color.white, TextAlignmentOptions.Center);
                        label.raycastTarget = false;
                        RectTransform lrt = label.GetComponent<RectTransform>();
                        if (lrt != null)
                        {
                            lrt.anchorMin = new Vector2(0f, 0f);
                            lrt.anchorMax = new Vector2(1f, 1f);
                            lrt.offsetMin = Vector2.zero;
                            lrt.offsetMax = Vector2.zero;
                        }
                    }
                    catch { }
                }
                return btn;
            }
            catch (Exception e) { RuWarn("button_err " + e.GetType().Name); return null; }
        }

        private void RuTogglePanel()
        {
            try
            {
                _ruOpen = !_ruOpen;
                RuLog("panel=" + (_ruOpen ? "open" : "close"));
                if (_ruPanel != null)
                {
                    try { _ruPanel.SetActive(_ruOpen); } catch { }
                    if (_ruOpen)
                    {
                        try { _ruPanel.transform.SetAsLastSibling(); } catch { }
                        RuAlignPanelToRoom();
                        RuUpdatePanel();
                        RuFocusJoinInput("toggle_open");
                    }
                }
            }
            catch (Exception e) { RuWarn("toggle_err " + e.GetType().Name); }
        }

        private void RuClosePanel()
        {
            try
            {
                bool was = _ruOpen || (_ruPanel != null && _ruPanel.activeSelf);
                _ruOpen = false;
                _ruKeyArmed = false;
                try { if (_ruInput != null) _ruInput.DeactivateInputField(); } catch { }
                if (_ruPanel != null) { try { _ruPanel.SetActive(false); } catch { } }
                if (was) RuLog("panel=close");
            }
            catch { }
        }

        // d292: hook the join InputField once: native-change detection + explicit click-to-focus.
        private void RuHookJoinInput()
        {
            try
            {
                if (_ruInput == null || _ruInputHooked) return;
                _ruInputHooked = true;
                _ruInput.onValueChanged.AddListener((UnityAction<string>)(v =>
                {
                    try
                    {
                        if (_ruFeedWriting) return;
                        // native InputField changed the text on its own -> it works; our fallback stays off
                        _ruLegacyWorks = true;
                        _ruPendKind = 0;
                        float now = Time.unscaledTime;
                        if (now >= _ruNativeLogAt)
                        {
                            _ruNativeLogAt = now + 0.5f;
                            RuLog("input_native len=" + ((v ?? "").Length));
                        }
                    }
                    catch { }
                }));
                GameObject go = null;
                try { go = _ruInput.gameObject; } catch { }
                if (go != null)
                {
                    EventTrigger et = null;
                    try { et = go.GetComponent<EventTrigger>(); } catch { }
                    if (et == null) { try { et = go.AddComponent<EventTrigger>(); } catch { } }
                    if (et != null)
                    {
                        try
                        {
                            if (et.triggers == null) et.triggers = new Il2CppSystem.Collections.Generic.List<EventTrigger.Entry>();
                            EventTrigger.Entry down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
                            down.callback.AddListener((UnityAction<BaseEventData>)(_ => RuFocusJoinInput("click")));
                            et.triggers.Add(down);
                        }
                        catch { }
                    }
                }
            }
            catch (Exception e) { RuWarn("input_hook_err " + e.GetType().Name); }
        }

        private void RuFocusJoinInput(string why)
        {
            try
            {
                if (_ruInput == null) return;
                if (_ruPanel == null || !_ruPanel.activeInHierarchy) return;
                bool inter = false; try { inter = _ruInput.interactable; } catch { }
                if (!inter) { _ruKeyArmed = false; RuLog("input_focus skip why=" + why + " interactable=0"); return; }
                // d293: arm the key feed for as long as the panel is open — do not wait for EventSystem selection.
                _ruKeyArmed = true;
                EventSystem es = null; try { es = EventSystem.current; } catch { }
                if (es == null) { RuLog("input_focus skip why=" + why + " es=0 armed=1"); return; }
                try { es.SetSelectedGameObject(_ruInput.gameObject); } catch { }
                try { _ruInput.ActivateInputField(); } catch { }
                bool sel = false, selPtr = false, foc = false;
                string selName = "-";
                try
                {
                    GameObject cur = es.currentSelectedGameObject;
                    if (cur == null) selName = "null";
                    else
                    {
                        selName = cur.name ?? "-";
                        sel = cur == _ruInput.gameObject;
                        try { selPtr = GameBridge.PtrOf(cur) == GameBridge.PtrOf(_ruInput.gameObject); } catch { }
                    }
                }
                catch { }
                try { foc = _ruInput.isFocused; } catch { }
                RuLog("input_focus why=" + why + " sel=" + (sel ? 1 : 0) + " sel_ptr=" + (selPtr ? 1 : 0) +
                      " sel_name=" + selName + " focus=" + (foc ? 1 : 0) + " armed=1");
            }
            catch (Exception e) { RuWarn("input_focus_err " + e.GetType().Name); }
        }

        private static char RuKeyChar(Keyboard kb)
        {
            if (kb == null) return '\0';
            if (kb.digit0Key.wasPressedThisFrame) return '0';
            if (kb.digit1Key.wasPressedThisFrame) return '1';
            if (kb.digit2Key.wasPressedThisFrame) return '2';
            if (kb.digit3Key.wasPressedThisFrame) return '3';
            if (kb.digit4Key.wasPressedThisFrame) return '4';
            if (kb.digit5Key.wasPressedThisFrame) return '5';
            if (kb.digit6Key.wasPressedThisFrame) return '6';
            if (kb.digit7Key.wasPressedThisFrame) return '7';
            if (kb.digit8Key.wasPressedThisFrame) return '8';
            if (kb.digit9Key.wasPressedThisFrame) return '9';
            if (kb.numpad0Key.wasPressedThisFrame) return '0';
            if (kb.numpad1Key.wasPressedThisFrame) return '1';
            if (kb.numpad2Key.wasPressedThisFrame) return '2';
            if (kb.numpad3Key.wasPressedThisFrame) return '3';
            if (kb.numpad4Key.wasPressedThisFrame) return '4';
            if (kb.numpad5Key.wasPressedThisFrame) return '5';
            if (kb.numpad6Key.wasPressedThisFrame) return '6';
            if (kb.numpad7Key.wasPressedThisFrame) return '7';
            if (kb.numpad8Key.wasPressedThisFrame) return '8';
            if (kb.numpad9Key.wasPressedThisFrame) return '9';
            if (kb.aKey.wasPressedThisFrame) return 'A';
            if (kb.bKey.wasPressedThisFrame) return 'B';
            if (kb.cKey.wasPressedThisFrame) return 'C';
            if (kb.dKey.wasPressedThisFrame) return 'D';
            if (kb.eKey.wasPressedThisFrame) return 'E';
            if (kb.fKey.wasPressedThisFrame) return 'F';
            if (kb.gKey.wasPressedThisFrame) return 'G';
            if (kb.hKey.wasPressedThisFrame) return 'H';
            if (kb.iKey.wasPressedThisFrame) return 'I';
            if (kb.jKey.wasPressedThisFrame) return 'J';
            if (kb.kKey.wasPressedThisFrame) return 'K';
            if (kb.lKey.wasPressedThisFrame) return 'L';
            if (kb.mKey.wasPressedThisFrame) return 'M';
            if (kb.nKey.wasPressedThisFrame) return 'N';
            if (kb.oKey.wasPressedThisFrame) return 'O';
            if (kb.pKey.wasPressedThisFrame) return 'P';
            if (kb.qKey.wasPressedThisFrame) return 'Q';
            if (kb.rKey.wasPressedThisFrame) return 'R';
            if (kb.sKey.wasPressedThisFrame) return 'S';
            if (kb.tKey.wasPressedThisFrame) return 'T';
            if (kb.uKey.wasPressedThisFrame) return 'U';
            if (kb.vKey.wasPressedThisFrame) return 'V';
            if (kb.wKey.wasPressedThisFrame) return 'W';
            if (kb.xKey.wasPressedThisFrame) return 'X';
            if (kb.yKey.wasPressedThisFrame) return 'Y';
            if (kb.zKey.wasPressedThisFrame) return 'Z';
            return '\0';
        }

        private void SetJoinText(string nt, int caret)
        {
            try
            {
                nt = nt ?? "";
                if (nt.Length > 32) nt = nt.Substring(0, 32);
                _ruFeedWriting = true;
                _ruInput.text = nt;
                try { _ruInput.caretPosition = Mathf.Clamp(caret, 0, nt.Length); } catch { }
                try { _ruInput.ForceLabelUpdate(); } catch { }
                _ruFeedWriting = false;
                float now = Time.unscaledTime;
                if (now >= _ruFeedLogAt)
                {
                    _ruFeedLogAt = now + 0.5f;
                    RuLog("input_feed len=" + nt.Length);
                }
            }
            catch { _ruFeedWriting = false; }
        }

        // d295/d296: wait-and-see fallback (Input System + legacy InputField).
        // Observe a key -> pending (baseline text). If text changes natively, mark legacy OK and never feed
        // again; otherwise feed the held key ourselves once the grace window (focused field) has elapsed or
        // immediately when the field is not focused (native input dead in that state).
        private void FeedJoinKeys()
        {
            try
            {
                if (_ruInput == null || !_ruInputHooked) return;
                if (!_ruKeyArmed) return;
                if (_ruInput.interactable == false) return;
                string cur = _ruInput.text ?? "";
                if (_ruPendKind != 0)
                {
                    int kind = _ruPendKind;
                    char pch = _ruPendChar;
                    string baseText = _ruPendBase ?? "";
                    if (cur != baseText)
                    {
                        _ruPendKind = 0;
                        _ruLegacyWorks = true;
                        float nw = Time.unscaledTime;
                        if (nw >= _ruNativeLogAt) { _ruNativeLogAt = nw + 0.5f; RuLog("input_native ok len=" + cur.Length); }
                        return;
                    }
                    if (_ruLegacyWorks) { _ruPendKind = 0; return; }
                    bool foc = false; try { foc = _ruInput.isFocused; } catch { }
                    float grace = kind == 3 ? 0.40f : 0.15f;
                    if (foc && (Time.unscaledTime - _ruPendAt) < grace) return;
                    _ruPendKind = 0;
                    if (kind == 1 && pch != '\0' && cur.Length < 32)
                    {
                        SetJoinText(cur + pch, cur.Length + 1);
                        cur = _ruInput.text ?? "";
                        RuLog("input_fallback key foc=" + (foc ? 1 : 0));
                    }
                    else if (kind == 2 && cur.Length > 0)
                    {
                        SetJoinText(cur.Substring(0, cur.Length - 1), cur.Length - 1);
                        cur = _ruInput.text ?? "";
                        RuLog("input_fallback backspace foc=" + (foc ? 1 : 0));
                    }
                    else if (kind == 3)
                    {
                        string clip = null; try { clip = GUIUtility.systemCopyBuffer; } catch { }
                        if (!string.IsNullOrEmpty(clip))
                        {
                            var sb = new System.Text.StringBuilder();
                            foreach (char ch in clip)
                            {
                                char u = char.ToUpperInvariant(ch);
                                if ((u >= '0' && u <= '9') || (u >= 'A' && u <= 'Z')) sb.Append(u);
                            }
                            string nt = cur + sb.ToString();
                            if (nt.Length > 32) nt = nt.Substring(0, 32);
                            if (nt.Length > cur.Length)
                            {
                                SetJoinText(nt, nt.Length);
                                cur = _ruInput.text ?? "";
                                RuLog("input_fallback paste add=" + (nt.Length - cur.Length) + " foc=" + (foc ? 1 : 0));
                            }
                        }
                    }
                }
                if (_ruLegacyWorks) return;
                Keyboard kb = null; try { kb = Keyboard.current; } catch { }
                if (kb == null) return;
                bool ctrl = false;
                try { ctrl = kb.ctrlKey.isPressed || kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed; } catch { }
                if (ctrl)
                {
                    if (kb.vKey.wasPressedThisFrame) { _ruPendKind = 3; _ruPendBase = cur; _ruPendAt = Time.unscaledTime; }
                    return;
                }
                if (kb.escapeKey.wasPressedThisFrame)
                {
                    _ruKeyArmed = false;
                    try { _ruInput.DeactivateInputField(); } catch { }
                    RuLog("input_key esc disarm=1");
                    return;
                }
                if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
                {
                    RuLog("input_key enter len=" + cur.Length);
                    RuFocusJoinInput("enter_refocus");
                    RuOnJoinClicked();
                    return;
                }
                if (kb.backspaceKey.wasPressedThisFrame)
                {
                    _ruPendKind = 2;
                    _ruPendBase = cur;
                    _ruPendAt = Time.unscaledTime;
                    return;
                }
                char c = RuKeyChar(kb);
                if (c != '\0' && cur.Length < 32)
                {
                    _ruPendKind = 1;
                    _ruPendChar = c;
                    _ruPendBase = cur;
                    _ruPendAt = Time.unscaledTime;
                }
            }
            catch { }
        }

        private void RuOnJoinClicked()
        {
            try
            {
                if (_lobbyId != 0 || _lobbyPending)
                {
                    _joinFailed = true;
                    _joinReason = "hosting";
                    RuLog("join_block reason=hosting lobby=" + _lobbyId + " pending=" + (_lobbyPending ? 1 : 0));
                    RuUpdatePanel();
                    return;
                }
                string code = _ruInput != null ? (_ruInput.text ?? "") : "";
                RuLog("click join len=" + code.Length);
                _joinFailed = false;
                _joinReason = "";
                StartJoinFromRoom(code);
                RuUpdatePanel();
            }
            catch (Exception e) { RuWarn("join_click_err " + e.GetType().Name); }
        }

        private void RuUpdatePanel()
        {
            try
            {
                if (_ruPanel == null) return;
                bool hosting = _lobbyId != 0 || _lobbyPending;
                bool pendingJoin = _joinSyncPending;
                bool joined = _joinedLobbyId != 0;
                bool guest = false; try { guest = GuestSession.Guest; } catch { }
                string msg;
                if (hosting) msg = "当前正在开房，请先关闭房间后再加入（此入口仅用于客人加入）";
                else if (pendingJoin) msg = "正在加入房间…";
                else if (guest) msg = "已连接房主，正在进入房主房间…";
                else if (joined) msg = "已进厅，等待房主发送房间数据…";
                else if (_joinFailed) msg = "加入失败：" + NuReasonText(string.IsNullOrEmpty(_joinReason) ? "?" : _joinReason);
                else msg = "输入房主分享的配对码后点“加入”。此入口只用于加入房间，不能开房。";
                NuSetText(_ruStatusTmp, msg);
                bool canInput = !hosting && !pendingJoin && !joined && !guest && !EnterRoom.Busy;
                if (_ruJoinBtn != null) { try { _ruJoinBtn.interactable = canInput; } catch { } }
                if (_ruInput != null) { try { _ruInput.interactable = canInput; } catch { } }
                if (_ruCloseBtn != null) { try { _ruCloseBtn.interactable = true; } catch { } }
            }
            catch { }
        }
    }
}
