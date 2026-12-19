using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 入力した文章を見出しと本文に分け、縦スクロールで出す。
/// 上の見出し一覧をクリックすると、本文のその見出しが枠の上に来る。
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(RectTransform))]
[AddComponentMenu("UI/Wiki Text View")]
public class WikiTextView : MonoBehaviour
{
    private const float TocIndent = 16f;
    private const float ScrollbarWidth = 12f;

    [InspectorName("文章ファイル")]
    [Tooltip(".txt を置くと、その内容を出す。空なら下の文章")]
    [SerializeField] private TextAsset textFile;

    [TextArea(6, 16)]
    [InspectorName("文章")]
    [Tooltip("文章ファイルが空のときに出す文章。行頭の # の数が見出し。空行はそのまま出す")]
    [SerializeField] private string source = "";

    [Tooltip("空なら TextMeshPro の標準フォント")]
    [SerializeField] private TMP_FontAsset font;

    [Header("本文")]
    [InspectorName("文字サイズ")]
    [Tooltip("本文と見出し一覧の文字サイズ")]
    [SerializeField] private int bodyFontSize = 18;

    [InspectorName("文字色")]
    [Tooltip("本文と見出し一覧の文字色")]
    [SerializeField] private Color bodyColor = new Color(0.89f, 0.89f, 0.89f, 1f);

    [InspectorName("空行の高さ")]
    [Tooltip("空行1行分の縦幅。続く空行は、その数だけ重ねる")]
    [SerializeField] private float blankLineHeight = 18f;

    [Header("見出し")]
    [InspectorName("見出しのサイズ")]
    [SerializeField] private int headingFontSize = 30;

    [InspectorName("中見出しのサイズ")]
    [SerializeField] private int middleHeadingFontSize = 24;

    [InspectorName("小見出しのサイズ")]
    [SerializeField] private int smallHeadingFontSize = 20;

    [InspectorName("文字色")]
    [Tooltip("本文中の見出しの文字色。見出し一覧は本文の色")]
    [SerializeField] private Color headingColor = new Color(0.89f, 0.89f, 0.89f, 1f);

    private readonly List<BlockLayout> blocks = new List<BlockLayout>();
    private ScrollRect scroll;
    private RectTransform viewport;
    private RectTransform contentRoot;
    private RectTransform pendingTarget;
    private float fittedWidth = -1f;
    private int scrollRequest;
    private bool refitting;
    private bool rebuildScheduled;

    private static Sprite whiteSprite;

    private struct Piece
    {
        public bool blank;
        public bool heading;
        public int level;
        public string text;
    }

    private sealed class BlockLayout
    {
        public LayoutElement layout;
        public TextMeshProUGUI label;
        public float indent;
        public float padX;
        public float padY;
        public bool gap;
        public float fixedHeight;
    }

    /// <summary>
    /// 表示する文章を渡し、作り直す。文章ファイルの参照は外す。無効なあいだは、次に有効になったときに出す。
    /// </summary>
    public void SetText(string text)
    {
        source = text ?? "";
        textFile = null;
        if (!isActiveAndEnabled) return;
        Show(true);
    }

    /// <summary>
    /// .txt の TextAsset を表示する。無効なあいだは、次に有効になったときに出す。
    /// </summary>
    public void SetTextFile(TextAsset asset)
    {
        textFile = asset;
        if (!isActiveAndEnabled) return;
        Show(true);
    }

    private void OnEnable()
    {
        Show(true);
    }

    private void OnDisable()
    {
        scrollRequest++;
        pendingTarget = null;
    }

    private void OnValidate()
    {
#if UNITY_EDITOR
        if (!isActiveAndEnabled || rebuildScheduled) return;
        rebuildScheduled = true;
        UnityEditor.EditorApplication.delayCall += DelayedRebuild;
#endif
    }

    private void OnRectTransformDimensionsChange()
    {
        if (Application.isPlaying) return;
        RefitIfWidthChanged();
    }

    private void LateUpdate()
    {
        RefitIfWidthChanged();
    }

    private void DelayedRebuild()
    {
        rebuildScheduled = false;
        if (this == null || !isActiveAndEnabled) return;
        Show(true);
    }

    private void Show(bool scrollToTop)
    {
        EnsureHierarchy();
        Rebuild();
        if (scrollToTop)
            RequestScroll(null);
    }

    private void EnsureHierarchy()
    {
        viewport = FindChild(transform, "Viewport");
        if (viewport == null)
        {
            GameObject viewportObject = CreateObject("Viewport", transform, typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            viewport = viewportObject.GetComponent<RectTransform>();
            Stretch(viewport);
            Image image = viewportObject.GetComponent<Image>();
            image.sprite = WhiteSprite();
            image.color = new Color(1f, 1f, 1f, 0f);
            image.raycastTarget = true;
        }

        contentRoot = FindChild(viewport, "Content");
        if (contentRoot == null)
        {
            GameObject contentObject = CreateObject(
                "Content",
                viewport,
                typeof(RectTransform),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter));
            contentRoot = contentObject.GetComponent<RectTransform>();
            contentRoot.anchorMin = new Vector2(0f, 1f);
            contentRoot.anchorMax = new Vector2(1f, 1f);
            contentRoot.pivot = new Vector2(0.5f, 1f);
            contentRoot.anchoredPosition = Vector2.zero;
            contentRoot.sizeDelta = new Vector2(0f, 0f);
        }

        ContentSizeFitter fitter = contentRoot.GetComponent<ContentSizeFitter>();
        if (fitter == null)
            fitter = contentRoot.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        VerticalLayoutGroup layout = contentRoot.GetComponent<VerticalLayoutGroup>();
        if (layout == null)
            layout = contentRoot.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(12, 12, 8, 12);
        layout.spacing = 10f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        scroll = GetComponent<ScrollRect>();
        if (scroll == null)
            scroll = gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = contentRoot;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 24f;
        scroll.inertia = true;

        EnsureScrollbar();
    }

    private void EnsureScrollbar()
    {
        if (scroll.verticalScrollbar != null) return;

        GameObject barObject = CreateObject("Scrollbar", transform, typeof(RectTransform), typeof(Image), typeof(Scrollbar));
        RectTransform barRect = barObject.GetComponent<RectTransform>();
        barRect.anchorMin = new Vector2(1f, 0f);
        barRect.anchorMax = new Vector2(1f, 1f);
        barRect.pivot = new Vector2(1f, 1f);
        barRect.anchoredPosition = Vector2.zero;
        barRect.sizeDelta = new Vector2(ScrollbarWidth, 0f);
        Image barImage = barObject.GetComponent<Image>();
        barImage.sprite = WhiteSprite();
        barImage.color = new Color(1f, 1f, 1f, 0.06f);

        GameObject sliding = CreateObject("Sliding Area", barRect, typeof(RectTransform));
        Stretch(sliding.GetComponent<RectTransform>());

        GameObject handle = CreateObject("Handle", sliding.transform, typeof(RectTransform), typeof(Image));
        RectTransform handleRect = handle.GetComponent<RectTransform>();
        Stretch(handleRect);
        Image handleImage = handle.GetComponent<Image>();
        handleImage.sprite = WhiteSprite();
        handleImage.color = new Color(1f, 1f, 1f, 0.28f);

        Scrollbar bar = barObject.GetComponent<Scrollbar>();
        bar.handleRect = handleRect;
        bar.direction = Scrollbar.Direction.BottomToTop;
        bar.value = 1f;
        bar.size = 1f;

        scroll.verticalScrollbar = bar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
        scroll.verticalScrollbarSpacing = 0f;
    }

    private void Rebuild()
    {
        if (contentRoot == null) return;
        ClearBlocks();
        fittedWidth = -1f;

        List<Piece> pieces = Parse(CurrentText());
        Transform body = CreateBody();
        var headingPieces = new List<Piece>();
        var headingRects = new List<RectTransform>();
        for (int i = 0; i < pieces.Count; i++)
        {
            Piece piece = pieces[i];
            if (piece.blank)
            {
                CreateBlank(body);
            }
            else if (piece.heading)
            {
                headingPieces.Add(piece);
                headingRects.Add(CreateHeading(body, piece.level, piece.text));
            }
            else
            {
                CreateTextBlock(body, "Line", piece.text, Sized(bodyFontSize), bodyColor, FontStyles.Normal, 0f, 0f, 1f);
            }
        }

        if (headingRects.Count > 0)
        {
            CreateGap().SetSiblingIndex(0);
            for (int i = headingRects.Count - 1; i >= 0; i--)
            {
                RectTransform row = CreateTocRow(headingPieces[i].level, headingPieces[i].text, headingRects[i]);
                row.SetSiblingIndex(0);
            }
        }

        RefitIfWidthChanged();
    }

    private Transform CreateBody()
    {
        GameObject bodyObject = CreateObject(
            "Body",
            contentRoot,
            typeof(RectTransform),
            typeof(VerticalLayoutGroup),
            typeof(LayoutElement));
        VerticalLayoutGroup layout = bodyObject.GetComponent<VerticalLayoutGroup>();
        layout.spacing = 0f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return bodyObject.transform;
    }

    private RectTransform CreateHeading(Transform parent, int level, string text)
    {
        BlockLayout block = CreateTextBlock(parent, "Heading", text, HeadingSize(level), headingColor, FontStyles.Bold, 0f, 0f, 1f);
        return block.layout.transform as RectTransform;
    }

    private void CreateBlank(Transform parent)
    {
        GameObject blankObject = CreateObject("Blank", parent, typeof(RectTransform), typeof(LayoutElement));
        blocks.Add(new BlockLayout
        {
            layout = blankObject.GetComponent<LayoutElement>(),
            gap = true,
            fixedHeight = Mathf.Max(0f, blankLineHeight)
        });
    }

    private RectTransform CreateTocRow(int level, string text, RectTransform target)
    {
        GameObject rowObject = CreateObject(
            "HeadingLink",
            contentRoot,
            typeof(RectTransform),
            typeof(Image),
            typeof(Button),
            typeof(LayoutElement));
        Image image = rowObject.GetComponent<Image>();
        image.sprite = WhiteSprite();
        image.color = Color.white;

        Button button = rowObject.GetComponent<Button>();
        button.targetGraphic = image;
        ColorBlock colors = ColorBlock.defaultColorBlock;
        colors.normalColor = new Color(1f, 1f, 1f, 0.06f);
        colors.highlightedColor = new Color(1f, 1f, 1f, 0.16f);
        colors.pressedColor = new Color(1f, 1f, 1f, 0.24f);
        colors.selectedColor = colors.highlightedColor;
        colors.disabledColor = new Color(1f, 1f, 1f, 0.03f);
        colors.fadeDuration = 0.08f;
        button.colors = colors;
        button.onClick.AddListener(() => RequestScroll(target));

        float indent = (Mathf.Max(1, level) - 1) * TocIndent;
        TextMeshProUGUI label = CreateLabel(rowObject.transform, text, Sized(bodyFontSize), bodyColor, FontStyles.Normal);
        RectTransform textRect = label.rectTransform;
        textRect.offsetMin = new Vector2(8f + indent, 4f);
        textRect.offsetMax = new Vector2(-8f, -4f);

        BlockLayout block = new BlockLayout
        {
            layout = rowObject.GetComponent<LayoutElement>(),
            label = label,
            indent = indent,
            padX = 8f,
            padY = 4f
        };
        blocks.Add(block);
        return rowObject.GetComponent<RectTransform>();
    }

    private RectTransform CreateGap()
    {
        GameObject gapObject = CreateObject("Gap", contentRoot, typeof(RectTransform), typeof(LayoutElement));
        LayoutElement layout = gapObject.GetComponent<LayoutElement>();
        blocks.Add(new BlockLayout
        {
            layout = layout,
            gap = true,
            fixedHeight = 8f
        });
        return gapObject.GetComponent<RectTransform>();
    }

    private BlockLayout CreateTextBlock(
        Transform parent,
        string name,
        string text,
        float size,
        Color color,
        FontStyles style,
        float indent,
        float padX,
        float padY)
    {
        GameObject blockObject = CreateObject(name, parent, typeof(RectTransform), typeof(LayoutElement));
        TextMeshProUGUI label = CreateLabel(blockObject.transform, text, size, color, style);
        BlockLayout block = new BlockLayout
        {
            layout = blockObject.GetComponent<LayoutElement>(),
            label = label,
            indent = indent,
            padX = padX,
            padY = padY
        };
        blocks.Add(block);
        return block;
    }

    private TextMeshProUGUI CreateLabel(Transform parent, string text, float size, Color color, FontStyles style)
    {
        GameObject textObject = CreateObject("Text", parent, typeof(RectTransform), typeof(TextMeshProUGUI));
        RectTransform rect = textObject.GetComponent<RectTransform>();
        Stretch(rect);

        TextMeshProUGUI label = textObject.GetComponent<TextMeshProUGUI>();
        TMP_FontAsset asset = font != null ? font : TMP_Settings.defaultFontAsset;
        if (asset != null)
            label.font = asset;
        label.text = text;
        label.fontSize = size;
        label.fontStyle = style;
        label.color = color;
        label.alignment = TextAlignmentOptions.TopLeft;
        label.enableWordWrapping = true;
        label.overflowMode = TextOverflowModes.Overflow;
        label.richText = false;
        label.parseCtrlCharacters = true;
        label.raycastTarget = false;
        return label;
    }

    private void ClearBlocks()
    {
        blocks.Clear();
        if (contentRoot == null) return;
        for (int i = contentRoot.childCount - 1; i >= 0; i--)
        {
            GameObject child = contentRoot.GetChild(i).gameObject;
            child.transform.SetParent(null, false);
            if (Application.isPlaying)
                Destroy(child);
            else
                DestroyImmediate(child);
        }
    }

    private void RequestScroll(RectTransform target)
    {
        pendingTarget = target;
        ApplyScroll();
        if (!Application.isPlaying || !isActiveAndEnabled) return;
        int request = ++scrollRequest;
        StartCoroutine(ApplyScrollNextFrame(request));
    }

    private IEnumerator ApplyScrollNextFrame(int request)
    {
        yield return null;
        if (request != scrollRequest || !isActiveAndEnabled) yield break;
        ApplyScroll();
    }

    private void ApplyScroll()
    {
        if (scroll == null || contentRoot == null || viewport == null) return;
        float width = ContentInnerWidth();
        if (width >= 1f)
            RefitHeights(width);
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(contentRoot);
        scroll.StopMovement();

        if (pendingTarget == null)
        {
            scroll.verticalNormalizedPosition = 1f;
            return;
        }

        float hidden = contentRoot.rect.height - viewport.rect.height;
        if (hidden <= 0.5f)
        {
            scroll.verticalNormalizedPosition = 1f;
            return;
        }

        Vector3 headingTop = pendingTarget.TransformPoint(new Vector3(pendingTarget.rect.center.x, pendingTarget.rect.yMax, 0f));
        float headingTopLocal = contentRoot.InverseTransformPoint(headingTop).y;
        float fromTop = contentRoot.rect.yMax - headingTopLocal;
        scroll.verticalNormalizedPosition = 1f - Mathf.Clamp01(fromTop / hidden);
    }

    private void RefitIfWidthChanged()
    {
        float width = ContentInnerWidth();
        if (width < 1f || Mathf.Abs(width - fittedWidth) <= 0.5f) return;
        RefitHeights(width);
    }

    private void RefitHeights(float width)
    {
        if (refitting || contentRoot == null) return;
        refitting = true;
        fittedWidth = width;
        for (int i = 0; i < blocks.Count; i++)
        {
            BlockLayout block = blocks[i];
            if (block.layout == null) continue;
            float height = block.gap ? block.fixedHeight : TextHeight(block, width);
            block.layout.preferredHeight = height;
            block.layout.minHeight = height;
            block.layout.flexibleHeight = 0f;
        }

        FitParagraphGroups();
        LayoutRebuilder.ForceRebuildLayoutImmediate(contentRoot);
        refitting = false;
    }

    private static float TextHeight(BlockLayout block, float width)
    {
        if (block.label == null) return 1f;
        float textWidth = Mathf.Max(1f, width - block.padX * 2f - block.indent);
        Vector2 preferred = block.label.GetPreferredValues(block.label.text, textWidth, 100000f);
        return Mathf.Max(1f, preferred.y + block.padY * 2f);
    }

    private void FitParagraphGroups()
    {
        if (contentRoot == null) return;
        for (int i = 0; i < contentRoot.childCount; i++)
        {
            Transform child = contentRoot.GetChild(i);
            LayoutElement group = child.GetComponent<LayoutElement>();
            if (group == null || child.GetComponent<VerticalLayoutGroup>() == null)
                continue;

            float height = 0f;
            for (int lineIndex = 0; lineIndex < child.childCount; lineIndex++)
            {
                LayoutElement line = child.GetChild(lineIndex).GetComponent<LayoutElement>();
                if (line == null)
                    continue;
                height += Mathf.Max(line.preferredHeight, line.minHeight);
            }

            group.preferredHeight = height;
            group.minHeight = height;
            group.flexibleHeight = 0f;
        }
    }

    private float ContentInnerWidth()
    {
        if (viewport == null || contentRoot == null) return 0f;
        float width = viewport.rect.width;
        VerticalLayoutGroup layout = contentRoot.GetComponent<VerticalLayoutGroup>();
        if (layout != null)
            width -= layout.padding.left + layout.padding.right;
        return width;
    }

    private string CurrentText()
    {
        if (textFile != null)
            return textFile.text ?? "";
        return source ?? "";
    }

    private static List<Piece> Parse(string text)
    {
        var pieces = new List<Piece>();
        if (string.IsNullOrEmpty(text)) return pieces;

        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int count = lines.Length;
        if (count > 0 && lines[count - 1].Length == 0 && text.EndsWith("\n", System.StringComparison.Ordinal))
            count--;

        for (int i = 0; i < count; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                pieces.Add(new Piece { blank = true });
                continue;
            }

            if (TryHeading(line, out int level, out string title))
            {
                pieces.Add(new Piece { heading = true, level = level, text = title });
                continue;
            }

            pieces.Add(new Piece { text = line });
        }

        return pieces;
    }

    private static bool TryHeading(string line, out int level, out string title)
    {
        level = 0;
        title = null;
        int marks = 0;
        while (marks < line.Length && line[marks] == '#')
            marks++;
        if (marks == 0) return false;

        int textStart = marks;
        while (textStart < line.Length && (line[textStart] == ' ' || line[textStart] == '\t'))
            textStart++;
        if (textStart >= line.Length) return false;

        title = line.Substring(textStart).TrimEnd();
        if (title.Length == 0) return false;
        level = marks > 3 ? 3 : marks;
        return true;
    }

    private float HeadingSize(int level)
    {
        if (level <= 1) return Sized(headingFontSize);
        if (level == 2) return Sized(middleHeadingFontSize);
        return Sized(smallHeadingFontSize);
    }

    private static float Sized(int size)
    {
        return Mathf.Max(1, size);
    }

    private GameObject CreateObject(string name, Transform parent, params System.Type[] components)
    {
        GameObject created = new GameObject(name, components);
        created.layer = gameObject.layer;
        created.transform.SetParent(parent, false);
        return created;
    }

    private static RectTransform FindChild(Transform parent, string name)
    {
        if (parent == null) return null;
        Transform child = parent.Find(name);
        return child as RectTransform;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private static Sprite WhiteSprite()
    {
        if (whiteSprite != null) return whiteSprite;
        Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        texture.SetPixel(0, 0, Color.white);
        texture.Apply();
        texture.hideFlags = HideFlags.HideAndDontSave;
        whiteSprite = Sprite.Create(texture, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
        whiteSprite.hideFlags = HideFlags.HideAndDontSave;
        return whiteSprite;
    }
}
