using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.ProjectWindowCallback;
using UnityEngine;

/// <summary>
/// StoryGraph の新規作成。Start と Exit を入れた状態で作る。
/// </summary>
public static class StoryGraphAssetFactory
{
    [MenuItem("Assets/Create/Story/GraphView/New Graph")]
    private static void Create()
    {
        StoryGraphCreateAction action = ScriptableObject.CreateInstance<StoryGraphCreateAction>();
        ProjectWindowUtil.StartNameEditingIfProjectWindowExists(
            default,
            action,
            "New Story Graph.asset",
            AssetPreview.GetMiniTypeThumbnail(typeof(StoryGraph)),
            null);
    }

    internal static void PopulateNewGraph(StoryGraph graph)
    {
        if (graph == null) return;
        if (graph.nodes != null && graph.nodes.Count > 0) return;

        if (graph.nodes == null) graph.nodes = new List<BaseNode>();
        if (graph.links == null) graph.links = new List<StoryLinkData>();

        StartNode start = ScriptableObject.CreateInstance<StartNode>();
        start.guid = Guid.NewGuid().ToString();
        start.position = Vector2.zero;

        ExitNode exit = ScriptableObject.CreateInstance<ExitNode>();
        exit.guid = Guid.NewGuid().ToString();
        exit.position = new Vector2(320f, 0f);

        AssetDatabase.AddObjectToAsset(start, graph);
        AssetDatabase.AddObjectToAsset(exit, graph);
        graph.nodes.Add(start);
        graph.nodes.Add(exit);

        StoryGraphNodeNaming.TryApply(start);
        StoryGraphNodeNaming.TryApply(exit);
        EditorUtility.SetDirty(graph);
    }
}

internal class StoryGraphCreateAction : AssetCreationEndAction
{
    public override void Action(EntityId entityId, string pathName, string resourceFile)
    {
        StoryGraph graph = ScriptableObject.CreateInstance<StoryGraph>();
        AssetDatabase.CreateAsset(graph, pathName);
        StoryGraphAssetFactory.PopulateNewGraph(graph);
        AssetDatabase.SaveAssets();
        ProjectWindowUtil.ShowCreatedAsset(graph);
    }
}
