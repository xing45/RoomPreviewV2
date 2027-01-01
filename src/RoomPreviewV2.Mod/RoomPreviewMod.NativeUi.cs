// Native edit-scene UI for RoomPreviewV2.
// Built by cloning the game's own edit-scene UI nodes (save/cancel footer buttons, inventory close button,
// scale-window 9-slice background) so sprites / TMP fonts / colors / nine-slice settings are the real native ones.
// Entry inside the red box = P_RoomEditUIParentObject/Body/Header/TopRightLayout, left of the native "恢复房间"
// button: "联机装修" button has the same 166x56 size/layout as the native restore button. To its LEFT: status text
// (未联机/创建中…/加入中…/加入失败) while no room is open, or native multiplayer icons (40x40 circular Mask BGImage +
// RawImage IconImage/DummyImage, same structure as P_RoomMultiUserIcon) once a room is open/connected. Avatars are
// display-only; the pill toggles the panel; the panel opens on the RIGHT under the entry.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RoomPreview
{
    public partial class RoomPreviewMod
    {
        private const string NuAvatarBarName = "RPV2_AvatarBar";
        private const string NuPanelName = "RPV2_NativePanel";
        private const float NuPanelW = 500f;
        private const float NuPanelH = 340f;

        private int _nuState;                 // 0 idle, 1 waiting for deferred destroys, 2 ready
        private float _nuFinalizeAt;
        private float _nuNextScanAt;
        private float _nuNextStateAt;
        private float _nuNextErrLogAt;

        private GameObject _nuEntry;          // avatar bar root in the title bar (red box)
        private GameObject _nuPanel;
        private TextMeshProUGUI _nuFontSrc;
        private TMP_FontAsset _nuFontAsset;

        // native-style multiplayer avatar icons (40x40 circular mask like P_RoomMultiUserIcon) + labeled entry pill
        private GameObject _nuAvatarBar;
        private RectTransform _nuEntryPillRt;
        private TextMeshProUGUI _nuEntryStatusTmp;
        private string _nuEntryModeKey = "";
        private const int NuMaxPeers = 3; // d314: host + up to 3 guests
        private GameObject _nuAvatarSlotSelf;
        private RawImage _nuAvatarSelfIcon;
        private RawImage _nuAvatarSelfDummy;
        private Texture2D _nuAvatarSelfTex;
        private string _nuAvatarSelfKey = "";
        private readonly GameObject[] _nuAvatarPeerSlots = new GameObject[3];
        private readonly RawImage[] _nuAvatarPeerIcons = new RawImage[3];
        private readonly RawImage[] _nuAvatarPeerDummies = new RawImage[3];
        private readonly Texture2D[] _nuAvatarPeerTexs = new Texture2D[3];
        private readonly string[] _nuAvatarPeerKeys = new string[3];
        private readonly string[] _nuAvatarPeerWhos = new string[3];
        private int _nuAvatarPeerN = -1;
        private float _nuAvatarNextAt;

        private TextMeshProUGUI _nuTitle;
        private TextMeshProUGUI _nuStatus;
        private TextMeshProUGUI _nuOnline;
        private TextMeshProUGUI _nuCode;
        private TextMeshProUGUI _nuHostLabel;
        private TextMeshProUGUI _nuCloseLabel;
        private TextMeshProUGUI _nuCopyLabel;
        private TextMeshProUGUI _nuResetLabel;

        private Button _nuHostBtn;
        private Button _nuCloseBtn;
        private Button _nuCopyBtn;
        private Button _nuResetBtn;
        private readonly List<GameObject> _nuActivate = new List<GameObject>();
        // d312: guest edit footer - native 保存 hidden; native 取消 kept visible and repurposed as 「离开」
        // (d311 cloned a new button under ButtonsLayout, which never showed in the guest edit scene).
        private Transform _nuNatSaveT;
        private Transform _nuNatCancelT;
        private Button _nuGuestLeaveBtn;            // native cancel's UnityEngine.UI.Button (onClick replaced)
        private TextMeshProUGUI _nuGuestLeaveLabel; // native cancel's TMP label (text overridden)
        private UnityAction _nuGuestLeaveAct;
        private bool _nuGuestCancelHooked;
        private bool _nuGuestSaveHidden;
        private string _nuGuestCancelOrigText;
        private string _nuGuestFooterKey = "";
        // d313: host save button (native 保存) + whether we forced it interactable for remote ops.
        private Button _nuSaveBtn;
        private bool _nuSaveForceLogged;

        private bool _nuOpen;
        private bool _nuWasEdit;
        private int _nuEditGoneFrames;
        private static bool _nuTmpWarmed;
        private static Sprite _nuPillSprite;
        private static Sprite _nuHouseSprite;
        private static Sprite _nuAvatarCircleSprite;
        private static Texture2D _nuAvatarDummyTex;
        private int _nuStripCount;
        private int _nuKeepCount;
        private string _nuStripSample = "";
        private string _nuEntryTplName;

        private static byte[] NuEmbeddedBytes(string res)
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream st = asm.GetManifestResourceStream(res))
                {
                    if (st == null) return null;
                    byte[] bytes = new byte[st.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int n = st.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    return bytes;
                }
            }
            catch { return null; }
        }

        private static Sprite NuEmbeddedSprite(string res, Vector4 border)
        {
            try
            {
                byte[] bytes = NuEmbeddedBytes(res);
                if (bytes == null || bytes.Length == 0) return null;
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, bytes)) return null;
                tex.name = res;
                tex.hideFlags = HideFlags.HideAndDontSave;
                Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
                if (sp != null) sp.hideFlags = HideFlags.HideAndDontSave;
                return sp;
            }
            catch { return null; }
        }

        private static Texture2D NuEmbeddedTexture(string res)
        {
            try
            {
                byte[] bytes = NuEmbeddedBytes(res);
                if (bytes == null || bytes.Length == 0) return null;
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, bytes)) return null;
                tex.name = res;
                tex.hideFlags = HideFlags.HideAndDontSave;
                return tex;
            }
            catch { return null; }
        }

        private void NuEnsureEmbeddedSprites()
        {
            // Runtime-created textures/sprites can be collected on scene unload (d285f log: second edit entry
            // printed circle=0 dummy=0 because the old static cache was dead). HideAndDontSave + null-check reload.
            bool reload = false;
            if (_nuPillSprite == null) { _nuPillSprite = NuEmbeddedSprite("RoomPreviewV2.Assets.T_AmbientMenu_Outside_3Button.png", new Vector4(80f, 0f, 80f, 0f)); reload = true; }
            if (_nuHouseSprite == null) { _nuHouseSprite = NuEmbeddedSprite("RoomPreviewV2.Assets.T_Icon_WorkshopItem_Room_On.png", Vector4.zero); reload = true; }
            if (_nuAvatarCircleSprite == null) { _nuAvatarCircleSprite = NuEmbeddedSprite("RoomPreviewV2.Assets.T_UserIcon_BG_Circle.png", Vector4.zero); reload = true; }
            if (_nuAvatarDummyTex == null) { _nuAvatarDummyTex = NuEmbeddedTexture("RoomPreviewV2.Assets.T_UserIcon_Dummy.png"); reload = true; }
            if (!reload) return;
            try
            {
                MLog("native_ui sprites pill=" + (_nuPillSprite != null ? 1 : 0) + " house=" + (_nuHouseSprite != null ? 1 : 0) +
                     " avatar_circle=" + (_nuAvatarCircleSprite != null ? 1 : 0) + " dummy=" + (_nuAvatarDummyTex != null ? 1 : 0));
            }
            catch { }
        }

        private void NuLog(string s)
        {
            try { MLog("native_ui " + s); } catch { }
        }

        private void NuWarn(string s)
        {
            try
            {
                if (Time.unscaledTime < _nuNextErrLogAt) return;
                _nuNextErrLogAt = Time.unscaledTime + 2f;
                GameBridge.Log("native_ui_warn " + s);
            }
            catch { }
        }

        private static string NuTrim(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace('\n', ' ').Replace('\r', ' ');
            if (s.Length > max) s = s.Substring(0, max);
            return s;
        }

        // ---------------------------------------------------------------- tick
        private void NativeUiTick()
        {
            try
            {
                if (_v2ConflictBlocked) return;
                string scene = "";
                try { scene = GameBridge.ActiveSceneName() ?? ""; } catch { }
                bool edit = false;
                try { edit = GameBridge.IsEditSceneLoaded() || scene == "S_RoomEditScene"; } catch { }
                if (edit)
                {
                    _nuWasEdit = true;
                    _nuEditGoneFrames = 0;
                }
                else
                {
                    // Leaving the edit scene (cancel / save / restore / exit) ends the multiplayer room:
                    // hosting/joining only lives in the edit scene. 2-frame debounce like P20.
                    if (_nuWasEdit)
                    {
                        _nuEditGoneFrames++;
                        if (_nuEditGoneFrames >= 2)
                        {
                            _nuWasEdit = false;
                            _nuEditGoneFrames = 0;
                            try { AutoCloseSessionOnEditExit(); } catch { }
                        }
                    }
                    if (_nuState != 0) NuResetState("scene=" + scene);
                    _nuNextScanAt = 0f;
                    return;
                }

                // S_RoomEditScene is loaded additively (the active scene stays S_RoomScene), so every edit
                // check must use IsEditSceneLoaded().

                if (_nuState == 1)
                {
                    if (Time.unscaledTime < _nuFinalizeAt) return;
                    if (NuFinalize()) _nuState = 2;
                    else NuResetState("finalize_fail");
                    return;
                }
                if (_nuState == 2)
                {
                    if (_nuEntry == null || _nuPanel == null)
                    {
                        NuResetState("destroyed");
                        return;
                    }
                    if (Time.unscaledTime >= _nuNextStateAt)
                    {
                        _nuNextStateAt = Time.unscaledTime + 0.15f;
                        NuPlacePanelSide();
                        NuApplyState();
                        NuTickAvatarUi();
                    }
                    try { EditGateTick(); } catch { }
                    return;
                }

                if (Time.unscaledTime < _nuNextScanAt) return;
                _nuNextScanAt = Time.unscaledTime + 0.5f;
                NuBuild();
            }
            catch (Exception e)
            {
                NuWarn("tick_err " + e.GetType().Name + ":" + NuTrim(e.Message, 120));
            }
        }

        private void AutoCloseSessionOnEditExit()
        {
            bool hosting = _lobbyId != 0 || _lobbyPending;
            bool joined = _joinedLobbyId != 0 || _joinSyncPending;
            bool guest = false; try { guest = GuestSession.Guest || P3Link.GuestActive; } catch { }
            bool active = false; try { active = SessionGate.Active; } catch { }
            if (!hosting && !joined && !guest && !active && !_p2pActive) return;
            MLog("edit_left_autoclose hosting=" + (hosting ? 1 : 0) + " joined=" + (joined ? 1 : 0) + " guest=" + (guest ? 1 : 0) +
                 " active=" + (active ? 1 : 0) + " p2p=" + (_p2pActive ? 1 : 0) + " lobby=" + _lobbyId + " joinedLobby=" + _joinedLobbyId);
            ResetRoomState("edit_left_autoclose");
        }

        private void NuResetState(string why)
        {
            try
            {
                if (_nuEntry != null) { try { UnityEngine.Object.Destroy(_nuEntry); } catch { } }
                if (_nuPanel != null) { try { UnityEngine.Object.Destroy(_nuPanel); } catch { } }
            }
            catch { }
            _nuState = 0;
            _nuEntry = null;
            _nuPanel = null;
            _nuPanelSideX = float.NaN;
            _nuAvatarBar = null;
            _nuEntryPillRt = null;
            _nuEntryStatusTmp = null;
            _nuEntryModeKey = "";
            _nuAvatarSlotSelf = null;
            _nuAvatarSelfIcon = null;
            _nuAvatarSelfDummy = null;
            if (_nuAvatarSelfTex != null) { try { UnityEngine.Object.Destroy(_nuAvatarSelfTex); } catch { } }
            _nuAvatarSelfTex = null;
            _nuAvatarSelfKey = "";
            for (int pi = 0; pi < NuMaxPeers; pi++)
            {
                _nuAvatarPeerSlots[pi] = null;
                _nuAvatarPeerIcons[pi] = null;
                _nuAvatarPeerDummies[pi] = null;
                if (_nuAvatarPeerTexs[pi] != null) { try { UnityEngine.Object.Destroy(_nuAvatarPeerTexs[pi]); } catch { } }
                _nuAvatarPeerTexs[pi] = null;
                _nuAvatarPeerKeys[pi] = "";
                _nuAvatarPeerWhos[pi] = "";
            }
            _nuAvatarPeerN = -1;
            _nuAvatarNextAt = 0f;
            _nuFontSrc = null;
            _nuTitle = null;
            _nuStatus = null;
            _nuOnline = null;
            _nuCode = null;
            _nuHostLabel = null;
            _nuCloseLabel = null;
            _nuCopyLabel = null;
            _nuResetLabel = null;
            _nuHostBtn = null;
            _nuCloseBtn = null;
            _nuCopyBtn = null;
            _nuResetBtn = null;
            // d312: undo footer overrides if the UI tears down while still in the edit scene.
            try
            {
                if (_nuGuestSaveHidden && _nuNatSaveT != null) _nuNatSaveT.gameObject.SetActive(true);
                if (_nuGuestCancelHooked && _nuNatCancelT != null) _nuNatCancelT.gameObject.SetActive(true);
                if (_nuGuestLeaveLabel != null && _nuGuestCancelOrigText != null && _nuGuestLeaveLabel.text != _nuGuestCancelOrigText) NuSetText(_nuGuestLeaveLabel, _nuGuestCancelOrigText);
                if (_nuGuestLeaveBtn != null) _nuGuestLeaveBtn.interactable = true;
            }
            catch { }
            _nuGuestCancelHooked = false;
            _nuGuestSaveHidden = false;
            _nuGuestCancelOrigText = null;
            _nuGuestFooterKey = "";
            _nuGuestLeaveAct = null;
            _nuSaveBtn = null;
            _nuSaveForceLogged = false;
            try { FurnitureSync.ClearHostRemoteDirty("native_ui_reset"); } catch { }
            _nuNatSaveT = null;
            _nuNatCancelT = null;
            _nuGuestLeaveBtn = null;
            _nuGuestLeaveLabel = null;
            _nuActivate.Clear();
            _nuOpen = false;
            _nuFinalizeAt = 0f;
            try { MLog("native_ui reset " + (why ?? "-")); } catch { }
        }

        // ---------------------------------------------------------------- lookup helpers
        private static Transform NuFindEditRoot()
        {
            try
            {
                GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (int i = 0; all != null && i < all.Length; i++)
                {
                    GameObject go = all[i];
                    if (go == null) continue;
                    string n = go.name;
                    if (n != "P_RoomEditUIParentObject") continue;
                    if (!go.activeInHierarchy) continue;
                    try
                    {
                        var sc = go.scene;
                        if (!sc.IsValid() || !sc.isLoaded) continue;
                    }
                    catch { }
                    return go.transform;
                }
            }
            catch { }
            return null;
        }

        private static Transform NuFindDeep(Transform root, string name)
        {
            if (root == null) return null;
            try
            {
                if (root.name == name) return root;
                int n = root.childCount;
                for (int i = 0; i < n; i++)
                {
                    Transform c = null;
                    try { c = root.GetChild(i); } catch { }
                    if (c == null) continue;
                    Transform r = NuFindDeep(c, name);
                    if (r != null) return r;
                }
            }
            catch { }
            return null;
        }


        private static Sprite NuFindSpriteIn(Transform root, string subtree, string spriteName)
        {
            try
            {
                Transform t = NuFindDeep(root, subtree);
                if (t == null) return null;
                Image[] imgs = t.GetComponentsInChildren<Image>(true);
                for (int i = 0; imgs != null && i < imgs.Length; i++)
                {
                    Image im = imgs[i];
                    if (im == null || im.sprite == null) continue;
                    string sn = im.sprite.name ?? "";
                    if (sn == spriteName) return im.sprite;
                }
            }
            catch { }
            return null;
        }

        private static Sprite NuFindSpriteByName(string name)
        {
            try
            {
                Sprite[] arr = Resources.FindObjectsOfTypeAll<Sprite>();
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    Sprite s = arr[i];
                    if (s != null && s.name == name) return s;
                }
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------- cloning helpers
        private static GameObject NuCloneInactive(Transform tpl, Transform parent, string name)
        {
            if (tpl == null || parent == null) return null;
            bool active = false;
            try { active = tpl.gameObject.activeSelf; } catch { }
            try { if (active) tpl.gameObject.SetActive(false); } catch { }
            GameObject go = null;
            try
            {
                go = UnityEngine.Object.Instantiate(tpl.gameObject, parent, false) as GameObject;
            }
            finally
            {
                if (active) { try { tpl.gameObject.SetActive(true); } catch { } }
            }
            if (go != null)
            {
                go.name = name;
                try { go.SetActive(false); } catch { }
            }
            return go;
        }

        // True only for plain UI widgets we must keep (Image/Button/TMP/Text/layouts...).
        // Do NOT rely on GetType().Name alone: in IL2CPP interop the enumerated MonoBehaviour wrapper
        // can expose a base type; TryCast<T>() resolves the real il2cpp class.
        private static bool NuIsUiBehaviour(MonoBehaviour mb)
        {
            if (mb == null) return true;
            try
            {
                if (mb is Image || mb is RawImage || mb is Button || mb is Toggle || mb is Slider || mb is ScrollRect
                    || mb is Text || mb is InputField || mb is Mask || mb is RectMask2D || mb is LayoutElement
                    || mb is HorizontalLayoutGroup || mb is VerticalLayoutGroup || mb is GridLayoutGroup
                    || mb is ContentSizeFitter || mb is AspectRatioFitter) return true;
                if (mb is TextMeshProUGUI || mb is TMP_InputField) return true;
            }
            catch { }
            try
            {
                if (mb.TryCast<Image>() != null || mb.TryCast<Button>() != null || mb.TryCast<Text>() != null
                    || mb.TryCast<InputField>() != null || mb.TryCast<TextMeshProUGUI>() != null
                    || mb.TryCast<TMP_InputField>() != null) return true;
            }
            catch { }
            string fn = "";
            try { fn = mb.GetType().FullName ?? ""; } catch { }
            if (fn.StartsWith("UnityEngine.UI.", StringComparison.Ordinal)
                || fn.StartsWith("Il2CppTMPro.", StringComparison.Ordinal)
                || fn.StartsWith("TMPro.", StringComparison.Ordinal)) return true;
            return false;
        }

        // Remove every MonoBehaviour except plain UI widgets (keeps Image/Button/TMP/layouts).
        // Object.Destroy is deferred to end of frame; the caller waits one tick before activating the clone.
        private void NuStripLogic(GameObject go)
        {
            if (go == null) return;
            MonoBehaviour[] mbs = null;
            try { mbs = go.GetComponentsInChildren<MonoBehaviour>(true); } catch { }
            if (mbs == null) return;
            for (int i = 0; i < mbs.Length; i++)
            {
                MonoBehaviour mb = mbs[i];
                if (mb == null) continue;
                if (NuIsUiBehaviour(mb)) { _nuKeepCount++; continue; }
                string sn = "";
                try { sn = mb.GetType().Name ?? ""; } catch { }
                if (_nuStripSample.Length < 140) _nuStripSample += (sn.Length > 0 ? sn : "?") + ",";
                try { UnityEngine.Object.Destroy(mb); _nuStripCount++; } catch { }
            }
        }

        private static RectTransform NuRect(GameObject go, float x, float y, float w, float h)
        {
            RectTransform rt = go != null ? go.GetComponent<RectTransform>() : null;
            if (rt == null) return null;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        private TextMeshProUGUI NuCloneLabel(Transform parent, string name, string text,
                                             float x, float y, float w, float h,
                                             float size, Color color, TextAlignmentOptions align)
        {
            GameObject go = null;
            try
            {
                if (_nuFontSrc != null)
                    go = UnityEngine.Object.Instantiate(_nuFontSrc.gameObject, parent, false) as GameObject;
            }
            catch { }
            if (go == null)
            {
                go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                go.AddComponent<TextMeshProUGUI>();
            }
            go.name = name;
            NuStripLogic(go);
            NuRect(go, x, y, w, h);
            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            if (tmp != null)
            {
                NuEnsureFont(tmp);
                tmp.text = text ?? "";
                tmp.fontSize = size;
                tmp.color = color;
                tmp.alignment = align;
                tmp.raycastTarget = false;
            }
            try { go.SetActive(true); } catch { }
            return tmp;
        }

        private static void NuWarmTmp()
        {
            if (_nuTmpWarmed) return;
            _nuTmpWarmed = true;
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(TextMeshProUGUI))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(TMP_FontAsset))); } catch { }
        }

        private void NuEnsureFont(TextMeshProUGUI tmp)
        {
            NuWarmTmp();
            if (tmp == null) return;
            try
            {
                if (tmp.font != null)
                {
                    if (_nuFontAsset == null) _nuFontAsset = tmp.font;
                    return;
                }
                if (_nuFontAsset == null)
                {
                    TextMeshProUGUI[] arr = Resources.FindObjectsOfTypeAll<TextMeshProUGUI>();
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        TextMeshProUGUI t = arr[i];
                        if (t == null) continue;
                        try { if (t.font != null) { _nuFontAsset = t.font; break; } } catch { }
                    }
                }
                if (_nuFontAsset != null) tmp.font = _nuFontAsset;
            }
            catch { }
        }

        private Button NuMakeButton(Transform tpl, Transform parent, bool primary, string name, string text,
                                    float x, float y, float w, float h, UnityAction onClick,
                                    out TextMeshProUGUI label)
        {
            label = null;
            if (tpl == null) return null;
            GameObject go = NuCloneInactive(tpl, parent, name);
            if (go == null) return null;
            NuStripLogic(go);
            NuRect(go, x, y, w, h);

            Button btn = null;
            try { btn = go.GetComponentInChildren<Button>(true); } catch { }
            Image img = null;
            try { img = go.GetComponentInChildren<Image>(true); } catch { }
            TextMeshProUGUI tmp = null;
            try { tmp = go.GetComponentInChildren<TextMeshProUGUI>(true); } catch { }

            if (img != null)
            {
                try { img.color = Color.white; } catch { }
                try { img.raycastTarget = true; } catch { }
            }
            if (tmp != null)
            {
                NuEnsureFont(tmp);
                try
                {
                    tmp.text = text ?? "";
                    tmp.fontSize = primary ? 16f : 15f;
                    tmp.color = primary ? new Color32(12, 12, 12, 255) : Color.white;
                    tmp.alignment = TextAlignmentOptions.Center;
                    tmp.raycastTarget = false;
                }
                catch { }
                label = tmp;
            }
            if (btn != null)
            {
                try
                {
                    if (img != null) btn.targetGraphic = img;
                    btn.onClick.RemoveAllListeners();
                    if (onClick != null) btn.onClick.AddListener(onClick);
                }
                catch { }
            }
            _nuActivate.Add(go);
            return btn;
        }

        // Native P_RoomMultiUserIcon structure: 40x40 root -> BGImage (Image circle + Mask, showMaskGraphic=1)
        // -> IconImage (RawImage avatar) + DummyImage (RawImage T_UserIcon_Dummy). Display-only; the labeled
        // "联机装修" pill (native dark pill + house icon + TMP) is the entry trigger.
        private GameObject NuCreateAvatarSlot(Transform parent, string name, float x, out RawImage icon, out RawImage dummy)
        {
            icon = null;
            dummy = null;
            GameObject slot = new GameObject(name);
            RectTransform rt = slot.AddComponent<RectTransform>();
            slot.transform.SetParent(parent, false);
            rt.anchorMin = new Vector2(1f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.pivot = new Vector2(1f, 0.5f);
            rt.anchoredPosition = new Vector2(x, 0f);
            rt.sizeDelta = new Vector2(40f, 40f);
            int layer = 5;
            try { layer = parent.gameObject.layer; } catch { }
            try { slot.layer = layer; } catch { }

            GameObject bgGo = new GameObject("BGImage");
            RectTransform brt = bgGo.AddComponent<RectTransform>();
            bgGo.transform.SetParent(slot.transform, false);
            brt.anchorMin = Vector2.zero;
            brt.anchorMax = Vector2.one;
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.anchoredPosition = Vector2.zero;
            brt.sizeDelta = Vector2.zero;
            try { bgGo.layer = layer; } catch { }
            Image bg = bgGo.AddComponent<Image>();
            if (_nuAvatarCircleSprite != null)
            {
                bg.sprite = _nuAvatarCircleSprite;
                bg.type = Image.Type.Simple;
            }
            bg.color = Color.white;
            bg.raycastTarget = false;
            Mask mask = bgGo.AddComponent<Mask>();
            mask.showMaskGraphic = true;

            GameObject iconGo = new GameObject("IconImage");
            RectTransform irt = iconGo.AddComponent<RectTransform>();
            iconGo.transform.SetParent(bgGo.transform, false);
            irt.anchorMin = Vector2.zero;
            irt.anchorMax = Vector2.one;
            irt.offsetMin = Vector2.zero;
            irt.offsetMax = Vector2.zero;
            try { iconGo.layer = layer; } catch { }
            icon = iconGo.AddComponent<RawImage>();
            icon.texture = null;
            icon.color = new Color(1f, 1f, 1f, 0f);
            icon.raycastTarget = false;
            icon.enabled = false;

            GameObject dumGo = new GameObject("DummyImage");
            RectTransform drt = dumGo.AddComponent<RectTransform>();
            dumGo.transform.SetParent(bgGo.transform, false);
            drt.anchorMin = Vector2.zero;
            drt.anchorMax = Vector2.one;
            drt.offsetMin = Vector2.zero;
            drt.offsetMax = Vector2.zero;
            try { dumGo.layer = layer; } catch { }
            dummy = dumGo.AddComponent<RawImage>();
            dummy.texture = _nuAvatarDummyTex;
            dummy.color = Color.white;
            dummy.raycastTarget = false;
            dummy.enabled = _nuAvatarDummyTex != null;

            try { slot.SetActive(true); } catch { }
            return slot;
        }

        // Labeled entry button: same 166x56 size/layout as the native restore-room button (clone of it),
        // plain native dark pill sprite + native house icon on the left + native TMP label (keeps native TMP rect).
        private GameObject NuCreateEntryPill(Transform parent, Transform tpl, string text, out RectTransform pillRt)
        {
            pillRt = null;
            if (tpl == null) return null;
            GameObject go = NuCloneInactive(tpl, parent, "RPV2_EntryPill");
            if (go == null) return null;
            NuStripLogic(go);
            RectTransform rt = go.GetComponent<RectTransform>();
            if (rt == null) { try { UnityEngine.Object.Destroy(go); } catch { } return null; }
            rt.anchorMin = new Vector2(1f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.pivot = new Vector2(1f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, 0f);
            rt.sizeDelta = new Vector2(166f, 56f);

            Image img = null;
            try { img = go.GetComponent<Image>(); } catch { }
            if (img == null) { try { img = go.GetComponentInChildren<Image>(true); } catch { } }
            if (img != null)
            {
                if (_nuPillSprite != null)
                {
                    // Simple (not Sliced ppuMult=4.61): keeps the sprite's natural capsule radius so the
                    // 166x56 button matches the native restore-room button instead of looking "fatter"/blockier.
                    img.sprite = _nuPillSprite;
                    img.type = Image.Type.Simple;
                    img.pixelsPerUnitMultiplier = 1f;
                }
                img.color = Color.white;
                img.raycastTarget = true;
            }
            TextMeshProUGUI tmp = null;
            try { tmp = go.GetComponentInChildren<TextMeshProUGUI>(true); } catch { }
            if (tmp != null)
            {
                NuEnsureFont(tmp);
                tmp.text = text ?? "";
                // keep the native restore-button TMP rect/size (sizeDelta -72,-34, anchoredPos 16,0, font 15.95 max16)
                try { tmp.fontSize = 15.95f; } catch { }
                tmp.color = Color.white;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.raycastTarget = false;
            }
            if (_nuHouseSprite != null)
            {
                try
                {
                    GameObject iconGo = new GameObject("RPV2_HouseIcon");
                    RectTransform irt = iconGo.AddComponent<RectTransform>();
                    iconGo.transform.SetParent(go.transform, false);
                    irt.anchorMin = new Vector2(0f, 0.5f);
                    irt.anchorMax = new Vector2(0f, 0.5f);
                    irt.pivot = new Vector2(0.5f, 0.5f);
                    irt.anchoredPosition = new Vector2(32f, 0f);
                    irt.sizeDelta = new Vector2(23f, 23f);
                    Image iconImg = iconGo.AddComponent<Image>();
                    iconImg.sprite = _nuHouseSprite;
                    iconImg.color = Color.white;
                    iconImg.preserveAspect = true;
                    iconImg.raycastTarget = false;
                    try { iconGo.layer = go.layer; } catch { }
                }
                catch { }
            }
            Button btn = null;
            try { btn = go.GetComponentInChildren<Button>(true); } catch { }
            if (btn != null)
            {
                try
                {
                    if (img != null) btn.targetGraphic = img;
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener((UnityAction)(() => NuTogglePanel()));
                }
                catch { }
            }
            _nuActivate.Add(go);
            pillRt = rt;
            return go;
        }

        // ---------------------------------------------------------------- build
        private void NuBuild()
        {
            NuWarmTmp();
            Transform editRoot = NuFindEditRoot();
            if (editRoot == null) { NuWarn("wait reason=no_edit_root"); return; }

            // Red box = empty slot left of the native "恢复房间" button inside Body/Header/TopRightLayout
            // (d285 history: the original native entry was inserted here; d285f wrongly moved it to the title bar).
            Transform topRight = null;
            try { topRight = editRoot.Find("Body/Header/TopRightLayout"); } catch { }
            if (topRight == null) topRight = NuFindDeep(editRoot, "TopRightLayout");
            if (topRight == null) { NuWarn("wait reason=no_topright"); return; }

            Transform restoreTpl = null;
            restoreTpl = NuFindDeep(topRight, "P_MoveToRoomRestoreSceneButtonObject");
            if (restoreTpl == null) restoreTpl = NuFindDeep(editRoot, "P_MoveToRoomRestoreSceneButtonObject");
            Transform primaryTpl = NuFindDeep(editRoot, "P_SaveRoomButtonObject");
            if (primaryTpl == null) primaryTpl = NuFindDeep(editRoot, "P_CustomRoomItemEditSaveButtonObject");
            Transform secondaryTpl = NuFindDeep(editRoot, "P_CancelRoomEditButtonObject");
            if (secondaryTpl == null) secondaryTpl = NuFindDeep(editRoot, "P_CustomRoomItemEditCancelButtonObject");
            if (secondaryTpl == null) secondaryTpl = NuFindDeep(editRoot, "P_CustomRoomItemEditCancelTextButtonObject");
            if (primaryTpl == null) primaryTpl = secondaryTpl;
            if (secondaryTpl == null) secondaryTpl = primaryTpl;
            Transform fontTpl = restoreTpl ?? primaryTpl;
            if (primaryTpl == null || secondaryTpl == null || fontTpl == null)
            {
                NuWarn("wait reason=no_template restore=" + (restoreTpl != null ? 1 : 0) +
                       " primary=" + (primaryTpl != null ? 1 : 0) + " secondary=" + (secondaryTpl != null ? 1 : 0));
                return;
            }
            TextMeshProUGUI fontSrc = null;
            try { fontSrc = fontTpl.GetComponentInChildren<TextMeshProUGUI>(true); } catch { }
            if (fontSrc == null) { try { fontSrc = editRoot.GetComponentInChildren<TextMeshProUGUI>(true); } catch { } }
            if (fontSrc == null) { NuWarn("wait reason=no_tmp_tpl"); return; }
            Transform closeTpl = NuFindDeep(editRoot, "P_RoomItemInventoryCloseButtonObject");
            if (closeTpl == null) closeTpl = NuFindDeep(editRoot, "P_CommonCloseButtonObject_Transparent");

            Sprite bgSprite = NuFindSpriteIn(editRoot, "P_RoomItemScaleWindowObject", "ShapeEditorBG");
            if (bgSprite == null) bgSprite = NuFindSpriteIn(editRoot, "P_MyColorWindowObject", "T_RoutineBG");
            if (bgSprite == null) bgSprite = NuFindSpriteByName("T_RoutineBG");
            if (bgSprite == null) bgSprite = NuFindSpriteByName("ShapeEditorBG");

            if (_font == null) { try { _font = CreateFont(); } catch { } }
            NuLog("templates top_right=" + topRight.name + " font_tpl=" + fontTpl.name +
                  " restore=" + (restoreTpl != null ? 1 : 0) +
                  " primary=" + primaryTpl.name + " secondary=" + secondaryTpl.name +
                  " close=" + (closeTpl != null ? closeTpl.name : "none") +
                  " bg=" + (bgSprite != null ? bgSprite.name : "solid") +
                  " font=" + (_font != null ? _font.name : "null"));

            _nuActivate.Clear();
            _nuFontAsset = null;
            _nuStripCount = 0;
            _nuKeepCount = 0;
            _nuStripSample = "";

            _nuFontSrc = fontSrc;
            _nuEntryTplName = "avatar_bar_topright";
            try { if (fontSrc.font != null) _nuFontAsset = fontSrc.font; } catch { }

            // ---- entry bar in TopRightLayout (red box), first child left of the native "恢复房间" button ----
            // TopRightLayout = HLG 600x56, childAlignment=UpperRight(2), spacing=18, childControlWidth/Height=0:
            // it uses each child's rect sizeDelta; SetAsFirstSibling puts us directly left of 恢复房间.
            NuEnsureEmbeddedSprites();
            GameObject bar = new GameObject(NuAvatarBarName);
            RectTransform barRt = bar.AddComponent<RectTransform>();
            bar.transform.SetParent(topRight, false);
            barRt.anchorMin = new Vector2(0f, 1f);
            barRt.anchorMax = new Vector2(0f, 1f);
            barRt.pivot = new Vector2(0f, 1f);
            barRt.anchoredPosition = new Vector2(0f, 0f);
            barRt.sizeDelta = new Vector2(360f, 56f); // d314: room for self + 3 peer avatars
            try { bar.layer = topRight.gameObject.layer; } catch { }
            LayoutElement barLe = bar.AddComponent<LayoutElement>();
            try { barLe.preferredWidth = 360f; barLe.preferredHeight = 56f; } catch { }
            try { bar.transform.SetAsFirstSibling(); } catch { }

            // labeled entry pill (restores the explicit "联机装修" built-in UI entry inside the red box)
            _nuEntryPillRt = null;
            NuCreateEntryPill(bar.transform, restoreTpl ?? primaryTpl, "联机装修", out _nuEntryPillRt);
            // status text LEFT of the 联机装修 button (not between the two buttons): 未联机 / 创建中… / 加入中… / 加入失败
            _nuEntryStatusTmp = NuCloneLabel(bar.transform, "RPV2_EntryStatus", "未联机", 0f, 0f, 64f, 40f, 13.5f,
                new Color(0.86f, 0.91f, 0.96f, 1f), TextAlignmentOptions.Center);
            if (_nuEntryStatusTmp != null)
            {
                try
                {
                    RectTransform srt = _nuEntryStatusTmp.GetComponent<RectTransform>();
                    if (srt != null)
                    {
                        srt.anchorMin = new Vector2(1f, 0.5f);
                        srt.anchorMax = new Vector2(1f, 0.5f);
                        srt.pivot = new Vector2(1f, 0.5f);
                        srt.anchoredPosition = new Vector2(-174f, 0f);
                        srt.sizeDelta = new Vector2(64f, 40f);
                    }
                    _nuEntryStatusTmp.raycastTarget = false;
                }
                catch { }
            }
            // avatars also sit LEFT of the 联机装修 button: [peer(-260..-220)] [self(-214..-174)] [pill(-166..0)]
            // d314: peers sit left of self: [peer3(-352..-312)][peer2(-306..-266)][peer1(-260..-220)][self(-214..-174)][pill(-166..0)]
            GameObject selfSlot = NuCreateAvatarSlot(bar.transform, "RPV2_AvatarSelf", -174f, out _nuAvatarSelfIcon, out _nuAvatarSelfDummy);
            if (selfSlot != null) { try { selfSlot.SetActive(false); } catch { } }
            for (int pi = 0; pi < NuMaxPeers; pi++)
            {
                RawImage pIcon, pDummy;
                GameObject pSlot = NuCreateAvatarSlot(bar.transform, "RPV2_AvatarPeer" + (pi + 1), -220f - 46f * pi, out pIcon, out pDummy);
                if (pSlot != null) { try { pSlot.SetActive(false); } catch { } }
                _nuAvatarPeerSlots[pi] = pSlot;
                _nuAvatarPeerIcons[pi] = pIcon;
                _nuAvatarPeerDummies[pi] = pDummy;
                _nuAvatarPeerTexs[pi] = null;
                _nuAvatarPeerKeys[pi] = "";
                _nuAvatarPeerWhos[pi] = "";
            }
            _nuAvatarBar = bar;
            _nuAvatarSlotSelf = selfSlot;
            _nuAvatarSelfKey = "";
            _nuAvatarPeerN = -1;
            _nuEntryModeKey = "";
            _nuAvatarNextAt = 0f;

            // ---- panel root ----
            Transform bodyRoot = null;
            try { bodyRoot = editRoot.Find("Body"); } catch { }
            if (bodyRoot == null) bodyRoot = editRoot;
            GameObject panel = new GameObject(NuPanelName);
            RectTransform prt = panel.AddComponent<RectTransform>();
            panel.transform.SetParent(bodyRoot, false);
            // panel opens on the RIGHT side, right under the right-top entry (联机入口在右，面板也在右)
            prt.anchorMin = new Vector2(1f, 1f);
            prt.anchorMax = new Vector2(1f, 1f);
            prt.pivot = new Vector2(1f, 1f);
            prt.anchoredPosition = new Vector2(-24f, -64f);
            prt.sizeDelta = new Vector2(NuPanelW, NuPanelH);
            try { prt.SetAsLastSibling(); } catch { }
            Image pbg = panel.AddComponent<Image>();
            if (bgSprite != null)
            {
                pbg.sprite = bgSprite;
                pbg.type = Image.Type.Sliced;
                pbg.pixelsPerUnitMultiplier = 2f;
                pbg.color = Color.white;
            }
            else
            {
                pbg.color = new Color(0.05f, 0.085f, 0.12f, 0.97f);
            }
            pbg.raycastTarget = true;
            panel.SetActive(false);

            _nuEntry = bar;
            _nuPanel = panel;
            _nuPanelSideX = float.NaN;
            NuPlacePanelSide();   // d329: mirror to the left when UI side-swap puts the entry bar on the left

            // ---- labels ----
            Color colDim = new Color(0.76f, 0.82f, 0.88f, 1f);
            Color colSmall = new Color(0.66f, 0.72f, 0.80f, 1f);
            Color colCode = new Color(1f, 0.94f, 0.80f, 1f);
            _nuTitle = NuCloneLabel(panel.transform, "Title", "联机装修", 30f, -18f, 280f, 32f, 22f, Color.white, TextAlignmentOptions.MidlineLeft);
            _nuStatus = NuCloneLabel(panel.transform, "Status", "未联机", 30f, -52f, 440f, 24f, 13.5f, colDim, TextAlignmentOptions.MidlineLeft);
            _nuOnline = NuCloneLabel(panel.transform, "Online", "", 246f, -94f, 226f, 32f, 14f, colDim, TextAlignmentOptions.MidlineLeft);
            _nuCode = NuCloneLabel(panel.transform, "Code", "配对码：------", 30f, -140f, 304f, 34f, 20f, colCode, TextAlignmentOptions.MidlineLeft);
            NuCloneLabel(panel.transform, "CloseHint", "关闭房间 / 断开当前联机（不写存档）", 198f, -192f, 274f, 30f, 12f, colSmall, TextAlignmentOptions.MidlineLeft);
            NuCloneLabel(panel.transform, "ResetHint", "复位：清空联机状态并还原注入（不写存档）", 198f, -242f, 274f, 30f, 12f, colSmall, TextAlignmentOptions.MidlineLeft);
            NuCloneLabel(panel.transform, "JoinWhereHint", "朋友加入：回自己的房间 → 右侧菜单《联机》→ 输入配对码", 30f, -292f, 440f, 24f, 12.5f, colSmall, TextAlignmentOptions.MidlineLeft);

            // ---- close panel button ----
            if (closeTpl != null)
            {
                GameObject cgo = NuCloneInactive(closeTpl, panel.transform, "RPV2_Close");
                if (cgo != null)
                {
                    NuStripLogic(cgo);
                    RectTransform crt = cgo.GetComponent<RectTransform>();
                    if (crt != null)
                    {
                        crt.anchorMin = new Vector2(1f, 1f);
                        crt.anchorMax = new Vector2(1f, 1f);
                        crt.pivot = new Vector2(1f, 1f);
                        crt.anchoredPosition = new Vector2(-18f, -16f);
                        crt.sizeDelta = new Vector2(40f, 32f);
                    }
                    Button cb = null;
                    try { cb = cgo.GetComponentInChildren<Button>(true); } catch { }
                    if (cb != null)
                    {
                        Image cimg = null;
                        try { cimg = cb.GetComponent<Image>(); } catch { }
                        try
                        {
                            if (cimg != null) cb.targetGraphic = cimg;
                            cb.onClick.RemoveAllListeners();
                            cb.onClick.AddListener((UnityAction)(() => NuSetOpen(false)));
                        }
                        catch { }
                    }
                    _nuActivate.Add(cgo);
                }
            }

            // ---- buttons ----
            _nuHostBtn = NuMakeButton(primaryTpl, panel.transform, true, "RPV2_HostBtn", "开房装修",
                28f, -88f, 204f, 44f, (UnityAction)(() => NuOnHostClicked()), out _nuHostLabel);
            _nuCopyBtn = NuMakeButton(secondaryTpl, panel.transform, false, "RPV2_CopyBtn", "复制",
                344f, -138f, 128f, 40f, (UnityAction)(() => NuOnCopyClicked()), out _nuCopyLabel);
            _nuCloseBtn = NuMakeButton(secondaryTpl, panel.transform, false, "RPV2_CloseBtn", "断开联机",
                28f, -186f, 156f, 42f, (UnityAction)(() => NuOnCloseClicked()), out _nuCloseLabel);
            _nuResetBtn = NuMakeButton(secondaryTpl, panel.transform, false, "RPV2_ResetBtn", "复位",
                28f, -236f, 156f, 42f, (UnityAction)(() => NuOnResetClicked()), out _nuResetLabel);
            if (_nuHostBtn == null || _nuCloseBtn == null)
            {
                NuWarn("buttons_incomplete host=" + (_nuHostBtn != null ? 1 : 0) +
                       " close=" + (_nuCloseBtn != null ? 1 : 0));
            }

            // ---- d312: guest footer - native save hidden, native cancel repurposed as 「离开」 in place ----
            Transform gSaveT = null, gCancelT = null;
            try { gSaveT = editRoot.Find("Body/Footer/P_RoomEditSaveOrDiscardButtonsLayoutObject/ButtonsLayout/P_SaveRoomButtonObject"); } catch { }
            if (gSaveT == null) gSaveT = NuFindDeep(editRoot, "P_SaveRoomButtonObject");
            try { gCancelT = editRoot.Find("Body/Footer/P_RoomEditSaveOrDiscardButtonsLayoutObject/ButtonsLayout/P_CancelRoomEditButtonObject"); } catch { }
            if (gCancelT == null) gCancelT = NuFindDeep(editRoot, "P_CancelRoomEditButtonObject");
            _nuNatSaveT = gSaveT;
            _nuNatCancelT = gCancelT;
            _nuGuestLeaveBtn = null;
            _nuGuestLeaveLabel = null;
            _nuGuestCancelHooked = false;
            _nuGuestSaveHidden = false;
            _nuGuestCancelOrigText = null;
            _nuGuestFooterKey = "";
            _nuGuestLeaveAct = null;
            _nuSaveBtn = null;
            _nuSaveForceLogged = false;
            if (gCancelT != null)
            {
                try { _nuGuestLeaveBtn = gCancelT.GetComponentInChildren<Button>(true); } catch { }
                try { _nuGuestLeaveLabel = gCancelT.GetComponentInChildren<TextMeshProUGUI>(true); } catch { }
                try { if (_nuGuestLeaveLabel != null) _nuGuestCancelOrigText = _nuGuestLeaveLabel.text; } catch { }
            }
            if (gSaveT != null)
            {
                try { _nuSaveBtn = gSaveT.GetComponentInChildren<Button>(true); } catch { }
            }
            NuLog("guest_footer save_tpl=" + (gSaveT != null ? 1 : 0) + " cancel_tpl=" + (gCancelT != null ? 1 : 0) +
                  " cancel_btn=" + (_nuGuestLeaveBtn != null ? 1 : 0) + " cancel_label=" + (_nuGuestLeaveLabel != null ? 1 : 0) +
                  " save_btn=" + (_nuSaveBtn != null ? 1 : 0));

            _nuFinalizeAt = Time.unscaledTime + 0.1f;
            _nuState = 1;
        }

        private InputField NuCreateInput(Transform parent, Sprite bgSprite, float x, float y, float w, float h)
        {
            try
            {
                GameObject go = new GameObject("RPV2_JoinInput");
                RectTransform rt = go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                NuRect(go, x, y, w, h);
                Image bg = go.AddComponent<Image>();
                if (bgSprite != null)
                {
                    bg.sprite = bgSprite;
                    bg.type = Image.Type.Sliced;
                    // keep the natural end caps (stars/diamonds) undistorted: ppuMult = spriteHeight / rectHeight
                    // -> border 80px renders at 80 * h / spriteH px (same aspect as native Simple scaling); only the
                    // middle section stretches.
                    float mult = 1f;
                    try { float sh = bgSprite.rect.height; if (sh > 1f && h > 1f) mult = sh / h; } catch { }
                    bg.pixelsPerUnitMultiplier = mult;
                    bg.color = Color.white;
                }
                else
                {
                    bg.color = new Color(0.12f, 0.15f, 0.20f, 0.95f);
                }
                bg.raycastTarget = true;

                InputField input = go.AddComponent<InputField>();
                input.targetGraphic = bg;
                input.transition = Selectable.Transition.None;

                // text starts after the left decorative cap (~40px) so the stars are not covered
                GameObject textGo = AddText(go.transform, "Text", "", 16, FontStyle.Normal, TextAnchor.MiddleLeft,
                    new Vector2(46f, 0f), new Vector2(w - 72f, h), Color.white);
                Text text = textGo.GetComponent<Text>();
                if (text != null)
                {
                    text.supportRichText = false;
                    text.raycastTarget = false;
                }
                GameObject phGo = AddText(go.transform, "Placeholder", "输入配对码", 15, FontStyle.Normal, TextAnchor.MiddleLeft,
                    new Vector2(46f, 0f), new Vector2(w - 72f, h), new Color32(170, 176, 188, 200));
                Text ph = phGo.GetComponent<Text>();
                if (ph != null)
                {
                    ph.supportRichText = false;
                    ph.raycastTarget = false;
                }
                input.textComponent = text;
                input.placeholder = ph;
                input.characterLimit = 32;
                input.lineType = InputField.LineType.SingleLine;
                return input;
            }
            catch (Exception e)
            {
                NuWarn("input_fail " + e.GetType().Name + ":" + NuTrim(e.Message, 80));
                return null;
            }
        }

        // ---------------------------------------------------------------- finalize
        private bool NuFinalize()
        {
            if (_nuEntry == null || _nuPanel == null) return false;
            try
            {
                for (int i = 0; i < _nuActivate.Count; i++)
                {
                    GameObject go = _nuActivate[i];
                    if (go == null) continue;
                    try { go.SetActive(true); } catch { }
                }
                _nuActivate.Clear();

                try { _nuEntry.SetActive(true); } catch { }
                try { _nuPanel.SetActive(false); } catch { }
                try { NuTickAvatarUi(true); } catch { }
                NuApplyState(true);
                try { NuGuestFooterTick(); } catch { }
                NuLog("built avatar_bar=1 entry=" + (_nuEntryPillRt != null ? 1 : 0) + " panel=1 font=" + (_nuFontAsset != null ? 1 : 0) +
                      " title=" + (_nuTitle != null ? 1 : 0) + " host=" + (_nuHostBtn != null ? 1 : 0) +
                      " close=" + (_nuCloseBtn != null ? 1 : 0) +
                      " self_slot=" + (_nuAvatarSlotSelf != null ? 1 : 0) + " peer_slots=" + (_nuAvatarPeerSlots[0] != null ? 1 : 0) +
                      " circle=" + (_nuAvatarCircleSprite != null ? 1 : 0) + " dummy=" + (_nuAvatarDummyTex != null ? 1 : 0) +
                      " stripped=" + _nuStripCount +
                      " kept=" + _nuKeepCount + " strip_types=" + (_nuStripSample.Length > 0 ? _nuStripSample : "-") +
                      " template=" + (_nuEntryTplName ?? "-"));
                return true;
            }
            catch (Exception e)
            {
                NuWarn("finalize_err " + e.GetType().Name + ":" + NuTrim(e.Message, 120));
                return false;
            }
        }

        private static void NuSetAvatarVisual(RawImage icon, RawImage dummy, Texture2D tex)
        {
            if (icon != null)
            {
                try
                {
                    icon.texture = tex;
                    icon.color = new Color(1f, 1f, 1f, 1f);
                    icon.enabled = tex != null;
                }
                catch { }
            }
            if (dummy != null)
            {
                try
                {
                    dummy.color = new Color(1f, 1f, 1f, 1f);
                    dummy.enabled = tex == null;
                }
                catch { }
            }
        }

        private void NuTickAvatarUi(bool force = false)
        {
            try
            {
                if (!force && _nuState != 2) return;
                if (_nuAvatarBar == null) return;
                if (!force && Time.unscaledTime < _nuAvatarNextAt) return;
                _nuAvatarNextAt = Time.unscaledTime + 0.25f;

                // ---- local avatar (always shown; native DummyImage placeholder if missing) ----
                string key = "";
                string path = null;
                try { path = AvatarIcons.GetLocalThumb(out key); } catch { }
                if (!string.IsNullOrEmpty(path) && key != _nuAvatarSelfKey)
                {
                    byte[] png = null;
                    try { png = File.ReadAllBytes(path); } catch { }
                    Texture2D tex = null;
                    if (png != null && png.Length > 0)
                    {
                        try { tex = AvatarIcons.LoadTexture(png, "rv2_self_avatar"); } catch { }
                    }
                    if (tex != null)
                    {
                        if (_nuAvatarSelfTex != null) { try { UnityEngine.Object.Destroy(_nuAvatarSelfTex); } catch { } }
                        _nuAvatarSelfTex = tex;
                        NuSetAvatarVisual(_nuAvatarSelfIcon, _nuAvatarSelfDummy, tex);
                        _nuAvatarSelfKey = key;
                        NuLog("avatar_self file=" + Path.GetFileName(path) + " tex=" + tex.width + "x" + tex.height);
                    }
                    else if (_nuAvatarSelfTex == null && _nuAvatarSelfKey != "missing:" + key)
                    {
                        _nuAvatarSelfKey = "missing:" + key;
                        NuSetAvatarVisual(_nuAvatarSelfIcon, _nuAvatarSelfDummy, null);
                        NuLog("avatar_self missing file=" + Path.GetFileName(path));
                    }
                }
                else if (string.IsNullOrEmpty(path) && _nuAvatarSelfTex == null)
                {
                    if (_nuAvatarSelfKey != "none")
                    {
                        _nuAvatarSelfKey = "none";
                        NuSetAvatarVisual(_nuAvatarSelfIcon, _nuAvatarSelfDummy, null);
                        NuLog("avatar_self none (thumbnail not found)");
                    }
                }

                // ---- room state: avatars appear only once a room is open; otherwise show status text ----
                bool guest = false; try { guest = GuestSession.Guest; } catch { }
                bool hosting = _lobbyId != 0;
                bool joined = _joinedLobbyId != 0;
                bool sessionActive = false; try { sessionActive = SessionGate.Active; } catch { }
                bool roomActive = hosting || joined || guest || sessionActive;
                // SnapP2P.SyncPeer == self while hosting alone (BindP2P peer=owner=self) -> that is NOT a peer.
                bool connected = false;
                try { connected = roomActive && FurnitureSync.HasRealPeer(); } catch { }
                if (connected)
                {
                    try { FurnitureSync.EnsureIconTx("tick", false); } catch { }
                }

                // self avatar slot: visible only while a room is open (not on first entering edit)
                if (_nuAvatarSlotSelf != null)
                {
                    bool active = false; try { active = _nuAvatarSlotSelf.activeSelf; } catch { }
                    if (active != roomActive)
                    {
                        try { _nuAvatarSlotSelf.SetActive(roomActive); } catch { }
                        NuLog("avatar_self_slot active=" + (roomActive ? 1 : 0));
                    }
                }

                // d314: up to 3 peer avatar slots, filled from FurnitureSync.GetPeerIcons() (sorted by who hash)
                int peerN = 0;
                try
                {
                    var icons = connected ? FurnitureSync.GetPeerIcons() : null;
                    for (int si = 0; si < NuMaxPeers; si++)
                    {
                        GameObject slot = _nuAvatarPeerSlots[si];
                        if (slot == null) continue;
                        bool wantSlot = icons != null && si < icons.Count;
                        bool slotActive = false;
                        try { slotActive = slot.activeSelf; } catch { }
                        if (slotActive != wantSlot) { try { slot.SetActive(wantSlot); } catch { } }
                        if (!wantSlot)
                        {
                            if (_nuAvatarPeerTexs[si] != null) { try { UnityEngine.Object.Destroy(_nuAvatarPeerTexs[si]); } catch { } }
                            _nuAvatarPeerTexs[si] = null;
                            _nuAvatarPeerKeys[si] = "";
                            _nuAvatarPeerWhos[si] = "";
                            NuSetAvatarVisual(_nuAvatarPeerIcons[si], _nuAvatarPeerDummies[si], null);
                            continue;
                        }
                        peerN++;
                        FurnitureSync.PeerIconView pv = icons[si];
                        string who = pv.Who ?? "";
                        string phash = pv.Hash ?? "";
                        if (who != _nuAvatarPeerWhos[si] || phash != _nuAvatarPeerKeys[si] || _nuAvatarPeerTexs[si] == null)
                        {
                            Texture2D tex = null;
                            try { tex = AvatarIcons.LoadTexture(pv.Bytes, "rv2_peer_avatar"); } catch { }
                            if (tex != null)
                            {
                                if (_nuAvatarPeerTexs[si] != null) { try { UnityEngine.Object.Destroy(_nuAvatarPeerTexs[si]); } catch { } }
                                _nuAvatarPeerTexs[si] = tex;
                                NuSetAvatarVisual(_nuAvatarPeerIcons[si], _nuAvatarPeerDummies[si], tex);
                                _nuAvatarPeerWhos[si] = who;
                                _nuAvatarPeerKeys[si] = phash;
                                NuLog("avatar_peer slot=" + si + " who=" + who + " bytes=" + pv.Bytes.Length + " h=" + phash + " tex=" + tex.width + "x" + tex.height);
                            }
                            else
                            {
                                NuSetAvatarVisual(_nuAvatarPeerIcons[si], _nuAvatarPeerDummies[si], null);
                            }
                        }
                    }
                }
                catch (Exception eA) { try { NuWarn("avatar_peers_err " + eA.GetType().Name); } catch { } }
                if (peerN != _nuAvatarPeerN)
                {
                    _nuAvatarPeerN = peerN;
                    NuLog("avatar_peer_slot active=" + peerN + " connected=" + (connected ? 1 : 0));
                }

                // status text (未联机 / 创建中… / 加入中… / 加入失败) shown in place of avatars while no room is open
                string statusText = "未联机";
                if (_lobbyPending) statusText = "创建中…";
                else if (_joinSyncPending) statusText = "加入中…";
                else if (_joinFailed) statusText = "加入失败";
                if (_nuEntryStatusTmp != null)
                {
                    bool statusOn = !roomActive;
                    try
                    {
                        if (_nuEntryStatusTmp.gameObject.activeSelf != statusOn) _nuEntryStatusTmp.gameObject.SetActive(statusOn);
                        if (statusOn) NuSetText(_nuEntryStatusTmp, statusText);
                    }
                    catch { }
                }

                // pill stays at the right edge (adjacent to 恢复房间); status text / avatars appear to its LEFT.

                string modeKey = roomActive ? ("avatars peers=" + peerN) : ("status " + statusText);
                if (modeKey != _nuEntryModeKey)
                {
                    _nuEntryModeKey = modeKey;
                    if (roomActive)
                    {
                        NuLog("entry mode=avatars self=1 peers=" + peerN);
                        if (connected && peerN == 0) NuLog("avatar_peer waiting");
                    }
                    else NuLog("entry mode=status text=" + statusText);
                }

            }
            catch (Exception e)
            {
                NuWarn("avatar_tick_err " + e.GetType().Name + ":" + NuTrim(e.Message, 100));
            }
        }

        // ---------------------------------------------------------------- actions
        private void NuTogglePanel()
        {
            NuSetOpen(!_nuOpen);
        }

        private void NuSetOpen(bool open)
        {
            _nuOpen = open;
            try { if (_nuPanel != null) _nuPanel.SetActive(open); } catch { }
            if (open)
            {
                NuPlacePanelSide();
                try { if (_nuPanel != null) _nuPanel.transform.SetAsLastSibling(); } catch { }
                NuApplyState(true);
            }
            NuLog("panel=" + (open ? "open" : "close"));
        }

        // ---- d329: UI 左右互换 (side-swap) support for the edit-scene panel ----
        // The game's setting mirrors the edit header (TopRightLayout, which holds the "联机装修" entry pill)
        // to the LEFT edge. That pill is a child of the HLG so it moves by itself, but our panel is anchored
        // top-right of the edit Body and stayed on the right - on the opposite side of the entry. Detect
        // which half of the screen the entry pill sits in and mirror the panel there (same rule as
        // RoomUi.RuMenuOnLeft for the room 《联机》 join panel; re-checked every tick so toggling the setting
        // mid-session flips the panel automatically).
        private float _nuPanelSideX = float.NaN;

        private bool NuEntryOnLeft()
        {
            try
            {
                Transform t = _nuEntryPillRt != null ? (Transform)_nuEntryPillRt : (_nuEntry != null ? _nuEntry.transform : null);
                if (t == null) return false;
                RectTransform rt = t as RectTransform;
                Vector3 wp = rt != null ? rt.TransformPoint(rt.rect.center) : t.position;
                Canvas c = null;
                try { c = t.GetComponentInParent<Canvas>(); } catch { }
                Camera cam = null;
                try { if (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay) cam = c.worldCamera; } catch { }
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, wp);
                return sp.x < Screen.width * 0.5f;
            }
            catch { return false; }
        }

        private void NuPlacePanelSide()
        {
            try
            {
                if (_nuPanel == null) return;
                RectTransform prt = _nuPanel.GetComponent<RectTransform>();
                if (prt == null) return;
                bool left = NuEntryOnLeft();
                float px = left ? 0f : 1f;
                float ax = left ? 24f : -24f;
                if (!float.IsNaN(_nuPanelSideX) && Mathf.Abs(_nuPanelSideX - px) < 0.01f) return;
                prt.anchorMin = new Vector2(px, 1f);
                prt.anchorMax = new Vector2(px, 1f);
                prt.pivot = new Vector2(px, 1f);
                prt.anchoredPosition = new Vector2(ax, -64f);
                _nuPanelSideX = px;
                NuLog("panel_side side=" + (left ? "left" : "right") + " x=" + ax.ToString("0"));
            }
            catch { }
        }

        private void NuOnHostClicked()
        {
            try
            {
                MLog("native_ui click=host");
                OnHostClicked();
                NuApplyState(true);
            }
            catch (Exception e) { NuWarn("host_click_err " + e.GetType().Name); }
        }

        private void StartJoinFromRoom(string raw)
        {
            try
            {
                // guard BEFORE SessionDirty/EnsureSteam/GuestSession.BeginHost: joining while hosting / already
                // joined used to self-join the same lobby and leave _joinedLobbyId dangling.
                if (_lobbyId != 0 || _lobbyPending)
                {
                    _joinFailed = true;
                    _joinReason = "hosting";
                    MLog("join_block reason=hosting lobby=" + _lobbyId + " pending=" + (_lobbyPending ? 1 : 0));
                    return;
                }
                if (_joinedLobbyId != 0 || _joinSyncPending)
                {
                    _joinFailed = true;
                    _joinReason = "already_joined";
                    MLog("join_block reason=already_joined lobby=" + _joinedLobbyId + " pending=" + (_joinSyncPending ? 1 : 0));
                    return;
                }
                EnsureNotStuck();
                if (EnterRoom.Busy) { MLog("enter_busy action=join"); return; }
                try { SessionDirty.Mark(); } catch { }
                bool ready = EnsureSteam();
                if (!ready)
                {
                    _joinFailed = true;
                    _joinReason = "steam";
                    MLog("join steam_unready");
                    return;
                }
                try { GuestSession.BeginHost("prestart_host"); } catch { }
                SubmitJoinCode(raw);
            }
            catch (Exception e) { NuWarn("start_join_err " + e.GetType().Name + ":" + NuTrim(e.Message, 80)); }
        }

        private void NuOnCopyClicked()
        {
            try
            {
                MLog("native_ui click=copy");
                OnCopyClicked();
            }
            catch (Exception e) { NuWarn("copy_click_err " + e.GetType().Name); }
        }

        private void NuOnCloseClicked()
        {
            try
            {
                bool guest = GuestSession.Guest;
                bool armed = P20.Armed;
                MLog("native_ui click=disconnect guest=" + (guest ? 1 : 0) + " armed=" + (armed ? 1 : 0));
                if (guest || armed) OnManualReset();
                else OnCloseHostClicked();
                NuApplyState(true);
            }
            catch (Exception e) { NuWarn("close_click_err " + e.GetType().Name); }
        }

        private void NuOnResetClicked()
        {
            try
            {
                MLog("native_ui click=reset");
                OnManualReset();
                NuApplyState(true);
            }
            catch (Exception e) { NuWarn("reset_click_err " + e.GetType().Name); }
        }

        // d311: guest footer 「离开」 - same clean leave as the panel's 断开联机 (P20.Restore(manual_reset) -> ResetRoomState
        // -> ReturnToOwnRoom), no native save/discard dialog involved. Double click is ignored (guest cleared on first).
        private void NuOnGuestLeaveClicked()
        {
            try
            {
                bool guest = false; try { guest = GuestSession.Guest || P3Link.GuestActive; } catch { }
                bool ret = false; try { ret = P20.ReturnInProgress; } catch { }
                MLog("native_ui click=guest_leave guest=" + (guest ? 1 : 0) + " armed=" + (P20.Armed ? 1 : 0) + " returning=" + (ret ? 1 : 0));
                if (!guest || ret) return;
                try { EnterOverlay.ShowToast("正在离开房间…"); } catch { }
                OnManualReset();
                NuApplyState(true);
            }
            catch (Exception e) { NuWarn("guest_leave_err " + e.GetType().Name); }
        }

        // d312: per-state footer swap without cloning.
        //  - guest / own-return in progress: hide native 保存; keep native 取消 visible, relabel it 「离开」 and
        //    replace its onClick listeners with NuOnGuestLeaveClicked (re-applied every tick so a late native
        //    rebind cannot bring back the discard-confirm flow).
        //  - host / normal: native 保存 + 取消 untouched (if we hid 保存 earlier, restore it).
        private void NuGuestFooterTick()
        {
            try
            {
                if (_nuNatSaveT == null && _nuNatCancelT == null) return;
                bool guest = false; try { guest = GuestSession.Guest || P3Link.GuestActive; } catch { }
                bool returning = false; try { returning = P20.ReturnInProgress; } catch { }
                bool hideSave = guest || returning;

                if (_nuNatSaveT != null)
                {
                    try
                    {
                        bool wantActive = !hideSave;
                        if (_nuNatSaveT.gameObject.activeSelf != wantActive)
                        {
                            _nuNatSaveT.gameObject.SetActive(wantActive);
                            _nuGuestSaveHidden = !wantActive;
                        }
                    }
                    catch { }
                }

                if (!hideSave)
                {
                    if (_nuGuestCancelHooked)
                    {
                        try { if (_nuGuestLeaveLabel != null && _nuGuestCancelOrigText != null) NuSetText(_nuGuestLeaveLabel, _nuGuestCancelOrigText); } catch { }
                        try { if (_nuGuestLeaveBtn != null) _nuGuestLeaveBtn.interactable = true; } catch { }
                    }
                    // d313: host save button force-enable (see FurnitureSync.HostRemoteDirty). Also arms SaveIntent so the
                    // click logs save_path / save_intent in V2 (d311 removed the KillUiTweens there).
                    try { SaveIntent.Ensure(); } catch { }
                    bool hdirty = false;
                    try { hdirty = FurnitureSync.HostRemoteDirty; } catch { }
                    bool saveInter = false;
                    if (_nuSaveBtn != null)
                    {
                        if (hdirty)
                        {
                            try
                            {
                                if (!_nuSaveBtn.interactable)
                                {
                                    _nuSaveBtn.interactable = true;
                                    if (!_nuSaveForceLogged)
                                    {
                                        _nuSaveForceLogged = true;
                                        NuLog("save_force on=1 why=host_remote_dirty");
                                    }
                                }
                            }
                            catch { }
                        }
                        else if (_nuSaveForceLogged)
                        {
                            _nuSaveForceLogged = false;
                            NuLog("save_force on=0 why=clean");
                        }
                        try { saveInter = _nuSaveBtn.interactable; } catch { }
                    }
                    string hkey = "host d=" + (hdirty ? 1 : 0) + " i=" + (saveInter ? 1 : 0);
                    if (_nuGuestFooterKey != hkey)
                    {
                        _nuGuestFooterKey = hkey;
                        bool sa = false, ca = false;
                        try { sa = _nuNatSaveT != null && _nuNatSaveT.gameObject.activeSelf; } catch { }
                        try { ca = _nuNatCancelT != null && _nuNatCancelT.gameObject.activeSelf; } catch { }
                        NuLog("guest_footer state mode=host save_act=" + (sa ? 1 : 0) + " cancel_act=" + (ca ? 1 : 0) +
                              " host_dirty=" + (hdirty ? 1 : 0) + " save_btn=" + (_nuSaveBtn != null ? 1 : 0) +
                              " save_inter=" + (saveInter ? 1 : 0));
                    }
                    return;
                }

                // guest / returning: native cancel stays visible and acts as 「离开」
                if (_nuNatCancelT != null)
                {
                    try { if (!_nuNatCancelT.gameObject.activeSelf) _nuNatCancelT.gameObject.SetActive(true); } catch { }
                }
                if (_nuGuestLeaveBtn != null)
                {
                    try
                    {
                        if (_nuGuestLeaveAct == null) _nuGuestLeaveAct = (UnityAction)(() => NuOnGuestLeaveClicked());
                        _nuGuestLeaveBtn.onClick.RemoveAllListeners();
                        _nuGuestLeaveBtn.onClick.AddListener(_nuGuestLeaveAct);
                        if (!_nuGuestCancelHooked) { _nuGuestCancelHooked = true; NuLog("guest_footer hook=ok"); }
                    }
                    catch (Exception e) { if (!_nuGuestCancelHooked) NuWarn("guest_footer hook_fail " + e.GetType().Name); }
                }
                string want = returning ? "离开中…" : "离开";
                if (_nuGuestLeaveLabel != null) { try { if (_nuGuestLeaveLabel.text != want) NuSetText(_nuGuestLeaveLabel, want); } catch { } }
                if (_nuGuestLeaveBtn != null) { try { if (_nuGuestLeaveBtn.interactable != !returning) _nuGuestLeaveBtn.interactable = !returning; } catch { } }

                string key = "guest r=" + (returning ? 1 : 0) + " hook=" + (_nuGuestCancelHooked ? 1 : 0);
                if (_nuGuestFooterKey != key)
                {
                    _nuGuestFooterKey = key;
                    bool ca = false, ci = false, ba = false, bi = false;
                    string lbl = "-";
                    try { ca = _nuNatCancelT != null && _nuNatCancelT.gameObject.activeSelf; } catch { }
                    try { ci = _nuNatCancelT != null && _nuNatCancelT.gameObject.activeInHierarchy; } catch { }
                    try { ba = _nuGuestLeaveBtn != null && _nuGuestLeaveBtn.gameObject.activeSelf; } catch { }
                    try { bi = _nuGuestLeaveBtn != null && _nuGuestLeaveBtn.interactable; } catch { }
                    try { if (_nuGuestLeaveLabel != null) lbl = _nuGuestLeaveLabel.text ?? "-"; } catch { }
                    NuLog("guest_footer state mode=guest returning=" + (returning ? 1 : 0) + " save_hidden=" + (_nuGuestSaveHidden ? 1 : 0) +
                          " cancel_act=" + (ca ? 1 : 0) + " cancel_inhier=" + (ci ? 1 : 0) + " btn_act=" + (ba ? 1 : 0) +
                          " btn_inter=" + (bi ? 1 : 0) + " label=\"" + lbl + "\"");
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- state mirror
        private static void NuSetText(TextMeshProUGUI tmp, string s)
        {
            if (tmp == null) return;
            try
            {
                string cur = tmp.text ?? "";
                string want = s ?? "";
                if (cur != want) tmp.text = want;
            }
            catch { }
        }

        private static void NuSetInteractable(Button btn, bool on)
        {
            if (btn == null) return;
            try { if (btn.interactable != on) btn.interactable = on; } catch { }
        }

        private static string NuReasonText(string r)
        {
            switch (r ?? "")
            {
                case "hosting": return "正在开房，请先关闭房间";
                case "already_joined": return "已在房间中，请先断开联机";
                case "code": return "配对码格式错误";
                case "managed": return "Steam 托管接口不可用";
                case "join": return "入厅失败";
                case "full": return "房间已满（最多 4 人：房主 + 3 位客人）";
                case "response4": return "入厅被拒 (4)";
                case "timeout": return "等待超时";
                case "steam": return "Steam 未就绪（请进入房间后再试）";
                case "need_room": return "请先进入自己的房间（房间内）再加入";
                case "exit_edit": return "退出编辑失败，请手动点取消返回房间后再加入";
                case "exit_edit_timeout": return "退出编辑超时，请手动退出编辑后再加入";
                case "": return "未知错误";
                default: return r;
            }
        }

        private void NuApplyState(bool force = false)
        {
            if (_nuStatus == null) return;
            try
            {
                bool pendingHost = _lobbyPending;
                bool hosting = _lobbyId != 0;
                bool pendingJoin = _joinSyncPending;
                bool joined = _joinedLobbyId != 0;
                bool guest = GuestSession.Guest;
                bool busyEnter = EnterRoom.Busy;

                string status;
                if (pendingHost) status = "正在创建房间…";
                else if (hosting)
                {
                    bool _peerNow = false;
                    try { _peerNow = FurnitureSync.HasRealPeer(); } catch { }
                    status = "房主 · 房间人数 " + _members + "/4" + ((_p2pActive && _peerNow) ? " · P2P 已启用" : "");
                }
                else if (pendingJoin) status = "正在加入房间…";
                else if (joined) status = "已加入 · 人数 " + _members + "/4" + (guest ? " · 已进入房主房间编辑" : " · 等待房主发送房间…");
                else if (_joinFailed) status = "加入失败：" + NuReasonText(_joinReason);
                else if (_steamAttempts > 0 && !_steamOk) status = "未联机 · Steam 未就绪（进入房间后再试）";
                else status = "未联机 · 开房装修；加入请回房间点右侧菜单《联机》";
                NuSetText(_nuStatus, status);

                string codeText = "配对码：------";
                bool hasCode = hosting && !string.IsNullOrEmpty(_hostCodeRaw) && _hostCodeRaw != "------";
                if (hasCode)
                {
                    string fmt = _hostCodeRaw;
                    try { fmt = LobbyCode.Format(_hostCodeRaw); } catch { }
                    codeText = "配对码：" + fmt;
                }
                NuSetText(_nuCode, codeText);

                string online;
                if (pendingHost) online = "人数 --/4";
                else if (hosting || joined) online = "人数 " + _members + "/4";
                else online = "";
                NuSetText(_nuOnline, online);

                NuSetText(_nuHostLabel, pendingHost ? "创建中…" : (hosting ? "已开房" : "开房装修"));
                NuSetText(_nuCloseLabel, (hosting || pendingHost) ? "关闭房间" : "断开联机");

                NuSetInteractable(_nuHostBtn, !pendingHost && !hosting && !busyEnter);
                NuSetInteractable(_nuCopyBtn, hasCode);
                NuSetInteractable(_nuCloseBtn, hosting || pendingHost || joined || pendingJoin || _p2pActive || guest);
                NuSetInteractable(_nuResetBtn, true);
                try { NuGuestFooterTick(); } catch { }
            }
            catch (Exception e)
            {
                if (force) NuWarn("apply_err " + e.GetType().Name + ":" + NuTrim(e.Message, 100));
            }
        }

        // ================================================================ d289: edit input health probe
        // Symptom (host, 23:53:17 d287 log / 23:55:59 screenshot): after 断开联机 in S_RoomEditScene the native
        // edit UI stays on screen but 保存/取消 and furniture selection stop reacting. The close-room flow ran
        // EnterRoom.Abort -> Reset -> KillUiTweens = DOTween.KillAll(false,null) -> TweenManager.DespawnAll()
        // (kills every live DOTween tween in the game; throws killall:NRE mid-way). d289 skips that call when
        // EnterRoom had no flow. This probe records what the edit input gate really looks like on the next
        // occurrence (EventSystem / button interactable / nearest CanvasGroup / top UGUI raycast hit at the
        // save & cancel buttons and screen centre / ModalEffectManager flag + handler count + semaphore) and
        // self-heals only the safe stuck-modal case (flag true with zero handlers -> set flag false).
        private float _epNextAt;
        private float _epBurstUntil;
        private float _epLastLogAt;
        private string _epLastSig = "";
        private int _epUnsticks;

        public void EditProbeKick()
        {
            try { _epBurstUntil = Time.unscaledTime + 6f; _epNextAt = 0f; _epLastSig = ""; } catch { }
        }

        private void EditGateTick()
        {
            try
            {
                // d311/d312: guests don't have the native save/cancel pair (save hidden, cancel = 离开); skip the probe.
                bool gHide = false; try { gHide = GuestSession.Guest || P3Link.GuestActive || P20.ReturnInProgress; } catch { }
                if (gHide) return;
                float now = Time.unscaledTime;
                if (now < _epNextAt) return;
                bool burst = now <= _epBurstUntil;
                _epNextAt = now + (burst ? 0.5f : 2.0f);
                Transform editRoot = NuFindEditRoot();
                if (editRoot == null) return;

                Transform saveT = null, cancelT = null;
                try { saveT = editRoot.Find("Body/Footer/P_RoomEditSaveOrDiscardButtonsLayoutObject/ButtonsLayout/P_SaveRoomButtonObject"); } catch { }
                if (saveT == null) { try { saveT = NuFindDeep(editRoot, "P_SaveRoomButtonObject"); } catch { } }
                try { cancelT = editRoot.Find("Body/Footer/P_RoomEditSaveOrDiscardButtonsLayoutObject/ButtonsLayout/P_CancelRoomEditButtonObject"); } catch { }
                if (cancelT == null) { try { cancelT = NuFindDeep(editRoot, "P_CancelRoomEditButtonObject"); } catch { } }

                bool saveActive = saveT != null && saveT.gameObject.activeInHierarchy;
                bool cancelActive = cancelT != null && cancelT.gameObject.activeInHierarchy;
                Button saveBtn = null, cancelBtn = null;
                try { if (saveT != null) saveBtn = saveT.GetComponentInChildren<Button>(true); } catch { }
                try { if (cancelT != null) cancelBtn = cancelT.GetComponentInChildren<Button>(true); } catch { }
                bool saveInter = saveBtn != null && saveBtn.interactable;
                bool cancelInter = cancelBtn != null && cancelBtn.interactable;
                string saveGate = EpCanvasGate(saveT);
                string cancelGate = EpCanvasGate(cancelT);

                EventSystem es = null;
                try { es = EventSystem.current; } catch { }
                string mod = "-";
                bool modOn = false;
                if (es != null)
                {
                    try
                    {
                        var im = es.currentInputModule;
                        mod = im == null ? "none" : (im.GetType().Name + (im.enabled ? "" : "(off)"));
                        modOn = im != null && im.enabled && im.isActiveAndEnabled;
                    }
                    catch { mod = "err"; }
                }

                Vector2 centerPt = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                Vector2 savePt = EpButtonPoint(saveT);
                Vector2 cancelPt = EpButtonPoint(cancelT);
                string saveChain, cancelChain, centerChain, saveUnder, cancelUnder, centerUnder;
                string saveHit = EpRaycastAt(es, savePt, out saveChain, out saveUnder);
                string cancelHit = EpRaycastAt(es, cancelPt, out cancelChain, out cancelUnder);
                string centerHit = EpRaycastAt(es, centerPt, out centerChain, out centerUnder);

                bool saveOk = saveUnder == "save";
                bool cancelOk = cancelUnder == "cancel";
                bool suspicious = saveT == null || cancelT == null || !saveActive || !cancelActive ||
                                  !saveInter || !cancelInter || !saveOk || !cancelOk || es == null || !modOn;

                // modal effect state (best effort) -> auto-clear only when flag=true with zero handlers
                bool mOk = EpTryModal(out bool mShown, out int mHandlers, out int mSem, out object mSetter, out Type mValType);
                if (mOk && mShown && mHandlers == 0 && _epUnsticks < 3)
                {
                    _epUnsticks++;
                    bool cleared = EpClearModalFlag(mSetter, mValType);
                    NuLog("modal_unstick try=" + _epUnsticks + " ok=" + (cleared ? 1 : 0) + " handlers=" + mHandlers + " sem=" + mSem);
                    if (cleared) mShown = false;
                }
                string modalSig = mOk ? ((mShown ? "1" : "0") + "/" + mHandlers + "/" + mSem) : "na";

                string sig = "save[a=" + (saveActive ? 1 : 0) + " i=" + (saveInter ? 1 : 0) + " u=" + saveUnder + "]" +
                             " cancel[a=" + (cancelActive ? 1 : 0) + " i=" + (cancelInter ? 1 : 0) + " u=" + cancelUnder + "]" +
                             " es=" + (es != null ? 1 : 0) + " mod=" + mod + " ctr=" + centerUnder + ":" + centerHit +
                             " modal=" + modalSig;
                bool logNow = sig != _epLastSig || (burst && now - _epLastLogAt >= 1.0f) ||
                              (suspicious && now - _epLastLogAt >= 10f);
                if (!logNow) return;
                _epLastSig = sig;
                _epLastLogAt = now;
                NuLog("gate " + sig + " saveGate=" + saveGate + " cancelGate=" + cancelGate);
                if (suspicious || burst)
                {
                    string st = "-";
                    try { st = GameBridge.ReadRoomSceneState().ToString(); } catch { }
                    NuLog("gate_detail state=" + st +
                          " savePt=" + (int)savePt.x + "," + (int)savePt.y + " saveHit=" + saveHit + " chain=" + saveChain +
                          " cancelPt=" + (int)cancelPt.x + "," + (int)cancelPt.y + " cancelHit=" + cancelHit + " chain=" + cancelChain +
                          " centerChain=" + centerChain);
                }
            }
            catch (Exception e) { NuWarn("gate_probe_err " + e.GetType().Name); }
        }

        private static string EpCanvasGate(Transform t)
        {
            try
            {
                if (t == null) return "no_t";
                Transform p = t;
                int d = 0;
                while (p != null && d < 10)
                {
                    CanvasGroup cg = null;
                    try { cg = p.GetComponent<CanvasGroup>(); } catch { }
                    if (cg != null)
                        return (p.name ?? "-") + ":a=" + ((int)(cg.alpha * 100f)) + ",i=" + (cg.interactable ? 1 : 0) +
                               ",r=" + (cg.blocksRaycasts ? 1 : 0) + ",act=" + (cg.gameObject.activeInHierarchy ? 1 : 0);
                    p = p.parent;
                    d++;
                }
                return "no_cg";
            }
            catch { return "err"; }
        }

        private static Vector2 EpButtonPoint(Transform t)
        {
            try
            {
                if (t == null) return new Vector2(-1f, -1f);
                Canvas c = null;
                try { c = t.GetComponentInParent<Canvas>(); } catch { }
                Camera cam = null;
                try { if (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay) cam = c.worldCamera; } catch { }
                return RectTransformUtility.WorldToScreenPoint(cam, t.position);
            }
            catch { return new Vector2(-1f, -1f); }
        }

        private static string EpRaycastAt(EventSystem es, Vector2 pos, out string chain, out string under)
        {
            chain = "-";
            under = "none";
            if (es == null) return "no_es";
            try
            {
                var pd = new PointerEventData(es);
                pd.position = pos;
                var res = new Il2CppSystem.Collections.Generic.List<RaycastResult>();
                es.RaycastAll(pd, res);
                if (res.Count == 0) return "none";
                GameObject top = null;
                try { top = res[0].gameObject; } catch { }
                if (top == null) return "null";
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < res.Count && i < 4; i++)
                {
                    GameObject g = null;
                    try { g = res[i].gameObject; } catch { }
                    if (g == null) continue;
                    if (sb.Length > 0) sb.Append(">");
                    sb.Append(g.name ?? "-");
                }
                chain = sb.Length == 0 ? "none" : sb.ToString();
                try
                {
                    Transform t = top.transform;
                    int d = 0;
                    while (t != null && d < 14)
                    {
                        string n = t.name ?? "";
                        if (n == "P_SaveRoomButtonObject") { under = "save"; break; }
                        if (n == "P_CancelRoomEditButtonObject") { under = "cancel"; break; }
                        if (n.StartsWith("RPV2_", StringComparison.Ordinal)) { under = "rpv2"; break; }
                        t = t.parent;
                        d++;
                    }
                }
                catch { }
                return top.name ?? "-";
            }
            catch { return "err"; }
        }

        private static bool EpTryModal(out bool shown, out int handlers, out int sem, out object setter, out Type valType)
        {
            shown = false;
            handlers = -1;
            sem = -1;
            setter = null;
            valType = null;
            try
            {
                object mgr = null;
                try
                {
                    Type ti = GameBridge.T("IModalEffectRequest");
                    if (ti != null) mgr = GameBridge.Resolve(ti);
                    if (mgr == null)
                    {
                        Type tc = GameBridge.T("ModalEffectManager");
                        if (tc != null) mgr = GameBridge.Resolve(tc);
                    }
                }
                catch { }
                if (mgr == null) return false;
                try
                {
                    object list = GameBridge.Prop(mgr, "modalEffectHandlers");
                    if (list == null) list = GameBridge.Field(mgr, "modalEffectHandlers");
                    if (list != null)
                    {
                        object c = GameBridge.Prop(list, "Count");
                        if (c != null) handlers = Convert.ToInt32(c);
                    }
                }
                catch { }
                try
                {
                    object semObj = GameBridge.Prop(mgr, "semaphore");
                    if (semObj == null) semObj = GameBridge.Field(mgr, "semaphore");
                    if (semObj != null)
                    {
                        object c = GameBridge.Prop(semObj, "CurrentCount");
                        if (c != null) sem = Convert.ToInt32(c);
                    }
                }
                catch { }
                try
                {
                    setter = GameBridge.Prop(mgr, "IsModalWindowShownSetter");
                    if (setter == null) setter = GameBridge.Field(mgr, "<IsModalWindowShownSetter>k__BackingField");
                }
                catch { }
                try { valType = GameBridge.T("IsModalWindowShown"); } catch { }

                object boxed = null;
                if (setter != null)
                {
                    try
                    {
                        foreach (MethodInfo m in setter.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            if (m.GetParameters().Length != 0) continue;
                            if (m.Name != "Read" && !m.Name.EndsWith(".Read", StringComparison.Ordinal)) continue;
                            try { boxed = m.Invoke(setter, null); } catch { }
                            if (boxed != null) break;
                        }
                    }
                    catch { }
                }
                if (boxed == null && valType != null)
                {
                    try
                    {
                        Type open = GameBridge.T("IVariableReader`1") ?? GameBridge.TFull("TanitakaTech.StateVariable.IVariableReader`1");
                        Type closed = open != null ? open.MakeGenericType(valType) : null;
                        object reader = closed != null ? GameBridge.Resolve(closed) : null;
                        if (reader != null)
                        {
                            foreach (MethodInfo m in reader.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                            {
                                if (m.GetParameters().Length != 0) continue;
                                if (m.Name != "Read" && !m.Name.EndsWith(".Read", StringComparison.Ordinal)) continue;
                                try { boxed = m.Invoke(reader, null); } catch { }
                                if (boxed != null) break;
                            }
                        }
                    }
                    catch { }
                }
                if (boxed != null)
                {
                    object v = null;
                    try { v = GameBridge.Prop(boxed, "Value"); } catch { }
                    if (v == null) { try { v = GameBridge.Field(boxed, "<Value>k__BackingField"); } catch { } }
                    if (v is bool b) shown = b;
                }
                return true;
            }
            catch { return false; }
        }

        private static bool EpClearModalFlag(object setter, Type valType)
        {
            try
            {
                if (setter == null || valType == null) return false;
                object val = null;
                try { val = Activator.CreateInstance(valType, new object[] { false }); } catch { }
                if (val == null) { try { val = Activator.CreateInstance(valType); } catch { } }
                if (val == null) return false;
                MethodInfo set = null;
                foreach (MethodInfo m in setter.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "Set" && !m.Name.EndsWith(".Set", StringComparison.Ordinal)) continue;
                    var ps = m.GetParameters();
                    if (ps.Length != 1) continue;
                    string pn = ps[0].ParameterType.Name ?? "";
                    if (pn.IndexOf("IsModalWindowShown", StringComparison.Ordinal) < 0) continue;
                    set = m;
                    break;
                }
                if (set == null) return false;
                set.Invoke(setter, new object[] { val });
                return true;
            }
            catch { return false; }
        }

    }
}
