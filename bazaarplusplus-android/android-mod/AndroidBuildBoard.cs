using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Core.Types;
using Il2CppInterop.Runtime;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using NativePreviewTask = Il2CppSystem.Threading.Tasks.Task<TheBazaar.UI.CardPreviewBase>;

namespace BazaarPlusPlus.Android;

// Renders one recommended ten-slot board at a time with the game's own card renderer.
internal sealed class AndroidBuildBoard
{
    private sealed class Request
    {
        internal required RectTransform Host;
        internal required AndroidBuildItem Item;
        internal NativePreviewTask? Creation;
        internal Il2CppSystem.Threading.Tasks.Task? Setup;
        internal Il2CppSystem.Threading.CancellationTokenSource? Cancellation;
        internal TCardInstance? Instance;
        internal CardPreviewBase? Card;
        internal bool Ready;
        internal int FitAttempts;
        internal int NextFitFrame;
    }

    private const float UnitAspect = NativeCardFit.UnitAspect;
    private const float RowPadding = 6;

    private readonly RectTransform _root;
    private readonly RectTransform _row;
    private readonly Action<string, string, string[]> _onSelect;
    private readonly Action<RectTransform, int>? _bindDrag;
    private readonly bool _keepSlots;
    private readonly TMP_FontAsset? _captionFont;
    private readonly List<Request> _requests = new();
    private AndroidBuild? _shownBuild;
    private Vector2 _laidOutSize;
    private int _units = 10;

    internal AndroidBuildBoard(RectTransform root, Action<string, string, string[]> onSelect, Action<RectTransform, int>? bindDrag = null,
        bool keepSlots = false, TMP_FontAsset? captionFont = null)
    {
        _root = root;
        _keepSlots = keepSlots;
        _captionFont = captionFont;
        _onSelect = onSelect;
        _bindDrag = bindDrag;
        _row = NativeUi.Rect("BPP.BuildBoardRow", root, new Vector2(.5f, .5f), new Vector2(.5f, .5f));
        var backing = _row.gameObject.AddComponent<Image>();
        backing.raycastTarget = false;
        if (AndroidLauncherSettings.MarketPanels)
        {
            backing.color = new Color(.07f, .035f, .10f, .8f);
            var outline = _row.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(.91f, .60f, .28f, .6f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);
            outline.useGraphicAlpha = false;
        }
        else backing.color = new Color(.08f, .10f, .13f, .85f);
    }

    internal void Show(AndroidBuild? build, IReadOnlyList<string>? captions = null)
    {
        if (build == null) { Hide(); return; }
        if (ReferenceEquals(_shownBuild, build)) return;
        Hide();
        _shownBuild = build;
        // Spans follow the current native template: a card recorded at another size
        // (a since-changed card) would otherwise be squeezed into the recorded span.
        var spans = build.Items.OrderBy(item => item.Slot).Select(item =>
        {
            var template = Data.GetStatic()?.GetCardById(
                Il2CppSystem.Guid.Parse(item.TemplateId.ToString()))?.TryCast<TCardBase>();
            return (Item: item, Span: template == null ? item.Size : NativeCardFit.SizeInSlots(template.Size));
        }).ToArray();
        // Recommended boards pack left; custom boards keep the gaps the player left between items.
        var starts = new int[spans.Length];
        var end = 0;
        for (var index = 0; index < spans.Length; index++)
        {
            starts[index] = _keepSlots ? Math.Max(end, spans[index].Item.Slot) : end;
            end = starts[index] + spans[index].Span;
        }
        _units = Math.Max(10, end);
        _laidOutSize = Vector2.zero;
        Layout();
        for (var index = 0; index < spans.Length; index++)
        {
            var (item, span) = spans[index];
            var start = starts[index];
            var host = NativeUi.Rect("BPP.BuildCard", _row,
                new Vector2((float)start / _units, 0),
                new Vector2((float)(start + span) / _units, 1),
                new Vector2(1, RowPadding), new Vector2(-1, -RowPadding));
            if (span != item.Size)
                Plugin.PluginLog?.LogInfo($"[BPP][Android] event=android.build_board.native_span template_id={item.TemplateId} recorded={item.Size} native={span}");
            if (captions != null && _captionFont != null && index < captions.Count)
            {
                var captionHost = NativeUi.Rect("BPP.BuildCardCaption", _row,
                    new Vector2((float)start / _units, 0), new Vector2((float)(start + span) / _units, 0),
                    new Vector2(0, -44), Vector2.zero);
                var label = NativeUi.Label(captionHost, _captionFont, captions[index], 24);
                label.rectTransform.offsetMin = Vector2.zero;
                label.rectTransform.offsetMax = Vector2.zero;
                label.textWrappingMode = TextWrappingModes.NoWrap;
                label.overflowMode = TextOverflowModes.Ellipsis;
                label.raycastTarget = false;
            }
            var request = new Request { Host = host, Item = item };
            var hitArea = host.gameObject.AddComponent<Image>();
            hitArea.color = new Color(0, 0, 0, .01f);
            hitArea.raycastTarget = true;
            var button = host.gameObject.AddComponent<Button>();
            button.targetGraphic = hitArea;
            button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(() => Select(request)));
            _bindDrag?.Invoke(host, _requests.Count);
            _requests.Add(request);
        }
        Plugin.PluginLog?.LogInfo($"[BPP][Android] event=android.build_board.started build={build.Id} items={build.Items.Count}");
    }

    // Size the row to the space it is given: width-bound on 16:9, height-bound on wide phones.
    private void Layout()
    {
        var size = _root.rect.size;
        if (size == _laidOutSize || size.x <= 1 || size.y <= 1) return;
        _laidOutSize = size;
        var unit = Mathf.Min(size.x / _units, (size.y - 2 * RowPadding) * UnitAspect);
        _row.sizeDelta = new Vector2(unit * _units, unit / UnitAspect + 2 * RowPadding);
        foreach (var request in _requests)
            if (request.Ready && request.Card != null) { request.FitAttempts = 3; request.NextFitFrame = Time.frameCount + 1; }
    }

    internal void Tick()
    {
        if (_shownBuild != null) Layout();
        if (_requests.Count == 0 || !Services.TryGet<AssetLoader>(out var loader) || loader == null) return;
        foreach (var request in _requests)
        {
            if (request.Ready)
            {
                if (request.FitAttempts > 0 && Time.frameCount >= request.NextFitFrame)
                {
                    NativeCardFit.FitItem(request.Card!, request.Host);
                    request.NextFitFrame = Time.frameCount + 2;
                    request.FitAttempts--;
                    if (request.FitAttempts == 0)
                    {
                        var art = request.Card!._cardImage;
                        var rect = request.Card.GetComponent<RectTransform>();
                        var frame = request.Card._currentFrame?.GetComponent<RectTransform>();
                        var frameWidth = frame != null ? frame.rect.width : 0;
                        var frameHeight = frame != null ? frame.rect.height : 0;
                        Plugin.PluginLog?.LogInfo($"[BPP][Android] event=android.build_board.card_fit template_id={request.Item.TemplateId} host={request.Host.rect.width:0.#}x{request.Host.rect.height:0.#} root={rect.rect.width:0.#}x{rect.rect.height:0.#} frame={frameWidth:0.#}x{frameHeight:0.#} art={art.rectTransform.rect.width:0.#}x{art.rectTransform.rect.height:0.#} texture={art.texture != null} material={request.Card._cardMaterial != null} active={art.gameObject.activeInHierarchy} alpha={art.color.a:0.##} scale={rect.localScale.x:0.###} position={rect.anchoredPosition}");
                    }
                }
                continue;
            }
            try
            {
                var template = Data.GetStatic()?.GetCardById(
                    Il2CppSystem.Guid.Parse(request.Item.TemplateId.ToString()))?.TryCast<TCardBase>();
                if (template == null) { request.Ready = true; continue; }
                if (request.Creation == null)
                {
                    var enchantment = Enum.TryParse<EEnchantmentType>(request.Item.Enchantment, true, out var parsed)
                        ? parsed : (EEnchantmentType?)null;
                    // The analyzer stores tiers as 1..5; native ETier uses 0..4.
                    request.Instance = AndroidCardVariants.CreateInstance(template,
                        (ETier)(request.Item.Tier - 1), enchantment);
                    request.Cancellation = new Il2CppSystem.Threading.CancellationTokenSource();
                    request.Creation = loader.GenerateUICard(request.Host, request.Cancellation.Token, template, request.Instance);
                    continue;
                }
                if (request.Card == null && request.Creation.IsCompleted)
                {
                    if (request.Creation.IsFaulted || request.Creation.IsCanceled)
                    {
                        Fail(request, "create", request.Creation.Exception);
                        continue;
                    }
                    request.Card = request.Creation.Result;
                    if (request.Card == null) { Fail(request, "create_null", null); continue; }
                    // The panel owns item details; a native tooltip would also feed the
                    // enchant/upgrade preview observer as if this were a real item.
                    NativePreviewTooltips.Suppress(request.Card);
                    NativeCardFit.Attach(request.Card, request.Host);
                    request.Setup = request.Card.SetUp(template, false, request.Instance, request.Cancellation!.Token);
                }
                if (request.Setup is { IsCompleted: true } && !request.Ready)
                {
                    request.Ready = true;
                    if (request.Setup.IsFaulted || request.Setup.IsCanceled)
                    {
                        Fail(request, "setup", request.Setup.Exception);
                        continue;
                    }
                    NativePreviewTooltips.Suppress(request.Card!);
                    request.Card!.Resize();
                    request.Card.Show(true);
                    NativeCardFit.FitItem(request.Card, request.Host);
                    request.FitAttempts = 3;
                    request.NextFitFrame = Time.frameCount + 2;
                    Plugin.PluginLog?.LogInfo($"[BPP][Android] event=android.build_board.card_ready template_id={request.Item.TemplateId} tier={request.Instance?.Tier}");
                }
            }
            catch (Exception error)
            {
                Fail(request, "exception", error);
            }
        }
    }

    private static void Fail(Request request, string phase, object? error)
    {
        request.Ready = true;
        if (request.Card != null) request.Card.gameObject.SetActive(false);
        Plugin.PluginLog?.LogWarning($"[BPP][Android] event=android.build_board.card_failed phase={phase} template_id={request.Item.TemplateId} exception={error}");
    }

    private void Select(Request request)
    {
        if (!request.Ready || request.Card?._tooltipData == null) return;
        var tooltip = request.Card._tooltipData;
        var template = Data.GetStatic()?.GetCardById(
            Il2CppSystem.Guid.Parse(request.Item.TemplateId.ToString()))?.TryCast<TCardBase>();
        var tags = new List<ECardTag>();
        if (template?.Tags != null) foreach (var tag in template.Tags) tags.Add(tag);
        var detail = AndroidItemDescription.Build(tooltip);
        if (string.IsNullOrWhiteSpace(detail))
            detail = NativeUi.Text("No item description available.", "暂无物品描述。");
        // Enchanted native titles put the enchantment on its own line.
        var title = string.Join(" ", NativeUi.TitleText(tooltip.GetTitle())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        _onSelect(title, detail,
            AndroidCardTagText.Labels(template?.Size, tags));
        Plugin.PluginLog?.LogInfo($"[BPP][Android] event=android.build_board.card_selected template_id={request.Item.TemplateId}");
    }

    internal void Hide()
    {
        _shownBuild = null;
        foreach (var request in _requests)
        {
            NativePreviewTooltips.Release(request.Card);
            NativePreviewCleanup.Retire(request.Creation, request.Setup, request.Card, request.Cancellation, request.Host.gameObject);
        }
        _requests.Clear();
        for (var index = _row.childCount - 1; index >= 0; index--)
            UnityEngine.Object.Destroy(_row.GetChild(index).gameObject);
    }
}
