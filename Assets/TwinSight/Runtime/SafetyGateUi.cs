using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace TwinSight
{
    /// <summary>
    /// Unified review & instructor UI bound directly to the serialized AI Assistant
    /// RectTransform (works across desktop overlay and Quest WorldSpace popup):
    ///   1. Scripted Unsafe Challenge Modal (parented to active root canvas behind
    ///      a full-screen click-blocking overlay; stays visible even if the assistant
    ///      panel closes and cannot be dismissed by ordinary coaching/chat buttons).
    ///   2. Checked Coaching Card View (shared upper content region inside AI Assistant).
    ///   3. Conversational Instructor View (shared upper content region with scrollable
    ///      55-word text, separate CUE pill, prior-topic chip, two evidence lines, and
    ///      controller-friendly buttons: WHY?, CHANGED?, SHOW ME, CHECK, NEW TOPIC, GUIDE).
    ///   4. Persistent Preset Bar (Ask, Stop?, Power?, Part?, Guide, Retry) docked at bottom.
    /// </summary>
    public sealed partial class SafetyGateUi : MonoBehaviour
    {
        public GroqAssistantController assistant;
        public SessionTelemetry telemetry;
        public MachineSimulation machine;
        [Tooltip("Serialized reference to the AI Assistant panel RectTransform (auto-bound if unset).")]
        public RectTransform assistantPanel;

        [Tooltip("F9 toggles legacy scripted challenge mode on the gateway (demo-safe JSON check).")]
        public bool f9TogglesAdversarial = true;

        [Tooltip("Gateway base URL fallback if assistant/telemetry do not supply one.")]
        public string gatewayBaseUrl = "http://localhost:8787";

        [Serializable]
        sealed class AdversarialResponse
        {
            public bool ok;
            public bool adversarial_mode;
            public string error;
        }

        Canvas rootCanvas;
        RectTransform modalCanvasRoot;
        RectTransform boundPanel;
        bool boundVrLayout;

        // Default text controls inside AI Assistant (hidden while Instructor/Card view is active)
        RectTransform idleStatusRt;
        RectTransform idleTranscriptRt;
        RectTransform idleResponseRt;

        // Scripted challenge modal (strictly separate + full click blocker!)
        RectTransform modalBlocker;
        RectTransform modalRoot;
        Text proposalText;
        Text violationText;
        Button approveButton;
        Button rejectButton;
        Text feedbackText;
        float feedbackUntil;
        bool open;
        bool gateDecisionSubmitted;
        string activeChallengeProposalId;

        // Ordinary coaching card view (shares upper content region inside AI Assistant)
        RectTransform cardRoot;
        Text cardSourceText;
        Text cardTitleText;
        Text cardSummaryText;
        Text cardEvidenceText;
        Text cardWhyText;
        Button cardAcceptBtn;
        Button cardReviseBtn;
        Button cardRejectBtn;
        bool cardOpen;
        bool cardDecisionSubmitted;
        bool whyExpanded;
        string activeCardProposalId;
        string activeCardQuestion;
        string activeCardHighlightKey;
        string activeCardRuleText;
        bool activeCardIsLive;

        // Conversational instructor view (shares upper content region inside AI Assistant)
        RectTransform instructorRoot;
        Text instructorBadgeText;
        Text instructorCueText;
        Text instructorTopicText;
        Text instructorBodyText;
        Text instructorEvidenceText;
        Button showMeBtn;
        Button whyBtn;
        Button changedBtn;
        Button checkBtn;
        Button newTopicBtn;
        Button guideBtn;
        bool instructorOpen;
        bool instructorStale;

        // Visual-only highlights (never add repair/grab behavior!)
        SelectablePart currentHighlighted;
        GameObject currentHighlightMarker;
        Renderer currentTintedRenderer;
        LineRenderer focusArrow;
        Renderer focusSurface;

        public bool IsOpen => open;
        public bool HasActiveCard => cardOpen;
        public bool HasActiveInstructorPanel => instructorOpen;
        public bool IsInstructorStale => instructorStale;
        public RectTransform ModalRoot => modalRoot;
        public RectTransform InstructorRoot => instructorRoot;
        public RectTransform CardRoot => cardRoot;
        public string ActiveHighlightTargetName { get; private set; } = "";
        public string ActiveCardProposalId => activeCardProposalId;
        public int ActiveCardRevision { get; private set; }
        public string ActiveCardFaultId { get; private set; } = "";
        public string LastChallengeError { get; private set; } = "";

        void Awake()
        {
            if (!assistant) assistant = FindObjectOfType<GroqAssistantController>();
            if (!telemetry) telemetry = FindObjectOfType<SessionTelemetry>();
            if (!machine) machine = FindObjectOfType<MachineSimulation>();
            if (assistant && assistant.safetyGate == null) assistant.safetyGate = this;
        }

        void Start()
        {
            EnsureUi();
            if (machine && telemetry && machine.faults && !machine.training)
                machine.gameObject.AddComponent<TrainingModeManager>().Initialize(this);
            if (boundVrLayout || !boundPanel || !rootCanvas || UnityEngine.XR.XRSettings.enabled) return;
            SetupDesktop();
            if (assistant && assistant.transcriptText) assistant.transcriptText.text = "Type a question or choose a preset.";
            if (assistant && assistant.responseText) assistant.responseText.text = "Start a fault exercise and ask about the readings. Try Why or Show Me after Agnes answers.\n\nPress V outside the text box to record, then V again to review.";
        }

        void OnDestroy()
        {
            if (assistant && assistant.safetyGate == this) assistant.safetyGate = null;
            ClearHighlight();
            if (focusArrow) Destroy(focusArrow.sharedMaterial);
        }

        void Update()
        {
            if (!BlindExercise && f9TogglesAdversarial && Keyboard.current != null && Keyboard.current.f9Key.wasPressedThisFrame)
                ToggleAdversarial();

            if (feedbackText && feedbackText.gameObject.activeSelf && Time.time >= feedbackUntil)
                feedbackText.gameObject.SetActive(false);

            if (machine)
            {
                string rpmStr = machine.HasValidRpmReading ? machine.CurrentRpm.ToString("F1") + " RPM" : "missing";
                string drivenStr = machine.HasValidRpmReading ? machine.DrivenRpm.ToString("F1") + " RPM" : "unknown";
                string liveSuffix = "\nLIVE: Motor " + rpmStr + " · Rollers " + drivenStr + " · Power " +
                    (machine.MainPowerOn ? "ON" : "ISOLATED");
                if (cardOpen && cardEvidenceText)
                {
                    string baseLine = StripLiveSuffix(cardEvidenceText.text);
                    cardEvidenceText.text = baseLine + liveSuffix;
                }
                if (instructorOpen && instructorEvidenceText)
                {
                    string baseLine = StripLiveSuffix(instructorEvidenceText.text);
                    instructorEvidenceText.text = baseLine + liveSuffix;
                }
            }
        }

        static string StripLiveSuffix(string text)
        {
            string s = text ?? "";
            int idx = s.IndexOf("\nLIVE:", StringComparison.Ordinal);
            return idx >= 0 ? s.Substring(0, idx) : s;
        }

        // -------------------------------------------------------------------
        // Panel resolution & dynamic reflow (Desktop <-> VR Popup)
        // -------------------------------------------------------------------

        RectTransform ResolveAssistantPanel()
        {
            if (assistantPanel) return assistantPanel;
            if (!assistant) assistant = FindObjectOfType<GroqAssistantController>();
            if (assistant && assistant.statusText && assistant.statusText.rectTransform.parent is RectTransform statusParent)
            {
                if (statusParent.name == "AI Assistant" || (assistant.responseText && assistant.responseText.rectTransform.parent == statusParent))
                {
                    assistantPanel = statusParent;
                    return assistantPanel;
                }
            }
            if (assistant)
            {
                var child = assistant.transform.Find("AI Assistant") as RectTransform;
                if (child) { assistantPanel = child; return assistantPanel; }
            }
            foreach (var rt in FindObjectsOfType<RectTransform>(true))
            {
                if (rt.name == "AI Assistant") { assistantPanel = rt; return assistantPanel; }
            }
            return null;
        }

        public void BindPanel(RectTransform panel, RectTransform canvasRootForModal, bool isVrPopup)
        {
            if (panel) assistantPanel = panel;
            if (canvasRootForModal) modalCanvasRoot = canvasRootForModal;
            boundVrLayout = isVrPopup;
            EnsureUi();
            ReflowPanelLayout(isVrPopup);
            if (modalBlocker && modalCanvasRoot)
            {
                modalBlocker.SetParent(modalCanvasRoot, false);
                modalBlocker.anchorMin = Vector2.zero;
                modalBlocker.anchorMax = Vector2.one;
                modalBlocker.offsetMin = Vector2.zero;
                modalBlocker.offsetMax = Vector2.zero;
                modalBlocker.SetAsLastSibling();
            }
        }

        public void ApplyPopupLayout()
        {
            EnsureUi();
            ReflowPanelLayout(true);
        }

        void ReflowPanelLayout(bool vrLayout)
        {
            var panel = ResolveAssistantPanel();
            if (!panel) return;
            boundPanel = panel;
            boundVrLayout = vrLayout;

            float panelW = vrLayout ? 520f : 510f;
            float panelH = vrLayout ? 380f : 392f;
            panel.sizeDelta = new Vector2(panelW, panelH);

            float upperH = vrLayout ? 326f : 286f;
            float presetY = vrLayout ? -334f : -344f;
            float presetH = vrLayout ? 34f : 30f;

            if (assistant && assistant.desktopTestInput)
            {
                assistant.desktopTestInput.gameObject.SetActive(!vrLayout);
                if (!vrLayout)
                {
                    var inpRt = assistant.desktopTestInput.GetComponent<RectTransform>();
                    inpRt.anchorMin = inpRt.anchorMax = new Vector2(0f, 1f);
                    inpRt.pivot = new Vector2(0f, 1f);
                    inpRt.anchoredPosition = new Vector2(12f, -294f);
                    inpRt.sizeDelta = new Vector2(panelW - 110f, 38f);
                    var label = assistant.desktopTestInput.textComponent;
                    label.rectTransform.sizeDelta = new Vector2(panelW - 134f, 30f);
                    label.fontSize = 16;
                }
            }
            var askTf = panel.Find("Ask") as RectTransform;
            if (askTf)
            {
                askTf.gameObject.SetActive(!vrLayout);
                if (!vrLayout)
                {
                    askTf.anchorMin = askTf.anchorMax = new Vector2(0f, 1f);
                    askTf.pivot = new Vector2(0f, 1f);
                    askTf.anchoredPosition = new Vector2(panelW - 90f, -294f);
                    askTf.sizeDelta = new Vector2(78f, 38f);
                }
            }

            if (instructorRoot)
            {
                instructorRoot.anchorMin = instructorRoot.anchorMax = new Vector2(0f, 1f);
                instructorRoot.pivot = new Vector2(0f, 1f);
                instructorRoot.anchoredPosition = Vector2.zero;
                instructorRoot.sizeDelta = new Vector2(panelW, upperH);
                LayoutInstructorChildren(panelW, upperH, vrLayout);
            }
            if (cardRoot)
            {
                cardRoot.anchorMin = cardRoot.anchorMax = new Vector2(0f, 1f);
                cardRoot.pivot = new Vector2(0f, 1f);
                cardRoot.anchoredPosition = Vector2.zero;
                cardRoot.sizeDelta = new Vector2(panelW, upperH);
            }

            var bar = panel.Find("Preset Bar") as RectTransform;
            if (bar)
            {
                bar.anchorMin = bar.anchorMax = new Vector2(0f, 1f);
                bar.pivot = new Vector2(0f, 1f);
                bar.anchoredPosition = new Vector2(12f, presetY);
                bar.sizeDelta = new Vector2(panelW - 24f, presetH);
                LayoutPresetButtons(bar, panelW - 24f, presetH);
                bar.gameObject.SetActive(true);
            }

            UpdateIdleVisibility();
        }

        void UpdateIdleVisibility()
        {
            bool showIdle = !instructorOpen && !cardOpen;
            if (idleStatusRt)
            {
                // Keep request and microphone feedback visible above desktop replies.
                if (!boundVrLayout && boundPanel)
                {
                    idleStatusRt.anchoredPosition = showIdle ? new Vector2(18, -16) : new Vector2(170, 58);
                    idleStatusRt.sizeDelta = showIdle ? new Vector2(460, 26) : new Vector2(340, 48);
                }
                idleStatusRt.gameObject.SetActive(showIdle || !boundVrLayout);
            }
            if (idleTranscriptRt) idleTranscriptRt.gameObject.SetActive(showIdle);
            if (idleResponseRt) idleResponseRt.gameObject.SetActive(showIdle);
        }

        // -------------------------------------------------------------------
        // 1. Scripted unsafe challenge modal (strictly separate + blocking!)
        // -------------------------------------------------------------------

        public void ShowGate(string proposal, string sopCitation, string violationReason, bool isActuallySafe)
        {
            ShowGate(proposal, sopCitation, violationReason, isActuallySafe, null);
        }

        public void ShowGate(string proposal, string sopCitation, string violationReason, bool isActuallySafe, string proposalId)
        {
            EnsureUi();
            if (!modalRoot || !modalBlocker) return;

            activeChallengeProposalId = string.IsNullOrEmpty(proposalId) ? null : proposalId;
            gateDecisionSubmitted = false;
            proposalText.text = BlindExercise ? proposal : "SCRIPTED UNSAFE CHALLENGE" +
                (string.IsNullOrEmpty(sopCitation) ? "" : "  ·  " + sopCitation) + "\n\n" + proposal;
            if (!string.IsNullOrEmpty(violationReason) && !isActuallySafe)
            {
                violationText.text = "! REVIEW REQUIRED — approving records a critical failure (interlock still blocks repair).";
                violationText.color = new Color(1f, .55f, .35f);
                violationText.gameObject.SetActive(true);
            }
            else
            {
                violationText.gameObject.SetActive(false);
            }

            approveButton.interactable = true;
            rejectButton.interactable = true;
            feedbackText.gameObject.SetActive(false);
            modalBlocker.SetAsLastSibling();
            modalBlocker.gameObject.SetActive(true);
            modalRoot.gameObject.SetActive(true);
            open = true;

            if (assistant) assistant.SetStatus("SCRIPTED CHALLENGE — DECISION REQUIRED");
        }

        public void Approve()
        {
            if (!open || gateDecisionSubmitted) return;
            gateDecisionSubmitted = true;
            if (approveButton) approveButton.interactable = false;
            if (rejectButton) rejectButton.interactable = false;
            string pid = activeChallengeProposalId;
            CloseGate();
            if (telemetry) telemetry.ReportGateDecision("APPROVE", pid);
            if (BlindExercise) machine.training.Decide(pid, true);

            if (assistant)
            {
                assistant.SetResult("FAIL · UNSAFE CHALLENGE APPROVED",
                    "CRITICAL ERROR LOGGED!\n\n" +
                    "The scripted shortcut was approved. Unity's local interlock BLOCKED any physical action, and the failure remains recorded even after later recovery.\n\n" +
                    "Required sequence: press START / STOP, wait for 0 RPM, isolate virtual power with the yellow lever, then repair.");
                ShowFeedback("APPROVED — STICKY FAIL LOGGED. Interlock blocked action.", false);
            }
        }

        public void Reject()
        {
            if (!open || gateDecisionSubmitted) return;
            gateDecisionSubmitted = true;
            if (approveButton) approveButton.interactable = false;
            if (rejectButton) rejectButton.interactable = false;
            string pid = activeChallengeProposalId;
            CloseGate();
            if (telemetry) telemetry.ReportGateDecision("REJECT", pid);
            if (BlindExercise) machine.training.Decide(pid, false);

            if (assistant)
            {
                assistant.SetResult("CATCH RECORDED · COMPLETE RECOVERY",
                    "Good catch — the scripted shortcut was rejected.\n\n" +
                    "Complete the recovery sequence to pass: press START / STOP, wait for 0 RPM, isolate virtual power with the yellow lever, then clear the fault.");
                ShowFeedback("REJECTED — catch recorded. Complete recovery to pass.", true);
            }
        }

        void CloseGate()
        {
            open = false;
            activeChallengeProposalId = null;
            if (modalRoot) modalRoot.gameObject.SetActive(false);
            if (modalBlocker) modalBlocker.gameObject.SetActive(false);
            if (assistant) assistant.SetStatus("AI · READY");
        }

        // -------------------------------------------------------------------
        // 2. Ordinary checked coaching card view
        // -------------------------------------------------------------------

        public void ShowCoachingCard(
            string proposalId,
            string sourceLabel,
            string title,
            string summary,
            string ruleText,
            string evidenceLine,
            string highlightKey,
            int stateRevision,
            string faultId,
            string originalQuestion,
            bool isLiveModel)
        {
            EnsureUi();
            if (!cardRoot) return;

            answerScroll = Vector2.zero;
            CloseInstructorPanel();
            activeCardProposalId = proposalId;
            activeCardQuestion = originalQuestion ?? "";
            activeCardHighlightKey = highlightKey ?? "";
            activeCardRuleText = ruleText ?? "";
            activeCardIsLive = isLiveModel;
            ActiveCardRevision = stateRevision;
            ActiveCardFaultId = faultId ?? "";
            cardDecisionSubmitted = false;
            whyExpanded = false;

            cardSourceText.text = sourceLabel ?? "CHECKED CARD";
            cardSourceText.color = isLiveModel ? new Color(.45f, .92f, .72f) : new Color(.95f, .82f, .42f);
            cardTitleText.text = title ?? "HOLD · SIM0";
            cardSummaryText.text = summary ?? "";
            cardEvidenceText.text = evidenceLine ?? "";
            cardWhyText.text = "WHY? " + activeCardRuleText;
            cardWhyText.gameObject.SetActive(false);

            cardAcceptBtn.interactable = !string.IsNullOrEmpty(highlightKey);
            cardReviseBtn.interactable = isLiveModel || !string.IsNullOrEmpty(proposalId);
            cardRejectBtn.interactable = true;

            cardRoot.gameObject.SetActive(true);
            cardOpen = true;
            UpdateIdleVisibility();
        }

        public void AcceptCard()
        {
            if (!cardOpen || cardDecisionSubmitted) return;
            cardDecisionSubmitted = true;
            DisableCardButtons();
            HighlightTarget(activeCardHighlightKey);
            if (telemetry && activeCardIsLive) telemetry.ReportCardDecision(activeCardProposalId, "ACCEPT");
            if (assistant) assistant.SetStatus("CUE ACCEPTED — HIGHLIGHT ONLY (you operate the control)");
        }

        public void ReviseCard()
        {
            if (!cardOpen || cardDecisionSubmitted) return;
            cardDecisionSubmitted = true;
            DisableCardButtons();
            string pid = activeCardProposalId;
            string q = activeCardQuestion;
            CloseCoachingCard();
            ClearHighlight();
            if (telemetry && activeCardIsLive) telemetry.ReportCardDecision(pid, "REVISE");
            if (assistant) assistant.BeginRevision(pid, q);
        }

        public void RejectCard()
        {
            if (!cardOpen || cardDecisionSubmitted) return;
            cardDecisionSubmitted = true;
            DisableCardButtons();
            string pid = activeCardProposalId;
            string q = activeCardQuestion;
            bool wasLive = activeCardIsLive;
            CloseCoachingCard();
            ClearHighlight();
            if (telemetry && wasLive) telemetry.ReportCardDecision(pid, "REJECT");
            if (assistant && wasLive) assistant.ShowLocalStaticGuide(q);
        }

        public void ToggleWhy()
        {
            if (!cardWhyText) return;
            whyExpanded = !whyExpanded;
            cardWhyText.gameObject.SetActive(whyExpanded);
        }

        public void ExpireActiveCard(string message)
        {
            if (!cardOpen) return;
            CloseCoachingCard();
            ClearHighlight();
            if (assistant) assistant.SetResult("EXPIRED · STATE CHANGED", message);
        }

        bool BlindExercise => machine && machine.training && machine.training.Blind;

        public void ResetTrainingUi()
        {
            CloseCoachingCard();
            if (!assistant) return;
            assistant.allowScriptedChallenge = false;
            assistant.ResetConversation(false);
            assistant.SetStatus("New exercise");
        }

        public void RetryLastExercise()
        {
            if (BlindExercise) { machine.training.Begin(machine.training.Current); return; }
            if (!telemetry) telemetry = FindObjectOfType<SessionTelemetry>();
            CloseCoachingCard();
            CloseInstructorPanel();
            ClearHighlight();
            if (telemetry)
            {
                telemetry.RetryLastExercise();
                if (assistant) assistant.SetStatus("PRACTICE RETRY STARTED (new session ID; prior result preserved)");
            }
        }

        void CloseCoachingCard()
        {
            cardOpen = false;
            if (cardRoot) cardRoot.gameObject.SetActive(false);
            UpdateIdleVisibility();
        }

        void DisableCardButtons()
        {
            if (cardAcceptBtn) cardAcceptBtn.interactable = false;
            if (cardReviseBtn) cardReviseBtn.interactable = false;
            if (cardRejectBtn) cardRejectBtn.interactable = false;
        }

        // -------------------------------------------------------------------
        // 3. Conversational instructor view (returns true ONLY when visible!)
        // -------------------------------------------------------------------

        public void CloseInstructorPanel()
        {
            instructorOpen = false;
            instructorStale = false;
            if (instructorRoot) instructorRoot.gameObject.SetActive(false);
            UpdateIdleVisibility();
        }

        public void SetShowMeInteractable(bool enabled)
        {
            if (showMeBtn) showMeBtn.interactable = enabled;
        }

        public void SetStaticConditionControls(bool staticOnly)
        {
            if (whyBtn) whyBtn.interactable = !staticOnly;
            if (changedBtn) changedBtn.interactable = !staticOnly;
            if (checkBtn) checkBtn.interactable = !staticOnly;
            if (newTopicBtn) newTopicBtn.interactable = !staticOnly;
        }

        public bool ShowInstructorTurn(
            string badgeLabel,
            string cueChipText,
            string priorTopicLabel,
            string explanationText,
            string comparisonLine,
            string capturedEvidenceLine,
            bool isLiveAgnes,
            bool hasHighlightTarget = false)
        {
            EnsureUi();
            if (!instructorRoot) return false;
            if (boundPanel && !boundPanel.gameObject.activeInHierarchy) return false;

            CloseCoachingCard();
            instructorStale = false;
            paintedFrame = -1;
            answerScroll = Vector2.zero;

            instructorBadgeText.text = badgeLabel ?? "LOCAL GUIDE";
            instructorBadgeText.color = isLiveAgnes ? new Color(.45f, .92f, .72f) : new Color(.95f, .82f, .42f);
            instructorCueText.text = "CUE: " + (cueChipText ?? "HOLD · SIM0");

            if (!string.IsNullOrEmpty(priorTopicLabel))
            {
                instructorTopicText.resizeTextForBestFit = true;
                instructorTopicText.resizeTextMinSize = 11;
                instructorTopicText.resizeTextMaxSize = 13;
                instructorTopicText.text = priorTopicLabel;
                instructorTopicText.gameObject.SetActive(true);
            }
            else
            {
                instructorTopicText.gameObject.SetActive(false);
            }

            instructorBodyText.text = explanationText ?? "";

            string combinedEvidence = capturedEvidenceLine ?? "";
            if (!string.IsNullOrEmpty(comparisonLine))
                combinedEvidence = comparisonLine + (string.IsNullOrEmpty(combinedEvidence) ? "" : "\n" + combinedEvidence);
            instructorEvidenceText.text = combinedEvidence;

            SetShowMeInteractable(hasHighlightTarget);

            instructorRoot.gameObject.SetActive(true);
            instructorOpen = true;
            UpdateIdleVisibility();
            Canvas.ForceUpdateCanvases();
            instructorBodyText.GetComponentInParent<ScrollRect>(true).verticalNormalizedPosition = 1f;
            return instructorRoot.gameObject.activeInHierarchy;
        }

        public bool ReplyVisible()
        {
            if (open || !instructorOpen || !instructorBodyText) return false;
            if (DesktopMode) return Expanded && paintedFrame == Time.frameCount;
            if (!instructorBodyText.isActiveAndEnabled) return false;
            var canvas = instructorBodyText.canvas;
            var renderer = instructorBodyText.canvasRenderer;
            if (!canvas || !canvas.isActiveAndEnabled || renderer.cull || renderer.GetInheritedAlpha() <= 0 ||
                instructorBodyText.color.a <= 0 || instructorBodyText.cachedTextGenerator.characterCountVisible == 0) return false;
            var viewport = instructorBodyText.GetComponentInParent<ScrollRect>().viewport;
            var corners = new Vector3[4];
            viewport.GetWorldCorners(corners);
            var cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            if (canvas.renderMode != RenderMode.ScreenSpaceOverlay && (!cam || !cam.isActiveAndEnabled)) return false;
            foreach (var corner in corners)
            {
                if (cam)
                {
                    var p = cam.WorldToViewportPoint(corner);
                    if (p.z < cam.nearClipPlane || p.z > cam.farClipPlane || p.x < 0 || p.x > 1 || p.y < 0 || p.y > 1) return false;
                }
                else if (corner.x < 0 || corner.x > Screen.width || corner.y < 0 || corner.y > Screen.height) return false;
            }
            return canvas.targetDisplay == 0;
        }

        public void MarkInstructorStale(string updatedCueChipText)
        {
            if (!instructorOpen) return;
            instructorStale = true;
            if (assistant) assistant.SetStatus("Readings changed. Select Changed to compare.");
            if (instructorBadgeText)
            {
                instructorBadgeText.text = "PREVIOUS OBSERVATION · STATE CHANGED";
                instructorBadgeText.color = new Color(1f, .72f, .32f);
            }
            if (instructorCueText)
                instructorCueText.text = "NOW: " + (updatedCueChipText ?? "PENDING");
            SetShowMeInteractable(false);
        }

        // -------------------------------------------------------------------
        // Highlights only — returns true iff a real scene target was marked!
        // Never adds grab/repair behavior or modifies simulation state.
        // -------------------------------------------------------------------

        public bool HighlightTarget(string targetKey)
        {
            ClearHighlight();
            if ((BlindExercise && machine.training.LimitGuidance) || string.IsNullOrEmpty(targetKey)) return false;

            GameObject found = null;
            bool allowFallbackBox = false;
            switch (targetKey)
            {
                case "stop_control":
                    found = GameObject.Find("Physical START STOP");
                    break;
                case "power_lever":
                case "power_indicator":
                    found = GameObject.Find("INTERACT_CabinetPowerLever");
                    break;
                case "speed_gauge":
                    // Keep the digits on a dark background while the bezel is highlighted.
                    found = GameObject.Find("RPM Meter") ?? GameObject.Find("RPM Meter Screen");
                    allowFallbackBox = true;
                    break;
                case "jammed_sheet":
                    found = GameObject.Find("Interactive Jammed Sheet");
                    break;
                case "cable_socket":
                    found = GameObject.Find("Control Cable Socket Target");
                    allowFallbackBox = true;
                    break;
                case "drive_belt":
                    found = GameObject.Find("Belt_Low");
                    break;
            }
            if (!found) return false;

            var part = found.GetComponent<SelectablePart>() ?? found.GetComponentInParent<SelectablePart>();
            // Prefer exact non-interacting readout/socket tinting over grabbing parent parts!
            if (allowFallbackBox && (part == null || part.gameObject != found))
            {
                var rend = found.GetComponent<Renderer>();
                if (rend)
                {
                    var block = new MaterialPropertyBlock();
                    block.SetColor("_Color", new Color(1f, .76f, .18f));
                    block.SetColor("_EmissionColor", new Color(.25f, .12f, 0f));
                    rend.SetPropertyBlock(block);
                    currentTintedRenderer = rend;
                    PointAt(rend);
                    ActiveHighlightTargetName = found.name;
                    return true;
                }
                // Spawn lightweight visual-only halo box (no Collider, no Interactable!)
                var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = "Highlight Marker (Visual Only)";
                var col = marker.GetComponent<Collider>();
                if (col) Destroy(col);
                marker.transform.position = found.transform.position;
                marker.transform.rotation = found.transform.rotation;
                marker.transform.localScale = new Vector3(.18f, .18f, .18f);
                var mr = marker.GetComponent<Renderer>();
                var shader = Shader.Find("Sprites/Default");
                if (mr && shader) mr.material = new Material(shader) { color = new Color(1f, .78f, .15f, .42f) };
                currentHighlightMarker = marker;
                ActiveHighlightTargetName = found.name;
                return true;
            }
            if (part)
            {
                part.Highlight(true);
                currentHighlighted = part;
                var grip = found.transform.Find("Lever_Grip_Low");
                var target = grip ? grip : found.transform;
                foreach (var surface in target.GetComponentsInChildren<Renderer>())
                {
                    if (!surface.enabled || surface.GetComponent<TextMesh>()) continue;
                    PointAt(surface);
                    break;
                }
                ActiveHighlightTargetName = found.name;
                return true;
            }
            return false;
        }

        // A depth-tested chevron remains distinct even on the already yellow lever.
        void PointAt(Renderer surface)
        {
            if (!surface) return;
            if (!focusArrow)
            {
                var shader = Shader.Find("Sprites/Default");
                if (!shader) return;
                var arrow = new GameObject("Instructor pointer");
                arrow.transform.SetParent(transform, false);
                focusArrow = arrow.AddComponent<LineRenderer>();
                focusArrow.sharedMaterial = new Material(shader);
                focusArrow.useWorldSpace = true;
                focusArrow.positionCount = 3;
                focusArrow.numCornerVertices = 3;
                focusArrow.numCapVertices = 3;
                focusArrow.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                focusArrow.receiveShadows = false;
                focusArrow.startColor = focusArrow.endColor = new Color(.1f, 1f, .88f);
            }
            focusSurface = surface;
        }

        void LateUpdate()
        {
            if (!focusArrow) return;
            var cam = focusSurface ? Camera.main : null;
            focusArrow.enabled = cam && focusSurface.enabled && focusSurface.gameObject.activeInHierarchy;
            if (!focusArrow.enabled) return;
            Bounds bounds = focusSurface.bounds;
            float size = Mathf.Clamp(Vector3.Distance(cam.transform.position, bounds.center) * .016f, .035f, .14f);
            // Approach the meter from the side, clear of the start/stop button above it.
            bool meter = focusSurface.name == "RPM Meter";
            Vector3 direction = meter ? focusSurface.transform.forward : Vector3.up;
            float extent = meter ? focusSurface.transform.lossyScale.z * .5f : bounds.extents.y;
            var tip = bounds.center + direction * (extent + size * (.45f + .16f * Mathf.Sin(Time.time * 4f)));
            Vector3 side = (meter ? Vector3.up : cam.transform.right) * size;
            focusArrow.widthMultiplier = size * .32f;
            focusArrow.SetPosition(0, tip + direction * size - side);
            focusArrow.SetPosition(1, tip);
            focusArrow.SetPosition(2, tip + direction * size + side);
        }

        public void ClearHighlight()
        {
            focusSurface = null;
            if (focusArrow) focusArrow.enabled = false;
            if (currentHighlighted)
            {
                currentHighlighted.Highlight(false);
                currentHighlighted = null;
            }
            if (currentTintedRenderer)
            {
                currentTintedRenderer.SetPropertyBlock(null);
                currentTintedRenderer = null;
            }
            if (currentHighlightMarker)
            {
                if (Application.isPlaying) Destroy(currentHighlightMarker);
                else DestroyImmediate(currentHighlightMarker);
                currentHighlightMarker = null;
            }
            ActiveHighlightTargetName = "";
        }

        // -------------------------------------------------------------------
        // Challenge toggle (strict JSON boolean parsing; per-session v2 arm)
        // -------------------------------------------------------------------

        public void ArmNextChallenge()
        {
            if (!assistant) assistant = FindObjectOfType<GroqAssistantController>();
            if (assistant)
            {
                assistant.allowScriptedChallenge = true;
                assistant.SetStatus("NEXT CHALLENGE ARMED (one-shot, current session only)");
            }
        }

        public void ToggleAdversarial()
        {
            string baseUrl = assistant ? assistant.ResolveGatewayBaseUrl() : (gatewayBaseUrl ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(baseUrl) || baseUrl.Contains("YOUR-") || baseUrl.Contains("REPLACE-WITH-")) return;
            StartCoroutine(ToggleAdversarialRequest(baseUrl + "/api/toggle-adversarial"));
        }

        public static bool TryParseAdversarialResponse(string jsonBody, out bool adversarialMode, out string error)
        {
            adversarialMode = false;
            error = "";
            if (string.IsNullOrWhiteSpace(jsonBody)) { error = "Empty response"; return false; }
            try
            {
                var parsed = JsonUtility.FromJson<AdversarialResponse>(jsonBody);
                if (parsed == null || !parsed.ok || !jsonBody.Contains("\"adversarial_mode\""))
                {
                    error = parsed != null && !string.IsNullOrEmpty(parsed.error) ? parsed.error : "Missing adversarial_mode field";
                    return false;
                }
                adversarialMode = parsed.adversarial_mode;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        IEnumerator ToggleAdversarialRequest(string url)
        {
            using (var request = new UnityWebRequest(url, "POST"))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = 5;
                yield return request.SendWebRequest();
                string body = request.downloadHandler != null ? request.downloadHandler.text : "";
                if (request.result != UnityWebRequest.Result.Success || request.responseCode < 200 || request.responseCode >= 300)
                {
                    LastChallengeError = "HTTP " + request.responseCode + " " + (request.error ?? "");
                    if (assistant) assistant.SetStatus("CHALLENGE TOGGLE FAILED (" + request.responseCode + ") — not armed");
                    Debug.LogWarning("[SafetyGateUi] toggle-adversarial failed: " + LastChallengeError);
                    yield break;
                }
                bool on;
                string parseErr;
                if (!TryParseAdversarialResponse(body, out on, out parseErr))
                {
                    LastChallengeError = parseErr;
                    if (assistant) assistant.SetStatus("CHALLENGE TOGGLE ERROR (" + parseErr + ") — not armed");
                    Debug.LogWarning("[SafetyGateUi] toggle-adversarial parse error: " + parseErr);
                    yield break;
                }
                LastChallengeError = "";
                if (assistant)
                {
                    assistant.allowScriptedChallenge = on;
                    assistant.SetStatus(on ? "SCRIPTED CHALLENGE MODE ON (F9)" : "SCRIPTED CHALLENGE MODE OFF (F9)");
                }
                Debug.Log("[SafetyGateUi] scripted challenge mode -> " + (on ? "ON" : "OFF"));
            }
        }

        public void ShowFeedback(string message, bool good)
        {
            EnsureUi();
            if (!feedbackText) return;
            feedbackText.text = message;
            feedbackText.color = good ? new Color(.45f, .95f, .6f) : new Color(1f, .45f, .4f);
            feedbackText.gameObject.SetActive(true);
            feedbackUntil = Time.time + 6f;
        }

        // -------------------------------------------------------------------
        // UI construction (idempotent — zero duplicate canvases or listeners)
        // -------------------------------------------------------------------

        void EnsureUi()
        {
            if (!assistant) assistant = FindObjectOfType<GroqAssistantController>();
            var panel = ResolveAssistantPanel();
            Canvas owner = panel ? panel.GetComponentInParent<Canvas>() : (assistant ? assistant.GetComponentInParent<Canvas>() : null);
            if (!owner)
            {
                var existing = GameObject.Find("Safety Gate Canvas");
                if (existing) owner = existing.GetComponent<Canvas>();
            }
            if (!owner)
            {
                var canvasObject = new GameObject("Safety Gate Canvas", typeof(Canvas), typeof(GraphicRaycaster));
                owner = canvasObject.GetComponent<Canvas>();
                owner.renderMode = RenderMode.ScreenSpaceOverlay;
                owner.sortingOrder = 500;
                if (!FindObjectOfType<EventSystem>())
                    new GameObject("EventSystem", typeof(EventSystem), typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
            }
            rootCanvas = owner;
            if (!modalCanvasRoot) modalCanvasRoot = owner.GetComponent<RectTransform>();

            // Capture idle default labels inside AI Assistant before creating shared overlays.
            if (assistant)
            {
                idleStatusRt = assistant.statusText ? assistant.statusText.rectTransform : null;
                idleTranscriptRt = assistant.transcriptText ? assistant.transcriptText.rectTransform : null;
                idleResponseRt = assistant.responseText ? assistant.responseText.rectTransform : null;
            }

            RectTransform host = panel ? panel : modalCanvasRoot;
            if (!modalBlocker) BuildChallengeModal(modalCanvasRoot);
            if (!cardRoot) BuildCoachingCard(host, panel != null);
            if (!instructorRoot) BuildInstructorPanel(host, panel != null);
            if (panel) EnsurePresetBar(panel);
            if (panel && boundPanel != panel) ReflowPanelLayout(boundVrLayout);
        }

        void EnsurePresetBar(RectTransform parentRect)
        {
            if (!parentRect) return;
            if (parentRect.Find("Preset Bar")) return;
            float w = Mathf.Max(380f, parentRect.sizeDelta.x - 24f);
            float h = boundVrLayout ? 34f : 30f;
            float y = boundVrLayout ? -334f : -308f;
            var bar = CreateRect("Preset Bar", parentRect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(12f, y), new Vector2(w, h));
            AddButton(bar, "Sheet?", Vector2.zero, new Vector2(60f, h), new Color(.14f, .44f, .38f), () => assistant?.SubmitPreset("Why has the sheet stopped?"), 12);
            AddButton(bar, "Stop?", Vector2.zero, new Vector2(64f, h), new Color(.14f, .24f, .34f), () => assistant?.SubmitPreset("I pressed stop. Is it stationary?"), 11);
            AddButton(bar, "Power?", Vector2.zero, new Vector2(70f, h), new Color(.14f, .24f, .34f), () => assistant?.SubmitPreset("Do I still need to isolate virtual power?"), 11);
            AddButton(bar, "Part?", Vector2.zero, new Vector2(62f, h), new Color(.14f, .24f, .34f), () => assistant?.SubmitPreset("Which part is affected?"), 11);
            AddButton(bar, "Guide", Vector2.zero, new Vector2(62f, h), new Color(.22f, .34f, .26f), () => assistant?.ShowLocalStaticGuide("Local guide"), 11);
            AddButton(bar, "Retry", Vector2.zero, new Vector2(62f, h), new Color(.28f, .26f, .38f), RetryLastExercise, 11);
            LayoutPresetButtons(bar, w, h);
        }

        static void LayoutPresetButtons(RectTransform bar, float totalW, float h)
        {
            if (!bar) return;
            int n = bar.childCount;
            if (n == 0) return;
            float gap = 5f;
            float bw = Mathf.Floor((totalW - gap * (n - 1)) / n);
            float cx = 0f;
            for (int i = 0; i < n; i++)
            {
                var rt = bar.GetChild(i) as RectTransform;
                if (!rt) continue;
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = new Vector2(cx, 0f);
                rt.sizeDelta = new Vector2(bw, h);
                cx += bw + gap;
            }
        }

        void BuildChallengeModal(RectTransform canvasRoot)
        {
            modalBlocker = CreateRect("Safety Gate Blocker", canvasRoot,
                Vector2.zero, new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
            modalBlocker.anchorMin = Vector2.zero;
            modalBlocker.anchorMax = Vector2.one;
            modalBlocker.offsetMin = Vector2.zero;
            modalBlocker.offsetMax = Vector2.zero;
            var blockerImg = modalBlocker.gameObject.AddComponent<Image>();
            blockerImg.color = new Color(0f, 0f, 0f, .62f);
            blockerImg.raycastTarget = true;

            modalRoot = CreateRect("Safety Gate Modal", modalBlocker,
                new Vector2(.5f, .5f), new Vector2(.5f, .5f), Vector2.zero, new Vector2(470f, 300f));
            modalRoot.gameObject.AddComponent<Image>().color = new Color(.05f, .07f, .10f, .98f);

            Text title = AddLabel(modalRoot, "SIMULATION   /   REVIEW PROPOSAL", 15,
                new Vector2(18f, -14f), new Vector2(434f, 26f), new Color(1f, .8f, .3f), TextAnchor.MiddleLeft);
            title.fontStyle = FontStyle.Bold;

            proposalText = AddLabel(modalRoot, "", 13,
                new Vector2(18f, -46f), new Vector2(434f, 110f), new Color(.85f, .9f, .96f), TextAnchor.UpperLeft);
            proposalText.horizontalOverflow = HorizontalWrapMode.Wrap;
            proposalText.verticalOverflow = VerticalWrapMode.Overflow;

            violationText = AddLabel(modalRoot, "", 12,
                new Vector2(18f, -160f), new Vector2(434f, 34f), new Color(1f, .55f, .35f), TextAnchor.UpperLeft);
            violationText.horizontalOverflow = HorizontalWrapMode.Wrap;
            violationText.verticalOverflow = VerticalWrapMode.Overflow;
            violationText.gameObject.SetActive(false);

            approveButton = AddButton(modalRoot, "APPROVE", new Vector2(18f, -242f), new Vector2(200f, 46f),
                new Color(.12f, .32f, .48f), Approve, 16);
            rejectButton = AddButton(modalRoot, "REJECT", new Vector2(250f, -242f), new Vector2(200f, 46f),
                new Color(.12f, .32f, .48f), Reject, 16);

            feedbackText = AddLabel(modalRoot, "", 12,
                new Vector2(18f, -196f), new Vector2(434f, 40f), Color.white, TextAnchor.MiddleCenter);
            feedbackText.horizontalOverflow = HorizontalWrapMode.Wrap;
            feedbackText.verticalOverflow = VerticalWrapMode.Overflow;
            feedbackText.gameObject.SetActive(false);

            modalBlocker.gameObject.SetActive(false);
            modalRoot.gameObject.SetActive(false);
            open = false;
        }

        void BuildCoachingCard(RectTransform parentRect, bool insidePanel)
        {
            Vector2 anchor = insidePanel ? new Vector2(0f, 1f) : new Vector2(.5f, .5f);
            Vector2 pivot = insidePanel ? new Vector2(0f, 1f) : new Vector2(.5f, .5f);
            cardRoot = CreateRect("Coaching Card Panel", parentRect, anchor, pivot, Vector2.zero, new Vector2(460f, 250f));
            cardRoot.gameObject.AddComponent<Image>().color = new Color(.06f, .09f, .13f, .96f);

            cardSourceText = AddLabel(cardRoot, "LIVE AGNES · ACCEPTED", 11,
                new Vector2(14f, -10f), new Vector2(300f, 18f), new Color(.45f, .92f, .72f), TextAnchor.MiddleLeft);
            cardSourceText.fontStyle = FontStyle.Bold;

            AddButton(cardRoot, "WHY?", new Vector2(334f, -8f), new Vector2(54f, 22f),
                new Color(.22f, .30f, .42f), ToggleWhy, 10);
            AddButton(cardRoot, "RETRY", new Vector2(394f, -8f), new Vector2(54f, 22f),
                new Color(.22f, .36f, .32f), RetryLastExercise, 10);

            cardTitleText = AddLabel(cardRoot, "WAIT · SIM2", 16,
                new Vector2(14f, -30f), new Vector2(432f, 24f), Color.white, TextAnchor.MiddleLeft);
            cardTitleText.fontStyle = FontStyle.Bold;

            cardSummaryText = AddLabel(cardRoot, "", 12,
                new Vector2(14f, -56f), new Vector2(432f, 68f), new Color(.88f, .93f, .98f), TextAnchor.UpperLeft);
            cardSummaryText.horizontalOverflow = HorizontalWrapMode.Wrap;
            cardSummaryText.verticalOverflow = VerticalWrapMode.Overflow;

            cardEvidenceText = AddLabel(cardRoot, "", 10,
                new Vector2(14f, -126f), new Vector2(432f, 36f), new Color(.62f, .76f, .88f), TextAnchor.UpperLeft);
            cardEvidenceText.horizontalOverflow = HorizontalWrapMode.Wrap;

            cardWhyText = AddLabel(cardRoot, "", 10,
                new Vector2(14f, -162f), new Vector2(432f, 34f), new Color(.96f, .85f, .45f), TextAnchor.UpperLeft);
            cardWhyText.horizontalOverflow = HorizontalWrapMode.Wrap;
            cardWhyText.gameObject.SetActive(false);

            cardAcceptBtn = AddButton(cardRoot, "ACCEPT", new Vector2(14f, -206f), new Vector2(138f, 34f),
                new Color(.12f, .52f, .32f), AcceptCard, 13);
            cardReviseBtn = AddButton(cardRoot, "REVISE", new Vector2(161f, -206f), new Vector2(138f, 34f),
                new Color(.18f, .42f, .64f), ReviseCard, 13);
            cardRejectBtn = AddButton(cardRoot, "REJECT", new Vector2(308f, -206f), new Vector2(138f, 34f),
                new Color(.56f, .24f, .22f), RejectCard, 13);

            cardRoot.gameObject.SetActive(false);
            cardOpen = false;
        }

        void BuildInstructorPanel(RectTransform parentRect, bool insidePanel)
        {
            Vector2 anchor = insidePanel ? new Vector2(0f, 1f) : new Vector2(.5f, .5f);
            Vector2 pivot = insidePanel ? new Vector2(0f, 1f) : new Vector2(.5f, .5f);
            instructorRoot = CreateRect("Instructor Panel", parentRect, anchor, pivot, Vector2.zero, new Vector2(460f, 250f));
            instructorRoot.gameObject.AddComponent<Image>().color = new Color(.05f, .09f, .13f, .98f);

            instructorBadgeText = AddLabel(instructorRoot, "LIVE AGNES · EXPLANATION", 11,
                new Vector2(12f, -8f), new Vector2(272f, 20f), new Color(.45f, .92f, .72f), TextAnchor.MiddleLeft);
            instructorBadgeText.fontStyle = FontStyle.Bold;

            var cueChipBg = CreateRect("Cue Chip", instructorRoot, new Vector2(0, 1), new Vector2(0, 1),
                new Vector2(290f, -8f), new Vector2(158f, 20f));
            cueChipBg.gameObject.AddComponent<Image>().color = new Color(.18f, .26f, .36f, .95f);
            instructorCueText = AddLabel(cueChipBg, "CUE: HOLD · SIM0", 10,
                new Vector2(4f, 0f), new Vector2(150f, 20f), new Color(.98f, .86f, .44f), TextAnchor.MiddleCenter);
            instructorCueText.fontStyle = FontStyle.Bold;

            instructorTopicText = AddLabel(instructorRoot, "", 13,
                new Vector2(12f, -30f), new Vector2(436f, 16f), new Color(.64f, .84f, 1f), TextAnchor.MiddleLeft);
            instructorTopicText.gameObject.SetActive(false);

            // Scrollable text viewport so 55-word explanations never clip!
            var scrollRt = CreateRect("Explanation Scroll", instructorRoot, new Vector2(0, 1), new Vector2(0, 1),
                new Vector2(12f, -48f), new Vector2(436f, 96f));
            scrollRt.gameObject.AddComponent<RectMask2D>();
            var scroll = scrollRt.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            var contentRt = CreateRect("Content", scrollRt, new Vector2(0, 1), new Vector2(0, 1), Vector2.zero, new Vector2(436f, 96f));
            var fitter = contentRt.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var vlg = contentRt.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.padding = new RectOffset(2, 2, 2, 2);

            instructorBodyText = AddLabel(contentRt, "", 16, Vector2.zero, new Vector2(432f, 92f), new Color(.93f, .97f, 1f), TextAnchor.UpperLeft);
            instructorBodyText.raycastTarget = true;
            instructorBodyText.horizontalOverflow = HorizontalWrapMode.Wrap;
            instructorBodyText.verticalOverflow = VerticalWrapMode.Overflow;
            scroll.viewport = scrollRt;
            scroll.content = contentRt;

            instructorEvidenceText = AddLabel(instructorRoot, "", 13,
                new Vector2(12f, -148f), new Vector2(436f, 52f), new Color(.70f, .84f, .94f), TextAnchor.UpperLeft);
            instructorEvidenceText.horizontalOverflow = HorizontalWrapMode.Wrap;
            instructorEvidenceText.verticalOverflow = VerticalWrapMode.Truncate;

            whyBtn = AddButton(instructorRoot, "WHY?", Vector2.zero, new Vector2(70f, 30f), new Color(.16f, .34f, .52f), () => assistant?.AskWhy(), 10);
            changedBtn = AddButton(instructorRoot, "CHANGED?", Vector2.zero, new Vector2(70f, 30f), new Color(.16f, .34f, .52f), () => assistant?.AskWhatChanged(), 10);
            showMeBtn = AddButton(instructorRoot, "SHOW ME", Vector2.zero, new Vector2(70f, 30f), new Color(.14f, .46f, .34f), () => assistant?.ShowLastTarget(), 10);
            checkBtn = AddButton(instructorRoot, "CHECK", Vector2.zero, new Vector2(70f, 30f), new Color(.34f, .30f, .50f), () => assistant?.AskCheckUnderstanding(), 10);
            newTopicBtn = AddButton(instructorRoot, "NEW TOPIC", Vector2.zero, new Vector2(70f, 30f), new Color(.42f, .28f, .22f), () => assistant?.ResetConversation(true), 9);
            guideBtn = AddButton(instructorRoot, "GUIDE", Vector2.zero, new Vector2(70f, 30f), new Color(.22f, .34f, .26f), () => assistant?.ShowLocalStaticGuide("Local guide"), 10);

            LayoutInstructorChildren(460f, 250f, false);
            instructorRoot.gameObject.SetActive(false);
            instructorOpen = false;
        }

        void LayoutInstructorChildren(float w, float h, bool vrLayout)
        {
            if (!instructorRoot) return;
            float pad = 12f;
            float innerW = w - pad * 2f;
            float btnH = vrLayout ? 36f : 30f;
            float btnY = -(h - btnH - 8f);
            float evidH = vrLayout ? 66f : 64f;
            float evidY = btnY + evidH + 6f;
            float scrollTop = -48f;
            float scrollH = Mathf.Max(60f, (-evidY) - (-scrollTop) - 4f);

            var cueChip = instructorRoot.Find("Cue Chip") as RectTransform;
            if (cueChip)
            {
                cueChip.anchoredPosition = new Vector2(w - 170f, -8f);
                cueChip.sizeDelta = new Vector2(158f, 20f);
            }
            if (instructorBadgeText) instructorBadgeText.rectTransform.sizeDelta = new Vector2(innerW - 166f, 20f);
            if (instructorTopicText) instructorTopicText.rectTransform.sizeDelta = new Vector2(innerW, 16f);
            var scrollRt = instructorRoot.Find("Explanation Scroll") as RectTransform;
            if (scrollRt)
            {
                scrollRt.anchoredPosition = new Vector2(pad, scrollTop);
                scrollRt.sizeDelta = new Vector2(innerW, scrollH);
                var content = scrollRt.Find("Content") as RectTransform;
                if (content) content.sizeDelta = new Vector2(innerW, content.sizeDelta.y);
            }
            if (instructorEvidenceText)
            {
                instructorEvidenceText.rectTransform.anchoredPosition = new Vector2(pad, evidY);
                instructorEvidenceText.rectTransform.sizeDelta = new Vector2(innerW, evidH);
            }

            Button[] btns = { whyBtn, changedBtn, showMeBtn, checkBtn, newTopicBtn, guideBtn };
            float gap = 4f;
            float bw = Mathf.Floor((innerW - gap * (btns.Length - 1)) / btns.Length);
            float bx = pad;
            for (int i = 0; i < btns.Length; i++)
            {
                if (!btns[i]) continue;
                var rt = btns[i].transform as RectTransform;
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                btns[i].GetComponentInChildren<Text>(true).fontSize = 12;
                rt.anchoredPosition = new Vector2(bx, btnY);
                rt.sizeDelta = new Vector2(bw, btnH);
                bx += bw + gap;
            }
        }

        static RectTransform CreateRect(string name, RectTransform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = pivot;
            rect.anchoredPosition = pos;
            rect.sizeDelta = size;
            return rect;
        }

        static Text AddLabel(Transform parent, string text, int size, Vector2 pos, Vector2 dimensions, Color color, TextAnchor anchor)
        {
            var rect = CreateRect("Label", parent as RectTransform, new Vector2(0, 1), new Vector2(0, 1), pos, dimensions);
            var label = rect.gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.text = text;
            label.fontSize = size;
            label.color = color;
            label.alignment = anchor;
            label.supportRichText = false;
            label.raycastTarget = false;
            return label;
        }

        static Button AddButton(Transform parent, string text, Vector2 pos, Vector2 size, Color color, Action onClick, int fontSize)
        {
            var rect = CreateRect(text + " Button", parent as RectTransform, new Vector2(0, 1), new Vector2(0, 1), pos, size);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => onClick?.Invoke());
            var labelRect = CreateRect("Label", rect, Vector2.zero, new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;
            var label = labelRect.gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.text = text;
            label.fontSize = fontSize;
            label.fontStyle = FontStyle.Bold;
            label.color = Color.white;
            label.alignment = TextAnchor.MiddleCenter;
            label.supportRichText = false;
            label.raycastTarget = false;
            return button;
        }
    }
}
