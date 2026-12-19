using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

/// <summary>
/// 変数データベースの実行中の値を一覧する。説明は StoryVariableListPanel.Summary。
/// </summary>
[RequireComponent(typeof(RectTransform))]
[AddComponentMenu("UI/Story Variable List")]
public class StoryVariableListPanel : MonoBehaviour
{
    public const string Summary =
        "実行中の変数を一覧します。並びは変数データベースの順で、見出しの下にその変数を出します。\n" +
        "そのあとに、プレイ開始から動いた StoryGraph の変数を、グラフ名の下に出します。ローカル変数は、そのグラフを離れても残します。\n" +
        "有効になったときに値を読みます。更新ボタン、Refresh、RefreshAll で、編集した値を書いてから取り直します。\n" +
        "開いたあとの変化は自動では追いません。\n" +
        "検索は名前と説明の部分一致です。大文字と小文字は区別しません。\n" +
        "フォントが空なら TextMeshPro の標準フォントです。日本語が豆腐になるときは、日本語を含むフォントを指定します。\n" +
        "Int、Float、String、Bool を変更できます。Video、Audio、Prefab は名前だけ出します。\n" +
        "シーンやプレファブには置きません。UI オブジェクトに付けて使います。";

    private const float ToggleWidth = 28f;
    private const float TypeWidth = 72f;
    private const float ValueWidth = 180f;
    private const float ScrollbarWidth = 12f;
    private const float BarGap = 4f;
    private const int ContentPad = 4;
    private const int RowPadX = 8;
    private const int IndentStep = 16;

    private static readonly List<StoryVariableListPanel> instances = new List<StoryVariableListPanel>();

    [InspectorName("変数データベース")]
    [Tooltip("空ならプレイヤーの Variable Database を使う")]
    [SerializeField] private StoryVariableDatabase variableDatabase;

    [InspectorName("プレイヤー")]
    [Tooltip("変数データベースが空のときに、このプレイヤーのデータベースを使う")]
    [SerializeField] private StoryPlayer storyPlayer;

    [InspectorName("フォント")]
    [Tooltip("空なら TextMeshPro の標準フォント。日本語が豆腐になるときは、日本語を含むフォントを指定する")]
    [SerializeField] private TMP_FontAsset font;

    [Header("表示")]
    [InspectorName("行の高さ")]
    [Tooltip("各行と検索欄の高さ。文字サイズより低いと文字が欠けます")]
    [SerializeField] private float rowHeight = 36f;

    [InspectorName("文字サイズ")]
    [SerializeField] private int rowFontSize = 18;

    [InspectorName("行の色")]
    [SerializeField] private Color rowColor = new Color(1f, 1f, 1f, 0.08f);

    [InspectorName("文字色")]
    [SerializeField] private Color textColor = new Color(0.89f, 0.89f, 0.89f, 1f);

    [InspectorName("最初は開く")]
    [SerializeField] private bool startExpanded = true;

    private readonly List<RowView> rows = new List<RowView>();
    private RectTransform toolbar;
    private RectTransform listArea;
    private RectTransform contentRoot;
    private TMP_InputField searchField;
    private RectTransform searchTextArea;
    private Button refreshButton;
    private TMP_Text refreshLabel;
    private string searchQuery = string.Empty;
    private readonly List<StoryGraph> listedGraphs = new List<StoryGraph>();
    private readonly List<StoryGraph> graphScratch = new List<StoryGraph>();
    private readonly List<GraphEntry> graphEntries = new List<GraphEntry>();
    private bool refreshing;
    private int readToken;
    private Coroutine deferredRead;

    private sealed class RowView
    {
        public StoryVariableDefinition definition;
        public string key = string.Empty;
        public string description = string.Empty;
        public StoryVariableType type;
        public bool heading;
        public int depth;
        public bool expanded;
        public GameObject root;
        public GameObject childrenHost;
        public TMP_Text toggleLabel;
        public TMP_InputField valueField;
        public TMP_Text valueLabel;
        public Button boolButton;
        public TMP_Text boolLabel;
        public bool editBool;
        public bool committedBool;
        public string committedText = string.Empty;
        public VariableDeclaration declaration;
        public StoryGraph owner;
        public bool local;
    }

    private struct GraphEntry
    {
        public VariableDeclaration declaration;
        public bool local;
    }

    /// <summary>
    /// 編集した値を実行中の変数へ書き、そのあと一覧の値を取り直す。
    /// 無効なあいだは何もしない。変数の変化は自動では追わない。
    /// </summary>
    public void Refresh()
    {
        if (!isActiveAndEnabled || refreshing) return;

        refreshing = true;
        try
        {
            ApplyEdits();
            FillShownGraphs(graphScratch);
            if (!SameGraphs(listedGraphs, graphScratch)) Rebuild();
            else ReadValues();
        }
        finally
        {
            refreshing = false;
        }
    }

    /// <summary>
    /// 有効な一覧すべてで Refresh する。
    /// </summary>
    public static void RefreshAll()
    {
        for (int i = 0; i < instances.Count; i++)
        {
            if (instances[i] != null) instances[i].Refresh();
        }
    }

    /// <summary>
    /// データベースから行を作り直し、値を読む。未更新の編集は捨てる。
    /// </summary>
    public void Rebuild()
    {
        EnsurePlayer();
        EnsureHierarchy();
        ApplyChrome();
        ClearRows();

        StoryVariableDatabase database = ResolveDatabase();
        bool hasDatabase = database != null && database.variables != null;
        if (hasDatabase) BuildRows(database);
        BuildGraphRows();
        if (rows.Count == 0)
        {
            CreateNotice(hasDatabase ? "変数がありません" : "変数データベースがありません");
        }

        ReadValues();
        ApplySearch();
    }

    private void OnEnable()
    {
        if (!instances.Contains(this)) instances.Add(this);
        Rebuild();
        BeginDeferredRead();
    }

    private void OnDisable()
    {
        readToken++;
        if (deferredRead != null) StopCoroutine(deferredRead);
        deferredRead = null;
        instances.Remove(this);
    }

    private void OnValidate()
    {
        rowHeight = Mathf.Max(1f, rowHeight);
        rowFontSize = Mathf.Max(1, rowFontSize);
        if (!isActiveAndEnabled) return;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.delayCall -= RebuildFromInspector;
        UnityEditor.EditorApplication.delayCall += RebuildFromInspector;
#endif
    }

#if UNITY_EDITOR
    private void RebuildFromInspector()
    {
        if (this == null || !isActiveAndEnabled) return;
        Rebuild();
    }
#endif

    private void BeginDeferredRead()
    {
        if (deferredRead != null) StopCoroutine(deferredRead);
        deferredRead = null;
        if (!Application.isPlaying) return;

        readToken++;
        deferredRead = StartCoroutine(ReadAfterStartup(readToken));
    }

    private IEnumerator ReadAfterStartup(int token)
    {
        yield return null;
        deferredRead = null;
        if (token != readToken || !isActiveAndEnabled) yield break;
        if (HasPending()) yield break;
        FillShownGraphs(graphScratch);
        if (!SameGraphs(listedGraphs, graphScratch)) Rebuild();
        else ReadValues();
    }

    private StoryVariableDatabase ResolveDatabase()
    {
        if (variableDatabase != null) return variableDatabase;
        EnsurePlayer();
        return storyPlayer != null ? storyPlayer.variableDatabase : null;
    }

    private void EnsurePlayer()
    {
        if (storyPlayer != null) return;
#if UNITY_2023_1_OR_NEWER
        storyPlayer = FindFirstObjectByType<StoryPlayer>();
#else
        storyPlayer = FindObjectOfType<StoryPlayer>();
#endif
    }

    private void BuildRows(StoryVariableDatabase database)
    {
        Transform parent = contentRoot;
        RowView heading = null;

        for (int i = 0; i < database.variables.Count; i++)
        {
            StoryVariableDefinition entry = database.variables[i];
            if (entry == null || string.IsNullOrWhiteSpace(entry.key)) continue;

            if (entry.type == StoryVariableType.Heading)
            {
                heading = CreateHeading(entry.key.Trim(), entry.description ?? string.Empty, contentRoot, 0);
                rows.Add(heading);
                heading.childrenHost = CreateHost(contentRoot);
                heading.childrenHost.SetActive(heading.expanded);
                parent = heading.childrenHost.transform;
                continue;
            }

            int depth = heading == null ? 0 : 1;
            rows.Add(CreateValue(entry, null, parent, depth, false, null));
        }
    }

    private void BuildGraphRows()
    {
        FillShownGraphs(listedGraphs);
        for (int i = 0; i < listedGraphs.Count; i++)
        {
            AppendGraph(listedGraphs[i]);
        }
    }

    private void AppendGraph(StoryGraph graph)
    {
        CollectGraphEntries(graph, graphEntries);
        if (!HasValue(graphEntries)) return;

        string title = graph != null && !string.IsNullOrWhiteSpace(graph.name) ? graph.name : "グラフ";
        RowView section = CreateHeading(title, string.Empty, contentRoot, 0);
        rows.Add(section);
        section.childrenHost = CreateHost(contentRoot);
        section.childrenHost.SetActive(section.expanded);

        Transform parent = section.childrenHost.transform;
        RowView heading = null;
        for (int i = 0; i < graphEntries.Count; i++)
        {
            GraphEntry entry = graphEntries[i];
            if (entry.declaration == null || string.IsNullOrWhiteSpace(entry.declaration.key)) continue;
            if (entry.declaration.type == StoryVariableType.Heading)
            {
                heading = CreateHeading(entry.declaration.key.Trim(), string.Empty, section.childrenHost.transform, 1);
                rows.Add(heading);
                heading.childrenHost = CreateHost(section.childrenHost.transform);
                heading.childrenHost.SetActive(heading.expanded);
                parent = heading.childrenHost.transform;
                continue;
            }

            int depth = heading == null ? 1 : 2;
            rows.Add(CreateValue(null, entry.declaration, parent, depth, entry.local, graph));
        }
    }

    private void FillShownGraphs(List<StoryGraph> destination)
    {
        destination.Clear();
        if (Application.isPlaying) StoryLocalVariables.CopySeen(destination);

        StoryGraph current = ResolveActiveGraph();
        if (current != null && !ContainsGraph(destination, current)) destination.Add(current);
    }

    private static bool ContainsGraph(List<StoryGraph> graphs, StoryGraph graph)
    {
        for (int i = 0; i < graphs.Count; i++)
        {
            if (graphs[i] == graph) return true;
        }

        return false;
    }

    private static bool SameGraphs(List<StoryGraph> left, List<StoryGraph> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            if (left[i] != right[i]) return false;
        }

        return true;
    }

    private static void CollectGraphEntries(StoryGraph graph, List<GraphEntry> result)
    {
        result.Clear();
        if (graph == null || graph.nodes == null) return;

        Dictionary<string, GraphEntry> winners = new Dictionary<string, GraphEntry>();
        CollectWinners(graph, true, winners);
        CollectWinners(graph, false, winners);

        for (int i = 0; i < graph.nodes.Count; i++)
        {
            List<VariableDeclaration> list = DeclarationsOn(graph.nodes[i]);
            if (list == null) continue;

            for (int v = 0; v < list.Count; v++)
            {
                VariableDeclaration entry = list[v];
                if (entry == null || string.IsNullOrWhiteSpace(entry.key)) continue;
                if (entry.type == StoryVariableType.Heading)
                {
                    result.Add(new GraphEntry { declaration = entry, local = false });
                    continue;
                }

                string key = entry.key.Trim();
                if (winners.TryGetValue(key, out GraphEntry winner) && ReferenceEquals(winner.declaration, entry))
                {
                    result.Add(winner);
                }
            }
        }
    }

    private static void CollectWinners(StoryGraph graph, bool locals, Dictionary<string, GraphEntry> winners)
    {
        for (int i = 0; i < graph.nodes.Count; i++)
        {
            List<VariableDeclaration> list = locals
                ? LocalDeclarations(graph.nodes[i])
                : DeclareDeclarations(graph.nodes[i]);
            if (list == null) continue;

            for (int v = 0; v < list.Count; v++)
            {
                VariableDeclaration entry = list[v];
                if (entry == null || entry.type == StoryVariableType.Heading || string.IsNullOrWhiteSpace(entry.key)) continue;
                string key = entry.key.Trim();
                if (!winners.ContainsKey(key))
                {
                    winners.Add(key, new GraphEntry { declaration = entry, local = locals });
                }
            }
        }
    }

    private static List<VariableDeclaration> DeclarationsOn(BaseNode node)
    {
        List<VariableDeclaration> local = LocalDeclarations(node);
        return local != null ? local : DeclareDeclarations(node);
    }

    private static List<VariableDeclaration> LocalDeclarations(BaseNode node)
    {
        return node is LocalVariableDeclareNode local ? local.variables : null;
    }

    private static List<VariableDeclaration> DeclareDeclarations(BaseNode node)
    {
        return node is VariableDeclareNode declare ? declare.variables : null;
    }

    private static bool HasValue(List<GraphEntry> entries)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            VariableDeclaration declaration = entries[i].declaration;
            if (declaration != null && declaration.type != StoryVariableType.Heading) return true;
        }

        return false;
    }

    private StoryGraph ResolveActiveGraph()
    {
        EnsurePlayer();
        return storyPlayer != null ? storyPlayer.ActiveGraph : null;
    }

    private RowView CreateHeading(string key, string description, Transform parent, int depth)
    {
        RowView row = new RowView
        {
            key = key,
            description = description ?? string.Empty,
            type = StoryVariableType.Heading,
            heading = true,
            depth = depth,
            expanded = startExpanded
        };

        RectTransform rect = CreateRowRoot(row.key, parent, true, out Button button);
        row.root = rect.gameObject;
        button.onClick.AddListener(() => Toggle(row));

        if (depth > 0) CreateSpacer(rect, "Indent", depth * IndentStep);
        row.toggleLabel = CreateSlotText(rect, "Toggle", ToggleWidth, row.expanded ? "-" : "+", TextAlignmentOptions.Center, textColor);
        CreateSlotText(rect, "Name", 0f, DisplayName(key, row.description), TextAlignmentOptions.MidlineLeft, textColor);
        return row;
    }

    private RowView CreateValue(StoryVariableDefinition definition, VariableDeclaration declaration, Transform parent, int depth, bool local, StoryGraph owner)
    {
        string key = definition != null ? definition.key.Trim() : declaration.key.Trim();
        string description = definition != null ? definition.description ?? string.Empty : string.Empty;
        StoryVariableType type = definition != null ? definition.type : declaration.type;
        RowView row = new RowView
        {
            definition = definition,
            declaration = declaration,
            key = key,
            description = description,
            type = type,
            depth = depth,
            local = local,
            owner = owner
        };

        RectTransform rect = CreateRowRoot(row.key, parent, false, out _);
        row.root = rect.gameObject;

        if (depth > 0) CreateSpacer(rect, "Indent", depth * IndentStep);
        CreateSpacer(rect, "ToggleSpace", ToggleWidth);
        CreateSlotText(rect, "Name", 0f, DisplayName(key, description), TextAlignmentOptions.MidlineLeft, textColor);
        CreateSlotText(rect, "Type", TypeWidth, TypeName(type), TextAlignmentOptions.MidlineLeft, Dim(textColor, 0.7f));

        if (type == StoryVariableType.Bool)
        {
            row.boolButton = CreateBoolButton(rect, row);
        }
        else if (IsEditable(type))
        {
            row.valueField = CreateValueField(rect);
        }
        else
        {
            row.valueLabel = CreateSlotText(rect, "Value", ValueWidth, string.Empty, TextAlignmentOptions.MidlineLeft, textColor);
        }

        return row;
    }

    private void Toggle(RowView row)
    {
        row.expanded = !row.expanded;
        ApplySearch();
    }

    private void ToggleBool(RowView row)
    {
        if (!Application.isPlaying || row == null) return;
        row.editBool = !row.editBool;
        if (row.boolLabel != null) row.boolLabel.text = row.editBool ? "On" : "Off";
    }

    private void ApplyEdits()
    {
        if (!Application.isPlaying) return;

        for (int i = 0; i < rows.Count; i++)
        {
            RowView row = rows[i];
            if (row.heading || string.IsNullOrEmpty(row.key)) continue;

            switch (row.type)
            {
                case StoryVariableType.Int:
                    TryWriteInt(row);
                    break;
                case StoryVariableType.Float:
                    TryWriteFloat(row);
                    break;
                case StoryVariableType.String:
                    TryWriteString(row);
                    break;
                case StoryVariableType.Bool:
                    if (row.editBool == row.committedBool) break;
                    if (row.local) WriteLocal(row, 0, row.editBool, 0f, string.Empty);
                    else GameManager.SetBool(row.key, row.editBool);
                    break;
            }
        }
    }

    private void TryWriteInt(RowView row)
    {
        string text = FieldText(row);
        if (text == row.committedText) return;
        if (!int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            Debug.LogWarning($"【VariableList】'{row.key}' の値 '{text}' は Int として読めません。");
            return;
        }

        if (row.local) WriteLocal(row, value, false, 0f, string.Empty);
        else GameManager.SetParameter(row.key, value);
    }

    private void TryWriteFloat(RowView row)
    {
        string text = FieldText(row);
        if (text == row.committedText) return;
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (!float.TryParse((text ?? string.Empty).Trim(), style, CultureInfo.InvariantCulture, out float value))
        {
            Debug.LogWarning($"【VariableList】'{row.key}' の値 '{text}' は Float として読めません。");
            return;
        }

        if (row.local) WriteLocal(row, 0, false, value, string.Empty);
        else GameManager.SetFloat(row.key, value);
    }

    private void TryWriteString(RowView row)
    {
        string text = FieldText(row);
        if (text == (row.committedText ?? string.Empty)) return;
        if (row.local) WriteLocal(row, 0, false, 0f, text);
        else GameManager.SetString(row.key, text);
    }

    private static void WriteLocal(RowView row, int intValue, bool boolValue, float floatValue, string stringValue)
    {
        if (row?.owner == null) return;
        if (StoryLocalVariables.TrySet(row.owner, row.key, row.type, intValue, boolValue, floatValue, stringValue, null, null, null)) return;
        Debug.LogWarning($"【VariableList】'{row.key}' を '{row.owner.name}' のローカル変数へ書けませんでした。");
    }

    private void ReadValues()
    {
        bool playing = Application.isPlaying;
        for (int i = 0; i < rows.Count; i++)
        {
            RowView row = rows[i];
            if (row.heading || (row.definition == null && row.declaration == null)) continue;

            bool fromLocal = false;
            StoryLocalVariables.Snapshot localValue = default;
            if (row.local && playing)
            {
                fromLocal = StoryLocalVariables.TryGet(row.owner, row.key, out localValue);
            }

            bool runtime = playing && !row.local;
            switch (row.type)
            {
                case StoryVariableType.Bool:
                    SetBool(row, fromLocal ? localValue.boolValue : runtime ? GameManager.GetBool(row.key) : DefaultBool(row));
                    if (row.boolButton != null) row.boolButton.interactable = playing;
                    break;
                case StoryVariableType.Int:
                    ShowText(row, fromLocal
                        ? localValue.intValue.ToString(CultureInfo.InvariantCulture)
                        : runtime
                            ? GameManager.GetParameter(row.key).ToString(CultureInfo.InvariantCulture)
                            : DefaultInt(row).ToString(CultureInfo.InvariantCulture));
                    break;
                case StoryVariableType.Float:
                    ShowText(row, fromLocal
                        ? localValue.floatValue.ToString("0.########", CultureInfo.InvariantCulture)
                        : runtime
                            ? GameManager.GetFloat(row.key).ToString("0.########", CultureInfo.InvariantCulture)
                            : DefaultFloat(row).ToString("0.########", CultureInfo.InvariantCulture));
                    break;
                case StoryVariableType.String:
                    ShowText(row, fromLocal
                        ? localValue.stringValue ?? string.Empty
                        : runtime
                            ? GameManager.GetString(row.key) ?? string.Empty
                            : DefaultString(row));
                    break;
                case StoryVariableType.VideoClip:
                    ShowText(row, AssetName(fromLocal ? localValue.videoClip : runtime ? GameManager.GetVideoClip(row.key) : DefaultVideo(row)));
                    break;
                case StoryVariableType.AudioClip:
                    ShowText(row, AssetName(fromLocal ? localValue.audioClip : runtime ? GameManager.GetAudioClip(row.key) : DefaultAudio(row)));
                    break;
                case StoryVariableType.Prefab:
                    ShowText(row, AssetName(fromLocal ? localValue.prefab : runtime ? GameManager.GetPrefab(row.key) : DefaultPrefab(row)));
                    break;
            }
        }
    }

    private bool HasPending()
    {
        for (int i = 0; i < rows.Count; i++)
        {
            RowView row = rows[i];
            if (row.heading) continue;
            if (row.type == StoryVariableType.Bool)
            {
                if (row.editBool != row.committedBool) return true;
                continue;
            }

            if (row.valueField != null && FieldText(row) != (row.committedText ?? string.Empty)) return true;
        }

        return false;
    }

    private void ShowText(RowView row, string text)
    {
        text ??= string.Empty;
        if (row.valueField != null)
        {
            row.valueField.readOnly = !Application.isPlaying;
            row.valueField.SetTextWithoutNotify(text);
            row.committedText = row.valueField.text ?? text;
            return;
        }

        row.committedText = text;
        if (row.valueLabel != null) row.valueLabel.text = text;
    }

    private void SetBool(RowView row, bool value)
    {
        row.editBool = value;
        row.committedBool = value;
        if (row.boolLabel != null) row.boolLabel.text = value ? "On" : "Off";
    }

    private static string FieldText(RowView row)
    {
        return row?.valueField != null ? row.valueField.text ?? string.Empty : string.Empty;
    }

    private void OnSearchChanged(string value)
    {
        searchQuery = value ?? string.Empty;
        ApplySearch();
    }

    private void ApplySearch()
    {
        string query = string.IsNullOrWhiteSpace(searchQuery) ? string.Empty : searchQuery.Trim();
        bool filtering = query.Length > 0;
        int count = rows.Count;
        var visible = new bool[count];

        for (int i = count - 1; i >= 0; i--)
        {
            bool show = !filtering || Matches(rows[i], query);
            if (!show)
            {
                int depth = rows[i].depth;
                for (int j = i + 1; j < count && rows[j].depth > depth; j++)
                {
                    if (!visible[j]) continue;
                    show = true;
                    break;
                }
            }

            visible[i] = show;
        }

        if (filtering)
        {
            for (int i = 0; i < count; i++)
            {
                if (!Matches(rows[i], query)) continue;
                int depth = rows[i].depth;
                for (int j = i + 1; j < count && rows[j].depth > depth; j++)
                {
                    visible[j] = true;
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            RowView row = rows[i];
            if (row.root != null) row.root.SetActive(visible[i]);
            if (row.childrenHost == null) continue;

            bool descendant = false;
            if (filtering)
            {
                int depth = row.depth;
                for (int j = i + 1; j < count && rows[j].depth > depth; j++)
                {
                    if (!visible[j]) continue;
                    descendant = true;
                    break;
                }

                if (descendant) row.expanded = true;
            }

            bool showHost = filtering ? row.expanded && descendant : row.expanded;
            if (row.toggleLabel != null) row.toggleLabel.text = showHost ? "-" : "+";
            row.childrenHost.SetActive(showHost);
        }
    }

    private static bool Matches(RowView row, string query)
    {
        if (row == null || string.IsNullOrEmpty(query)) return false;
        if (!string.IsNullOrEmpty(row.key) && row.key.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return !string.IsNullOrEmpty(row.description) && row.description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void EnsureHierarchy()
    {
        RectTransform self = transform as RectTransform;
        bool createdScroll = GetComponent<ScrollRect>() == null;

        Image background = GetComponent<Image>();
        if (background == null)
        {
            background = gameObject.AddComponent<Image>();
            background.color = new Color(0.12f, 0.12f, 0.12f, 0.85f);
        }

        if (createdScroll && self != null && self.anchorMin == self.anchorMax)
        {
            if (self.sizeDelta.x < 8f || self.sizeDelta.y < 8f)
            {
                self.anchorMin = new Vector2(0f, 1f);
                self.anchorMax = new Vector2(0f, 1f);
                self.pivot = new Vector2(0f, 1f);
                self.anchoredPosition = Vector2.zero;
                self.sizeDelta = new Vector2(420f, 520f);
            }
        }

        toolbar = EnsureRect(transform, "Toolbar");
        listArea = EnsureRect(transform, "ListArea");

        bool createdViewport = listArea.Find("Viewport") == null;
        RectTransform viewport = EnsureRect(listArea, "Viewport", typeof(Image), typeof(Mask));
        Stretch(viewport);
        viewport.offsetMax = new Vector2(-ScrollbarWidth, 0f);
        Image viewportImage = viewport.GetComponent<Image>();
        if (createdViewport) viewportImage.color = new Color(1f, 1f, 1f, 0.02f);
        viewport.GetComponent<Mask>().showMaskGraphic = false;

        contentRoot = EnsureRect(viewport, "Content", typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        contentRoot.anchorMin = new Vector2(0f, 1f);
        contentRoot.anchorMax = new Vector2(1f, 1f);
        contentRoot.pivot = new Vector2(0.5f, 1f);

        VerticalLayoutGroup layout = contentRoot.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(ContentPad, ContentPad, ContentPad, ContentPad);
        layout.spacing = 2f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        layout.childControlWidth = true;
        layout.childControlHeight = true;

        ContentSizeFitter fitter = contentRoot.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        ScrollRect scroll = GetComponent<ScrollRect>();
        if (scroll == null) scroll = gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = contentRoot;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 24f;

        EnsureScrollbar(scroll, listArea);
        EnsureSearch(toolbar);
        EnsureRefresh(toolbar);
    }

    private void EnsureSearch(RectTransform parent)
    {
        if (searchField == null)
        {
            Transform existing = parent.Find("Search");
            if (existing != null) searchField = existing.GetComponent<TMP_InputField>();
        }

        if (searchField == null)
        {
            GameObject go = CreateObject("Search", parent, typeof(Image));
            go.SetActive(false);

            searchTextArea = CreateObject("Text Area", go.transform, typeof(RectMask2D)).GetComponent<RectTransform>();
            Stretch(searchTextArea);

            TMP_Text placeholder = CreateText(searchTextArea, "Placeholder", "検索", TextAlignmentOptions.MidlineLeft, textColor);
            placeholder.raycastTarget = false;
            TMP_Text text = CreateText(searchTextArea, "Text", string.Empty, TextAlignmentOptions.MidlineLeft, textColor);

            searchField = go.AddComponent<TMP_InputField>();
            searchField.targetGraphic = go.GetComponent<Image>();
            searchField.textViewport = searchTextArea;
            searchField.textComponent = text;
            searchField.placeholder = placeholder;
            searchField.lineType = TMP_InputField.LineType.SingleLine;
            searchField.resetOnDeActivation = false;
            go.SetActive(true);
        }

        if (searchTextArea == null && searchField.textViewport != null)
        {
            searchTextArea = searchField.textViewport;
        }

        searchField.onValueChanged.RemoveListener(OnSearchChanged);
        searchField.onValueChanged.AddListener(OnSearchChanged);
        searchQuery = searchField.text ?? string.Empty;
    }

    private void EnsureRefresh(RectTransform parent)
    {
        if (refreshButton == null)
        {
            Transform existing = parent.Find("Refresh");
            if (existing != null) refreshButton = existing.GetComponent<Button>();
        }

        if (refreshButton == null)
        {
            GameObject go = CreateObject("Refresh", parent, typeof(Image), typeof(Button));
            refreshButton = go.GetComponent<Button>();
            refreshLabel = CreateText(go.transform, "Text", "更新", TextAlignmentOptions.Center, textColor);
        }
        else if (refreshLabel == null)
        {
            Transform text = refreshButton.transform.Find("Text");
            if (text != null) refreshLabel = text.GetComponent<TMP_Text>();
        }

        refreshButton.onClick.RemoveAllListeners();
        refreshButton.onClick.AddListener(Refresh);
    }

    private void ApplyChrome()
    {
        float height = Mathf.Max(1f, rowHeight);
        float refreshWidth = Mathf.Max(72f, rowFontSize * 3.2f);

        if (toolbar != null)
        {
            toolbar.anchorMin = new Vector2(0f, 1f);
            toolbar.anchorMax = new Vector2(1f, 1f);
            toolbar.pivot = new Vector2(0.5f, 1f);
            toolbar.anchoredPosition = Vector2.zero;
            toolbar.sizeDelta = new Vector2(0f, height);
            toolbar.SetAsLastSibling();
        }

        if (searchField != null)
        {
            RectTransform rect = searchField.transform as RectTransform;
            if (rect != null)
            {
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = new Vector2(-(refreshWidth + BarGap), 0f);
            }

            Image image = searchField.GetComponent<Image>();
            if (image != null) image.color = rowColor;

            if (searchTextArea != null)
            {
                searchTextArea.anchorMin = Vector2.zero;
                searchTextArea.anchorMax = Vector2.one;
                searchTextArea.offsetMin = new Vector2(RowPadX, 0f);
                searchTextArea.offsetMax = new Vector2(-RowPadX, 0f);
            }

            TMP_FontAsset asset = FontAsset();
            if (asset != null) searchField.fontAsset = asset;
            searchField.pointSize = rowFontSize;
            searchField.customCaretColor = true;
            searchField.caretColor = textColor;
            searchField.richText = false;
            StyleInputText(searchField.textComponent, textColor);
            if (searchField.placeholder is TMP_Text placeholder)
            {
                StyleInputText(placeholder, Dim(textColor));
                placeholder.text = "検索";
            }
        }

        if (refreshButton != null)
        {
            RectTransform rect = refreshButton.transform as RectTransform;
            if (rect != null)
            {
                rect.anchorMin = new Vector2(1f, 0f);
                rect.anchorMax = new Vector2(1f, 1f);
                rect.pivot = new Vector2(1f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(refreshWidth, 0f);
            }

            Image image = refreshButton.GetComponent<Image>();
            if (image != null) image.color = new Color(1f, 1f, 1f, 0.16f);
            if (refreshLabel != null)
            {
                ApplyFont(refreshLabel);
                refreshLabel.fontSize = rowFontSize;
                refreshLabel.color = textColor;
                refreshLabel.alignment = TextAlignmentOptions.Center;
                refreshLabel.text = "更新";
            }
        }

        if (listArea != null)
        {
            listArea.anchorMin = Vector2.zero;
            listArea.anchorMax = Vector2.one;
            listArea.pivot = new Vector2(0.5f, 0.5f);
            listArea.offsetMin = Vector2.zero;
            listArea.offsetMax = new Vector2(0f, -height);
        }
    }

    private void EnsureScrollbar(ScrollRect scroll, RectTransform parent)
    {
        if (scroll == null) return;

        RectTransform barRect = null;
        if (scroll.verticalScrollbar != null) barRect = scroll.verticalScrollbar.transform as RectTransform;
        if (barRect == null)
        {
            Transform existing = parent.Find("Scrollbar");
            if (existing != null) barRect = existing as RectTransform;
        }

        if (barRect == null)
        {
            GameObject barGo = CreateObject("Scrollbar", parent, typeof(Image), typeof(Scrollbar));
            barRect = barGo.GetComponent<RectTransform>();
            barGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.06f);

            RectTransform sliding = CreateObject("Sliding Area", barRect).GetComponent<RectTransform>();
            Stretch(sliding);

            RectTransform handle = CreateObject("Handle", sliding, typeof(Image)).GetComponent<RectTransform>();
            Stretch(handle);
            handle.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.28f);

            Scrollbar bar = barGo.GetComponent<Scrollbar>();
            bar.handleRect = handle;
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.value = 1f;
            bar.size = 1f;
            scroll.verticalScrollbar = bar;
        }

        barRect.anchorMin = new Vector2(1f, 0f);
        barRect.anchorMax = new Vector2(1f, 1f);
        barRect.pivot = new Vector2(1f, 1f);
        barRect.anchoredPosition = Vector2.zero;
        barRect.sizeDelta = new Vector2(ScrollbarWidth, 0f);
        if (barRect.parent != parent) barRect.SetParent(parent, false);

        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
        scroll.verticalScrollbarSpacing = 0f;
    }

    private RectTransform CreateRowRoot(string name, Transform parent, bool asButton, out Button button)
    {
        GameObject root = asButton
            ? CreateObject(name, parent, typeof(Image), typeof(LayoutElement), typeof(HorizontalLayoutGroup), typeof(Button))
            : CreateObject(name, parent, typeof(Image), typeof(LayoutElement), typeof(HorizontalLayoutGroup));

        RectTransform rect = root.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);

        root.GetComponent<Image>().color = rowColor;

        float height = Mathf.Max(1f, rowHeight);
        LayoutElement layoutElement = root.GetComponent<LayoutElement>();
        layoutElement.minHeight = height;
        layoutElement.preferredHeight = height;
        layoutElement.flexibleWidth = 1f;

        HorizontalLayoutGroup rowLayout = root.GetComponent<HorizontalLayoutGroup>();
        rowLayout.padding = new RectOffset(RowPadX, RowPadX, 0, 0);
        rowLayout.spacing = 4f;
        rowLayout.childAlignment = TextAnchor.MiddleLeft;
        rowLayout.childForceExpandWidth = false;
        rowLayout.childForceExpandHeight = true;
        rowLayout.childControlWidth = true;
        rowLayout.childControlHeight = true;

        button = asButton ? root.GetComponent<Button>() : null;
        return rect;
    }

    private GameObject CreateHost(Transform parent)
    {
        GameObject host = CreateObject("Children", parent, typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        RectTransform rect = host.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);

        VerticalLayoutGroup layout = host.GetComponent<VerticalLayoutGroup>();
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.spacing = 2f;

        ContentSizeFitter fitter = host.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return host;
    }

    private TMP_InputField CreateValueField(Transform parent)
    {
        GameObject go = CreateObject("Value", parent, typeof(Image), typeof(LayoutElement));
        go.SetActive(false);

        LayoutElement layoutElement = go.GetComponent<LayoutElement>();
        layoutElement.minWidth = 96f;
        layoutElement.preferredWidth = ValueWidth;
        layoutElement.flexibleWidth = 0f;
        layoutElement.minHeight = InnerHeight();

        Image image = go.GetComponent<Image>();
        image.color = new Color(0f, 0f, 0f, 0.35f);

        RectTransform textArea = CreateObject("Text Area", go.transform, typeof(RectMask2D)).GetComponent<RectTransform>();
        Stretch(textArea);
        textArea.offsetMin = new Vector2(6f, 0f);
        textArea.offsetMax = new Vector2(-6f, 0f);

        TMP_Text text = CreateText(textArea, "Text", string.Empty, TextAlignmentOptions.MidlineLeft, textColor);
        TMP_InputField field = go.AddComponent<TMP_InputField>();
        field.targetGraphic = image;
        field.textViewport = textArea;
        field.textComponent = text;
        field.lineType = TMP_InputField.LineType.SingleLine;
        field.richText = false;
        field.resetOnDeActivation = false;
        field.customCaretColor = true;
        field.caretColor = textColor;
        TMP_FontAsset asset = FontAsset();
        if (asset != null) field.fontAsset = asset;
        field.pointSize = rowFontSize;
        go.SetActive(true);
        return field;
    }

    private Button CreateBoolButton(Transform parent, RowView row)
    {
        GameObject go = CreateObject("Bool", parent, typeof(Image), typeof(Button), typeof(LayoutElement));
        LayoutElement layoutElement = go.GetComponent<LayoutElement>();
        layoutElement.minWidth = 72f;
        layoutElement.preferredWidth = ValueWidth;
        layoutElement.flexibleWidth = 0f;
        layoutElement.minHeight = InnerHeight();
        go.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.35f);

        Button button = go.GetComponent<Button>();
        button.onClick.AddListener(() => ToggleBool(row));
        row.boolLabel = CreateText(go.transform, "Text", "Off", TextAlignmentOptions.Center, textColor);
        return button;
    }

    private TMP_Text CreateSlotText(Transform parent, string name, float width, string text, TextAlignmentOptions alignment, Color color)
    {
        GameObject slot = CreateObject(name, parent, typeof(LayoutElement));
        LayoutElement layoutElement = slot.GetComponent<LayoutElement>();
        if (width > 0f)
        {
            layoutElement.minWidth = width;
            layoutElement.preferredWidth = width;
            layoutElement.flexibleWidth = 0f;
        }
        else
        {
            layoutElement.minWidth = 40f;
            layoutElement.flexibleWidth = 1f;
        }

        layoutElement.minHeight = InnerHeight();
        TMP_Text label = CreateText(slot.transform, "Text", text, alignment, color);
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.enableWordWrapping = false;
        return label;
    }

    private void CreateSpacer(Transform parent, string name, float width)
    {
        GameObject go = CreateObject(name, parent, typeof(LayoutElement));
        LayoutElement layoutElement = go.GetComponent<LayoutElement>();
        layoutElement.minWidth = width;
        layoutElement.preferredWidth = width;
        layoutElement.flexibleWidth = 0f;
        layoutElement.minHeight = 1f;
    }

    private void CreateNotice(string message)
    {
        RectTransform rect = CreateRowRoot("Notice", contentRoot, false, out _);
        CreateSlotText(rect, "Name", 0f, message, TextAlignmentOptions.MidlineLeft, textColor);
    }

    private TMP_Text CreateText(Transform parent, string name, string text, TextAlignmentOptions alignment, Color color)
    {
        GameObject go = CreateObject(name, parent, typeof(TextMeshProUGUI));
        RectTransform rect = go.GetComponent<RectTransform>();
        Stretch(rect);

        TMP_Text label = go.GetComponent<TextMeshProUGUI>();
        ApplyFont(label);
        label.text = text;
        label.fontSize = rowFontSize;
        label.color = color;
        label.alignment = alignment;
        label.enableWordWrapping = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.richText = false;
        label.raycastTarget = false;
        return label;
    }

    private void StyleInputText(TMP_Text label, Color color)
    {
        if (label == null) return;
        ApplyFont(label);
        label.fontSize = rowFontSize;
        label.color = color;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.enableWordWrapping = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.richText = false;
    }

    private GameObject CreateObject(string name, Transform parent, params Type[] components)
    {
        var types = new Type[components.Length + 1];
        types[0] = typeof(RectTransform);
        Array.Copy(components, 0, types, 1, components.Length);

        GameObject go = new GameObject(name, types);
        go.layer = gameObject.layer;
        go.transform.SetParent(parent, false);
        return go;
    }

    private RectTransform EnsureRect(Transform parent, string name, params Type[] components)
    {
        Transform existing = parent.Find(name);
        if (existing != null) return existing as RectTransform;

        return CreateObject(name, parent, components).GetComponent<RectTransform>();
    }

    private TMP_FontAsset FontAsset()
    {
        return font != null ? font : TMP_Settings.defaultFontAsset;
    }

    private void ApplyFont(TMP_Text label)
    {
        if (label == null) return;
        TMP_FontAsset asset = FontAsset();
        if (asset != null) label.font = asset;
    }

    private float InnerHeight()
    {
        return Mathf.Max(1f, rowHeight - 4f);
    }

    private static string DisplayName(string key, string description)
    {
        if (string.IsNullOrWhiteSpace(description)) return key ?? string.Empty;
        return (key ?? string.Empty) + "  " + description.Trim();
    }

    private static int DefaultInt(RowView row)
    {
        if (row.definition != null) return row.definition.defaultIntValue;
        return row.declaration != null ? row.declaration.defaultIntValue : 0;
    }

    private static float DefaultFloat(RowView row)
    {
        if (row.definition != null) return row.definition.defaultFloatValue;
        return row.declaration != null ? row.declaration.defaultFloatValue : 0f;
    }

    private static bool DefaultBool(RowView row)
    {
        if (row.definition != null) return row.definition.defaultBoolValue;
        return row.declaration != null && row.declaration.defaultBoolValue;
    }

    private static string DefaultString(RowView row)
    {
        if (row.definition != null) return row.definition.defaultStringValue ?? string.Empty;
        return row.declaration != null ? row.declaration.defaultStringValue ?? string.Empty : string.Empty;
    }

    private static VideoClip DefaultVideo(RowView row)
    {
        if (row.definition != null) return row.definition.defaultVideoClip;
        return row.declaration != null ? row.declaration.defaultVideoClip : null;
    }

    private static AudioClip DefaultAudio(RowView row)
    {
        if (row.definition != null) return row.definition.defaultAudioClip;
        return row.declaration != null ? row.declaration.defaultAudioClip : null;
    }

    private static GameObject DefaultPrefab(RowView row)
    {
        if (row.definition != null) return row.definition.defaultPrefab;
        return row.declaration != null ? row.declaration.defaultPrefab : null;
    }

    private static string TypeName(StoryVariableType type)
    {
        switch (type)
        {
            case StoryVariableType.Int: return "Int";
            case StoryVariableType.Bool: return "Bool";
            case StoryVariableType.Float: return "Float";
            case StoryVariableType.String: return "String";
            case StoryVariableType.VideoClip: return "Video";
            case StoryVariableType.AudioClip: return "Audio";
            case StoryVariableType.Prefab: return "Prefab";
            default: return string.Empty;
        }
    }

    private static string AssetName(UnityEngine.Object asset)
    {
        return asset != null ? asset.name : "なし";
    }

    private static Color Dim(Color color, float scale = 0.45f)
    {
        color.a *= scale;
        return color;
    }

    private static bool IsEditable(StoryVariableType type)
    {
        return type == StoryVariableType.Int
            || type == StoryVariableType.Float
            || type == StoryVariableType.String;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private void ClearRows()
    {
        rows.Clear();
        if (contentRoot == null) return;
        for (int i = contentRoot.childCount - 1; i >= 0; i--)
        {
            GameObject child = contentRoot.GetChild(i).gameObject;
            child.transform.SetParent(null, false);
            if (Application.isPlaying) Destroy(child);
            else DestroyImmediate(child);
        }
    }
}

#if UNITY_EDITOR
/// <summary>
/// StoryVariableListPanel のインスペクタ。説明を出す。
/// </summary>
[UnityEditor.CanEditMultipleObjects]
[UnityEditor.CustomEditor(typeof(StoryVariableListPanel))]
public class StoryVariableListPanelEditor : UnityEditor.Editor
{
    public override void OnInspectorGUI()
    {
        UnityEditor.EditorGUILayout.HelpBox(StoryVariableListPanel.Summary, UnityEditor.MessageType.Info);
        DrawDefaultInspector();
    }
}
#endif
