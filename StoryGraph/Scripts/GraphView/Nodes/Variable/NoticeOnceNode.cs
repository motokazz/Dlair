using UnityEngine;

/// <summary>
/// 成立済みの Bool を、このノードを通過したときだけ一度通知する。
/// フラグを立てた瞬間には進まない。演出は Show の先につなぐ。
/// </summary>
public class NoticeOnceNode : BaseNode
{
    public const string Summary =
        "見るフラグが On で、まだ通知していないときだけ Show へ進み、通知済みにします。Off のときと、すでに通知済みのときは Skip へ進みます。フラグが立った瞬間には動きません。キャラクターセレクトに戻ったところなど、出したい場所に置きます。演出はこのノードでは作らず、Show の先にサブグラフや再生ノードをつなぎます。通知済みは起動し直しても残ります。進行データのクリアか、セーブデータの全消去まで、同じフラグは二度と Show へ進みません。";

    public string variableName = "";

    public override void Execute(StoryPlayer player)
    {
        if (string.IsNullOrEmpty(variableName))
        {
            Debug.LogWarning("【Notice Once】見るフラグが未選択です。Skip へ進みます。");
            player.ContinueTo(this, "Skip");
            return;
        }

        bool flagOn = GameManager.GetBool(variableName);
        bool alreadyShown = NoticeOnceLog.IsShown(variableName);

        if (flagOn && !alreadyShown)
        {
            NoticeOnceLog.MarkShown(variableName);
            Debug.Log($"【Notice Once】{variableName} を初めて通知します。Show へ進みます。");
            player.ContinueTo(this, "Show");
            return;
        }

        Debug.Log($"【Notice Once】{variableName} は通知しません。flag={(flagOn ? "On" : "Off")} shown={(alreadyShown ? "On" : "Off")} → Skip");
        player.ContinueTo(this, "Skip");
    }

    public string GetDisplayTitle()
    {
        return string.IsNullOrEmpty(variableName) ? "ONCE" : variableName;
    }
}
