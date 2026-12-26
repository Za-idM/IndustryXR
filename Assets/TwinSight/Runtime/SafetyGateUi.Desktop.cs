using UnityEngine;
using UnityEngine.UI;

namespace TwinSight
{
    public sealed partial class SafetyGateUi
    {
        DesktopExperience desktop;
        DesktopDiagnosticOverlay diagnostics;
        bool focusQuestion;
        public void FocusQuestion()
        {
            if (DesktopMode) focusQuestion = true;
            else assistant.desktopTestInput.ActivateInputField();
        }
        Vector2 answerScroll;
        int paintedFrame = -1;
        GUIStyle caption, answer, heading, input, key;
        public bool DesktopTyping { get; private set; }

        bool DesktopMode => desktop && !boundVrLayout && !UnityEngine.XR.XRSettings.enabled;
        bool Expanded => boundPanel && boundPanel.gameObject.activeSelf;
        float PanelWidth => Mathf.Min(478, Screen.width * .375f);
        public float DesktopPanelWidth => DesktopMode && Expanded ? PanelWidth : 0;
        bool ShowInspector => desktop && desktop.HasSelection && Screen.height >= 600;
        Rect PanelArea => new Rect(Screen.width - PanelWidth - 10, 10, PanelWidth,
            Expanded ? Mathf.Min(610, Screen.height - 20) : 44);
        Rect StatusArea => new Rect(10, 10, Mathf.Min(306, Screen.width * .28f), 108);
        Rect footerArea;
        Rect InspectorArea => new Rect(10, 128, StatusArea.width, 226);

        public bool CapturesPointer(Vector2 screenPoint)
        {
            screenPoint.y = Screen.height - screenPoint.y;
            return DesktopMode && (open || trainingArea.Contains(screenPoint) || PanelArea.Contains(screenPoint) || StatusArea.Contains(screenPoint)
                || (diagnostics && diagnostics.visible && screenPoint.x > Screen.width - 560 && screenPoint.y < 520)
                || footerArea.Contains(screenPoint) || (ShowInspector && InspectorArea.Contains(screenPoint)));
        }

        void SetupDesktop()
        {
            desktop = FindAnyObjectByType<DesktopExperience>();
            diagnostics = FindAnyObjectByType<DesktopDiagnosticOverlay>();
            if (!DesktopMode || !rootCanvas) return;
            // The same Text and Button components still own the data and actions.
            // Only one renderer and one input route should be active.
            var raycaster = rootCanvas.GetComponent<GraphicRaycaster>();
            if (raycaster) raycaster.enabled = false;
            rootCanvas.enabled = false;
            if (assistant && assistant.desktopTestInput) assistant.desktopTestInput.enabled = false;
        }

        static void Fill(Rect area, Color color)
        {
            var saved = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = saved;
        }

        static readonly Color Ink = new Color(.035f, .075f, .115f, .97f);
        static readonly Color Mint = new Color(.38f, .95f, .79f);
        static readonly Color Sky = new Color(.65f, .84f, .98f);

        void Label(Rect rect, string value, GUIStyle style, Color color)
        {
            style.normal.textColor = color;
            GUI.Label(rect, value ?? "", style);
        }

        bool Press(Rect rect, string label, bool primary = false)
        {
            var saved = GUI.backgroundColor;
            GUI.backgroundColor = primary ? new Color(.1f, .82f, .67f) : new Color(.31f, .53f, .72f);
            bool clicked = GUI.Button(rect, label, key);
            GUI.backgroundColor = saved;
            return clicked;
        }

        void Actions(Rect row, params Button[] buttons)
        {
            float width = (row.width + 3) / buttons.Length;
            foreach (var button in buttons)
            {
                bool enabledBefore = GUI.enabled;
                GUI.enabled = enabledBefore && button && button.IsInteractable();
                if (button && Press(new Rect(row.x, row.y, width - 3, row.height),
                    button.GetComponentInChildren<Text>(true).text, button == showMeBtn))
                    button.onClick.Invoke();
                GUI.enabled = enabledBefore;
                row.x += width;
            }
        }

        void OnGUI()
        {
            if (!desktop && boundPanel && !boundVrLayout && !UnityEngine.XR.XRSettings.enabled) SetupDesktop();
            if (!DesktopMode || !assistant || !boundPanel) return;
            if (diagnostics && diagnostics.visible && !open)
            {
                DesktopTyping = false;
                return;
            }
            if (caption == null)
            {
                caption = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true, fontSize = 13, clipping = TextClipping.Clip };
                answer = new GUIStyle(caption) { fontSize = 16 };
                heading = new GUIStyle(caption) { fontSize = 17, fontStyle = FontStyle.Bold };
                input = new GUIStyle(GUI.skin.textField) { fontSize = 15, alignment = TextAnchor.MiddleLeft };
                key = new GUIStyle(GUI.skin.button) { fontSize = 12, fontStyle = FontStyle.Bold };
            }
            GUI.depth = open ? -20 : 10;
            var status = StatusArea;
            Fill(status, Ink);
            Label(new Rect(18, 16, 38, 21), "View", caption, Sky);
            float tabWidth = (status.width - 52) / 3;
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && !open;
            if (Press(new Rect(54, 14, tabWidth - 2, 24), "Overview")) desktop.ResetView();
            if (Press(new Rect(54 + tabWidth, 14, tabWidth - 2, 24), "Controls")) desktop.ViewPanel(false);
            if (Press(new Rect(54 + 2 * tabWidth, 14, tabWidth - 2, 24), "Faults")) desktop.ViewPanel(true);
            GUI.enabled = wasEnabled;
            var faults = machine.faults;
            bool startBlocked = !BlindExercise && faults && faults.BlocksStart && machine.MainPowerOn && machine.IsZeroSpeed;
            Label(new Rect(20, 39, status.width - 20, 24), startBlocked ? "START BLOCKED" : desktop.stateText.text,
                heading, startBlocked ? new Color(1f, .8f, .38f) : Mint);
            string speeds = machine.HasValidRpmReading
                ? $"Motor {machine.CurrentRpm:F1} RPM    Rollers {machine.DrivenRpm:F1} RPM"
                : "Motor and roller readings unavailable";
            Label(new Rect(20, 63, status.width - 20, 22), speeds, caption, Color.white);
            string process = $"Grip {machine.GripSetting01:P0}   Target {machine.RequestedRpm:F0} RPM";
            if (!BlindExercise && faults && faults.ActiveFault != MachineFaultController.FaultScenario.None)
            {
                process = faults.SheetJammed ? "Fault 2 · Jam engaged" :
                    faults.ActiveFault == MachineFaultController.FaultScenario.Fault2 ? "Fault 2 armed" :
                    $"Fault {(int)faults.ActiveFault} active";
            }
            Label(new Rect(20, 86, status.width - 20, 22), process + "    Sheets " + machine.FinishedSheetCount, caption, Sky);
            if (ShowInspector)
            {
                Fill(InspectorArea, Ink);
                Label(new Rect(20, 136, status.width - 20, 48), desktop.partTitle.text, heading, Sky);
                Label(new Rect(20, 184, status.width - 20, 88), desktop.partDescription.text, caption, Color.white);
                Label(new Rect(20, 274, status.width - 20, 76), desktop.partStatus.text, caption, Mint);
            }
            string hint = string.IsNullOrEmpty(desktop.interactionText.text) ? desktop.actionText.text : desktop.interactionText.text;
            float hintWidth = Mathf.Min(440, Screen.width * .32f);
            float hintHeight = caption.CalcHeight(new GUIContent(hint), hintWidth - 20) + 12;
            footerArea = new Rect(10, Screen.height - hintHeight - 10, hintWidth, hintHeight);
            Fill(footerArea, Ink);
            Label(new Rect(20, footerArea.y + 6, hintWidth - 20, hintHeight - 12), hint, caption, Sky);

            if (open)
            {
                DesktopTyping = false;
                GUI.FocusControl(null);
                Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0, 0, 0, .68f));
                GUI.BeginGroup(new Rect(Screen.width / 2f - 250, Screen.height / 2f - 162, 500, 324));
                Fill(new Rect(0, 0, 500, 324), Ink);
                Label(new Rect(16, 12, 468, 30), "SIMULATION   /   REVIEW PROPOSAL", heading, Sky);
                Label(new Rect(16, 48, 468, 132), proposalText.text, answer, Color.white);
                if (violationText.gameObject.activeSelf) Label(new Rect(16, 180, 468, 44), violationText.text, caption, Color.yellow);
                if (feedbackText.gameObject.activeSelf) Label(new Rect(16, 224, 468, 42), feedbackText.text, caption, Mint);
                Actions(new Rect(16, 272, 468, 38), approveButton, rejectButton);
                GUI.EndGroup();
                return;
            }

            if (machine && machine.training) DrawTraining(machine.training);
            var panel = PanelArea;
            if (Event.current.type == EventType.MouseDown && !panel.Contains(Event.current.mousePosition))
                GUI.FocusControl(null);
            Fill(panel, Ink);
            GUI.BeginGroup(panel);
            float w = panel.width - 24, h = panel.height;
            Label(new Rect(12, 7, w - 88, 28), "Ask Agnes", heading, Mint);
            if (Press(new Rect(w - 68, 6, 80, 29), Expanded ? "Close" : "Open"))
            {
                if (Expanded)
                {
                    FindAnyObjectByType<QuestVoiceInput>()?.CancelRecording();
                    assistant.InvalidatePendingOnHide();
                }
                GUI.FocusControl(null);
                boundPanel.gameObject.SetActive(!Expanded);
            }
            if (Expanded) DrawConversation(w, h);
            DesktopTyping = Expanded && GUI.GetNameOfFocusedControl() == "AgnesQuestion";
            GUI.EndGroup();
        }

        void DrawConversation(float w, float h)
        {
            bool compact = h < 500;
            answer.fontSize = compact ? 14 : 17;
            key.fontSize = w < 410 ? 11 : 12;
            Label(new Rect(12, 37, w, 37), assistant.statusText.text, caption, Sky);
            float bottom = h - 86;
            if (instructorOpen || cardOpen)
            {
                string source = instructorOpen ? instructorBadgeText.text : cardSourceText.text;
                string cue = instructorOpen ? instructorCueText.text : cardTitleText.text;
                Label(new Rect(12, 75, w, 21), source, caption, Mint);
                Label(new Rect(12, 96, w, 22), "SIMULATION   /   " + cue, caption, new Color(1, .82f, .4f));
                string question = instructorOpen ? instructorTopicText.text : activeCardQuestion;
                string body = instructorOpen ? instructorBodyText.text : cardSummaryText.text;
                string evidence = instructorOpen ? instructorEvidenceText.text : cardEvidenceText.text;
                if (cardOpen && whyExpanded) body += "\n" + cardWhyText.text;
                var viewport = new Rect(12, 121, w, bottom - 160);
                float tw = w - 20;
                float qh = caption.CalcHeight(new GUIContent(question), tw);
                float bh = answer.CalcHeight(new GUIContent(body), tw);
                float eh = caption.CalcHeight(new GUIContent(evidence), tw);
                answerScroll = GUI.BeginScrollView(viewport, answerScroll, new Rect(0, 0, tw, qh + bh + eh + 16));
                Label(new Rect(0, 0, tw, qh), question, caption, Sky);
                Label(new Rect(0, qh + 6, tw, bh), body, answer, Color.white);
                Label(new Rect(0, qh + bh + 12, tw, eh), evidence, caption, Sky);
                GUI.EndScrollView();
                if (Event.current.type == EventType.Repaint && instructorOpen && !string.IsNullOrWhiteSpace(body)
                    && viewport.height > qh + 20 && answerScroll.y < qh + bh)
                    paintedFrame = Time.frameCount;
                var row = new Rect(12, bottom - 34, w, 30);
                if (instructorOpen) Actions(row, whyBtn, changedBtn, showMeBtn, checkBtn, newTopicBtn, guideBtn);
                else Actions(row, cardRoot.GetComponentsInChildren<Button>());
            }
            else
            {
                Label(new Rect(12, 83, w, 70), assistant.transcriptText.text, answer, Color.white);
                Label(new Rect(12, 155, w, bottom - 155), assistant.responseText.text, answer, Sky);
            }

            var field = assistant.desktopTestInput;
            var ev = Event.current;
            bool enter = GUI.GetNameOfFocusedControl() == "AgnesQuestion" && ev.type == EventType.KeyDown &&
                (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter);
            if (enter) ev.Use();
            GUI.SetNextControlName("AgnesQuestion");
            string draft = GUI.TextField(new Rect(12, bottom, w - 68, 36), field.text, 500, input);
            if (draft != field.text) field.text = draft;
            if (focusQuestion)
            {
                GUI.FocusControl("AgnesQuestion");
                focusQuestion = false;
            }
            if (Press(new Rect(w - 52, bottom, 64, 36), "Ask", true) || enter)
            {
                GUI.FocusControl(null);
                assistant.SubmitDesktopTest();
            }
            var presets = boundPanel.Find("Preset Bar");
            if (presets) Actions(new Rect(12, h - 43, w, 32), presets.GetComponentsInChildren<Button>());
        }
    }
}
