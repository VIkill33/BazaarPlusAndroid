using BazaarGameClient.Domain.Models.Cards;
using Il2CppInterop.Runtime;
using TheBazaar;
using TheBazaar.UI;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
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
    private sealed class Hit(RectTransform root, RawImage line, Texture2D texture)
    {
        internal readonly RectTransform Root = root;
        internal readonly RawImage Line = line;
        internal readonly Texture2D Texture = texture;
        internal int[] Palette = Array.Empty<int>();
        internal CardController? Card;
        internal Guid Template;
        internal IntPtr PressedCard;
        internal Guid PressedTemplate;
    }
    private readonly List<Hit> _hits = new();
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
            if (_stale) { _popup.Close(); Reload(); }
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
            Draw();
        }
        catch (Exception error)
        {
            _failures++;
            Plugin.PluginLog?.LogError($"[BPP][Android] event=android.favorite_marks.failed count={_failures} exception={error}");
            _popup.Close();
            _targets.Clear();
            foreach (var hit in _hits) hit.Root.gameObject.SetActive(false);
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

    private void Draw()
    {
        var pulse = .82f + .18f * Mathf.Sin(Time.realtimeSinceStartup * Mathf.PI);
        var hits = 0;
        foreach (var (card, template, colors) in _targets)
        {
            if (card == null) continue;
            var bounds = AndroidHoldPreviewVisuals.CardBounds(card);
            if (!bounds.HasValue) continue;
            var box = bounds.Value;
            var hit = HitArea(hits++);
            hit.Card = card;
            hit.Template = template;

            // Centre the glow 9% below the top. Even its soft outer edge clears the frame.
            var height = box.height * .10f;
            var bottom = box.yMax - box.height * .14f;
            var dpi = Screen.dpi > 0 ? Screen.dpi : 160;
            // Extend upwards for fingertip taps, leaving the rest of the card playable.
            var touchHeight = Mathf.Max(height, Mathf.Min(dpi * .4f, Screen.height - bottom));
            hit.Root.sizeDelta = new Vector2(box.width, touchHeight);
            hit.Root.anchoredPosition = new Vector2(box.center.x, bottom + touchHeight / 2);
            hit.Line.rectTransform.sizeDelta = new Vector2(box.width * .88f, height);
            if (!hit.Palette.SequenceEqual(colors))
            {
                PaintLine(hit.Texture, colors);
                hit.Palette = colors;
            }
            hit.Line.color = new Color(1, 1, 1, pulse);
            hit.Root.gameObject.SetActive(true);
        }
        for (var index = hits; index < _hits.Count; index++)
        {
            _hits[index].PressedCard = IntPtr.Zero;
            _hits[index].Root.gameObject.SetActive(false);
        }
    }

    private Hit HitArea(int index)
    {
        if (_root == null)
        {
            var canvas = new GameObject("BPP.FavoriteMarksCanvas", new Il2CppSystem.Type[] { Il2CppType.Of<RectTransform>() });
            DontDestroyOnLoad(canvas);
            var overlay = canvas.AddComponent<Canvas>();
            overlay.renderMode = RenderMode.ScreenSpaceOverlay;
            // Above the table, below every plugin panel. Only line hit areas receive touches.
            overlay.sortingOrder = 5;
            canvas.AddComponent<GraphicRaycaster>();
            _root = canvas.GetComponent<RectTransform>();
        }
        while (_hits.Count <= index)
        {
            var rect = NativeUi.Rect("BPP.FavoriteMarkHit", _root!, Vector2.zero, Vector2.zero);
            var bottom = new Vector2(.5f, 0);
            var line = NativeUi.Rect("Glow", rect, bottom, bottom);
            line.pivot = bottom;
            var glow = line.gameObject.AddComponent<RawImage>();
            glow.raycastTarget = false;
            var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            glow.texture = texture;
            var hit = new Hit(rect, glow, texture);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = Color.clear;
            image.raycastTarget = true;
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.None;
            var trigger = rect.gameObject.AddComponent<EventTrigger>();
            var down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
            down.callback.AddListener(DelegateSupport.ConvertDelegate<UnityAction<BaseEventData>>((BaseEventData _) =>
            {
                hit.PressedCard = hit.Card?.Pointer ?? IntPtr.Zero;
                hit.PressedTemplate = hit.Template;
            }));
            trigger.triggers.Add(down);
            button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(() =>
            {
                if (hit.Card == null || hit.PressedCard == IntPtr.Zero || hit.PressedCard != hit.Card.Pointer
                    || hit.PressedTemplate != hit.Template || !_stars.TryGetValue(hit.Template, out var builds)) return;
                // Match once more at release: a removed offer must not open stale data.
                var selected = Data.CurrentState?.SelectionSet;
                var lookup = Data.CardAndSkillLookup;
                var present = false;
                if (selected != null && lookup != null)
                    for (var i = 0; i < selected.Count; i++)
                    {
                        var card = Data.GetCard(selected[i]);
                        if (card != null && lookup.GetCardController(card)?.Pointer == hit.PressedCard) { present = true; break; }
                    }
                hit.PressedCard = IntPtr.Zero;
                if (!present) return;
                _selection = Selection();
                _state = Data.CurrentState?.Pointer ?? IntPtr.Zero;
                _player = Data.Run?.Player?.Pointer ?? IntPtr.Zero;
                _scene = SceneManager.GetActiveScene().handle;
                _popup.Open(hit.Template, builds);
                _targets.Clear();
                Draw();
            }));
            _hits.Add(hit);
        }
        return _hits[index];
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
        foreach (var hit in _hits) if (hit.Root != null) hit.Root.gameObject.SetActive(false);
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
