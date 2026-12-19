using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Video;

/// <summary>
/// Play 終了時だけ、残っている音声を止める。
/// Direct の動画音声と Audio Random Container は Stop だけでは残るため、破棄前に出力を外す。
/// </summary>
[InitializeOnLoad]
public static class StopAudioOnExitPlayMode
{
    private const string SilencedKey = "StopAudioOnExitPlayMode.Silenced";

    static StopAudioOnExitPlayMode()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;

        EditorApplication.update -= ApplySceneViewAudioToggle;
        EditorApplication.update += ApplySceneViewAudioToggle;

        if (!SessionState.GetBool(SilencedKey, false))
        {
            SessionState.SetBool(SilencedKey, true);
            EditorApplication.delayCall += SilenceOrphanedAudio;
        }
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingEditMode)
        {
            AudioListener.pause = false;
            return;
        }

        if (state == PlayModeStateChange.ExitingPlayMode)
        {
            ReleasePlayModeAudio(detach: true);
            EditorApplication.update -= ReleaseWhileExiting;
            EditorApplication.update += ReleaseWhileExiting;
            return;
        }

        if (state == PlayModeStateChange.EnteredEditMode)
        {
            EditorApplication.update -= ReleaseWhileExiting;
            EditorApplication.delayCall += SilenceOrphanedAudio;
        }
    }

    private static void ReleaseWhileExiting()
    {
        if (EditorApplication.isPlaying)
        {
            ReleasePlayModeAudio(detach: true);
            return;
        }

        EditorApplication.update -= ReleaseWhileExiting;
    }

    private static void SilenceOrphanedAudio()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            return;

        StopPreviewClips();
        ReleasePlayModeAudio(detach: false);
        AudioSettings.Reset(AudioSettings.GetConfiguration());
        ReleasePlayModeAudio(detach: false);
        ApplySceneViewAudioToggle();
    }

    static bool sceneAudioWasOn;
    static bool silencedWhileSceneAudioOff;

    /// <summary>
    /// シーンビューの音声トグルを切っても、Audio Random Container は Stop だけでは鳴り続ける。
    /// オフのあいだはリスナーを止め、再生中のソースも止める。プレイ中は触らない。
    /// </summary>
    private static void ApplySceneViewAudioToggle()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            if (AudioListener.pause)
                AudioListener.pause = false;
            sceneAudioWasOn = false;
            silencedWhileSceneAudioOff = false;
            return;
        }

        if (SceneView.sceneViews == null || SceneView.sceneViews.Count == 0)
            return;

        bool preview = false;
        foreach (SceneView view in SceneView.sceneViews)
        {
            if (view != null && view.audioPlay)
            {
                preview = true;
                break;
            }
        }

        if (preview)
        {
            AudioListener.pause = false;
            sceneAudioWasOn = true;
            silencedWhileSceneAudioOff = false;
            return;
        }

        if (sceneAudioWasOn || !silencedWhileSceneAudioOff)
        {
            StopSceneAudio();
            AudioSettings.Reset(AudioSettings.GetConfiguration());
            StopSceneAudio();
            silencedWhileSceneAudioOff = true;
        }

        sceneAudioWasOn = false;
        AudioListener.pause = true;
    }

    private static void StopSceneAudio()
    {
        AudioSource[] sources = Resources.FindObjectsOfTypeAll<AudioSource>();
        for (int i = 0; i < sources.Length; i++)
        {
            AudioSource source = sources[i];
            if (!IsLiveSceneObject(source))
                continue;

            source.Stop();
        }

        VideoPlayer[] players = Resources.FindObjectsOfTypeAll<VideoPlayer>();
        for (int i = 0; i < players.Length; i++)
        {
            VideoPlayer player = players[i];
            if (!IsLiveSceneObject(player))
                continue;

            player.Stop();
        }
    }

    private static void ReleasePlayModeAudio(bool detach)
    {
        if (detach)
            AudioListener.pause = true;

        AudioSource[] sources = Resources.FindObjectsOfTypeAll<AudioSource>();
        for (int i = 0; i < sources.Length; i++)
        {
            AudioSource source = sources[i];
            if (!IsLiveSceneObject(source))
                continue;

            source.Stop();
            if (detach && source.resource != null)
            {
                source.resource = null;
                source.Stop();
            }
        }

        VideoPlayer[] players = Resources.FindObjectsOfTypeAll<VideoPlayer>();
        for (int i = 0; i < players.Length; i++)
        {
            VideoPlayer player = players[i];
            if (!IsLiveSceneObject(player))
                continue;

            if (detach)
                DetachVideoAudio(player);

            player.Stop();
        }
    }

    private static void DetachVideoAudio(VideoPlayer player)
    {
        ushort tracks = player.controlledAudioTrackCount;
        if (tracks < 1)
            tracks = 1;

        for (ushort track = 0; track < tracks; track++)
        {
            player.EnableAudioTrack(track, false);
            player.SetDirectAudioMute(track, true);
            player.SetDirectAudioVolume(track, 0f);
        }

        player.audioOutputMode = VideoAudioOutputMode.None;
        player.clip = null;
    }

    private static bool IsLiveSceneObject(Component component)
    {
        return component != null
            && !EditorUtility.IsPersistent(component)
            && component.gameObject.scene.IsValid();
    }

    private static void StopPreviewClips()
    {
        System.Type audioUtil = System.Type.GetType("UnityEditor.AudioUtil, UnityEditor");
        if (audioUtil == null)
            return;

        MethodInfo[] methods = audioUtil.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        for (int i = 0; i < methods.Length; i++)
        {
            if (methods[i].Name != "StopAllPreviewClips" || methods[i].GetParameters().Length != 0)
                continue;

            methods[i].Invoke(null, null);
            return;
        }
    }
}
