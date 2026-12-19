using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 一度通知したフラグ名。
/// </summary>
[Serializable]
public class NoticeOnceEntry
{
    public string flagName;
}

/// <summary>
/// 一度出した通知を NoticeOnce.json に残す。
/// 説明は NoticeOnceLog.Summary。
/// </summary>
public static class NoticeOnceLog
{
    public const string Summary =
        "Notice Once が Show へ進んだフラグ名を NoticeOnce.json に残します。\n" +
        "起動し直しても残ります。進行データのクリアと、セーブデータの全消去で消えます。";

    static readonly List<NoticeOnceEntry> entries = new List<NoticeOnceEntry>();
    static readonly HashSet<string> shown = new HashSet<string>();
    static bool loaded;

    public static bool IsShown(string flagName)
    {
        Load();
        if (string.IsNullOrEmpty(flagName))
            return false;

        return shown.Contains(flagName);
    }

    public static void MarkShown(string flagName)
    {
        if (!Application.isPlaying || string.IsNullOrEmpty(flagName))
            return;

        Load();
        if (!shown.Add(flagName))
            return;

        entries.Add(new NoticeOnceEntry { flagName = flagName });
        Save();
    }

    public static void Load()
    {
        if (loaded)
            return;

        loaded = true;
        entries.Clear();
        shown.Clear();

        if (!JsonSaveFile.TryRead(SaveDataPaths.NoticeOnceFile, out string json))
            return;

        NoticeOnceSaveData data = JsonUtility.FromJson<NoticeOnceSaveData>(json);
        if (data?.entries == null)
            return;

        for (int i = 0; i < data.entries.Count; i++)
        {
            NoticeOnceEntry entry = data.entries[i];
            if (entry == null || string.IsNullOrEmpty(entry.flagName))
                continue;

            if (shown.Add(entry.flagName))
                entries.Add(new NoticeOnceEntry { flagName = entry.flagName });
        }
    }

    public static void Clear()
    {
        entries.Clear();
        shown.Clear();
        loaded = true;
        JsonSaveFile.Delete(SaveDataPaths.NoticeOnceFile);
    }

    static void Save()
    {
        NoticeOnceSaveData data = new NoticeOnceSaveData { entries = entries };
        JsonSaveFile.Write(SaveDataPaths.NoticeOnceFile, JsonUtility.ToJson(data, true));
    }

    [Serializable]
    class NoticeOnceSaveData
    {
        public List<NoticeOnceEntry> entries = new List<NoticeOnceEntry>();
    }
}
