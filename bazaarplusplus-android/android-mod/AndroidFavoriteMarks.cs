using BazaarGameClient.Domain.Models.Cards;
using Il2CppInterop.Runtime;
using TheBazaar;
using TheBazaar.UI;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

namespace BazaarPlusPlus.Android;

// Flags offered cards (shop, rewards, events) that belong to a starred custom build with
// a pulsing line inside the top border. Game-owned card objects are never touched.
public sealed class AndroidFavoriteMarks(IntPtr pointer) : MonoBehaviour(pointer)
{
    // Indexed by CustomBuildStore.StarColor; the build list paints each starred row with the same colour.
    internal static readonly Color[] Colors =
    {
        new(1f, .78f, .30f, 1), new(.35f, .75f, 1f, 1), new(.45f, .90f, .50f, 1),
        new(1f, .50f, .75f, 1), new(.72f, .55f, 1f, 1), new(1f, .55f, .40f, 1),
    };
    private const int MaxColorsPerCard = 3;
    private static bool _stale = true;

    // Call after any change to the saved builds.
    internal static void Invalidate() => _stale = true;

    private readonly CustomBuildStore _store = new(AndroidCustomBuildPanel.StorePath);
    private readonly Dictionary<Guid, (CustomBuild Build, int Number)[]> _stars = new();
    private readonly List<(CardController Card, Guid Template, int[] Colors)> _targets = new();
    private sealed class Mark(RawImage line, Texture2D texture)
    {
        internal readonly RawImage Line = line;
        internal readonly Texture2D Texture = texture;
        internal int[] Palette = Array.Empty<int>();
    }
    private readonly List<Mark> _marks = new();
    private FavoriteSwipe? _swipe;
    private IntPtr _pressedCard;
    private Guid _pressedTemplate;
    private readonly AndroidFavoriteBuildPopup _popup = new();
    private string[] _selection = Array.Empty<string>();
    private IntPtr _state;
    private IntPtr _player;
    private int _scene;
    private RectTransform? _root;
    private float _nextMatch;
    private int _shown = -1;
    private int _failures;

    public void Update()
    {
        try
        {
            if (_stale) { _swipe = null; _popup.Close(); Reload(); }
            var hidden = _stars.Count == 0 || AndroidBuildPanelController.AnyOpen || CollectionController.AnyOpen
                || AndroidHistoryPanel.AnyOpen || AndroidHoldPreview.Active;
            if (_popup.IsOpen && (hidden || !SameSelection())) _popup.Close();
            _popup.Tick();
            if (hidden || _popup.IsOpen)
            {
                _targets.Clear();
                _nextMatch = 0;
            }
            else if (Time.realtimeSinceStartup >= _nextMatch)
            {
                _nextMatch = Time.realtimeSinceStartup + .25f;
                Match();
            }
            if (_targets.Count == 0) _swipe = null;
            else TrackSwipe();
            Draw();
        }
        catch (Exception error)
        {
            _failures++;
            Plugin.PluginLog?.LogError($"[BPP][Android] event=android.favorite_marks.failed count={_failures} exception={error}");
            _popup.Close();
            _targets.Clear();
            _swipe = null;
            foreach (var mark in _marks) mark.Line.gameObject.SetActive(false);
            if (_failures >= 3) enabled = false;
        }
    }

    private void Reload()
    {
        _stale = false;
        _stars.Clear();
        _nextMatch = 0;
        try { _store.Load(); }
        catch (Exception error)
        {
            Plugin.PluginLog?.LogWarning($"[BPP][Android] event=android.favorite_marks.load_failed type={error.GetType().Name}");
            return;
        }
        var starred = _store.Builds.Select((build, index) => (Build: build, Number: index + 1))
            .Where(entry => entry.Build.Star != null).ToArray();
        foreach (var cards in starred.SelectMany(entry => entry.Build.Items.Select(item =>
            (item.TemplateId, entry.Build, entry.Number))).GroupBy(entry => entry.TemplateId))
            _stars[cards.Key] = cards.Select(entry => (entry.Build, entry.Number)).Distinct().ToArray();
        Plugin.PluginLog?.LogInfo($"[BPP][Android] event=android.favorite_marks.loaded builds={starred.Length} cards={_stars.Count}");
    }

    // Shop stock, monster loot and event offers are all read from the current selection set.
    private void Match()
    {
        _targets.Clear();
        var offered = Data.CurrentState?.SelectionSet;
        var lookup = Data.CardAndSkillLookup;
        if (offered != null && lookup != null)
        {
            for (var index = 0; index < offered.Count; index++)
            {
                var card = Data.GetCard(offered[index]);
                var item = card?.TryCast<ItemCard>();
                if (item == null || !_stars.TryGetValue(Guid.Parse(item.TemplateId.ToString()), out var builds)) continue;
                var controller = lookup.GetCardController(card!)?.TryCast<CardController>();
                if (controller != null) _targets.Add((controller, Guid.Parse(item.TemplateId.ToString()),
                    builds.Select(entry => CustomBuildStore.StarColor(entry.Build.Star!.Value)).Distinct().Take(MaxColorsPerCard).ToArray()));
            }
        }
        if (_targets.Count == _shown) return;
        _shown = _targets.Count;
        Plugin.PluginLog?.LogInfo($"[BPP][Android] event=android.favorite_marks.matched offered={offered?.Count ?? 0} marked={_shown}");
    }

    // Observe the native card drag without placing a button over the card.
    private void TrackSwipe()
    {
        var screen = Touchscreen.current;
        if (screen == null) { _swipe = null; return; }
        var touch = screen.primaryTouch;
        if (!touch.press.isPressed && !touch.press.wasReleasedThisFrame) { _swipe = null; return; }
        if (_swipe == null && !touch.press.wasPressedThisFrame) return;
        var id = touch.touchId.ReadValue();
        var position = touch.position.ReadValue();
        foreach (var contact in screen.touches)
        {
            if (contact.press.isPressed && contact.touchId.ReadValue() != id)
            {
                _swipe = null;
                return;
            }
        }
        if (touch.press.wasPressedThisFrame)
        {
            _swipe = null;
            BeginSwipe(id, touch.startPosition.ReadValue());
        }
        if (_swipe == null) return;
        if (touch.phase.ReadValue() == UnityEngine.InputSystem.TouchPhase.Canceled)
        {
            _swipe = null;
            return;
        }
        var open = _swipe.Move(id, position.x, position.y);
        if (_swipe.Finished || !touch.press.isPressed) _swipe = null;
        if (!open || !SameSelection() || !_stars.TryGetValue(_pressedTemplate, out var builds)) return;
        Match();
        foreach (var target in _targets)
        {
            if (target.Card == null || target.Card.Pointer != _pressedCard || target.Template != _pressedTemplate) continue;
            _popup.Open(_pressedTemplate, builds);
            break;
        }
        if (_popup.IsOpen) _targets.Clear();
    }

    private void BeginSwipe(int id, Vector2 start)
    {
        var events = EventSystem.current;
        if (events == null) return;
        var results = new Il2CppSystem.Collections.Generic.List<RaycastResult>();
        events.RaycastAll(new PointerEventData(events) { pointerId = id, position = start }, results);
        // A menu or tooltip in front of a card owns the gesture.
        foreach (var result in results)
        {
            if (result.gameObject == null || result.gameObject.name == "BPP.MonsterBackdrop") continue;
            var card = result.gameObject.GetComponentInParent<CardController>();
            if (card == null) return;
            foreach (var target in _targets)
            {
                if (target.Card == null || target.Card.Pointer != card.Pointer) continue;
                var box = AndroidHoldPreviewVisuals.CardBounds(card);
                if (!box.HasValue) return;
                _pressedCard = card.Pointer;
                _pressedTemplate = target.Template;
                _selection = Selection();
                _state = Data.CurrentState?.Pointer ?? IntPtr.Zero;
                _player = Data.Run?.Player?.Pointer ?? IntPtr.Zero;
                _scene = SceneManager.GetActiveScene().handle;
                _swipe = new FavoriteSwipe(id, start.x, start.y, box.Value.height);
                return;
            }
            return;
        }
    }

    private void Draw()
    {
        var pulse = .82f + .18f * Mathf.Sin(Time.realtimeSinceStartup * Mathf.PI);
        var used = 0;
        foreach (var (card, _, colors) in _targets)
        {
            if (card == null) continue;
            var bounds = AndroidHoldPreviewVisuals.CardBounds(card);
            if (!bounds.HasValue) continue;
            var box = bounds.Value;
            var mark = GetMark(used++);
            mark.Line.rectTransform.sizeDelta = new Vector2(box.width * .88f, box.height * .10f);
            mark.Line.rectTransform.anchoredPosition = new Vector2(box.center.x, box.yMax - box.height * .09f);
            if (!mark.Palette.SequenceEqual(colors))
            {
                PaintLine(mark.Texture, colors);
                mark.Palette = colors;
            }
            mark.Line.color = new Color(1, 1, 1, pulse);
            mark.Line.gameObject.SetActive(true);
        }
        for (var index = used; index < _marks.Count; index++) _marks[index].Line.gameObject.SetActive(false);
    }

    private Mark GetMark(int index)
    {
        if (_root == null)
        {
            var canvas = new GameObject("BPP.FavoriteMarksCanvas", new Il2CppSystem.Type[] { Il2CppType.Of<RectTransform>() });
            DontDestroyOnLoad(canvas);
            var overlay = canvas.AddComponent<Canvas>();
            overlay.renderMode = RenderMode.ScreenSpaceOverlay;
            // Above the table, below every plugin panel.
            overlay.sortingOrder = 5;
            _root = canvas.GetComponent<RectTransform>();
        }
        while (_marks.Count <= index)
        {
            var line = NativeUi.Rect("BPP.FavoriteGlow", _root!, Vector2.zero, Vector2.zero);
            var glow = line.gameObject.AddComponent<RawImage>();
            glow.raycastTarget = false;
            var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            glow.texture = texture;
            _marks.Add(new Mark(glow, texture));
        }
        return _marks[index];
    }

    private static string[] Selection()
    {
        var selection = Data.CurrentState?.SelectionSet;
        if (selection == null) return Array.Empty<string>();
        var ids = new string[selection.Count];
        for (var i = 0; i < ids.Length; i++) ids[i] = selection[i].ToString();
        return ids;
    }

    private bool SameSelection() => _selection.Length > 0
        && _state == (Data.CurrentState?.Pointer ?? IntPtr.Zero)
        && _player != IntPtr.Zero && _player == (Data.Run?.Player?.Pointer ?? IntPtr.Zero)
        && _scene == SceneManager.GetActiveScene().handle && _selection.SequenceEqual(Selection());

    public void OnDisable()
    {
        _popup.Close();
        _targets.Clear();
        _swipe = null;
        foreach (var mark in _marks) if (mark.Line != null) mark.Line.gameObject.SetActive(false);
    }

    private const int Width = 128;
    private const int Height = 32;

    // Only palette changes repaint the pooled texture. Animation changes UI opacity.
    private static void PaintLine(Texture2D texture, int[] palette)
    {
        var pixels = new Color[Width * Height];
        for (var x = 0; x < Width; x++)
        {
            var u = x / (Width - 1f);
            var fade = Mathf.SmoothStep(0, 1, Mathf.Min(u, 1 - u) / .18f);
            var position = Mathf.Clamp(u * palette.Length - .5f, 0, palette.Length - 1);
            var left = Mathf.FloorToInt(position);
            var right = Mathf.Min(left + 1, palette.Length - 1);
            var tint = Color.Lerp(Colors[palette[left]], Colors[palette[right]], position - left);
            for (var y = 0; y < Height; y++)
            {
                var distance = Mathf.Abs(2f * y / (Height - 1) - 1);
                var core = 1 - Mathf.SmoothStep(0, 1, (distance - .10f) / .12f);
                var glow = .72f * (1 - distance) * (1 - distance);
                var color = Color.Lerp(tint, Color.white, .28f * core);
                color.a = fade * Mathf.Lerp(glow, 1, core);
                pixels[y * Width + x] = color;
            }
        }
        texture.SetPixels(pixels);
        texture.Apply(false);
    }
}
