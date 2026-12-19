using System.Collections;
using UnityEngine;

/// <summary>
/// 指定した秒数が経過するまで Next に進まないフローノード。
/// 待ち時間は Sec の数値か、他の変数の値。変数は Int / Float / Bool を数値として読む。
/// 経過時間は毎フレーム Time.deltaTime を積算して測る。フレームレートや PC の処理速度には依存せず、
/// Time.timeScale が 0 のときは待機も止まる。
/// </summary>
public class WaitNode : BaseNode
{
    [Tooltip("Next に進むまでの待ち時間（秒）。Time.deltaTime の積算で計測する。")]
    public float sec = 1f;

    [Tooltip("オンのとき、待ち時間は参照変数の値（秒）を使う。")]
    public bool useVariableOperand;

    [Tooltip("待ち時間（秒）に使う変数。Int / Float / Bool を数値として読む。")]
    public string operandVariableName = "";

    [System.NonSerialized]
    private Coroutine routine;

    [System.NonSerialized]
    private int runId;

    /// <summary>
    /// 待ち時間だけ待ってから Next へ進む。0 以下なら待たずに Next へ進む。
    /// 他の変数値を使うときは、実行した瞬間の値を秒として読む。
    /// </summary>
    public override void Execute(StoryPlayer player)
    {
        if (player == null) return;

        StopWait(player);

        float duration = ResolveDuration();
        if (duration <= 0f)
        {
            player.ContinueTo(this, "Next");
            return;
        }

        int id = ++runId;
        routine = player.StartCoroutine(WaitThenContinue(player, duration, id));
    }

    /// <summary>
    /// 進行中の待機を打ち切る。Goto などでこのノードを離れたあと、古い待機が Next を発火しないようにする。
    /// </summary>
    public void StopWait(StoryPlayer player)
    {
        runId++;
        if (routine == null) return;

        if (player != null)
        {
            player.StopCoroutine(routine);
        }

        routine = null;
    }

    private IEnumerator WaitThenContinue(StoryPlayer player, float duration, int id)
    {
        float elapsed = 0f;
        while (elapsed < duration)
        {
            if (!IsCurrentRun(player, id))
            {
                yield break;
            }

            elapsed += Time.deltaTime;
            if (elapsed >= duration)
            {
                break;
            }

            yield return null;
        }

        if (routine != null && id == runId)
        {
            routine = null;
        }

        if (!IsCurrentRun(player, id))
        {
            yield break;
        }

        player.ContinueTo(this, "Next");
    }

    private bool IsCurrentRun(StoryPlayer player, int id)
    {
        return id == runId && player != null && player.CurrentNode == this;
    }

    /// <summary>
    /// グラフ上のタイトルに出す待ち時間。変数参照中はその変数名。
    /// </summary>
    public string GetDisplayTitle()
    {
        if (useVariableOperand && !string.IsNullOrEmpty(operandVariableName))
        {
            return operandVariableName;
        }

        return Mathf.Max(0f, sec).ToString("0.###") + "s";
    }

    /// <summary>
    /// 実行時点の待ち時間（秒）。0 未満は 0。変数が無いときは 0。
    /// 変数参照がオフ、または変数名が空のときは Sec。
    /// </summary>
    private float ResolveDuration()
    {
        if (!useVariableOperand || string.IsNullOrEmpty(operandVariableName))
        {
            return Mathf.Max(0f, sec);
        }

        float value = GameManager.TryGetNumeric(operandVariableName, out float number) ? number : 0f;
        return Mathf.Max(0f, value);
    }
}
