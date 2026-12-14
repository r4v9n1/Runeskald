using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Runeskald.Core;
using Runeskald.Pure;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Runeskald.UI
{
    public enum GameFont
    {
        /// <summary>Headings (Valheim-Norsebold).</summary>
        Norse,
        /// <summary>Body text (Valheim-AveriaSansLibre).</summary>
        Averia,
    }

    /// <summary>Where the game's controls can be copied from.</summary>
    public enum UiScene { MainMenu, World }

    /// <summary>
    /// Valheim-looking UI built from the game's own fonts, sprites and controls (copied from the inventory screen, the start menu
    /// and the settings window), so mod windows match the game and follow its UI scale, in a world and in the start menu. Also: inventory open/close events and input blocking for mod windows.
    /// </summary>
    public static class GameUI
    {
        private static readonly string[] NorseNames = { "Valheim-Norsebold", "Valheim-Norse", "Norsebold", "Norse" };
        private static readonly string[] AveriaNames = { "Valheim-AveriaSansLibre", "Valheim-AveriaSerifLibre", "AveriaSansLibre-Regular", "AveriaSerifLibre-Regular" };
        private static readonly Dictionary<GameFont, TMP_FontAsset> Fonts = new Dictionary<GameFont, TMP_FontAsset>();
        private static readonly LookupIndex<Sprite> Sprites = new LookupIndex<Sprite>(ListSprites, s => s != null);
        private static readonly List<GameObject> Windows = new List<GameObject>();
        private static bool _inventoryWasVisible;
        private static Canvas _canvas;
        private static readonly HashSet<GameObject> Blockers = new HashSet<GameObject>();

        /// <summary>The inventory screen opened (argument: the opened container, or null).</summary>
        public static event Action<Container> InventoryShown;
        public static event Action InventoryHidden;
        /// <summary>The inventory screen was created: game controls can now be copied (fires again after each new world).</summary>
        public static event Action<InventoryGui> TemplatesReady;

        /// <summary>
        /// Game controls can be copied: the start menu is ready, or the inventory screen was created in a world. Comes again
        /// with every menu and every world; a window on <see cref="Canvas"/> stays, so keep it and do not make it twice.
        /// </summary>
        public static event Action<UiScene> ControlsReady;

        /// <summary>True when the builders below have something to copy right now.</summary>
        public static bool ControlsAvailable { get { return InventoryGui.instance != null || (_menuReady && FejdStartup.instance != null); } }

        private static bool _menuReady;

        internal static void Init()
        {
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(InventoryGui), "Awake", null, PatchKind.Postfix, typeof(GameUI), nameof(AwakePostfix)),
                PatchSpec.Of(typeof(InventoryGui), "Show", new[] { typeof(Container), typeof(int) }, PatchKind.Postfix, typeof(GameUI), nameof(ShowPostfix)),
                PatchSpec.Of(typeof(InventoryGui), "Hide", Type.EmptyTypes, PatchKind.Prefix, typeof(GameUI), nameof(HidePrefix)),
                PatchSpec.Of(typeof(InventoryGui), "Hide", Type.EmptyTypes, PatchKind.Postfix, typeof(GameUI), nameof(HidePostfix)),
                // Movement and camera read PlayerController.TakeInput; use, hotbar and the other actions read Player.TakeInput.
                PatchSpec.Of(typeof(PlayerController), "TakeInput", new[] { typeof(bool) }, PatchKind.Postfix, typeof(GameUI), nameof(TakeInputPostfix)),
                PatchSpec.Of(typeof(Player), "TakeInput", Type.EmptyTypes, PatchKind.Postfix, typeof(GameUI), nameof(TakeInputPostfix)),
                PatchSpec.Of(typeof(GameCamera), "UpdateMouseCapture", Type.EmptyTypes, PatchKind.Postfix, typeof(GameUI), nameof(MouseCapturePostfix)),
            };
            Patches.Apply("UI", specs);
            Session.Ended += HideAllWindows;
            InitEscape();
            InitMenu();
        }

        private static void InitMenu()
        {
            if (Session.IsHeadless) return;
            KeyField.Init();
            Patches.Apply("UIMenu", new List<PatchSpec>
            {
                PatchSpec.Of(typeof(FejdStartup), "SetupGui", Type.EmptyTypes, PatchKind.Postfix, typeof(GameUI), nameof(MenuSetupPostfix)),
                PatchSpec.Of(typeof(FejdStartup), "OnDestroy", Type.EmptyTypes, PatchKind.Postfix, typeof(GameUI), nameof(MenuDestroyPostfix)),
                PatchSpec.Of(typeof(FejdStartup), "UpdateKeyboard", Type.EmptyTypes, PatchKind.Prefix, typeof(GameUI), nameof(MenuKeyboardPrefix)),
                PatchSpec.Of(typeof(FejdStartup), "UpdateGamepad", Type.EmptyTypes, PatchKind.Prefix, typeof(GameUI), nameof(MenuGamepadPrefix)),
            });
        }

        private static void MenuSetupPostfix(FejdStartup __instance)
        {
            _menuReady = true;
            Sprites.Invalidate();
            Fonts.Clear();
            MainMenu.MenuReady(__instance);
            SafeEvents.Invoke(ControlsReady, UiScene.MainMenu, "GameUI.ControlsReady");
        }

        private static void MenuDestroyPostfix()
        {
            _menuReady = false;
            MainMenu.MenuGone();
            HideAllWindows();
        }

        // The start menu reads arrows, Enter and the gamepad itself, past the windows above it.
        private static bool MenuKeyboardPrefix()
        {
            var top = TopEscapeWindow();
            if (top != null && EscapePressed() && !Runeskald.Input.InputState.IsTyping) { top.SetActive(false); return false; }
            return !IsBlockingInput;
        }

        private static bool MenuGamepadPrefix() { return !IsBlockingInput; }

        /// <summary>Leaving a world or the start menu closes every window made with <see cref="CreateWindow"/>.</summary>
        private static void HideAllWindows()
        {
            Windows.RemoveAll(w => w == null);
            foreach (var w in Windows) if (w.activeSelf) w.SetActive(false);
        }

        private static void AwakePostfix(InventoryGui __instance)
        {
            Sprites.Invalidate();
            Fonts.Clear();
            SafeEvents.Invoke(TemplatesReady, __instance, "GameUI.TemplatesReady");
            SafeEvents.Invoke(ControlsReady, UiScene.World, "GameUI.ControlsReady");
        }

        private static void ShowPostfix(Container container) { SafeEvents.Invoke(InventoryShown, container, "GameUI.InventoryShown"); }
        // The game calls Hide every frame while there is no live player (main menu, death); only a real close is an event.
        private static void HidePrefix() { _inventoryWasVisible = InventoryGui.IsVisible(); }
        private static void HidePostfix()
        {
            if (!_inventoryWasVisible) return;
            _inventoryWasVisible = false;
            SafeEvents.Invoke(InventoryHidden, "GameUI.InventoryHidden");
        }

        // ---------------- Input blocking ----------------

        /// <summary>
        /// While <paramref name="window"/> is active, the player does not move, attack or look around, and the mouse cursor is
        /// free. The block ends by itself when the window is hidden or destroyed.
        /// </summary>
        public static void BlockInputWhileActive(GameObject window)
        {
            if (window == null) throw new ArgumentNullException("window");
            Blockers.Add(window);
        }

        public static void StopBlocking(GameObject window) { Blockers.Remove(window); }

        /// <summary>True while any mod window blocks game input.</summary>
        public static bool IsBlockingInput
        {
            get
            {
                if (Blockers.Count == 0) return false;
                Blockers.RemoveWhere(g => g == null);
                foreach (var g in Blockers) if (g.activeInHierarchy) return true;
                return false;
            }
        }

        private static void TakeInputPostfix(ref bool __result) { if (__result && IsBlockingInput) __result = false; }

        private static void MouseCapturePostfix()
        {
            if (!IsBlockingInput) return;
            ZCursor.LockState = CursorLockMode.None;
            ZCursor.Show();
        }

        // ---------------- Fonts and sprites ----------------

        /// <summary>A game font. Falls back to any font the game's UI uses, then TextMeshPro's default.</summary>
        public static TMP_FontAsset Font(GameFont which)
        {
            TMP_FontAsset f;
            if (Fonts.TryGetValue(which, out f) && f != null) return f;
            var names = which == GameFont.Norse ? NorseNames : AveriaNames;
            var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            foreach (var n in names)
            {
                foreach (var a in all) if (a != null && string.Equals(a.name, n, StringComparison.Ordinal)) { f = a; break; }
                if (f != null) break;
            }
            if (f == null && InventoryGui.instance != null)
            {
                var t = InventoryGui.instance.GetComponentInChildren<TMP_Text>(true);
                if (t != null) f = t.font;
            }
            if (f == null) f = TMP_Settings.defaultFontAsset;
            if (f != null) Fonts[which] = f;
            return f;
        }

        /// <summary>A loaded game sprite by name ("panel_separator", "item_background", ...); null when not loaded.</summary>
        public static Sprite Sprite(string name)
        {
            Sprite s;
            // Listed again only after new assets may have loaded, not on each miss (listing every sprite is slow).
            return Sprites.TryGet(name, out s) ? s : null;
        }

        private static IEnumerable<KeyValuePair<string, Sprite>> ListSprites()
        {
            foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
                if (sp != null) yield return new KeyValuePair<string, Sprite>(sp.name, sp);
        }

        internal static void ForgetSprites() { Sprites.Invalidate(); }

        // ---------------- Builders ----------------

        /// <summary>
        /// A screen canvas for mod windows, drawn above the game's HUD, with the same scaling as the game's own UI.
        /// </summary>
        public static Transform Canvas
        {
            get
            {
                if (_canvas != null) return _canvas.transform;
                var go = new GameObject("Runeskald.Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                UnityEngine.Object.DontDestroyOnLoad(go);
                _canvas = go.GetComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = 1000;
                var scaler = go.GetComponent<CanvasScaler>();
                // The game's own scaler sets the scale every frame from the resolution and the GUI scale setting, as on
                // the game's canvases; Constant Pixel Size makes that scale the whole canvas.
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
                var gameUi = UiTemplates.AnyGameUi;
                var gameScaler = gameUi != null ? gameUi.GetComponentInParent<CanvasScaler>() : null;
                if (gameScaler != null) scaler.referencePixelsPerUnit = gameScaler.referencePixelsPerUnit;
                go.AddComponent<GuiScaler>();
                return _canvas.transform;
            }
        }

        /// <summary>A centred window with the inventory's wooden background, a title and optional dragging; hidden until shown.</summary>
        public static RectTransform CreateWindow(string name, Vector2 size, string title = null, bool draggable = true, bool blockInput = true)
        {
            var rt = CreatePanel(Canvas, name, size);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            if (!string.IsNullOrEmpty(title))
            {
                var t = CreateText(rt, title, 26f, GameFont.Norse, TextAlignmentOptions.Center);
                var trt = t.rectTransform;
                trt.anchorMin = new Vector2(0, 1); trt.anchorMax = new Vector2(1, 1); trt.pivot = new Vector2(0.5f, 1);
                trt.sizeDelta = new Vector2(-40, 40); trt.anchoredPosition = new Vector2(0, -12);
                t.color = new Color(1f, 0.63f, 0.24f); // the game's orange heading colour
            }
            if (draggable) rt.gameObject.AddComponent<DragWindow>();
            if (blockInput) BlockInputWhileActive(rt.gameObject);
            Windows.Add(rt.gameObject);
            rt.gameObject.SetActive(false);
            return rt;
        }

        /// <summary>A panel with the inventory's background image (copied, so it follows the game's look).</summary>
        public static RectTransform CreatePanel(Transform parent, string name, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.sizeDelta = size;
            var img = go.GetComponent<Image>();
            var source = UiTemplates.Background;
            if (source != null)
            {
                img.sprite = source.sprite;
                img.type = source.type;
                img.color = source.color;
                img.material = source.material;
                img.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier;
            }
            else img.color = new Color(0.12f, 0.1f, 0.08f, 0.94f);
            return rt;
        }

        /// <summary>Text in a game font. "$key" text is translated.</summary>
        public static TextMeshProUGUI CreateText(Transform parent, string text, float size = 18f, GameFont font = GameFont.Averia, TextAlignmentOptions align = TextAlignmentOptions.Left)
        {
            // TextMeshPro looks for its font in Awake and Valheim has no default TMP font (one warning per text):
            // the component is added while the object is inactive and gets the game font before Awake runs. It is
            // activated while still an (active) root object, so Awake runs now and loads the TMP default settings
            // (wrapping, kerning, box size) even under a hidden window, then it is parented.
            var go = new GameObject("Text", typeof(RectTransform));
            go.SetActive(false);
            var t = go.AddComponent<TextMeshProUGUI>();
            t.font = Font(font);
            go.SetActive(true);
            go.transform.SetParent(parent, false);
            t.fontSize = size;
            t.alignment = align;
            t.color = Color.white;
            t.raycastTarget = false;
            t.text = text != null && text.IndexOf('$') >= 0 && global::Localization.instance != null ? global::Localization.instance.Localize(text) : (text ?? "");
            return t;
        }

        /// <summary>A copy of the game's button with new text and click action. Null while <see cref="ControlsAvailable"/> is false.</summary>
        public static Button CreateButton(Transform parent, string text, Action onClick, Vector2? size = null)
        {
            var go = Control(UiTemplates.Button, "CreateButton", parent);
            if (go == null) return null;
            go.name = "Button";
            foreach (var extra in go.GetComponentsInChildren<UIGamePad>(true)) UnityEngine.Object.Destroy(extra); // no gamepad hint of the craft key
            var b = go.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent(); // drops the game's persistent craft listener too
            if (onClick != null) b.onClick.AddListener(() => { try { onClick(); } catch (Exception e) { Log.Error("Button '" + text + "' failed: " + e); } });
            b.interactable = true;
            var label = go.GetComponentInChildren<TMP_Text>(true);
            if (label != null) label.text = text != null && text.IndexOf('$') >= 0 && global::Localization.instance != null ? global::Localization.instance.Localize(text) : (text ?? "");
            if (size.HasValue) ((RectTransform)go.transform).sizeDelta = size.Value;
            return b;
        }

        /// <summary>A copy of the inventory's item slot (background, icon, amount, durability, quality children). Null before the inventory exists.</summary>
        public static GameObject CreateItemSlot(Transform parent)
        {
            var gui = InventoryGui.instance;
            if (gui == null || gui.m_playerGrid == null || gui.m_playerGrid.m_elementPrefab == null) { Log.Warn("CreateItemSlot before the inventory screen exists; use GameUI.TemplatesReady."); return null; }
            var go = UnityEngine.Object.Instantiate(gui.m_playerGrid.m_elementPrefab, parent, false);
            go.name = "ItemSlot";
            go.SetActive(true);
            return go;
        }

        /// <summary>Shows an item in a slot made by <see cref="CreateItemSlot"/>, the way the inventory does (null clears it).</summary>
        public static void SetSlot(GameObject slot, ItemDrop.ItemData item)
        {
            var el = slot != null ? slot.GetComponent<InventoryElement>() : null;
            if (el == null) return;
            if (el.m_icon != null) { el.m_icon.enabled = item != null; if (item != null) { el.m_icon.sprite = item.GetIcon(); el.m_icon.color = Color.white; } }
            if (el.m_amount != null) { el.m_amount.enabled = item != null && item.m_shared.m_maxStackSize > 1; if (item != null) el.m_amount.text = item.m_stack + "/" + item.m_shared.m_maxStackSize; }
            if (el.m_quality != null) { el.m_quality.enabled = item != null && item.m_shared.m_maxQuality > 1; if (item != null) el.m_quality.text = item.m_quality.ToString(); }
            if (el.m_durability != null)
            {
                bool show = item != null && item.m_shared.m_useDurability && item.m_durability < item.GetMaxDurability();
                el.m_durability.gameObject.SetActive(show);
                if (show) el.m_durability.SetValue(item.GetDurabilityPercentage());
            }
            if (el.m_equiped != null) el.m_equiped.enabled = item != null && item.m_equipped;
            if (el.m_queued != null) el.m_queued.enabled = false;
            if (el.m_noteleport != null) el.m_noteleport.enabled = item != null && !item.m_shared.m_teleportable;
            if (el.m_food != null) el.m_food.enabled = false;
            if (el.m_tooltip != null)
            {
                if (item != null) el.m_tooltip.Set(item.m_shared.m_name, item.GetTooltip());
                else el.m_tooltip.Set("", "");
            }
        }

        /// <summary>Adds the game's tooltip to any element (copies the tooltip prefab from the inventory).</summary>
        public static UITooltip AddTooltip(GameObject target, string topic, string text)
        {
            if (target == null) throw new ArgumentNullException("target");
            var tip = target.GetComponent<UITooltip>() ?? target.AddComponent<UITooltip>();
            if (tip.m_tooltipPrefab == null && InventoryGui.instance != null)
            {
                var source = InventoryGui.instance.GetComponentInChildren<UITooltip>(true);
                if (source != null) tip.m_tooltipPrefab = source.m_tooltipPrefab;
            }
            tip.m_topic = topic ?? "";
            tip.m_text = text ?? "";
            return tip;
        }

        /// <summary>
        /// A vertical scroll view of the given size (a mask and a copy of the game's scrollbar). Returns the
        /// content RectTransform (VerticalLayoutGroup + ContentSizeFitter); add children to it. Null while
        /// <see cref="ControlsAvailable"/> is false.
        /// </summary>
        public static RectTransform CreateScrollList(Transform parent, Vector2 size)
        {
            var source = Available("CreateScrollList") ? UiTemplates.Scrollbar : null;
            if (source == null) return null;
            try
            {
                var root = new GameObject("ScrollList", typeof(RectTransform), typeof(ScrollRect));
                var rrt = (RectTransform)root.transform;
                rrt.SetParent(parent, false);
                rrt.sizeDelta = size;

                var bar = UnityEngine.Object.Instantiate(source.gameObject, rrt, false);
                bar.name = "Scrollbar";
                bar.SetActive(true);
                foreach (var extra in bar.GetComponentsInChildren<UIGamePad>(true)) UnityEngine.Object.Destroy(extra);
                var brt = (RectTransform)bar.transform;
                float barWidth = brt.rect.width > 1f ? brt.rect.width : (brt.sizeDelta.x > 1f ? brt.sizeDelta.x : 16f);
                brt.anchorMin = new Vector2(1, 0); brt.anchorMax = new Vector2(1, 1); brt.pivot = new Vector2(1, 0.5f);
                brt.anchoredPosition = Vector2.zero; brt.sizeDelta = new Vector2(barWidth, 0);
                var scrollbar = bar.GetComponent<Scrollbar>();
                scrollbar.onValueChanged = new Scrollbar.ScrollEvent();
                scrollbar.direction = Scrollbar.Direction.BottomToTop;
                scrollbar.value = 1f;

                var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
                var vrt = (RectTransform)viewport.transform;
                vrt.SetParent(rrt, false);
                vrt.anchorMin = Vector2.zero; vrt.anchorMax = Vector2.one; vrt.pivot = new Vector2(0, 1);
                vrt.offsetMin = Vector2.zero; vrt.offsetMax = new Vector2(-barWidth - 4f, 0);
                viewport.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.2f); // also catches the wheel over empty space

                var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
                var crt = (RectTransform)content.transform;
                crt.SetParent(vrt, false);
                crt.anchorMin = new Vector2(0, 1); crt.anchorMax = new Vector2(1, 1); crt.pivot = new Vector2(0.5f, 1);
                crt.anchoredPosition = Vector2.zero; crt.sizeDelta = Vector2.zero;
                var layout = content.GetComponent<VerticalLayoutGroup>();
                layout.padding = new RectOffset(8, 8, 6, 6);
                layout.spacing = 4f;
                layout.childAlignment = TextAnchor.UpperLeft;
                layout.childControlWidth = true; layout.childControlHeight = true;
                layout.childForceExpandWidth = true; layout.childForceExpandHeight = false;
                content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                var scroll = root.GetComponent<ScrollRect>();
                scroll.content = crt;
                scroll.viewport = vrt;
                scroll.horizontal = false;
                scroll.vertical = true;
                scroll.movementType = ScrollRect.MovementType.Clamped;
                scroll.scrollSensitivity = 40f;
                scroll.verticalScrollbar = scrollbar;
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
                return crt;
            }
            catch (Exception e)
            {
                Log.Error("CreateScrollList failed: " + e);
                return null;
            }
        }

        /// <summary>A copy of the game's toggle, a 22 px box. Null while <see cref="ControlsAvailable"/> is false.</summary>
        public static Toggle CreateToggle(Transform parent, bool value, Action<bool> onChanged)
        {
            return CreateToggle(parent, value, onChanged, 22f);
        }

        /// <summary>
        /// A copy of the game's toggle as a square box of <paramref name="size"/> px, without a label (the caller labels
        /// it). Null while <see cref="ControlsAvailable"/> is false.
        /// </summary>
        public static Toggle CreateToggle(Transform parent, bool value, Action<bool> onChanged, float size)
        {
            var go = Control(UiTemplates.Toggle, "CreateToggle", parent);
            if (go == null) return null;
            go.name = "Toggle";
            go.SetActive(true);
            foreach (var extra in go.GetComponentsInChildren<UIGamePad>(true)) UnityEngine.Object.Destroy(extra);
            var t = go.GetComponent<Toggle>();
            FitToggle(t, size);
            t.onValueChanged = new Toggle.ToggleEvent(); // drops the game's PvP listener
            t.group = null;
            t.isOn = value;
            t.interactable = true;
            if (onChanged != null) t.onValueChanged.AddListener(v => { try { onChanged(v); } catch (Exception e) { Log.Error("Toggle failed: " + e); } });
            return t;
        }

        // The PvP prefab keeps its own box, tick and label sizes, so sizing only the toggle's root leaves a large box and a
        // hidden label taking room: drop the labels and fit the box to the root and the tick inside the box.
        private static void FitToggle(Toggle t, float size)
        {
            var root = (RectTransform)t.transform;
            var box = t.targetGraphic != null ? t.targetGraphic.rectTransform : null;
            var tick = t.graphic != null ? t.graphic.rectTransform : null;
            foreach (var label in t.GetComponentsInChildren<TMP_Text>(true))
            {
                var lt = label.transform;
                bool holdsGraphic = (box != null && box.IsChildOf(lt)) || (tick != null && tick.IsChildOf(lt));
                if (lt == root || holdsGraphic) { label.text = ""; continue; }
                label.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(label.gameObject);
            }
            // A fitter or layout group on the copied root would size the box again on every layout pass.
            foreach (var fitter in t.GetComponents<ContentSizeFitter>()) UnityEngine.Object.Destroy(fitter);
            foreach (var group in t.GetComponents<LayoutGroup>()) group.enabled = false;
            root.sizeDelta = new Vector2(size, size);
            if (box != null && box != root) Fill(box, 0f);
            if (tick != null && tick != root && tick != box) Fill(tick, Mathf.Round(size * 0.12f));
            // With the label gone, the box is what takes the click.
            if (t.targetGraphic != null) t.targetGraphic.raycastTarget = true;
        }

        private static void Fill(RectTransform r, float inset)
        {
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.pivot = new Vector2(0.5f, 0.5f);
            r.anchoredPosition = Vector2.zero;
            r.offsetMin = new Vector2(inset, inset); r.offsetMax = new Vector2(-inset, -inset);
            r.localScale = Vector3.one;
        }

        /// <summary>
        /// A copy of the game's text input field. <paramref name="onSubmit"/> runs on Enter or when
        /// focus leaves with a changed text. Null while <see cref="ControlsAvailable"/> is false.
        /// </summary>
        public static TMP_InputField CreateInputField(Transform parent, string text, Action<string> onSubmit, Vector2? size = null)
        {
            var go = Control(UiTemplates.InputField, "CreateInputField", parent);
            if (go == null) return null;
            go.name = "InputField";
            go.SetActive(true);
            foreach (var extra in go.GetComponentsInChildren<UIGamePad>(true)) UnityEngine.Object.Destroy(extra);
            var field = go.GetComponent<TMP_InputField>();
            field.onSubmit = new TMP_InputField.SubmitEvent();
            field.onEndEdit = new TMP_InputField.SubmitEvent();
            field.onValueChanged = new TMP_InputField.OnChangeEvent();
            field.onSelect = new TMP_InputField.SelectionEvent();
            field.onDeselect = new TMP_InputField.SelectionEvent();
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.characterLimit = 0;
            field.interactable = true;
            field.text = text ?? "";
            string last = field.text;
            if (onSubmit != null)
                field.onEndEdit.AddListener(v =>
                {
                    if (string.Equals(v, last, StringComparison.Ordinal)) return;
                    last = v;
                    try { onSubmit(v); } catch (Exception e) { Log.Error("Input field failed: " + e); }
                });
            if (size.HasValue) ((RectTransform)go.transform).sizeDelta = size.Value;
            return field;
        }

        private static bool Available(string builder)
        {
            if (ControlsAvailable) return true;
            Log.Warn(builder + " before the game's controls exist; use GameUI.ControlsReady.");
            return false;
        }

        // The inventory's controls are made to be copied in place; those of the settings window are cleaned first.
        private static GameObject Control(Component source, string builder, Transform parent)
        {
            if (!Available(builder)) return null;
            if (source == null) { Log.Warn(builder + ": the game has no such control in this scene."); return null; }
            if (InventoryGui.instance != null)
            {
                var copy = UnityEngine.Object.Instantiate(source.gameObject, parent, false);
                UiTemplates.Unstretch((RectTransform)copy.transform, ((RectTransform)source.transform).rect.size);
                return copy;
            }
            var go = UiTemplates.Copy(source.gameObject, source.name);
            UiTemplates.Place(go, parent, null);
            return go;
        }

        // ---------------- Controls of the settings window ----------------

        /// <summary>
        /// A copy of the slider of the game's settings window. <paramref name="valueText"/> writes the value at its right end
        /// (left out: no text). Null while <see cref="ControlsAvailable"/> is false.
        /// </summary>
        public static Slider CreateSlider(Transform parent, float min, float max, float value, Action<float> onChanged, bool wholeNumbers = false, Func<float, string> valueText = null, Vector2? size = null)
        {
            if (!(max > min)) throw new ArgumentException("the largest value must be above the smallest", "max");
            if (!Available("CreateSlider") || UiTemplates.Slider == null) return null;
            var go = UiTemplates.Copy(UiTemplates.Slider.gameObject, "Slider");
            var s = go.GetComponent<Slider>();
            s.onValueChanged = new Slider.SliderEvent(); // drops the game's setting
            s.wholeNumbers = wholeNumbers;
            s.minValue = min; s.maxValue = max;
            s.value = value;
            s.interactable = true;
            TMP_Text shown = null;
            foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
            {
                if (valueText != null && shown == null && t.name == "Value") { shown = t; continue; }
                UnityEngine.Object.DestroyImmediate(t.gameObject); // the caller labels it
            }
            if (shown != null)
            {
                var rt = shown.rectTransform;
                rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f); rt.pivot = new Vector2(0f, 0.5f);
                rt.anchoredPosition = new Vector2(12f, 0f); rt.sizeDelta = new Vector2(60f, 20f);
                shown.alignment = TextAlignmentOptions.Left;
                shown.gameObject.SetActive(true);
                shown.text = valueText(s.value);
            }
            s.onValueChanged.AddListener(v => UiTemplates.Guard(() =>
            {
                if (shown != null) shown.text = valueText(v);
                if (onChanged != null) onChanged(v);
            }, "Slider"));
            UiTemplates.Place(go, parent, size);
            return s;
        }

        /// <summary>
        /// A copy of the dropdown of the game's settings window. "$key" options are translated. <paramref name="onChanged"/>
        /// gets the place of the choice in the list. Null while <see cref="ControlsAvailable"/> is false.
        /// </summary>
        public static TMP_Dropdown CreateDropdown(Transform parent, IList<string> options, int selected, Action<int> onChanged, Vector2? size = null)
        {
            if (options == null || options.Count == 0) throw new ArgumentException("a dropdown needs at least one option", "options");
            if (!Available("CreateDropdown") || UiTemplates.Dropdown == null) return null;
            var go = UiTemplates.Copy(UiTemplates.Dropdown.gameObject, "Dropdown");
            var d = go.GetComponent<TMP_Dropdown>();
            d.onValueChanged = new TMP_Dropdown.DropdownEvent(); // drops the game's setting
            for (int i = go.transform.childCount - 1; i >= 0; i--)
            {
                // The setting's name stands beside the box as a second label.
                var c = go.transform.GetChild(i);
                if (c.GetComponent<TMP_Text>() != null && d.captionText != null && c != d.captionText.transform) UnityEngine.Object.DestroyImmediate(c.gameObject);
            }
            d.ClearOptions();
            var texts = new List<string>();
            foreach (var o in options) texts.Add(UiTemplates.Translated(o));
            d.AddOptions(texts);
            d.value = Mathf.Clamp(selected, 0, options.Count - 1);
            d.interactable = true;
            if (onChanged != null) d.onValueChanged.AddListener(i => UiTemplates.Guard(() => onChanged(i), "Dropdown"));
            UiTemplates.Place(go, parent, size);
            d.RefreshShownValue();
            return d;
        }

        /// <summary>
        /// A button that shows the key of <paramref name="entry"/> and lets the player press a new one. Null while
        /// <see cref="ControlsAvailable"/> is false.
        /// </summary>
        public static KeyField CreateKeyField(Transform parent, ConfigEntry<KeyboardShortcut> entry, Vector2? size = null)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            return MakeKeyField(parent, entry, null, size);
        }

        /// <summary>The same for a gamepad binding: one button, or a second one pressed while the first is held.</summary>
        public static KeyField CreateGamepadField(Transform parent, ConfigEntry<Runeskald.Input.GamepadChord> entry, Vector2? size = null)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            return MakeKeyField(parent, null, entry, size);
        }

        private static KeyField MakeKeyField(Transform parent, ConfigEntry<KeyboardShortcut> key, ConfigEntry<Runeskald.Input.GamepadChord> pad, Vector2? size)
        {
            var b = CreateButton(parent, "", null, size ?? new Vector2(200f, 40f));
            if (b == null) return null;
            b.name = "KeyField";
            var f = b.gameObject.AddComponent<KeyField>();
            f.Setup(b, key, pad);
            return f;
        }

        // ---------------- Escape ----------------

        private static readonly List<GameObject> EscapeWindows = new List<GameObject>();

        /// <summary>
        /// While <paramref name="window"/> is active, Escape (or the gamepad menu button) closes it instead of opening the
        /// game menu; the topmost such window closes first. Escape while a text field of it has focus only leaves the field.
        /// </summary>
        public static void CloseOnEscape(GameObject window)
        {
            if (window == null) throw new ArgumentNullException("window");
            if (!EscapeWindows.Contains(window)) EscapeWindows.Add(window);
        }

        private static void InitEscape()
        {
            System.Reflection.MethodInfo m;
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Method(typeof(ZInput), "GetKeyDown", new[] { typeof(KeyCode), typeof(bool) }, out m),
                MemberInfoCheck.Method(typeof(ZInput), "GetButtonDown", new[] { typeof(string) }, out m),
            };
            var specs = new List<PatchSpec>
            {
                // Menu.Update opens the menu with Show() when Escape is pressed and no game window is open.
                PatchSpec.Of(typeof(Menu), "Show", Type.EmptyTypes, PatchKind.Prefix, typeof(GameUI), nameof(MenuShowPrefix)),
            };
            Patches.Apply("UIEscape", specs, members);
        }

        private static bool MenuShowPrefix()
        {
            var top = TopEscapeWindow();
            if (top == null || !EscapePressed()) return true; // another caller of Show: untouched
            if (Runeskald.Input.InputState.IsTyping) return false; // the text field leaves focus; the window stays open
            top.SetActive(false);
            return false;
        }

        private static GameObject TopEscapeWindow()
        {
            if (EscapeWindows.Count == 0) return null;
            EscapeWindows.RemoveAll(w => w == null);
            GameObject top = null;
            foreach (var w in EscapeWindows)
            {
                if (!w.activeInHierarchy) continue;
                if (top == null || w.transform.GetSiblingIndex() > top.transform.GetSiblingIndex()) top = w;
            }
            return top;
        }

        private static bool EscapePressed()
        {
            try { return ZInput.GetKeyDown(KeyCode.Escape, true) || ZInput.GetButtonDown("JoyMenu"); }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Lets the player drag a window by any part not covered by a control.</summary>
    public sealed class DragWindow : MonoBehaviour, IBeginDragHandler, IDragHandler
    {
        private RectTransform _rt;
        private Vector2 _offset;

        private void Awake() { _rt = (RectTransform)transform; }

        public void OnBeginDrag(PointerEventData e)
        {
            Vector2 local;
            RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)_rt.parent, e.position, e.pressEventCamera, out local);
            _offset = _rt.anchoredPosition - local;
        }

        public void OnDrag(PointerEventData e)
        {
            Vector2 local;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)_rt.parent, e.position, e.pressEventCamera, out local))
                _rt.anchoredPosition = local + _offset;
        }
    }
}
