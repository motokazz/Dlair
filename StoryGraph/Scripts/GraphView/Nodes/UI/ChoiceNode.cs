using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Choice の 1 つの UI。プレハブ、親、選択肢を持つ。
/// </summary>
[Serializable]
public class ChoiceUiEntry
{
    public int uiId = 1;

    [Tooltip("オンのとき、出力名は選択肢名のまま。オフのとき UI番号:選択肢名")]
    public bool legacyPorts;

    public GameObject prefab;

    [Tooltip("選ぶと、この変数のプレハブを出します。未選択ならこの UI のプレハブです。")]
    public string prefabVariable = "";

    [Tooltip("-1: Canvas直下 / 0: UI Parent / 1以降: UIParent1...")]
    public int parentSlot;

    public List<string> choices = new List<string> { "Choice 1" };
}

/// <summary>
/// 説明は ChoiceNode.Summary。
/// </summary>
public class ChoiceNode : BaseNode, ISerializationCallbackReceiver
{
    public const string Summary =
        "1 つ以上の UI を同時に表示し、UI ごとに選択肢へ分岐します。\n" +
        "各 UI はプレハブ、親、選択肢を持ちます。親は Canvas 直下、UI Parent、UIParent1 以降から選びます。未設定の親は Canvas 直下です。\n" +
        "取得したボタンのうち、その UI の選択肢と同じ名前だけを分岐にします。\n" +
        "もともと 1 つの UI だった Choice の出力名は、選択肢名のままです。あとから足した UI の出力名は UI番号:選択肢名 です。\n" +
        "取得したボタンに付いているコンポーネントと、プレハブに設定したクリックは残します。\n" +
        "取得していないボタンは Choice では扱いません。プレハブに設定したクリックのまま動きます。\n" +
        "選択後に UI を消すがオンのときは、どれかを選ぶと、このノードが出した UI をまとめて消してからその出力へ進みます。\n" +
        "タイトル右のボタンでノード全体、設定ボタンで項目だけ、折りたたみと展開ができます。\n" +
        "Prefab 変数を選ぶと、その変数のプレハブを出します。未選択なら、その UI のプレハブです。変数を選んでいるときは、値が空でも UI のプレハブには戻しません。\n" +
        "出力ポートと選択肢名は、プレハブを変えても変わりません。差し替えプレハブは、選択肢と同じ名前のボタンか、BranchPanelUI の choiceKey を持ちます。";

    [HideInInspector]
    public GameObject branchUIPrefab;

    [HideInInspector]
    public List<string> choices = new List<string> { "Choice 1", "Choice 2" };

    public List<ChoiceUiEntry> uis = new List<ChoiceUiEntry>();

    [Header("オプション")]
    public bool autoDestroyUI = true;

    [HideInInspector]
    public bool parentToUiParent = true;

    [HideInInspector]
    public int parentSlot;

    [SerializeField, HideInInspector]
    private bool parentSlotReady;

    [Tooltip("オンでノード全体を展開、オフで折りたたみ。")]
    public bool nodeExpanded = true;

    [Tooltip("オンで設定項目を展開、オフで折りたたみ。")]
    public bool settingsExpanded = true;

    [SerializeField]
    private int layoutVersion = 1;

    [SerializeField]
    private int uiListVersion;

    [SerializeField]
    private int nextUiId = 2;

    [NonSerialized]
    private List<GameObject> currentUIInstances = new List<GameObject>();

    [NonSerialized]
    private List<GameObject> currentUIPrefabs = new List<GameObject>();

    /// <summary>
    /// グラフ上の説明文。Summary と同じです。
    /// </summary>
    public string GetHelpText()
    {
        return Summary;
    }

    /// <summary>
    /// ノードタイトル用の選択肢。
    /// </summary>
    public string GetDisplayTitle()
    {
        MigrateLegacyIfNeeded();
        if (uis == null || uis.Count == 0) return "Choice";

        List<string> parts = new List<string>();
        for (int i = 0; i < uis.Count; i++)
        {
            ChoiceUiEntry entry = uis[i];
            if (entry?.choices == null) continue;
            for (int c = 0; c < entry.choices.Count; c++)
            {
                if (string.IsNullOrWhiteSpace(entry.choices[c])) continue;
                parts.Add(PortName(entry, entry.choices[c].Trim()));
            }
        }

        return parts.Count == 0 ? "Choice" : "Choice  " + string.Join(" / ", parts);
    }

    /// <summary>
    /// 出力ポート名。legacyPorts の UI は選択肢名のまま、それ以外は UI番号:選択肢名。
    /// </summary>
    public static string PortName(ChoiceUiEntry entry, string choice)
    {
        if (entry != null && entry.legacyPorts)
            return choice ?? "";
        int id = entry != null ? entry.uiId : 0;
        return "UI" + id + ":" + (choice ?? "");
    }

    /// <summary>
    /// 新しい UI 行用の番号。消した番号は再利用しません。
    /// </summary>
    public int AllocateUiId()
    {
        MigrateLegacyIfNeeded();
        int id = nextUiId < 1 ? 1 : nextUiId;
        nextUiId = id + 1;
        return id;
    }

    /// <summary>
    /// 古い 1 UI の Choice を、ポート名を変えない 1 件目へ移します。
    /// </summary>
    public void MigrateLegacyIfNeeded()
    {
        if (uiListVersion >= 1)
        {
            RepairDetachedLegacy();
            EnsureEntries();
            return;
        }

        ChoiceUiEntry entry = new ChoiceUiEntry
        {
            uiId = 1,
            legacyPorts = true,
            prefab = branchUIPrefab,
            parentSlot = parentSlotReady ? parentSlot : (parentToUiParent ? 0 : -1),
            choices = new List<string>()
        };
        if (choices != null)
        {
            for (int i = 0; i < choices.Count; i++)
                entry.choices.Add(choices[i]);
        }
        if (entry.choices.Count == 0)
            entry.choices.Add("Choice 1");

        uis = new List<ChoiceUiEntry> { entry };
        nextUiId = 2;
        uiListVersion = 1;
    }

    /// <summary>
    /// 読み込み前に空の UI が保存された Choice を、残っているプレハブと選択肢から戻します。
    /// </summary>
    private void RepairDetachedLegacy()
    {
        if (branchUIPrefab == null || uis == null || choices == null || choices.Count == 0) return;

        int slot = parentSlotReady ? parentSlot : (parentToUiParent ? 0 : -1);
        for (int i = 0; i < uis.Count; i++)
        {
            ChoiceUiEntry entry = uis[i];
            if (entry == null || !entry.legacyPorts || entry.prefab != null) continue;
            if (!IsPlaceholderChoices(entry.choices)) continue;

            entry.prefab = branchUIPrefab;
            entry.parentSlot = slot;
            entry.choices = new List<string>(choices);
        }
    }

    private static bool IsPlaceholderChoices(List<string> list)
    {
        return list != null
            && list.Count == 2
            && list[0] == "Choice 1"
            && list[1] == "Choice 2";
    }

    /// <summary>
    /// 欠けている番号と選択肢リストを補います。
    /// </summary>
    public void EnsureEntries()
    {
        if (uis == null) uis = new List<ChoiceUiEntry>();

        int maxId = 0;
        for (int i = 0; i < uis.Count; i++)
        {
            if (uis[i] == null) uis[i] = new ChoiceUiEntry();
            if (uis[i].choices == null) uis[i].choices = new List<string> { "Choice 1" };
            if (uis[i].uiId > maxId) maxId = uis[i].uiId;
        }

        if (nextUiId <= maxId) nextUiId = maxId + 1;
        if (nextUiId < 1) nextUiId = 1;

        HashSet<int> used = new HashSet<int>();
        for (int i = 0; i < uis.Count; i++)
        {
            ChoiceUiEntry entry = uis[i];
            if (entry.uiId >= 1 && used.Add(entry.uiId)) continue;

            entry.uiId = nextUiId;
            nextUiId++;
            used.Add(entry.uiId);
        }
    }

    /// <summary>
    /// 出すプレハブ。Prefab 変数を選んでいるときはその値。未選択ならこの UI のプレハブ。
    /// 変数を選んでいるときは、値が空でも UI のプレハブには戻さない。
    /// </summary>
    public GameObject ResolvePrefab(ChoiceUiEntry entry)
    {
        if (entry == null) return null;
        if (!string.IsNullOrWhiteSpace(entry.prefabVariable))
            return GameManager.GetPrefab(entry.prefabVariable.Trim());
        return entry.prefab;
    }

    /// <summary>
    /// 生成した UI が、このノードのどのプレハブからか。
    /// </summary>
    public bool TryGetSpawnedPrefab(GameObject instance, out GameObject prefab)
    {
        prefab = null;
        if (instance == null || currentUIInstances == null || currentUIPrefabs == null) return false;
        for (int i = 0; i < currentUIInstances.Count; i++)
        {
            if (currentUIInstances[i] != instance) continue;
            if (i < currentUIPrefabs.Count) prefab = currentUIPrefabs[i];
            return true;
        }

        return false;
    }

    public override void Execute(StoryPlayer player)
    {
        if (currentUIInstances == null) currentUIInstances = new List<GameObject>();
        if (currentUIPrefabs == null) currentUIPrefabs = new List<GameObject>();
        currentUIInstances.Clear();
        currentUIPrefabs.Clear();

        MigrateLegacyIfNeeded();
        if (player == null || uis.Count == 0)
        {
            Debug.LogError("【Choice Node】UIが設定されていません！");
            return;
        }

        int spawned = 0;
        for (int i = 0; i < uis.Count; i++)
        {
            ChoiceUiEntry entry = uis[i];
            if (entry == null)
            {
                Debug.LogError("【Choice Node】UIが設定されていません！");
                continue;
            }

            GameObject prefab = ResolvePrefab(entry);
            if (prefab == null)
            {
                Debug.LogError($"【Choice Node】UI{entry.uiId} のプレハブが設定されていません！");
                continue;
            }

            Transform parent = player.GetUIParentSlot(entry.parentSlot);
            if (parent == null)
            {
                Debug.LogError($"【Choice Node】UI{entry.uiId} を表示するための親 / Canvas がシーン内に見つかりません！");
                continue;
            }

            GameObject instance = player.SpawnPrefab(prefab, parent);
            if (instance == null) continue;

            instance.SetActive(true);
            currentUIInstances.Add(instance);
            currentUIPrefabs.Add(prefab);
            BindAcquiredButtons(instance, entry, player);
            spawned++;
            Debug.Log($"【Choice Node】UI{entry.uiId} を表示します: {prefab.name}");
        }

        if (spawned == 0)
            Debug.LogError("【Choice Node】表示できたUIがありません。");
    }

    private void BindAcquiredButtons(GameObject rootUI, ChoiceUiEntry entry, StoryPlayer player)
    {
        Button[] buttons = rootUI.GetComponentsInChildren<Button>(true);
        if (buttons.Length == 0)
        {
            Debug.LogWarning($"【Choice Node】UI{entry.uiId} のプレハブ内にButtonコンポーネントが見つかりません。");
            return;
        }

        HashSet<Button> bound = new HashSet<Button>();
        BranchPanelUI panelUI = rootUI.GetComponent<BranchPanelUI>();
        if (panelUI != null && panelUI.namedButtons != null)
        {
            for (int i = 0; i < panelUI.namedButtons.Count; i++)
            {
                BranchPanelUI.NamedButton item = panelUI.namedButtons[i];
                if (item.button == null || bound.Contains(item.button)) continue;

                string key = FindAcquiredChoice(entry, item.choiceKey);
                if (key == null) continue;

                BindChoiceButton(item.button, entry, key, player);
                bound.Add(item.button);
            }
        }

        for (int i = 0; i < buttons.Length; i++)
        {
            Button btn = buttons[i];
            if (bound.Contains(btn)) continue;

            string key = FindAcquiredChoice(entry, WithoutCloneSuffix(btn.gameObject.name));
            if (key == null) continue;

            BindChoiceButton(btn, entry, key, player);
        }
    }

    private static string FindAcquiredChoice(ChoiceUiEntry entry, string key)
    {
        if (string.IsNullOrWhiteSpace(key) || entry == null || entry.choices == null) return null;

        string trimmed = key.Trim();
        for (int i = 0; i < entry.choices.Count; i++)
        {
            string choice = entry.choices[i];
            if (string.IsNullOrWhiteSpace(choice)) continue;
            if (string.Equals(choice.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                return choice;
        }

        return null;
    }

    private static string WithoutCloneSuffix(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;

        const string suffix = "(Clone)";
        while (name.EndsWith(suffix, StringComparison.Ordinal))
        {
            name = name.Substring(0, name.Length - suffix.Length).TrimEnd();
        }

        return name;
    }

    private void BindChoiceButton(Button button, ChoiceUiEntry entry, string choiceKey, StoryPlayer player)
    {
        string portName = PortName(entry, choiceKey);
        button.onClick.AddListener(() => OnChoiceSelected(player, portName));
    }

    private void OnChoiceSelected(StoryPlayer player, string portName)
    {
        Debug.Log($"【Choice Node】選択肢がクリックされました: '{portName}'");

        if (autoDestroyUI && currentUIInstances != null)
        {
            for (int i = 0; i < currentUIInstances.Count; i++)
            {
                GameObject instance = currentUIInstances[i];
                if (instance == null) continue;
                player.UnregisterSpawned(instance);
                UnityEngine.Object.Destroy(instance);
            }

            currentUIInstances.Clear();
            if (currentUIPrefabs != null) currentUIPrefabs.Clear();
        }

        player.ContinueTo(this, portName);
    }

    public void OnBeforeSerialize()
    {
    }

    public void OnAfterDeserialize()
    {
        if (layoutVersion < 1)
        {
            nodeExpanded = true;
            settingsExpanded = true;
            layoutVersion = 1;
        }

        MigrateLegacyIfNeeded();
    }
}
