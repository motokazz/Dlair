using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 実行中に選んだボタンを半透明で表示し、UIプレファブの変更を元のプレファブへ書き戻す。
/// 変更は監視しない。名前、位置、サイズ、コンポーネントのパラメーターを含む。
/// デバッグ表示の半透明と白い画像は書き戻さない。
/// </summary>
public class UiAdjustDebugWindow : EditorWindow
{
    const float DefaultAlpha = 0.5f;
    const float MinAlpha = 0.15f;
    const float MaxAlpha = 0.85f;

    [SerializeField] string editTargetId = "";
    [SerializeField] string editTargetPath = "";
    [SerializeField] bool debugVisible;
    [SerializeField] float debugAlpha = DefaultAlpha;

    GameObject editTarget;
    readonly Dictionary<EntityId, SavedVisual> visuals = new Dictionary<EntityId, SavedVisual>();
    readonly List<ButtonRow> rows = new List<ButtonRow>();
    readonly Dictionary<EntityId, string> attributeDrafts = new Dictionary<EntityId, string>();
    readonly List<GameObject> displayed = new List<GameObject>();
    static readonly Dictionary<EntityId, GameObject> clonePrefabCache = new Dictionary<EntityId, GameObject>();
    static readonly Dictionary<string, GameObject[]> prefabNameCache = new Dictionary<string, GameObject[]>();
    Vector2 scroll;
    Vector2 displayedScroll;
    bool displayedDirty = true;
    double nextDisplayedRefresh;
    string status = "";
    MessageType statusType = MessageType.Info;
    bool rowsDirty = true;
    bool applyingVisuals;
    bool visualQueued;
    bool writing;

    struct SavedVisual
    {
        public Color color;
        public Sprite sprite;
        public bool assignedSprite;
    }

    class ButtonRow
    {
        public GameObject gameObject;
        public string name;
        public string detail;
        public bool canWrite;
    }

    class RectSample
    {
        public string prefabPath;
        public string[] namePath;
        public int[] indexPath;
        public string name;
        public string rectId;
        public Vector2 anchorMin;
        public Vector2 anchorMax;
        public Vector2 pivot;
        public Vector2 sizeDelta;
        public Vector3 anchoredPosition3D;
        public Quaternion localRotation;
        public Vector3 localScale;
        public RectTransform rect;
        public RectTransform sourceRect;
        public bool sceneInstance;
        public string attributeName;
        public bool attributeChanged;
        public bool writeRect;
    }

    [MenuItem("Tools/UI/UI調整デバッグ")]
    static void Open()
    {
        UiAdjustDebugWindow window = GetWindow<UiAdjustDebugWindow>("UI調整デバッグ");
        window.minSize = new Vector2(440f, 520f);
        window.Show();
        window.Focus();
    }

    void OnEnable()
    {
        titleContent = new GUIContent("UI調整デバッグ");
        minSize = new Vector2(440f, 520f);
        debugAlpha = Mathf.Clamp(debugAlpha <= 0f ? DefaultAlpha : debugAlpha, MinAlpha, MaxAlpha);
        EditorApplication.playModeStateChanged += OnPlayMode;
        EditorApplication.hierarchyChanged += OnHierarchy;
        EditorApplication.update += OnEditorUpdate;
        rowsDirty = true;
        displayedDirty = true;
        if (debugVisible && EditorApplication.isPlaying)
            ApplyVisuals();
    }

    void OnDisable()
    {
        EditorApplication.playModeStateChanged -= OnPlayMode;
        EditorApplication.hierarchyChanged -= OnHierarchy;
        EditorApplication.update -= OnEditorUpdate;
        EditorApplication.delayCall -= ApplyQueuedVisuals;
        visualQueued = false;
        RestoreVisuals();
    }

    void OnPlayMode(PlayModeStateChange change)
    {
        rowsDirty = true;
        displayedDirty = true;
        if (change == PlayModeStateChange.EnteredPlayMode && debugVisible)
            ApplyVisuals();
        if (change == PlayModeStateChange.ExitingPlayMode)
            RestoreVisuals();
        Repaint();
    }

    void OnHierarchy()
    {
        rowsDirty = true;
        displayedDirty = true;
        QueueVisuals();
        Repaint();
    }

    void OnEditorUpdate()
    {
        if (EditorApplication.timeSinceStartup >= nextDisplayedRefresh)
        {
            nextDisplayedRefresh = EditorApplication.timeSinceStartup + 0.5d;
            displayedDirty = true;
            Repaint();
        }

        if (!EditorApplication.isPlaying)
        {
            if (clonePrefabCache.Count > 0) clonePrefabCache.Clear();
            if (prefabNameCache.Count > 0) prefabNameCache.Clear();
            return;
        }

        if (debugVisible)
            ApplyVisuals();
    }

    void OnGUI()
    {
        if (displayedDirty)
        {
            RefreshDisplayed();
            displayedDirty = false;
        }

        if (ResolveTarget() == null && displayed.Count == 1)
            SetTarget(displayed[0]);

        if (rowsDirty)
        {
            RefreshRows();
            rowsDirty = false;
        }

        EditorGUILayout.Space(6f);
        EditorGUILayout.HelpBox(
            "表示中の Canvas か Panel を押して監視対象にします。実行中は、プレファブへ書き戻すボタンが常に押せます。名前、位置、サイズ、パラメーターなど、UIプレファブとの違いをすべて書き戻します。",
            MessageType.Info);

        DrawTargetField();
        DrawDebugToggle();
        DrawRows();
        DrawStatus();
        DrawWriteButton();
    }

    void DrawTargetField()
    {
        GameObject current = ResolveTarget();
        EditorGUI.BeginChangeCheck();
        GameObject picked = (GameObject)EditorGUILayout.ObjectField("監視対象", current, typeof(GameObject), true);
        if (EditorGUI.EndChangeCheck())
        {
            if (picked != null && EditorUtility.IsPersistent(picked))
                SetStatus("シーンに置いてあるオブジェクトを選んでください。", MessageType.Warning);
            else
                SetTarget(picked);
        }

        EditorGUILayout.LabelField("監視対象", displayed.Count + " 件");
        displayedScroll = EditorGUILayout.BeginScrollView(displayedScroll, GUILayout.MaxHeight(140f));
        if (displayed.Count == 0)
            EditorGUILayout.LabelField("表示中の Canvas か Panel がありません。");

        for (int i = 0; i < displayed.Count; i++)
        {
            GameObject candidate = displayed[i];
            if (candidate == null) continue;
            bool selected = candidate == current;
            string label = selected ? DisplayLabel(candidate) + "（監視中）" : DisplayLabel(candidate);
            if (!GUILayout.Button(label, EditorStyles.miniButton)) continue;
            Selection.activeGameObject = candidate;
            EditorGUIUtility.PingObject(candidate);
            if (!selected)
                SetTarget(candidate);
        }

        EditorGUILayout.EndScrollView();
    }

    void DrawDebugToggle()
    {
        EditorGUI.BeginChangeCheck();
        debugVisible = EditorGUILayout.ToggleLeft("デバッグ表示", debugVisible);
        if (EditorGUI.EndChangeCheck())
        {
            if (debugVisible && EditorApplication.isPlaying)
                ApplyVisuals();
            else
                RestoreVisuals();
            rowsDirty = true;
        }

        EditorGUI.BeginChangeCheck();
        debugAlpha = EditorGUILayout.Slider("表示アルファ", debugAlpha, MinAlpha, MaxAlpha);
        if (EditorGUI.EndChangeCheck() && debugVisible && EditorApplication.isPlaying)
            ApplyVisuals();

        if (!EditorApplication.isPlaying)
            EditorGUILayout.HelpBox("ゲームを実行すると、デバッグ表示のボタンが半透明になります。実行中は書き戻しが押せます。", MessageType.None);
        else if (!debugVisible)
            EditorGUILayout.HelpBox("デバッグ表示を付けると、半透明になります。書き戻しは常に押せます。", MessageType.None);
    }

    void DrawRows()
    {
        int writable = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].canWrite) writable++;
        }

        EditorGUILayout.LabelField("ボタン", rows.Count + " 件（書き戻せる " + writable + " 件）");
        EditorGUILayout.LabelField("各行の属性名を書いて付与します。空にして付与すると、カーソル属性を外します。", EditorStyles.miniLabel);
        scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
        if (ResolveTarget() == null)
            EditorGUILayout.LabelField("監視対象を選んでください。");
        else if (rows.Count == 0)
            EditorGUILayout.LabelField("配下にボタンがありません。");

        for (int i = 0; i < rows.Count; i++)
        {
            ButtonRow row = rows[i];
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(row.name, EditorStyles.miniButton, GUILayout.MinWidth(140f), GUILayout.MaxWidth(240f)))
                {
                    if (row.gameObject != null)
                    {
                        Selection.activeGameObject = row.gameObject;
                        EditorGUIUtility.PingObject(row.gameObject);
                    }
                }

                string currentAttribute = AttributeName(row.gameObject);
                EntityId id = row.gameObject != null ? row.gameObject.GetEntityId() : default;
                string shown = currentAttribute;
                if (row.gameObject != null && attributeDrafts.TryGetValue(id, out string draft))
                    shown = draft;
                string edited = EditorGUILayout.TextField(shown, GUILayout.Width(110f));
                if (row.gameObject != null && edited != shown)
                    attributeDrafts[id] = edited;
                string action = string.IsNullOrEmpty(edited) ? "削除" : "付与";
                if (GUILayout.Button(action, EditorStyles.miniButton, GUILayout.Width(44f)))
                    AssignCursorAttribute(row.gameObject, edited);

                EditorGUILayout.LabelField(row.detail, EditorStyles.miniLabel);
            }
        }

        EditorGUILayout.EndScrollView();
    }

    static string AttributeName(GameObject button)
    {
        if (button == null) return "";
        UiCursorAttribute attribute = button.GetComponent<UiCursorAttribute>();
        if (attribute == null || attribute.attributeName == null) return "";
        return attribute.attributeName;
    }

    void AssignCursorAttribute(GameObject buttonObject, string attributeName)
    {
        if (buttonObject == null)
        {
            SetStatus("ボタンを選んでください。", MessageType.Warning);
            return;
        }

        attributeName = attributeName == null ? "" : attributeName.Trim();
        Button button = buttonObject.GetComponent<Button>();
        RectSample sample;
        string reason;
        if (!TrySample(button, out sample, out reason))
        {
            SetStatus(buttonObject.name + " : " + reason, MessageType.Warning);
            return;
        }

        if (AttributeName(buttonObject) == attributeName)
        {
            attributeDrafts.Remove(buttonObject.GetEntityId());
            rowsDirty = true;
            SetStatus(attributeName.Length == 0
                ? buttonObject.name + " にカーソル属性はありません。"
                : buttonObject.name + " はすでに「" + attributeName + "」です。", MessageType.Info);
            return;
        }

        if (attributeName.Length == 0)
            RemoveLiveAttribute(buttonObject);
        else
            SetLiveAttribute(buttonObject, attributeName);

        attributeDrafts.Remove(buttonObject.GetEntityId());
        rowsDirty = true;
        string next = attributeName.Length == 0
            ? buttonObject.name + " のカーソル属性を外しました。書き戻しでプレファブから消します。"
            : buttonObject.name + " の属性を「" + attributeName + "」にしました。書き戻しでプレファブへ書けます。";
        if (!EditorApplication.isPlaying)
            next += " ゲームの実行中にしてください。";
        SetStatus(next, MessageType.Info);
    }

    static void SetLiveAttribute(GameObject buttonObject, string attributeName)
    {
        UiCursorAttribute live = buttonObject.GetComponent<UiCursorAttribute>();
        if (live == null)
            live = buttonObject.AddComponent<UiCursorAttribute>();
        live.attributeName = attributeName;
    }

    static void RemoveLiveAttribute(GameObject buttonObject)
    {
        UiCursorAttribute live = buttonObject.GetComponent<UiCursorAttribute>();
        if (live == null) return;
        UnityEngine.Object.DestroyImmediate(live);
    }

    string IntendedAttribute(GameObject button)
    {
        if (button != null && attributeDrafts.TryGetValue(button.GetEntityId(), out string draft))
            return draft == null ? "" : draft.Trim();
        return AttributeName(button);
    }

    void DrawStatus()
    {
        if (string.IsNullOrEmpty(status)) return;
        EditorGUILayout.HelpBox(status, statusType);
    }

    void DrawWriteButton()
    {
        bool canPress = EditorApplication.isPlaying && ResolveTarget() != null && !writing;
        using (new EditorGUI.DisabledScope(!canPress))
        {
            if (GUILayout.Button("プレファブへ書き戻す", GUILayout.Height(32f)))
                WriteBack();
        }
    }

    void SetTarget(GameObject target)
    {
        RestoreVisuals();
        editTarget = target;
        if (target == null)
        {
            editTargetId = "";
            editTargetPath = "";
        }
        else
        {
            editTargetId = GlobalObjectId.GetGlobalObjectIdSlow(target).ToString();
            editTargetPath = HierarchyPath(target);
        }

        rowsDirty = true;
        SetStatus("", MessageType.Info);
        if (debugVisible && EditorApplication.isPlaying)
            ApplyVisuals();
    }

    GameObject ResolveTarget()
    {
        if (editTarget != null) return editTarget;
        if (!string.IsNullOrEmpty(editTargetId) && GlobalObjectId.TryParse(editTargetId, out GlobalObjectId id))
            editTarget = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as GameObject;
        if (editTarget == null)
            editTarget = FindByHierarchyPath(editTargetPath);
        return editTarget;
    }

    void RefreshDisplayed()
    {
        displayed.Clear();
        Button[] buttons = UnityEngine.Object.FindObjectsByType<Button>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < buttons.Length; i++)
        {
            if (!IsShownButton(buttons[i])) continue;
            AddWatchParents(buttons[i].transform);
        }

        displayed.Sort(CompareDisplayed);
    }

    void AddWatchParents(Transform start)
    {
        Transform current = start.parent;
        while (current != null)
        {
            if (IsWatchParent(current.gameObject) && !displayed.Contains(current.gameObject))
                displayed.Add(current.gameObject);
            current = current.parent;
        }
    }

    static bool IsWatchParent(GameObject gameObject)
    {
        if (gameObject == null || !gameObject.activeInHierarchy) return false;
        if (gameObject.GetComponent<Canvas>() != null) return true;
        string name = gameObject.name;
        if (name.IndexOf("Canvas", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return name.IndexOf("Panel", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    static int CompareDisplayed(GameObject a, GameObject b)
    {
        if (a == null && b == null) return 0;
        if (a == null) return 1;
        if (b == null) return -1;
        return string.Compare(DisplayLabel(a), DisplayLabel(b), StringComparison.Ordinal);
    }

    static string DisplayLabel(GameObject gameObject)
    {
        Transform parent = gameObject.transform.parent;
        if (parent == null) return gameObject.name;
        return parent.name + "/" + gameObject.name;
    }

    static bool IsShownButton(Button button)
    {
        if (button == null || !button.gameObject.activeInHierarchy) return false;
        RectTransform rect = button.transform as RectTransform;
        if (rect == null) return false;
        return IsShown(button.gameObject);
    }

    static bool IsShown(GameObject gameObject)
    {
        if (gameObject == null || !gameObject.activeInHierarchy) return false;
        Canvas nearest = null;
        Transform current = gameObject.transform;
        while (current != null)
        {
            if (nearest == null)
            {
                Canvas canvas = current.GetComponent<Canvas>();
                if (canvas != null)
                    nearest = canvas;
            }

            CanvasGroup group = current.GetComponent<CanvasGroup>();
            if (group != null && group.alpha <= 0.001f)
                return false;
            current = current.parent;
        }

        return nearest != null && nearest.isActiveAndEnabled;
    }

    void RefreshRows()
    {
        rows.Clear();
        GameObject target = ResolveTarget();
        if (target == null) return;

        Button[] buttons = target.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            Button button = buttons[i];
            if (button == null) continue;
            ButtonRow row = new ButtonRow();
            row.gameObject = button.gameObject;
            row.name = button.gameObject.activeInHierarchy ? button.name : button.name + "（非表示）";
            string reason;
            RectSample sample;
            row.canWrite = TrySample(button, out sample, out reason);
            string attribute = AttributeName(button.gameObject);
            row.detail = attribute.Length == 0 ? reason : reason + " / " + attribute;
            rows.Add(row);
        }
    }

    void QueueVisuals()
    {
        if (visualQueued || applyingVisuals) return;
        if (!debugVisible || !EditorApplication.isPlaying) return;
        visualQueued = true;
        EditorApplication.delayCall += ApplyQueuedVisuals;
    }

    void ApplyQueuedVisuals()
    {
        visualQueued = false;
        if (this == null) return;
        ApplyVisuals();
        Repaint();
    }

    void ApplyVisuals()
    {
        if (applyingVisuals) return;
        if (!debugVisible || !EditorApplication.isPlaying) return;
        GameObject target = ResolveTarget();
        if (target == null) return;

        applyingVisuals = true;
        try
        {
            PruneVisuals();
            debugAlpha = Mathf.Clamp(debugAlpha, MinAlpha, MaxAlpha);
            Button[] buttons = target.GetComponentsInChildren<Button>(true);
            for (int i = 0; i < buttons.Length; i++)
            {
                Image image = ButtonImage(buttons[i]);
                if (image == null) continue;
                EntityId id = image.GetEntityId();
                SavedVisual saved;
                if (!visuals.TryGetValue(id, out saved))
                {
                    saved.color = image.color;
                    saved.sprite = image.sprite;
                    saved.assignedSprite = image.sprite == null;
                    if (saved.assignedSprite)
                        image.sprite = WhiteSprite();
                    visuals[id] = saved;
                }
                else if (saved.assignedSprite && image.sprite == null)
                {
                    image.sprite = WhiteSprite();
                }

                Color next = saved.color;
                next.a = debugAlpha;
                if (image.color != next)
                    image.color = next;
            }
        }
        finally
        {
            applyingVisuals = false;
        }
    }

    void RestoreVisuals()
    {
        foreach (KeyValuePair<EntityId, SavedVisual> pair in visuals)
        {
            Image image = EditorUtility.EntityIdToObject(pair.Key) as Image;
            if (image == null) continue;
            if (pair.Value.assignedSprite)
                image.sprite = pair.Value.sprite;
            image.color = pair.Value.color;
        }

        visuals.Clear();
    }

    void PruneVisuals()
    {
        List<EntityId> missing = null;
        foreach (KeyValuePair<EntityId, SavedVisual> pair in visuals)
        {
            if (EditorUtility.EntityIdToObject(pair.Key) != null) continue;
            if (missing == null) missing = new List<EntityId>();
            missing.Add(pair.Key);
        }

        if (missing == null) return;
        for (int i = 0; i < missing.Count; i++)
            visuals.Remove(missing[i]);
    }

    class WriteRoot
    {
        public GameObject instance;
        public string path;
        public string name;
    }

    class ObjectPair
    {
        public GameObject instance;
        public GameObject prefab;
    }

    class PendingComponent
    {
        public GameObject prefabHost;
        public Component instanceComponent;
    }

    class AddedButton
    {
        public Transform instance;
        public Transform prefabParent;
        public Transform created;
    }

    class RemovedButton
    {
        public GameObject prefabObject;
    }

    void WriteBack()
    {
        if (writing) return;
        if (!EditorApplication.isPlaying) return;

        GameObject target = ResolveTarget();
        if (target == null)
        {
            SetStatus("監視対象を選んでください。", MessageType.Warning);
            return;
        }

        bool restoreDebug = debugVisible;
        if (restoreDebug)
            RestoreVisuals();

        writing = true;
        try
        {
            List<WriteRoot> roots = new List<WriteRoot>();
            List<string> skipped = new List<string>();
            CollectWriteRoots(target, roots, skipped);

            List<WriteRoot> changed = new List<WriteRoot>();
            List<string> errors = new List<string>();
            for (int i = 0; i < roots.Count; i++)
            {
                WriteRoot root = roots[i];
                try
                {
                    if (PrefabDiffers(root) || DraftsDiffer(root.instance))
                        changed.Add(root);
                }
                catch (Exception exception)
                {
                    errors.Add(Path.GetFileName(root.path) + " : " + exception.Message);
                }
            }

            if (changed.Count == 0)
            {
                string empty = errors.Count > 0
                    ? JoinLines(errors)
                    : skipped.Count == 0
                        ? "プレファブと違う名前、位置、サイズ、パラメーターがありません。"
                        : "書き戻すプレファブがありません。\n" + JoinLines(skipped);
                SetStatus(empty, errors.Count == 0 && skipped.Count == 0 ? MessageType.Info : MessageType.Warning);
                return;
            }

            if (!EditorUtility.DisplayDialog("プレファブへ書き戻す", BuildWriteConfirm(changed, skipped), "書き戻す", "キャンセル"))
                return;

            for (int i = 0; i < changed.Count; i++)
                ApplyDrafts(changed[i].instance);
            List<string> writtenNames = new List<string>();
            List<UiAdjustDebugSceneRevert.PendingRect> pending = new List<UiAdjustDebugSceneRevert.PendingRect>();
            try
            {
                for (int i = 0; i < changed.Count; i++)
                {
                    WriteRoot root = changed[i];
                    EditorUtility.DisplayProgressBar("プレファブへ書き戻す", Path.GetFileName(root.path), (float)i / changed.Count);
                    try
                    {
                        if (!SavePrefab(root))
                            continue;
                        writtenNames.Add(root.name + " → " + Path.GetFileName(root.path));
                        RememberSceneRoot(pending, root);
                    }
                    catch (Exception exception)
                    {
                        errors.Add(Path.GetFileName(root.path) + " : " + exception.Message);
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (writtenNames.Count > 0)
                AssetDatabase.SaveAssets();
            if (pending.Count > 0)
                UiAdjustDebugSceneRevert.Remember(pending);

            rowsDirty = true;
            SetStatus(BuildWriteResult(writtenNames, errors, pending.Count), errors.Count > 0 ? MessageType.Warning : MessageType.Info);
        }
        finally
        {
            writing = false;
            if (restoreDebug && debugVisible && EditorApplication.isPlaying)
                ApplyVisuals();
        }
    }

    void CollectWriteRoots(GameObject target, List<WriteRoot> roots, List<string> skipped)
    {
        Button[] buttons = target.GetComponentsInChildren<Button>(true);
        Dictionary<EntityId, WriteRoot> seen = new Dictionary<EntityId, WriteRoot>();
        for (int i = 0; i < buttons.Length; i++)
        {
            Button button = buttons[i];
            if (button == null) continue;
            GameObject instance;
            GameObject prefab;
            string reason;
            if (!TryResolveWriteRoot(button.gameObject, out instance, out prefab, out reason))
            {
                skipped.Add(button.name + " : " + reason);
                continue;
            }

            if (PrefabUtility.IsPartOfImmutablePrefab(prefab))
            {
                skipped.Add(button.name + " : 編集できないプレファブ");
                continue;
            }

            string path = AssetDatabase.GetAssetPath(prefab);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(button.name + " : プレファブ資産ではない");
                continue;
            }

            EntityId id = instance.GetEntityId();
            if (seen.ContainsKey(id)) continue;
            WriteRoot root = new WriteRoot();
            root.instance = instance;
            root.path = path;
            root.name = StripCloneSuffix(instance.name);
            seen.Add(id, root);
            roots.Add(root);
        }
    }

    bool DraftsDiffer(GameObject instanceRoot)
    {
        if (instanceRoot == null) return false;
        Button[] buttons = instanceRoot.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            GameObject buttonObject = buttons[i].gameObject;
            if (buttonObject == null) continue;
            if (!attributeDrafts.ContainsKey(buttonObject.GetEntityId())) continue;
            if (IntendedAttribute(buttonObject) != AttributeName(buttonObject)) return true;
        }

        return false;
    }

    void ApplyDrafts(GameObject target)
    {
        Button[] buttons = target.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            GameObject buttonObject = buttons[i].gameObject;
            if (buttonObject == null) continue;
            if (!attributeDrafts.ContainsKey(buttonObject.GetEntityId())) continue;
            string intended = IntendedAttribute(buttonObject);
            if (AttributeName(buttonObject) != intended)
            {
                if (intended.Length == 0)
                    RemoveLiveAttribute(buttonObject);
                else
                    SetLiveAttribute(buttonObject, intended);
            }

            attributeDrafts.Remove(buttonObject.GetEntityId());
        }

        rowsDirty = true;
    }

    static bool PrefabDiffers(WriteRoot root)
    {
        GameObject contents = PrefabUtility.LoadPrefabContents(root.path);
        try
        {
            return SyncPrefab(root.instance, contents, false);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(contents);
        }
    }

    static bool SavePrefab(WriteRoot root)
    {
        GameObject contents = PrefabUtility.LoadPrefabContents(root.path);
        try
        {
            if (!SyncPrefab(root.instance, contents, true))
                return false;
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(contents, root.path);
            if (saved == null)
                throw new InvalidOperationException("プレファブを保存できない");
            return true;
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(contents);
        }
    }

    static bool SyncPrefab(GameObject instanceRoot, GameObject prefabRoot, bool apply)
    {
        if (instanceRoot == null || prefabRoot == null || instanceRoot == prefabRoot) return false;

        List<ObjectPair> pairs = new List<ObjectPair>();
        List<AddedButton> addedButtons = new List<AddedButton>();
        List<RemovedButton> removedButtons = new List<RemovedButton>();
        MapHierarchy(instanceRoot.transform, prefabRoot.transform, pairs, addedButtons, removedButtons);
        bool structureChanged = addedButtons.Count > 0 || removedButtons.Count > 0;
        if (!apply && structureChanged) return true;

        Dictionary<EntityId, UnityEngine.Object> map = new Dictionary<EntityId, UnityEngine.Object>();
        for (int i = 0; i < pairs.Count; i++)
        {
            map[pairs[i].instance.GetEntityId()] = pairs[i].prefab;
            map[pairs[i].instance.transform.GetEntityId()] = pairs[i].prefab.transform;
        }

        if (apply)
            ApplyButtonStructure(addedButtons, removedButtons, pairs, map);

        List<PendingComponent> additions = new List<PendingComponent>();
        List<Component> removals = new List<Component>();
        for (int i = 0; i < pairs.Count; i++)
        {
            ObjectPair pair = pairs[i];
            map[pair.instance.GetEntityId()] = pair.prefab;
            map[pair.instance.transform.GetEntityId()] = pair.prefab.transform;
            CollectComponents(pair.instance, pair.prefab, map, additions, removals);
        }

        bool changed = structureChanged || additions.Count > 0 || removals.Count > 0;
        if (!apply && changed) return true;

        if (apply)
        {
            for (int i = 0; i < additions.Count; i++)
            {
                PendingComponent pending = additions[i];
                Component created = pending.prefabHost.AddComponent(pending.instanceComponent.GetType());
                map[pending.instanceComponent.GetEntityId()] = created;
            }
        }

        for (int i = 0; i < pairs.Count; i++)
        {
            ObjectPair pair = pairs[i];
            if (SyncGameObject(pair.instance, pair.prefab, apply))
                changed = true;
            if (!apply && changed) return true;
            if (SyncComponents(pair.instance, map, apply))
                changed = true;
            if (!apply && changed) return true;
        }

        if (apply)
        {
            for (int i = 0; i < removals.Count; i++)
            {
                if (removals[i] == null) continue;
                UnityEngine.Object.DestroyImmediate(removals[i], true);
            }
        }

        return changed;
    }

    static void MapHierarchy(
        Transform instance,
        Transform prefab,
        List<ObjectPair> pairs,
        List<AddedButton> addedButtons,
        List<RemovedButton> removedButtons)
    {
        if (instance == null || prefab == null) return;
        pairs.Add(new ObjectPair { instance = instance.gameObject, prefab = prefab.gameObject });

        int childCount = prefab.childCount;
        bool[] used = new bool[childCount];
        List<Transform> unmatched = new List<Transform>();
        for (int i = 0; i < instance.childCount; i++)
        {
            Transform child = instance.GetChild(i);
            int index = FindUnusedChild(prefab, used, StripCloneSuffix(child.name));
            if (index >= 0)
            {
                used[index] = true;
                MapHierarchy(child, prefab.GetChild(index), pairs, addedButtons, removedButtons);
                continue;
            }

            unmatched.Add(child);
        }

        List<Transform> leftover = new List<Transform>();
        for (int i = 0; i < childCount; i++)
        {
            if (!used[i]) leftover.Add(prefab.GetChild(i));
        }

        PairRemainder(unmatched, leftover, prefab, pairs, addedButtons, removedButtons, true);
        PairRemainder(unmatched, leftover, prefab, pairs, addedButtons, removedButtons, false);
    }

    static void PairRemainder(
        List<Transform> unmatched,
        List<Transform> leftover,
        Transform prefabParent,
        List<ObjectPair> pairs,
        List<AddedButton> addedButtons,
        List<RemovedButton> removedButtons,
        bool buttons)
    {
        List<Transform> unmatchedGroup = new List<Transform>();
        List<Transform> leftoverGroup = new List<Transform>();
        for (int i = 0; i < unmatched.Count; i++)
        {
            if (ContainsButton(unmatched[i]) == buttons)
                unmatchedGroup.Add(unmatched[i]);
        }

        for (int i = 0; i < leftover.Count; i++)
        {
            if (ContainsButton(leftover[i]) == buttons)
                leftoverGroup.Add(leftover[i]);
        }

        int pairCount = Mathf.Min(unmatchedGroup.Count, leftoverGroup.Count);
        for (int i = 0; i < pairCount; i++)
            MapHierarchy(unmatchedGroup[i], leftoverGroup[i], pairs, addedButtons, removedButtons);
        if (!buttons) return;

        for (int i = pairCount; i < unmatchedGroup.Count; i++)
            addedButtons.Add(new AddedButton { instance = unmatchedGroup[i], prefabParent = prefabParent });
        for (int i = pairCount; i < leftoverGroup.Count; i++)
            removedButtons.Add(new RemovedButton { prefabObject = leftoverGroup[i].gameObject });
    }

    static bool ContainsButton(Transform node)
    {
        return node != null && node.GetComponentInChildren<Button>(true) != null;
    }

    static void ApplyButtonStructure(
        List<AddedButton> addedButtons,
        List<RemovedButton> removedButtons,
        List<ObjectPair> pairs,
        Dictionary<EntityId, UnityEngine.Object> map)
    {
        for (int i = 0; i < removedButtons.Count; i++)
        {
            GameObject target = removedButtons[i].prefabObject;
            if (target == null) continue;
            UnityEngine.Object.DestroyImmediate(target, true);
        }

        for (int i = 0; i < addedButtons.Count; i++)
        {
            AddedButton added = addedButtons[i];
            if (added.instance == null || added.prefabParent == null) continue;
            GameObject created = UnityEngine.Object.Instantiate(added.instance.gameObject, added.prefabParent);
            created.name = StripCloneSuffix(added.instance.gameObject.name);
            PooledObject[] pooled = created.GetComponentsInChildren<PooledObject>(true);
            for (int p = pooled.Length - 1; p >= 0; p--)
            {
                if (pooled[p] == null) continue;
                UnityEngine.Object.DestroyImmediate(pooled[p], true);
            }

            added.created = created.transform;
            RegisterCreated(added.instance, added.created, pairs, map);
        }

        for (int i = 0; i < addedButtons.Count; i++)
            PlaceAdded(addedButtons[i], map);
    }

    static void RegisterCreated(
        Transform instance,
        Transform created,
        List<ObjectPair> pairs,
        Dictionary<EntityId, UnityEngine.Object> map)
    {
        if (instance == null || created == null) return;
        pairs.Add(new ObjectPair { instance = instance.gameObject, prefab = created.gameObject });
        map[instance.gameObject.GetEntityId()] = created.gameObject;
        map[instance.GetEntityId()] = created;
        int count = Mathf.Min(instance.childCount, created.childCount);
        for (int i = 0; i < count; i++)
            RegisterCreated(instance.GetChild(i), created.GetChild(i), pairs, map);
    }

    static void PlaceAdded(AddedButton added, Dictionary<EntityId, UnityEngine.Object> map)
    {
        if (added.created == null || added.instance == null || added.instance.parent == null) return;
        Transform instanceParent = added.instance.parent;
        int sibling = added.instance.GetSiblingIndex();
        int insertAt = added.created.parent.childCount - 1;
        bool found = false;
        for (int i = sibling - 1; i >= 0; i--)
        {
            Transform previous = instanceParent.GetChild(i);
            int index;
            if (!TrySiblingIndex(previous, added.created.parent, map, out index)) continue;
            insertAt = index + 1;
            found = true;
            break;
        }

        if (!found)
        {
            for (int i = sibling + 1; i < instanceParent.childCount; i++)
            {
                Transform next = instanceParent.GetChild(i);
                int index;
                if (!TrySiblingIndex(next, added.created.parent, map, out index)) continue;
                insertAt = index;
                found = true;
                break;
            }
        }

        if (!found) insertAt = 0;
        int last = added.created.parent.childCount - 1;
        if (insertAt > last) insertAt = last;
        if (insertAt < 0) insertAt = 0;
        added.created.SetSiblingIndex(insertAt);
    }

    static bool TrySiblingIndex(Transform instance, Transform prefabParent, Dictionary<EntityId, UnityEngine.Object> map, out int index)
    {
        index = 0;
        if (instance == null) return false;
        UnityEngine.Object mapped;
        if (!map.TryGetValue(instance.gameObject.GetEntityId(), out mapped) || mapped == null) return false;
        GameObject prefabObject = mapped as GameObject;
        if (prefabObject == null || prefabObject.transform.parent != prefabParent) return false;
        index = prefabObject.transform.GetSiblingIndex();
        return true;
    }

    static int FindUnusedChild(Transform prefab, bool[] used, string name)
    {
        int found = -1;
        for (int i = 0; i < prefab.childCount; i++)
        {
            if (used[i]) continue;
            if (prefab.GetChild(i).name != name) continue;
            if (found >= 0) return -1;
            found = i;
        }

        return found;
    }

    static void CollectComponents(
        GameObject instance,
        GameObject prefab,
        Dictionary<EntityId, UnityEngine.Object> map,
        List<PendingComponent> additions,
        List<Component> removals)
    {
        Component[] live = instance.GetComponents<Component>();
        Component[] assets = prefab.GetComponents<Component>();
        bool[] used = new bool[assets.Length];
        for (int i = 0; i < live.Length; i++)
        {
            Component comp = live[i];
            if (comp == null || comp is PooledObject) continue;
            if (comp is Transform)
            {
                for (int j = 0; j < assets.Length; j++)
                {
                    if (!(assets[j] is Transform)) continue;
                    used[j] = true;
                    break;
                }

                continue;
            }

            int found = -1;
            for (int j = 0; j < assets.Length; j++)
            {
                if (used[j] || assets[j] == null) continue;
                if (assets[j].GetType() != comp.GetType()) continue;
                found = j;
                break;
            }

            if (found >= 0)
            {
                used[found] = true;
                map[comp.GetEntityId()] = assets[found];
            }
            else
            {
                additions.Add(new PendingComponent { prefabHost = prefab, instanceComponent = comp });
            }
        }

        for (int j = 0; j < assets.Length; j++)
        {
            if (used[j] || assets[j] == null || assets[j] is Transform) continue;
            removals.Add(assets[j]);
        }
    }

    static bool SyncGameObject(GameObject instance, GameObject prefab, bool apply)
    {
        bool changed = false;
        string name = StripCloneSuffix(instance.name);
        if (prefab.name != name)
        {
            changed = true;
            if (apply) prefab.name = name;
        }

        if (prefab.activeSelf != instance.activeSelf)
        {
            changed = true;
            if (apply) prefab.SetActive(instance.activeSelf);
        }

        if (prefab.layer != instance.layer)
        {
            changed = true;
            if (apply) prefab.layer = instance.layer;
        }

        if (prefab.tag != instance.tag)
        {
            changed = true;
            if (apply) prefab.tag = instance.tag;
        }

        return changed;
    }

    static bool SyncComponents(GameObject instance, Dictionary<EntityId, UnityEngine.Object> map, bool apply)
    {
        bool changed = false;
        Component[] live = instance.GetComponents<Component>();
        for (int i = 0; i < live.Length; i++)
        {
            Component comp = live[i];
            if (comp == null || comp is PooledObject) continue;
            UnityEngine.Object target;
            if (!map.TryGetValue(comp.GetEntityId(), out target) || target == null) continue;
            if (SyncSerialized(comp, target, map, apply))
                changed = true;
            if (!apply && changed) return true;
        }

        return changed;
    }

    static bool SyncSerialized(UnityEngine.Object from, UnityEngine.Object to, Dictionary<EntityId, UnityEngine.Object> map, bool apply)
    {
        SerializedObject src = new SerializedObject(from);
        SerializedObject dst = new SerializedObject(to);
        SerializedProperty prop = src.GetIterator();
        bool changed = false;
        bool enter = true;
        while (prop.Next(enter))
        {
            if (SkipProperty(prop))
            {
                enter = false;
                continue;
            }

            if (prop.propertyType == SerializedPropertyType.ArraySize)
            {
                if (SyncArraySize(prop, dst, apply))
                {
                    changed = true;
                    if (!apply) return true;
                }

                enter = false;
                continue;
            }

            if (prop.propertyType == SerializedPropertyType.Generic
                || prop.propertyType == SerializedPropertyType.ManagedReference)
            {
                enter = true;
                continue;
            }

            enter = false;
            if (SyncLeaf(prop, dst, map, apply))
            {
                changed = true;
                if (!apply) return true;
            }
        }

        if (apply && changed)
            dst.ApplyModifiedPropertiesWithoutUndo();
        return changed;
    }

    static bool SyncArraySize(SerializedProperty src, SerializedObject dst, bool apply)
    {
        SerializedProperty dstProp = dst.FindProperty(src.propertyPath);
        if (dstProp == null || dstProp.intValue == src.intValue) return false;
        if (!apply) return true;
        dstProp.intValue = src.intValue;
        dst.ApplyModifiedPropertiesWithoutUndo();
        return true;
    }

    static bool SyncLeaf(SerializedProperty src, SerializedObject dst, Dictionary<EntityId, UnityEngine.Object> map, bool apply)
    {
        SerializedProperty dstProp = dst.FindProperty(src.propertyPath);
        if (dstProp == null || dstProp.propertyType != src.propertyType) return false;
        if (src.propertyType == SerializedPropertyType.ObjectReference)
        {
            UnityEngine.Object remapped;
            bool skip;
            if (!TryRemap(src.objectReferenceValue, map, out remapped, out skip))
                return false;
            if (dstProp.objectReferenceValue == remapped) return false;
            if (!apply) return true;
            dstProp.objectReferenceValue = remapped;
            return true;
        }

        if (SerializedProperty.DataEquals(src, dstProp)) return false;
        if (!apply) return true;
        dst.CopyFromSerializedProperty(src);
        return true;
    }

    static bool TryRemap(UnityEngine.Object value, Dictionary<EntityId, UnityEngine.Object> map, out UnityEngine.Object remapped, out bool skip)
    {
        remapped = null;
        skip = false;
        if (value == null) return true;
        UnityEngine.Object mapped;
        if (map.TryGetValue(value.GetEntityId(), out mapped))
        {
            remapped = mapped;
            return true;
        }

        if (EditorUtility.IsPersistent(value))
        {
            remapped = value;
            return true;
        }

        skip = true;
        return false;
    }

    static bool SkipProperty(SerializedProperty prop)
    {
        string name = prop.name;
        return name == "m_Script"
            || name == "m_GameObject"
            || name == "m_Father"
            || name == "m_Children"
            || name == "m_Parent"
            || name == "m_RootOrder"
            || name == "m_CorrespondingSourceObject"
            || name == "m_PrefabInstance"
            || name == "m_PrefabAsset"
            || name == "m_ObjectHideFlags"
            || name == "m_EditorHideFlags";
    }

    static string BuildWriteConfirm(List<WriteRoot> roots, List<string> skipped)
    {
        List<string> lines = new List<string>();
        lines.Add("名前、有効、位置、サイズ、コンポーネントのパラメーターに加え、ボタンの追加と削除も書き戻します。");
        lines.Add("デバッグ表示の半透明と白い画像は書きません。");
        lines.Add("ボタン以外の新しいオブジェクトは足しません。");
        lines.Add("");
        for (int i = 0; i < roots.Count && i < 20; i++)
            lines.Add(Path.GetFileName(roots[i].path) + "（" + roots[i].name + "）");
        if (roots.Count > 20)
            lines.Add("ほか " + (roots.Count - 20) + " 件");
        if (skipped.Count > 0)
        {
            lines.Add("");
            lines.Add("戻さない " + skipped.Count + " 件");
        }

        return string.Join("\n", lines.ToArray());
    }

    static string BuildWriteResult(List<string> writtenNames, List<string> errors, int revertCount)
    {
        List<string> lines = new List<string>();
        if (writtenNames.Count == 0 && errors.Count == 0)
            lines.Add("プレファブと同じです。");
        else if (writtenNames.Count > 0)
            lines.Add(revertCount > 0
                ? writtenNames.Count + " 件のプレファブを書き戻しました。再生を止めると、シーンに残っていた上書きを外します。"
                : writtenNames.Count + " 件のプレファブを書き戻しました。");

        for (int i = 0; i < writtenNames.Count && i < 12; i++)
            lines.Add(writtenNames[i]);
        if (writtenNames.Count > 12)
            lines.Add("ほか " + (writtenNames.Count - 12) + " 件");
        for (int i = 0; i < errors.Count; i++)
            lines.Add(errors[i]);
        return string.Join("\n", lines.ToArray());
    }

    static void RememberSceneRoot(List<UiAdjustDebugSceneRevert.PendingRect> pending, WriteRoot root)
    {
        if (root == null || root.instance == null || !IsSavedSceneObject(root.instance)) return;
        pending.Add(new UiAdjustDebugSceneRevert.PendingRect
        {
            id = GlobalObjectId.GetGlobalObjectIdSlow(root.instance).ToString(),
            name = root.name
        });
    }

    static bool TrySample(Button button, out RectSample sample, out string reason)
    {
        sample = null;
        reason = "";
        if (button == null)
        {
            reason = "ボタンが無い";
            return false;
        }

        if (button.transform as RectTransform == null)
        {
            reason = "RectTransform が無い";
            return false;
        }

        GameObject instanceRoot;
        GameObject prefab;
        if (!TryResolveWriteRoot(button.gameObject, out instanceRoot, out prefab, out reason))
            return false;
        if (PrefabUtility.IsPartOfImmutablePrefab(prefab))
        {
            reason = "編集できないプレファブ";
            return false;
        }

        string path = AssetDatabase.GetAssetPath(prefab);
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
        {
            reason = "プレファブ資産ではない";
            return false;
        }

        sample = new RectSample();
        sample.prefabPath = path;
        sample.name = button.name;
        sample.rect = button.transform as RectTransform;
        reason = Path.GetFileName(path);
        return true;
    }

    static bool TryResolveWriteRoot(GameObject buttonObject, out GameObject instanceRoot, out GameObject prefabAsset, out string reason)
    {
        instanceRoot = null;
        prefabAsset = null;
        reason = "";
        if (buttonObject == null)
        {
            reason = "ボタンが無い";
            return false;
        }

        GameObject linked = PrefabUtility.GetOutermostPrefabInstanceRoot(buttonObject);
        if (linked != null)
        {
            GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(linked) as GameObject;
            if (source == null)
                source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(linked) as GameObject;
            if (IsPrefabAsset(source))
            {
                instanceRoot = linked;
                prefabAsset = source;
                return true;
            }
        }

        Transform clone = SpawnedRoot(buttonObject.transform);
        if (clone == null)
        {
            reason = "プレファブに無い";
            return false;
        }

        GameObject prefab = PrefabForClone(clone.gameObject, out reason);
        if (prefab == null) return false;
        instanceRoot = clone.gameObject;
        prefabAsset = prefab;
        return true;
    }

    static bool IsPrefabAsset(GameObject asset)
    {
        if (asset == null) return false;
        string path = AssetDatabase.GetAssetPath(asset);
        return !string.IsNullOrEmpty(path) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
    }

    static bool TryCorrespondingRect(RectTransform rect, out RectTransform source, out string reason)
    {
        source = null;
        reason = "";
        RectTransform linked = LinkedPrefabRect(rect);
        if (linked != null)
        {
            source = linked;
            return true;
        }

        Transform clone = SpawnedRoot(rect);
        if (clone == null)
        {
            reason = "プレファブに無い";
            return false;
        }

        GameObject prefab = PrefabForClone(clone.gameObject, out reason);
        if (prefab == null) return false;

        Transform found = FindByNamePath(prefab.transform, NamePath(clone, rect));
        RectTransform foundRect = found as RectTransform;
        if (foundRect == null)
        {
            reason = "プレファブに同じボタンが無い";
            return false;
        }

        source = foundRect;
        return true;
    }

    static RectTransform LinkedPrefabRect(RectTransform rect)
    {
        RectTransform source = PrefabAssetRect(PrefabUtility.GetCorrespondingObjectFromSource(rect) as RectTransform);
        if (source != null) return source;
        source = PrefabAssetRect(PrefabUtility.GetCorrespondingObjectFromOriginalSource(rect) as RectTransform);
        if (source != null) return source;

        Transform current = rect.parent;
        while (current != null)
        {
            Transform sourceParent = PrefabUtility.GetCorrespondingObjectFromSource(current) as Transform;
            if (sourceParent == null)
                sourceParent = PrefabUtility.GetCorrespondingObjectFromOriginalSource(current) as Transform;
            sourceParent = PrefabAssetTransform(sourceParent);
            if (sourceParent != null)
            {
                Transform found = FindByNamePath(sourceParent, NamePath(current, rect));
                RectTransform foundRect = PrefabAssetRect(found as RectTransform);
                if (foundRect != null) return foundRect;
            }

            current = current.parent;
        }

        return null;
    }

    static RectTransform PrefabAssetRect(RectTransform rect)
    {
        if (rect == null) return null;
        string path = AssetDatabase.GetAssetPath(rect);
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            return null;
        return rect;
    }

    static Transform PrefabAssetTransform(Transform source)
    {
        if (source == null) return null;
        string path = AssetDatabase.GetAssetPath(source);
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            return null;
        return source;
    }

    static Transform SpawnedRoot(Transform node)
    {
        Transform current = node;
        while (current != null)
        {
            if (current.name.Contains("(Clone)")) return current;
            PooledObject pooled = current.GetComponent<PooledObject>();
            if (pooled != null && pooled.OriginPrefab != null) return current;
            current = current.parent;
        }

        return null;
    }

    static GameObject PrefabForClone(GameObject clone, out string reason)
    {
        reason = "";
        EntityId id = clone.GetEntityId();
        GameObject cached;
        if (clonePrefabCache.TryGetValue(id, out cached) && cached != null)
            return cached;

        PooledObject pooled = clone.GetComponent<PooledObject>();
        if (pooled != null && pooled.OriginPrefab != null)
        {
            clonePrefabCache[id] = pooled.OriginPrefab;
            return pooled.OriginPrefab;
        }

        string prefabName = StripCloneSuffix(clone.name);
        if (string.IsNullOrEmpty(prefabName))
        {
            reason = "プレファブに無い";
            return null;
        }

        GameObject instanceMatch = null;
        List<GameObject> playing = new List<GameObject>();
        CollectPlayingPrefabs(clone, prefabName, playing, ref instanceMatch);
        GameObject resolved = null;
        if (instanceMatch != null)
            resolved = instanceMatch;
        else if (playing.Count == 1)
            resolved = playing[0];
        else if (playing.Count > 1)
            resolved = PreferCurrentNode(playing, prefabName);

        if (resolved == null && playing.Count > 1)
            resolved = PickByHierarchy(playing, clone.transform);

        if (resolved == null && playing.Count == 0)
        {
            GameObject[] assets = FindPrefabsNamed(prefabName);
            if (assets.Length == 1)
                resolved = assets[0];
            else if (assets.Length > 1)
                resolved = PickByHierarchy(assets, clone.transform);
        }

        if (resolved == null)
        {
            reason = playing.Count > 1 || FindPrefabsNamed(prefabName).Length > 1
                ? "同名のプレファブが複数ある"
                : "元のプレファブが見つからない";
            return null;
        }

        clonePrefabCache[id] = resolved;
        return resolved;
    }

    static GameObject PreferCurrentNode(List<GameObject> playing, string prefabName)
    {
        StoryPlayer[] players = UnityEngine.Object.FindObjectsByType<StoryPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            GameObject prefab = NodePrefab(players[i].CurrentNode);
            if (prefab == null || StripCloneSuffix(prefab.name) != prefabName) continue;
            if (playing.Contains(prefab)) return prefab;
        }

        return null;
    }

    static void CollectPlayingPrefabs(GameObject clone, string prefabName, List<GameObject> matches, ref GameObject instanceMatch)
    {
        StoryPlayer[] players = UnityEngine.Object.FindObjectsByType<StoryPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        HashSet<StoryGraph> visited = new HashSet<StoryGraph>();
        for (int i = 0; i < players.Length; i++)
        {
            ConsiderNode(players[i].CurrentNode, clone, prefabName, matches, ref instanceMatch);
            CollectGraph(players[i].graph, visited, clone, prefabName, matches, ref instanceMatch);
            CollectGraph(players[i].ActiveGraph, visited, clone, prefabName, matches, ref instanceMatch);
        }
    }

    static void CollectGraph(
        StoryGraph graph,
        HashSet<StoryGraph> visited,
        GameObject clone,
        string prefabName,
        List<GameObject> matches,
        ref GameObject instanceMatch)
    {
        if (graph == null || !visited.Add(graph) || graph.nodes == null) return;
        for (int i = 0; i < graph.nodes.Count; i++)
        {
            BaseNode node = graph.nodes[i];
            ConsiderNode(node, clone, prefabName, matches, ref instanceMatch);
            if (StoryGraph.TryGetNestedGraph(node, out StoryGraph nested))
                CollectGraph(nested, visited, clone, prefabName, matches, ref instanceMatch);
            else if (node is GotoNode gotoNode)
                CollectGraph(gotoNode.targetGraph, visited, clone, prefabName, matches, ref instanceMatch);
            else if (node is ConditionMultiNode condition && condition.conditions != null)
            {
                for (int c = 0; c < condition.conditions.Count; c++)
                {
                    ConditionMultiEntry entry = condition.conditions[c];
                    if (entry == null) continue;
                    CollectGraph(entry.visitGraph, visited, clone, prefabName, matches, ref instanceMatch);
                }
            }
        }
    }

    static void ConsiderNode(BaseNode node, GameObject clone, string prefabName, List<GameObject> matches, ref GameObject instanceMatch)
    {
        ChoiceNode choice = node as ChoiceNode;
        if (choice != null)
        {
            choice.MigrateLegacyIfNeeded();
            if (choice.TryGetSpawnedPrefab(clone, out GameObject spawnedPrefab) && spawnedPrefab != null)
                instanceMatch = spawnedPrefab;
            if (choice.uis == null) return;
            for (int i = 0; i < choice.uis.Count; i++)
            {
                GameObject prefab = choice.uis[i] != null ? choice.uis[i].prefab : null;
                if (prefab == null) continue;
                if (StripCloneSuffix(prefab.name) != prefabName) continue;
                if (!matches.Contains(prefab)) matches.Add(prefab);
            }
            return;
        }

        GameObject single = NodePrefab(node);
        if (single == null) return;
        GameObject spawned = SpawnedInstance(node);
        if (spawned == clone)
            instanceMatch = single;
        if (StripCloneSuffix(single.name) != prefabName) return;
        if (!matches.Contains(single)) matches.Add(single);
    }

    static GameObject NodePrefab(BaseNode node)
    {
        TextNode text = node as TextNode;
        if (text != null) return text.textUIPrefab;
        VariableTextNode variableText = node as VariableTextNode;
        if (variableText != null) return variableText.textUIPrefab;
        SpawnPrefabNode spawn = node as SpawnPrefabNode;
        if (spawn != null) return spawn.prefab;
        return null;
    }

    static GameObject SpawnedInstance(BaseNode node)
    {
        if (node == null) return null;
        FieldInfo field = node.GetType().GetField("currentUIInstance", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null) return null;
        return field.GetValue(node) as GameObject;
    }

    static GameObject PickByHierarchy(IList<GameObject> prefabs, Transform clone)
    {
        GameObject match = null;
        for (int i = 0; i < prefabs.Count; i++)
        {
            GameObject prefab = prefabs[i];
            if (prefab == null || !SameHierarchy(prefab.transform, clone)) continue;
            if (match != null && match != prefab) return null;
            match = prefab;
        }

        return match;
    }

    static bool SameHierarchy(Transform prefab, Transform instance)
    {
        if (prefab.childCount != instance.childCount) return false;
        for (int i = 0; i < prefab.childCount; i++)
        {
            Transform prefabChild = prefab.GetChild(i);
            Transform instanceChild = instance.GetChild(i);
            if (prefabChild.name != StripCloneSuffix(instanceChild.name)) return false;
            if (!SameHierarchy(prefabChild, instanceChild)) return false;
        }

        return true;
    }

    static GameObject[] FindPrefabsNamed(string prefabName)
    {
        GameObject[] cached;
        if (prefabNameCache.TryGetValue(prefabName, out cached)) return cached;

        List<GameObject> found = new List<GameObject>();
        string[] guids = AssetDatabase.FindAssets("t:Prefab " + prefabName);
        for (int i = 0; i < guids.Length; i++)
        {
            string path = AssetDatabase.GUIDToAssetPath(guids[i]);
            if (!string.Equals(Path.GetFileNameWithoutExtension(path), prefabName, StringComparison.Ordinal))
                continue;
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab != null) found.Add(prefab);
        }

        cached = found.ToArray();
        prefabNameCache[prefabName] = cached;
        return cached;
    }

    static string StripCloneSuffix(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        const string suffix = "(Clone)";
        while (name.EndsWith(suffix, StringComparison.Ordinal))
            name = name.Substring(0, name.Length - suffix.Length).TrimEnd();
        return name;
    }

    static bool IsSavedSceneObject(UnityEngine.Object target)
    {
        if (target == null) return false;
        GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(target);
        // 2 はシーンに保存されているオブジェクト。実行中に作られたものは対象にしない。
        return id.identifierType == 2 && id.targetObjectId != 0;
    }

    static string JoinLines(List<string> lines)
    {
        return string.Join("\n", lines.ToArray());
    }

    static Image ButtonImage(Button button)
    {
        if (button == null) return null;
        Image graphic = button.targetGraphic as Image;
        if (graphic != null) return graphic;
        return button.GetComponent<Image>();
    }

    static int[] IndexPath(Transform root, Transform node)
    {
        List<int> indices = new List<int>();
        Transform current = node;
        while (current != null && current != root)
        {
            indices.Add(current.GetSiblingIndex());
            current = current.parent;
        }

        if (current != root) return null;
        indices.Reverse();
        return indices.ToArray();
    }

    static string[] NamePath(Transform root, Transform node)
    {
        List<string> names = new List<string>();
        Transform current = node;
        while (current != null && current != root)
        {
            names.Add(current.name);
            current = current.parent;
        }

        if (current != root) return null;
        names.Reverse();
        return names.ToArray();
    }

    static Transform FindSample(Transform root, RectSample sample)
    {
        if (sample.indexPath != null && sample.indexPath.Length == 0)
            return root;

        Transform byIndex = FindByIndex(root, sample.indexPath);
        if (byIndex != null && byIndex.name == sample.name)
            return byIndex;
        return FindByNamePath(root, sample.namePath);
    }

    static Transform FindByIndex(Transform root, int[] path)
    {
        if (root == null || path == null) return null;
        Transform current = root;
        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] < 0 || path[i] >= current.childCount) return null;
            current = current.GetChild(path[i]);
        }

        return current;
    }

    static Transform FindByNamePath(Transform root, string[] names)
    {
        if (root == null || names == null) return null;
        Transform current = root;
        for (int i = 0; i < names.Length; i++)
        {
            Transform next = null;
            int matches = 0;
            for (int c = 0; c < current.childCount; c++)
            {
                Transform child = current.GetChild(c);
                if (child.name != names[i]) continue;
                next = child;
                matches++;
            }

            if (matches != 1) return null;
            current = next;
        }

        return current;
    }

    static string HierarchyPath(GameObject gameObject)
    {
        List<string> names = new List<string>();
        Transform current = gameObject.transform;
        while (current != null)
        {
            names.Add(current.name);
            current = current.parent;
        }

        names.Reverse();
        return string.Join("/", names.ToArray());
    }

    static GameObject FindByHierarchyPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string[] names = path.Split('/');
        if (names.Length == 0) return null;

        for (int s = 0; s < SceneManager.sceneCount; s++)
        {
            Scene scene = SceneManager.GetSceneAt(s);
            if (!scene.isLoaded) continue;
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i].name != names[0]) continue;
                Transform current = roots[i].transform;
                bool match = true;
                for (int n = 1; n < names.Length; n++)
                {
                    Transform next = null;
                    for (int c = 0; c < current.childCount; c++)
                    {
                        Transform child = current.GetChild(c);
                        if (child.name != names[n]) continue;
                        next = child;
                        break;
                    }

                    if (next == null)
                    {
                        match = false;
                        break;
                    }

                    current = next;
                }

                if (match) return current.gameObject;
            }
        }

        return null;
    }

    void SetStatus(string message, MessageType type)
    {
        status = message;
        statusType = type;
        Repaint();
    }

    static Sprite whiteSprite;

    static Sprite WhiteSprite()
    {
        if (whiteSprite != null) return whiteSprite;
        Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        texture.name = "UiAdjustDebugWhite";
        texture.hideFlags = HideFlags.HideAndDontSave;
        texture.SetPixel(0, 0, Color.white);
        texture.Apply();
        whiteSprite = Sprite.Create(texture, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 100f);
        whiteSprite.name = "UiAdjustDebugWhite";
        whiteSprite.hideFlags = HideFlags.HideAndDontSave;
        return whiteSprite;
    }
}

/// <summary>
/// 再生を止めたあと、書き戻したプレファブ実体のシーン上の上書きを外す。
/// </summary>
[InitializeOnLoad]
public static class UiAdjustDebugSceneRevert
{
    const string PendingKey = "Dlair.UiAdjustDebug.PendingRevert";

    [Serializable]
    public class PendingRect
    {
        public string id;
        public string name;
    }

    [Serializable]
    class PendingRectList
    {
        public PendingRect[] items;
    }

    static UiAdjustDebugSceneRevert()
    {
        EditorApplication.playModeStateChanged += OnPlayMode;
    }

    static void OnPlayMode(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.EnteredEditMode)
            TryRevert();
    }

    public static void Remember(List<PendingRect> added)
    {
        if (added == null || added.Count == 0) return;
        PendingRectList current = Load();
        List<PendingRect> merged = new List<PendingRect>();
        if (current.items != null)
        {
            for (int i = 0; i < current.items.Length; i++)
            {
                if (current.items[i] != null)
                    merged.Add(current.items[i]);
            }
        }

        for (int i = 0; i < added.Count; i++)
        {
            if (added[i] == null || string.IsNullOrEmpty(added[i].id)) continue;
            bool exists = false;
            for (int j = 0; j < merged.Count; j++)
            {
                if (merged[j].id == added[i].id)
                {
                    exists = true;
                    break;
                }
            }

            if (!exists) merged.Add(added[i]);
        }

        current.items = merged.ToArray();
        SessionState.SetString(PendingKey, JsonUtility.ToJson(current));
    }

    static void TryRevert()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        PendingRectList pending = Load();
        if (pending.items == null || pending.items.Length == 0) return;
        SessionState.EraseString(PendingKey);

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("UI調整のシーン上書きを外す");
        bool reverted = false;

        for (int i = 0; i < pending.items.Length; i++)
        {
            PendingRect item = pending.items[i];
            if (item == null || string.IsNullOrEmpty(item.id)) continue;
            if (!GlobalObjectId.TryParse(item.id, out GlobalObjectId id)) continue;
            UnityEngine.Object found = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id);
            GameObject root = found as GameObject;
            if (root == null)
            {
                Component component = found as Component;
                if (component != null) root = component.gameObject;
            }

            if (root == null)
            {
                Debug.LogWarning("UI調整デバッグ: シーン上の " + item.name + " を見つけられませんでした。プレファブは更新済みです。");
                continue;
            }

            GameObject instanceRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(root);
            if (instanceRoot == null) instanceRoot = root;
            if (!PrefabUtility.IsPartOfPrefabInstance(instanceRoot)) continue;
            if (!PrefabUtility.HasPrefabInstanceAnyOverrides(instanceRoot, false)) continue;
            PrefabUtility.RevertPrefabInstance(instanceRoot, InteractionMode.UserAction);
            EditorSceneManager.MarkSceneDirty(instanceRoot.scene);
            reverted = true;
        }

        if (reverted)
            Undo.CollapseUndoOperations(group);
    }

    static PendingRectList Load()
    {
        string json = SessionState.GetString(PendingKey, "");
        if (string.IsNullOrEmpty(json)) return new PendingRectList();
        PendingRectList list = JsonUtility.FromJson<PendingRectList>(json);
        return list ?? new PendingRectList();
    }
}
