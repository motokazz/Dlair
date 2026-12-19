using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Video;

/// <summary>
/// ストーリー変数の型。Int、Bool、Float、String、VideoClip、AudioClip、見出し、Prefab。
/// Prefab は末尾に足す。既存の Heading の保存値をずらさない。
/// </summary>
public enum StoryVariableType
{
    Int,
    Bool,
    Float,
    String,
    VideoClip,
    AudioClip,
    Heading,
    Prefab
}

/// <summary>
/// 変数1件の名前、説明、型、初期値。
/// </summary>
[Serializable]
public class StoryVariableDefinition
{
    public string key = "NewVariable";
    public string description = "";
    public StoryVariableType type = StoryVariableType.Int;

    public int defaultIntValue = 0;
    public bool defaultBoolValue = false;
    public float defaultFloatValue = 0f;
    public string defaultStringValue = "";
    public VideoClip defaultVideoClip;
    public AudioClip defaultAudioClip;
    public GameObject defaultPrefab;
}

/// <summary>
/// ストーリー変数の定義一覧。実行中の値は持たず、初期値のマスターデータ。
/// </summary>
[CreateAssetMenu(fileName = "StoryVariableDatabase", menuName = "Story/Variable Database")]
public class StoryVariableDatabase : ScriptableObject
{
    public List<StoryVariableDefinition> variables = new List<StoryVariableDefinition>();

    public StoryVariableDefinition GetDefinition(string key)
    {
        return variables.Find(v => v.key == key);
    }

    public List<string> GetAllKeys()
    {
        List<string> keys = new List<string>();
        foreach (var v in variables)
        {
            if (!string.IsNullOrEmpty(v.key) && !keys.Contains(v.key))
            {
                keys.Add(v.key);
            }
        }
        return keys;
    }
}