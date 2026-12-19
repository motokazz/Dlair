using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Text ノードの本文へ埋め込む既存変数。tokenId が本文の {番号} に対応する。
/// </summary>
[Serializable]
public class TextEmbedVariable
{
    public int tokenId;
    public string variableName = "";
}

/// <summary>
/// 本文を UI に出す。タイプライタ、フェード、クリック送りのあと Next へ進む。
/// 本文中の {番号} は、指定した既存変数の実行時点の値に置き換える。
/// </summary>
public class TextNode : BaseNode
{
    public const string EmbedSummary =
        "本文の {0} のような番号を、実行した瞬間の変数値に置き換えます。番号は変数を追加したときに決まり、消しても他の番号は変わりません。変数は既存のものから選び、名前の直接入力はしません。変数が無い本文は、これまでどおりそのまま出します。";

    [Header("表示するUIプレハブ")]
    public GameObject textUIPrefab;

    [Header("本文")]
    [TextArea(3, 8)]
    public string message = "";

    [Header("埋め込み変数")]
    [Tooltip("本文の {番号} に、実行した瞬間の値を入れます")]
    public List<TextEmbedVariable> textVariables = new List<TextEmbedVariable>();

    [Header("見た目")]
    public Color fontColor = Color.white;
    public float fadeInDuration = 0f;
    public float fadeOutDuration = 0f;

    [Header("オプション")]
    [Tooltip("オン: 全文表示後のクリックから Next までの待ちを開始 / オフ: Typewriter 終了後に待ちを開始")]
    public bool waitUntilComplete = true;

    [Tooltip("Next に進むのと同時にUIを破棄します")]
    public bool autoDestroyUI = true;

    [Tooltip("Next に進むまでの時間（秒）。フェードアウトはこの時点から逆算して始まります")]
    public float destroyDelay = 0f;

    [Tooltip("入力中のクリックで全文を出して打ちを飛ばす。進むのは全文表示後のクリック")]
    public bool clickToSkip = true;

    [Tooltip("オン: StoryPlayer の UI Parent 配下 / オフ: Canvas 直下。Parent 未指定時はどちらも Canvas 直下")]
    public bool parentToUiParent = true;

    [NonSerialized]
    private GameObject currentUIInstance;

    [NonSerialized]
    private bool hasAdvanced;

    [NonSerialized]
    private StoryPlayer currentPlayer;

    [NonSerialized]
    private Coroutine lifetimeRoutine;

    [NonSerialized]
    private Coroutine fadeInRoutine;

    [NonSerialized]
    private Coroutine continueRoutine;

    public override void Execute(StoryPlayer player)
    {
        StopLifetime(player);
        hasAdvanced = false;
        currentPlayer = player;
        currentUIInstance = null;

        Debug.Log($"【Text Node】テキストを表示します: {(textUIPrefab != null ? textUIPrefab.name : "None")}");

        if (textUIPrefab == null)
        {
            Debug.LogError("【Text Node】UIプレハブが設定されていません！");
            Advance(player);
            return;
        }

        Transform parent = player.GetUIParent(parentToUiParent);
        if (parent == null)
        {
            Debug.LogError("【Text Node】UIを表示するための親 / Canvas がシーン内に見つかりません！");
            Advance(player);
            return;
        }

        currentUIInstance = player.SpawnPrefab(textUIPrefab, parent);
        ApplyFontColor(currentUIInstance);
        CanvasGroup canvasGroup = GetOrAddCanvasGroup(currentUIInstance);
        canvasGroup.alpha = fadeInDuration > 0f ? 0f : 1f;
        canvasGroup.interactable = true;
        canvasGroup.blocksRaycasts = true;
        currentUIInstance.SetActive(true);

        if (fadeInDuration > 0f)
        {
            fadeInRoutine = player.StartCoroutine(FadeCanvas(currentUIInstance, 0f, 1f, fadeInDuration));
        }

        string shownMessage = ResolveMessage();
        TypewriterEffect typewriter = currentUIInstance.GetComponentInChildren<TypewriterEffect>(true);
        if (typewriter != null)
        {
            if (waitUntilComplete)
            {
                BindClick(currentUIInstance, typewriter, player);
                BindClick(typewriter.gameObject, typewriter, player);
                typewriter.Play(shownMessage);
            }
            else
            {
                typewriter.Play(shownMessage, () => FinishDisplay(player));
            }
            return;
        }

        TMP_Text tmp = currentUIInstance.GetComponentInChildren<TMP_Text>(true);
        if (tmp != null)
        {
            tmp.text = shownMessage;
            Debug.LogWarning("【Text Node】TypewriterEffect がないため、本文を一気に表示します。");
        }
        else
        {
            Debug.LogWarning("【Text Node】プレハブ内に TypewriterEffect / TextMeshPro が見つかりません。");
        }

        if (waitUntilComplete)
        {
            BindClick(currentUIInstance, null, player);
        }
        else
        {
            continueRoutine = player.StartCoroutine(FinishAfterShow(player));
        }
    }

    /// <summary>
    /// 次に追加する埋め込み変数の番号。既存の番号は再利用しない。
    /// </summary>
    public int AllocateTokenId()
    {
        int max = -1;
        if (textVariables != null)
        {
            for (int i = 0; i < textVariables.Count; i++)
            {
                TextEmbedVariable slot = textVariables[i];
                if (slot != null && slot.tokenId > max)
                {
                    max = slot.tokenId;
                }
            }
        }

        return max + 1;
    }

    /// <summary>
    /// 本文の {番号} を、実行時点の変数値に置き換えた文字列。変数指定が無ければ本文をそのまま返す。
    /// </summary>
    public string ResolveMessage()
    {
        string text = message ?? "";
        if (textVariables == null || textVariables.Count == 0) return text;
        if (text.IndexOf('{') < 0) return text;

        Dictionary<int, string> names = new Dictionary<int, string>();
        for (int i = 0; i < textVariables.Count; i++)
        {
            TextEmbedVariable slot = textVariables[i];
            if (slot == null || names.ContainsKey(slot.tokenId)) continue;
            names.Add(slot.tokenId, slot.variableName);
        }

        StringBuilder builder = new StringBuilder(text.Length);
        HashSet<int> warned = null;
        int index = 0;
        while (index < text.Length)
        {
            int open = text.IndexOf('{', index);
            if (open < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }

            builder.Append(text, index, open - index);
            int close = text.IndexOf('}', open + 1);
            if (close < 0)
            {
                builder.Append(text, open, text.Length - open);
                break;
            }

            string inside = text.Substring(open + 1, close - open - 1);
            if (int.TryParse(inside, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                && inside == id.ToString(CultureInfo.InvariantCulture)
                && names.TryGetValue(id, out string key))
            {
                if (!TryReadEmbedValue(key, out string value))
                {
                    if (warned == null) warned = new HashSet<int>();
                    if (warned.Add(id))
                    {
                        Debug.LogWarning($"【Text Node】変数 '{key}' が見つかりません。");
                    }

                    value = "";
                }

                builder.Append(value);
                index = close + 1;
                continue;
            }

            builder.Append('{');
            index = open + 1;
        }

        return builder.ToString();
    }

    private static bool TryReadEmbedValue(string key, out string value)
    {
        value = "";
        if (string.IsNullOrWhiteSpace(key)) return true;
        if (!GameManager.TryGetDisplayText(key.Trim(), out string shown)) return false;
        value = shown ?? "";
        return true;
    }

    public string GetDisplayTitle()
    {
        if (string.IsNullOrWhiteSpace(message)) return "Text";

        string oneLine = message.Replace("\r\n", " ").Replace('\n', ' ').Trim();
        return oneLine.Length > 18 ? oneLine.Substring(0, 18) + "…" : oneLine;
    }

    private IEnumerator FinishAfterShow(StoryPlayer player)
    {
        yield return null;
        continueRoutine = null;
        FinishDisplay(player);
    }

    private void FinishDisplay(StoryPlayer player)
    {
        if (hasAdvanced) return;
        hasAdvanced = true;
        lifetimeRoutine = player.StartCoroutine(DestroyThenContinue(player));
    }

    private void Advance(StoryPlayer player)
    {
        FinishDisplay(player);
    }

    private IEnumerator DestroyThenContinue(StoryPlayer player)
    {
        GameObject instance = currentUIInstance;
        float nextAt = Mathf.Max(0f, destroyDelay);
        float fadeOut = autoDestroyUI ? Mathf.Max(0f, fadeOutDuration) : 0f;
        float fadeStart = Mathf.Max(0f, nextAt - fadeOut);

        float remaining = nextAt - fadeStart;

        if (fadeStart > 0f)
        {
            yield return new WaitForSeconds(fadeStart);
        }

        if (autoDestroyUI && instance != null && fadeOut > 0f && remaining > 0f)
        {
            if (fadeInRoutine != null && player != null)
            {
                player.StopCoroutine(fadeInRoutine);
                fadeInRoutine = null;
            }

            yield return FadeCanvas(instance, GetCanvasAlpha(instance), 0f, remaining);
        }
        else if (remaining > 0f)
        {
            yield return new WaitForSeconds(remaining);
        }

        if (autoDestroyUI)
        {
            DestroyInstance(player, instance);
        }

        player.ContinueTo(this, "Next");
        lifetimeRoutine = null;
    }

    private void DestroyInstance(StoryPlayer player, GameObject instance)
    {
        if (fadeInRoutine != null && player != null)
        {
            player.StopCoroutine(fadeInRoutine);
            fadeInRoutine = null;
        }

        if (instance == null) return;

        if (currentUIInstance == instance)
        {
            currentUIInstance = null;
        }

        player.UnregisterSpawned(instance);
        UnityEngine.Object.Destroy(instance);
    }

    /// <summary>
    /// 表示待ちを打ち切る。Goto で UI を捨てたあと、古い処理が Next を発火しないようにする。
    /// </summary>
    public void StopPresentation(StoryPlayer player)
    {
        StopLifetime(player);
    }

    private void StopLifetime(StoryPlayer player)
    {
        if (lifetimeRoutine != null && currentPlayer != null)
        {
            currentPlayer.StopCoroutine(lifetimeRoutine);
        }
        else if (lifetimeRoutine != null && player != null)
        {
            player.StopCoroutine(lifetimeRoutine);
        }

        if (fadeInRoutine != null && currentPlayer != null)
        {
            currentPlayer.StopCoroutine(fadeInRoutine);
        }
        else if (fadeInRoutine != null && player != null)
        {
            player.StopCoroutine(fadeInRoutine);
        }

        if (continueRoutine != null && currentPlayer != null)
        {
            currentPlayer.StopCoroutine(continueRoutine);
        }
        else if (continueRoutine != null && player != null)
        {
            player.StopCoroutine(continueRoutine);
        }

        lifetimeRoutine = null;
        fadeInRoutine = null;
        continueRoutine = null;
    }

    private void ApplyFontColor(GameObject root)
    {
        TMP_Text[] texts = root.GetComponentsInChildren<TMP_Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            texts[i].color = fontColor;
        }
    }

    private static CanvasGroup GetOrAddCanvasGroup(GameObject root)
    {
        CanvasGroup group = root.GetComponent<CanvasGroup>();
        if (group == null)
        {
            group = root.AddComponent<CanvasGroup>();
        }

        return group;
    }

    private static float GetCanvasAlpha(GameObject root)
    {
        if (root == null) return 1f;
        CanvasGroup group = root.GetComponent<CanvasGroup>();
        return group != null ? group.alpha : 1f;
    }

    private static IEnumerator FadeCanvas(GameObject root, float from, float to, float duration)
    {
        if (root == null) yield break;

        CanvasGroup group = GetOrAddCanvasGroup(root);
        if (duration <= 0f)
        {
            group.alpha = to;
            yield break;
        }

        group.alpha = from;
        if (to <= 0f)
        {
            group.interactable = false;
            group.blocksRaycasts = false;
        }

        float time = 0f;
        while (time < duration)
        {
            if (root == null) yield break;
            time += Time.deltaTime;
            group.alpha = Mathf.Lerp(from, to, Mathf.Clamp01(time / duration));
            yield return null;
        }

        if (root == null) yield break;
        group.alpha = to;
    }

    private void BindClick(GameObject target, TypewriterEffect typewriter, StoryPlayer player)
    {
        if (target == null) return;

        EventTrigger trigger = target.GetComponent<EventTrigger>();
        if (trigger == null)
        {
            trigger = target.AddComponent<EventTrigger>();
        }

        EventTrigger.Entry entry = new EventTrigger.Entry
        {
            eventID = EventTriggerType.PointerClick
        };
        entry.callback.AddListener(_ => OnClicked(typewriter, player));
        trigger.triggers.Add(entry);
    }

    private void OnClicked(TypewriterEffect typewriter, StoryPlayer player)
    {
        if (hasAdvanced) return;

        if (typewriter != null && typewriter.IsPlaying)
        {
            if (clickToSkip)
            {
                typewriter.Skip();
            }
            return;
        }

        Advance(player);
    }
}
