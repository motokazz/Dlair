using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// 終了ボタンに付ける。押したあと確認ダイアログを出し、了承されたときだけ終了する。
/// 説明は ExitGameButton.Summary。
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("UI/Exit Game Button")]
public class ExitGameButton : MonoBehaviour
{
    public const string Summary =
        "終了ボタンの OnClick から ShowConfirm を呼ぶと、割り当てた確認ダイアログを出します。\n" +
        "終了ボタンのクリックには自動では登録しません。Button の OnClick に ShowConfirm を指定します。\n" +
        "確認ダイアログにプレハブを割り当てたときは、終了ボタンと同じ Canvas の下へ生成して出します。シーン上のオブジェクトなら、その表示を切り替えます。\n" +
        "ダイアログの ButtonYes は終了、ButtonNo と ButtonClose はダイアログを閉じます。\n" +
        "ダイアログが開いているあいだは、そのボタンの左クリック以外の入力を止めます。右クリック、中クリック、ホイール、キー、ダイアログの外のクリックは届きません。\n" +
        "閉じるときに子のパネルが無効になっても、次に出すときは開いたときの表示へ戻します。\n" +
        "開始時に隠すのは、シーン上に置いたダイアログだけです。プレハブ資産の表示は変えません。\n" +
        "エディタの再生中は再生を止めます。ビルドしたゲームではアプリケーションを終了します。";

    [Tooltip("終了ボタンを押したときに出す確認ダイアログ。プレハブでも、シーン上のオブジェクトでも指定できる")]
    [SerializeField] private GameObject confirmDialog;

    [Tooltip("オンなら、シーン上に置いた確認ダイアログを開始時に隠す")]
    [SerializeField] private bool hideDialogOnStart = true;

    static readonly List<ExitGameButton> blockingDialogs = new List<ExitGameButton>();
    static readonly List<RaycastResult> blockingHits = new List<RaycastResult>();
    static PointerEventData blockingPointer;
    static Button blockingPress;

    GameObject dialogInstance;
    bool dialogButtonsBound;
    bool blockingInput;
    GameObject[] activeAtOpen;

    /// <summary>
    /// Summary と同じ説明を返します。
    /// </summary>
    public string GetHelpText()
    {
        return Summary;
    }

    void Awake()
    {
        if (!hideDialogOnStart || !IsInScene(confirmDialog))
            return;

        confirmDialog.SetActive(false);
    }

    /// <summary>
    /// 確認ダイアログを出す。Button の OnClick から呼ぶ。終了はしない。
    /// </summary>
    public void ShowConfirm()
    {
        if (confirmDialog == null)
        {
            Debug.LogError("【Exit Game】確認ダイアログが未設定です。");
            return;
        }

        GameObject dialog = EnsureDialog();
        if (dialog == null)
            return;

        dialog.SetActive(true);
        RestoreOpenState();
        dialog.transform.SetAsLastSibling();
        SetBlockingInput(true);
    }

    /// <summary>
    /// 確認ダイアログを隠す。終了しない。
    /// </summary>
    public void HideConfirm()
    {
        GameObject dialog = ShownDialog;
        if (dialog != null)
            dialog.SetActive(false);
        SetBlockingInput(false);
    }

    void OnDisable()
    {
        SetBlockingInput(false);
    }

    /// <summary>
    /// アプリケーションを終了する。確認ダイアログの了承ボタンから呼ぶ。
    /// </summary>
    public void Quit()
    {
        Debug.Log("【Exit Game】アプリケーションを終了します。");
#if UNITY_EDITOR
        EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    GameObject ShownDialog
    {
        get
        {
            if (dialogInstance != null)
                return dialogInstance;
            if (IsInScene(confirmDialog))
                return confirmDialog;
            return null;
        }
    }

    /// <summary>
    /// シーン上のダイアログを使う。プレハブ資産なら、同じ Canvas の下へ一度だけ生成する。
    /// </summary>
    GameObject EnsureDialog()
    {
        if (confirmDialog == null)
            return null;

        if (IsInScene(confirmDialog))
        {
            BindDialogButtons(confirmDialog);
            RememberOpenState(confirmDialog);
            return confirmDialog;
        }

        if (dialogInstance != null)
            return dialogInstance;

        Transform parent = FindCanvasParent();
        if (parent == null)
        {
            Debug.LogError("【Exit Game】確認ダイアログを出す Canvas が見つかりません。");
            return null;
        }

        dialogInstance = Instantiate(confirmDialog, parent, false);
        dialogInstance.name = confirmDialog.name;
        BindDialogButtons(dialogInstance);
        RememberOpenState(dialogInstance);
        return dialogInstance;
    }

    /// <summary>
    /// 最初に開いたときの有効状態を覚える。閉じるボタンが子だけを無効にしても、次に出せるようにする。
    /// </summary>
    void RememberOpenState(GameObject dialog)
    {
        if (activeAtOpen != null || dialog == null)
            return;

        Transform[] parts = dialog.GetComponentsInChildren<Transform>(true);
        int count = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].gameObject.activeSelf)
                count++;
        }

        activeAtOpen = new GameObject[count];
        int index = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            GameObject part = parts[i].gameObject;
            if (!part.activeSelf)
                continue;

            activeAtOpen[index] = part;
            index++;
        }
    }

    void RestoreOpenState()
    {
        if (activeAtOpen == null)
            return;

        for (int i = 0; i < activeAtOpen.Length; i++)
        {
            GameObject part = activeAtOpen[i];
            if (part != null)
                part.SetActive(true);
        }
    }

    /// <summary>
    /// 了承は終了、取消と閉じるはダイアログを隠す。プレハブからはシーン上のこのコンポーネントを指せない。
    /// </summary>
    void BindDialogButtons(GameObject dialog)
    {
        if (dialogButtonsBound || dialog == null)
            return;

        dialogButtonsBound = true;
        Button[] buttons = dialog.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            Button button = buttons[i];
            string buttonName = button.gameObject.name;
            if (buttonName == "ButtonYes")
                button.onClick.AddListener(Quit);
            else if (buttonName == "ButtonNo" || buttonName == "ButtonClose")
                button.onClick.AddListener(HideConfirm);
        }
    }

    Transform FindCanvasParent()
    {
        Canvas canvas = GetComponentInParent<Canvas>();
        if (canvas == null)
        {
#if UNITY_2023_1_OR_NEWER
            canvas = FindFirstObjectByType<Canvas>();
#else
            canvas = FindObjectOfType<Canvas>();
#endif
        }

        return canvas != null ? canvas.transform : null;
    }

    static bool IsInScene(GameObject target)
    {
        return target != null && target.scene.IsValid() && target.scene.isLoaded;
    }

    /// <summary>
    /// 開いているあいだ、ダイアログのボタン以外へ入力を届かせない。
    /// </summary>
    void SetBlockingInput(bool block)
    {
        if (blockingInput == block)
            return;

        blockingInput = block;
        if (block)
        {
            bool first = blockingDialogs.Count == 0;
            blockingDialogs.Add(this);
            if (!first)
                return;

            InputSystem.onEvent += OnBlockInput;
            ReleaseHeldMouse();
            return;
        }

        blockingDialogs.Remove(this);
        if (blockingPress != null && !IsDialogButton(blockingPress))
            blockingPress = null;

        if (blockingDialogs.Count > 0)
            return;

        InputSystem.onEvent -= OnBlockInput;
        blockingPress = null;
    }

    static void OnBlockInput(InputEventPtr eventPtr, InputDevice device)
    {
        if (device is not Mouse mouse)
        {
            if (eventPtr.IsA<StateEvent>() || eventPtr.IsA<DeltaStateEvent>())
                eventPtr.handled = true;
            return;
        }

        if (!eventPtr.IsA<StateEvent>() && !eventPtr.IsA<DeltaStateEvent>())
            return;

        Vector2 position = mouse.position.ReadValue();
        if (mouse.position.ReadValueFromEvent(eventPtr, out Vector2 eventPosition))
            position = eventPosition;

        Button click = null;
        if (mouse.leftButton.ReadValueFromEvent(eventPtr, out float left))
        {
            bool down = left >= 0.5f;
            if (down)
            {
                if (blockingPress == null)
                    blockingPress = DialogButtonAt(position);
            }
            else if (blockingPress != null)
            {
                Button pressed = blockingPress;
                blockingPress = null;
                if (pressed == DialogButtonAt(position))
                    click = pressed;
            }

            mouse.leftButton.WriteValueIntoEvent(0f, eventPtr);
        }

        mouse.rightButton.WriteValueIntoEvent(0f, eventPtr);
        mouse.middleButton.WriteValueIntoEvent(0f, eventPtr);
        mouse.forwardButton.WriteValueIntoEvent(0f, eventPtr);
        mouse.backButton.WriteValueIntoEvent(0f, eventPtr);
        mouse.scroll.WriteValueIntoEvent(Vector2.zero, eventPtr);

        if (click != null)
            ClickDialogButton(click);
    }

    static void ReleaseHeldMouse()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null)
            return;

        InputSystem.QueueStateEvent(mouse, new MouseState
        {
            position = mouse.position.ReadValue()
        });
    }

    static Button DialogButtonAt(Vector2 screenPosition)
    {
        EventSystem eventSystem = EventSystem.current;
        if (eventSystem == null)
            return null;

        if (blockingPointer == null)
            blockingPointer = new PointerEventData(eventSystem);

        blockingPointer.position = screenPosition;
        blockingHits.Clear();
        eventSystem.RaycastAll(blockingPointer, blockingHits);
        if (blockingHits.Count == 0)
            return null;

        Button button = blockingHits[0].gameObject.GetComponentInParent<Button>();
        if (!IsDialogButton(button))
            return null;

        return button;
    }

    static bool IsDialogButton(Button button)
    {
        if (button == null || !button.IsInteractable())
            return false;

        Transform buttonTransform = button.transform;
        for (int i = 0; i < blockingDialogs.Count; i++)
        {
            GameObject dialog = blockingDialogs[i].ShownDialog;
            if (dialog == null)
                continue;

            Transform dialogTransform = dialog.transform;
            if (buttonTransform == dialogTransform || buttonTransform.IsChildOf(dialogTransform))
                return true;
        }

        return false;
    }

    static void ClickDialogButton(Button button)
    {
        EventSystem eventSystem = EventSystem.current;
        if (eventSystem == null || !IsDialogButton(button))
            return;

        PointerEventData pointer = new PointerEventData(eventSystem)
        {
            button = PointerEventData.InputButton.Left
        };
        ExecuteEvents.Execute(button.gameObject, pointer, ExecuteEvents.pointerClickHandler);
    }
}

#if UNITY_EDITOR
/// <summary>
/// ExitGameButton のインスペクタ。説明を出す。
/// </summary>
[CanEditMultipleObjects]
[CustomEditor(typeof(ExitGameButton))]
public class ExitGameButtonEditor : Editor
{
    public override void OnInspectorGUI()
    {
        EditorGUILayout.HelpBox(ExitGameButton.Summary, MessageType.Info);
        DrawDefaultInspector();
    }
}
#endif
