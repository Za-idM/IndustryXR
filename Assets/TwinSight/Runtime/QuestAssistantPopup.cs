using UnityEngine;
using UnityEngine.UI;

namespace TwinSight
{
    public sealed class QuestAssistantPopup : MonoBehaviour
    {
        public Vector3 headLocalPosition = new Vector3(-.38f, .20f, 1.05f);
        public Vector3 headLocalEuler = Vector3.zero;
        public float worldScale = .00125f;

        Camera xrCamera;
        QuestVoiceInput voiceInput;
        RectTransform assistantPanel;
        RectTransform popupRoot;

        public bool IsVisible => assistantPanel && assistantPanel.gameObject.activeSelf;
        public RectTransform PopupCanvasRoot => popupRoot;
        public RectTransform AssistantPanelRect => assistantPanel;

        public void Initialize(Camera camera, Canvas trainingCanvas, QuestVoiceInput voice)
        {
            xrCamera = camera;
            voiceInput = voice;
            if (!xrCamera || !trainingCanvas || assistantPanel) return;

            var assistant = voiceInput ? voiceInput.assistant : FindObjectOfType<GroqAssistantController>();
            if (assistant && assistant.safetyGate && assistant.safetyGate.assistantPanel)
                assistantPanel = assistant.safetyGate.assistantPanel;
            if (!assistantPanel)
            {
                foreach (var candidate in trainingCanvas.GetComponentsInChildren<RectTransform>(true))
                    if (candidate.name == "AI Assistant") { assistantPanel = candidate; break; }
            }
            if (!assistantPanel) return;

            var popup = new GameObject("AI Assistant Popup Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            popupRoot = popup.GetComponent<RectTransform>();
            popupRoot.SetParent(xrCamera.transform, false);
            popupRoot.sizeDelta = new Vector2(540f, 400f);
            popupRoot.pivot = new Vector2(.5f, .5f);
            popupRoot.localPosition = headLocalPosition;
            popupRoot.localEulerAngles = headLocalEuler;
            popupRoot.localScale = Vector3.one * worldScale;

            var popupCanvas = popup.GetComponent<Canvas>();
            popupCanvas.renderMode = RenderMode.WorldSpace;
            popupCanvas.worldCamera = xrCamera;
            popupCanvas.sortingOrder = 200;

            assistantPanel.SetParent(popupRoot, false);
            assistantPanel.anchorMin = assistantPanel.anchorMax = new Vector2(.5f, .5f);
            assistantPanel.pivot = new Vector2(.5f, .5f);
            assistantPanel.anchoredPosition = Vector2.zero;
            assistantPanel.sizeDelta = new Vector2(520f, 380f);
            if (assistant && assistant.safetyGate)
                assistant.safetyGate.BindPanel(assistantPanel, popupRoot, true);
            ArrangeContent();
            assistantPanel.gameObject.SetActive(false);
        }

        void ArrangeContent()
        {
            var assistant = voiceInput ? voiceInput.assistant : null;
            if (!assistant) return;
            Place(assistant.statusText, new Vector2(20f, -18f), new Vector2(480f, 28f));
            Place(assistant.transcriptText, new Vector2(20f, -62f), new Vector2(480f, 72f));
            Place(assistant.responseText, new Vector2(20f, -142f), new Vector2(480f, 190f));
            if (assistant.responseText)
            {
                assistant.responseText.horizontalOverflow = HorizontalWrapMode.Wrap;
                assistant.responseText.verticalOverflow = VerticalWrapMode.Overflow;
            }
            if (assistant.desktopTestInput) assistant.desktopTestInput.gameObject.SetActive(false);
            Transform ask = assistantPanel.Find("Ask");
            if (ask) ask.gameObject.SetActive(false);
            // Keep VR-accessible preset bar visible so headset users can ask,
            // revise, open the static guide, and retry even without voice STT.
            if (assistant.safetyGate) assistant.safetyGate.ApplyPopupLayout();
            else
            {
                Transform presetBar = assistantPanel.Find("Preset Bar");
                if (presetBar)
                {
                    var rt = presetBar as RectTransform;
                    if (rt)
                    {
                        rt.anchoredPosition = new Vector2(20f, -342f);
                        rt.sizeDelta = new Vector2(480f, 28f);
                    }
                    presetBar.gameObject.SetActive(true);
                }
            }
        }

        static void Place(Text text, Vector2 position, Vector2 size)
        {
            if (!text) return;
            var rect = text.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        public void HandleXButton()
        {
            var assistant = voiceInput ? voiceInput.assistant : null;
            bool voiceAllowed = assistant == null || assistant.TranscribeAvailable;
            if (!IsVisible)
            {
                // Open silently first so VR users can operate presets without immediately recording!
                if (assistantPanel) assistantPanel.gameObject.SetActive(true);
                if (assistant)
                {
                    assistant.SetStatus(voiceAllowed
                        ? "ASK AGNES · POINT + TRIGGER a button, or press X again to speak"
                        : "ASK AGNES · POINT + TRIGGER a preset (voice STT disabled)");
                }
                return;
            }
            if (voiceAllowed && voiceInput) voiceInput.ToggleRecording();
            else if (assistant) assistant.SetStatus("AI · VOICE DISABLED — point + trigger a VR preset");
        }

        public void ShowPreview() { if (assistantPanel) assistantPanel.gameObject.SetActive(true); }

        public void Hide()
        {
            if (voiceInput) voiceInput.CancelRecording();
            var assistant = voiceInput ? voiceInput.assistant : null;
            if (assistant) assistant.InvalidatePendingOnHide();
            if (assistantPanel) assistantPanel.gameObject.SetActive(false);
        }
    }
}
