using System;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

namespace TwinSight
{
    /// <summary>
    /// TEMPORARY desktop diagnostic overlay drawn via legacy OnGUI (completely
    /// independent of Unity Canvas / UGUI / GraphicRaycaster).
    ///
    /// Toggle with F8 to inspect the runtime canvas.
    ///
    /// Contains zero API keys, zero raw audio logging, and does NOT touch interlocks.
    /// Remove or disable before final production build.
    /// </summary>
    public sealed class DesktopDiagnosticOverlay : MonoBehaviour
    {
        public bool visible;
        string questionInput = "Why has the sheet stopped if the motor is still running?";
        Vector2 scrollPos;
        string lastUiDump = "(press Log UI State to inspect)";
        float nextHealthRefreshAt;
        bool dumpLoggedOnce;

        GroqAssistantController assistant;
        QuestVoiceInput voiceInput;
        MachineSimulation machine;
        MachineFaultController faults;
        SessionTelemetry telemetry;
        SafetyGateUi safetyGate;
        Canvas trainingCanvas;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoAttach()
        {
            if (FindObjectOfType<DesktopDiagnosticOverlay>()) return;
            var go = new GameObject("Desktop Diagnostic Overlay (TEMP F8)");
            DontDestroyOnLoad(go);
            go.AddComponent<DesktopDiagnosticOverlay>();
        }

        void Awake()
        {
            FindRefs();
            if (XRSettings.enabled) visible = false;
        }

        void Start()
        {
            FindRefs();
            if (!dumpLoggedOnce)
            {
                dumpLoggedOnce = true;
                Invoke(nameof(DumpCanvasDiagnostics), 0.75f);
            }
        }

        void FindRefs()
        {
            if (!assistant) assistant = FindObjectOfType<GroqAssistantController>();
            if (!voiceInput) voiceInput = FindObjectOfType<QuestVoiceInput>();
            if (!machine) machine = FindObjectOfType<MachineSimulation>();
            if (!faults) faults = FindObjectOfType<MachineFaultController>();
            if (!telemetry) telemetry = FindObjectOfType<SessionTelemetry>();
            if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
            if (!trainingCanvas)
            {
                var go = GameObject.Find("Training UI");
                if (go) trainingCanvas = go.GetComponent<Canvas>();
            }
        }

        void Update()
        {
            if (Keyboard.current != null && Keyboard.current.f8Key.wasPressedThisFrame)
                visible = !visible;

            if (Time.unscaledTime >= nextHealthRefreshAt)
            {
                nextHealthRefreshAt = Time.unscaledTime + 1.5f;
                FindRefs();
            }
        }

        public void DumpCanvasDiagnostics()
        {
            FindRefs();
            var sb = new StringBuilder();
            sb.AppendLine("[IXR-DIAG][UI] === Runtime Canvas Diagnostics ===");
            sb.AppendLine("  Screen: " + Screen.width + "x" + Screen.height +
                " | ActiveDisplay: " + Display.main.renderingWidth + "x" + Display.main.renderingHeight +
                " | XRSettings.enabled=" + XRSettings.enabled + " isDeviceActive=" + XRSettings.isDeviceActive);
            sb.AppendLine("  EventSystem: " + (EventSystem.current ? EventSystem.current.name : "NULL") +
                " | UI/Default supported=" + (Shader.Find("UI/Default") != null && Shader.Find("UI/Default").isSupported));
            var allCams = FindObjectsOfType<Camera>(true);
            for (int i = 0; i < allCams.Length; i++)
            {
                var c = allCams[i];
                sb.AppendLine("  Camera[" + i + "]: " + c.name +
                    " active=" + c.gameObject.activeInHierarchy +
                    " enabled=" + c.enabled +
                    " display=" + c.targetDisplay +
                    " stereo=" + c.stereoEnabled +
                    " eye=" + c.stereoTargetEye +
                    " mask=" + c.cullingMask +
                    " depth=" + c.depth);
            }
            var allCanvases = FindObjectsOfType<Canvas>(true);
            for (int i = 0; i < allCanvases.Length; i++)
            {
                var cv = allCanvases[i];
                var rt = cv.GetComponent<RectTransform>();
                var scaler = cv.GetComponent<CanvasScaler>();
                var gr = cv.GetComponent<GraphicRaycaster>();
                var cg = cv.GetComponent<CanvasGroup>();
                sb.AppendLine("  Canvas[" + i + "]: " + cv.name +
                    " active=" + cv.gameObject.activeInHierarchy +
                    " enabled=" + cv.enabled +
                    " mode=" + cv.renderMode +
                    " display=" + cv.targetDisplay +
                    " sortOrder=" + cv.sortingOrder +
                    " scaleFactor=" + cv.scaleFactor.ToString("F3") +
                    " localScale=" + (rt ? rt.localScale.ToString("F4") : "null") +
                    " rect=" + (rt ? rt.rect.ToString() : "null") +
                    " layer=" + cv.gameObject.layer +
                    " worldCam=" + (cv.worldCamera ? cv.worldCamera.name : "null") +
                    " scaler=" + (scaler ? (scaler.enabled + "/" + scaler.uiScaleMode + "/ref=" + scaler.referenceResolution) : "null") +
                    " raycaster=" + (gr ? gr.enabled.ToString() : "null") +
                    " canvasGroup=" + (cg ? ("alpha=" + cg.alpha) : "none"));
                if (cv.transform.childCount > 0)
                {
                    int limit = Mathf.Min(cv.transform.childCount, 12);
                    for (int k = 0; k < limit; k++)
                    {
                        var ch = cv.transform.GetChild(k) as RectTransform;
                        if (!ch) continue;
                        var corners = new Vector3[4];
                        ch.GetWorldCorners(corners);
                        var cam = cv.renderMode == RenderMode.ScreenSpaceOverlay ? null : cv.worldCamera;
                        sb.AppendLine("    " + cv.name + "/" + ch.name + " screen=" +
                            RectTransformUtility.WorldToScreenPoint(cam, corners[0]) + " to " +
                            RectTransformUtility.WorldToScreenPoint(cam, corners[2]) +
                            " masks=" + ch.GetComponentsInParent<RectMask2D>().Length);
                        var img = ch.GetComponent<Image>();
                        var cr = ch.GetComponent<CanvasRenderer>();
                        var txt = ch.GetComponent<Text>();
                        sb.AppendLine("    Child: " + ch.name +
                            " active=" + ch.gameObject.activeInHierarchy +
                            " scale=" + ch.localScale.ToString("F2") +
                            " pos=" + ch.anchoredPosition +
                            " size=" + ch.sizeDelta +
                            " crCull=" + (cr ? cr.cull.ToString() : "-") +
                            " crAlpha=" + (cr ? cr.GetAlpha().ToString("F2") : "-") +
                            " crInheritedAlpha=" + (cr ? cr.GetInheritedAlpha().ToString("F2") : "-") +
                            " img=" + (img ? (img.enabled + "/a=" + img.color.a.ToString("F2")) : "-") +
                            " txt=" + (txt ? (txt.enabled + "/a=" + txt.color.a.ToString("F2") + "/font=" + (txt.font ? txt.font.name : "null")) : "-"));
                    }
                }
            }
            lastUiDump = sb.ToString();
            Debug.Log(lastUiDump);
        }

        void OnGUI()
        {
            if (!visible) return;

            float w = Mathf.Min(540f, Screen.width - 20f);
            float h = Mathf.Min(500f, Screen.height - 20f);
            Rect box = new Rect(Screen.width - w - 10f, 10f, w, h);

            Color oldBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.06f, 0.09f, 0.14f, 0.94f);
            GUI.Box(box, "");
            GUI.backgroundColor = oldBg;

            GUILayout.BeginArea(new Rect(box.x + 10, box.y + 8, box.width - 20, box.height - 16));
            GUILayout.BeginHorizontal();
            GUILayout.Label("<b>TEMP DIAGNOSTICS (F8 toggle) — Independent of Canvas</b>", RichLabel());
            if (GUILayout.Button("Hide", GUILayout.Width(52))) visible = false;
            GUILayout.EndHorizontal();

            // 1. Gateway status
            string gwUrl = assistant ? assistant.ResolveGatewayBaseUrl() : "(no assistant)";
            string gwStatus = !assistant ? "assistant=NULL"
                : !assistant.HealthChecked ? "checking health…"
                : !assistant.GatewayReachable ? "UNREACHABLE (" + gwUrl + ")"
                : "ONLINE (" + gwUrl + ") | agnes=" + assistant.AgnesConfigured +
                  " | instructor=" + assistant.InstructorAvailable +
                  " | transcribe=" + assistant.TranscribeAvailable;
            GUILayout.Label("<b>Gateway:</b> " + gwStatus, RichLabel());

            // 2. Microphone status
            string[] devs = Microphone.devices;
            string micList = devs.Length == 0 ? "NONE" : string.Join(", ", devs);
            string micState = (voiceInput && voiceInput.IsRecording ? "RECORDING" : "IDLE") +
                " | devices(" + devs.Length + "): " + micList;
            GUILayout.Label("<b>Mic (V key):</b> " + micState, RichLabel());

            // 3. Machine state
            string mState = machine
                ? (machine.State + " | Motor=" + machine.CurrentRpm.ToString("F1") + " RPM | Rollers=" +
                   machine.DrivenRpm.ToString("F1") + " RPM | Power=" + (machine.MainPowerOn ? "ON" : "ISOLATED") +
                   " | Rev=" + machine.StateRevision)
                : "machine=NULL";
            string fState = faults ? (" | Fault=" + faults.ActiveFaultId + (faults.SheetJammed ? " (ENGAGED)" : "")) : "";
            GUILayout.Label("<b>Machine:</b> " + mState + fState, RichLabel());

            // 4. Canvas quick summary + Force Fix buttons
            string cvInfo = trainingCanvas
                ? ("mode=" + trainingCanvas.renderMode + " enabled=" + trainingCanvas.enabled +
                   " scaleFactor=" + trainingCanvas.scaleFactor.ToString("F2") +
                   " localScale=" + trainingCanvas.GetComponent<RectTransform>().localScale.ToString("F2") +
                   " display=" + trainingCanvas.targetDisplay)
                : "Training UI=NOT FOUND";
            GUILayout.Label("<b>Canvas:</b> " + cvInfo, RichLabel());

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Log UI State", GUILayout.Height(24))) DumpCanvasDiagnostics();
            if (GUILayout.Button("Force Overlay Reset", GUILayout.Height(24)))
            {
                FindRefs();
                if (trainingCanvas)
                {
                    trainingCanvas.gameObject.SetActive(true);
                    trainingCanvas.enabled = true;
                    trainingCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    trainingCanvas.targetDisplay = 0;
                    trainingCanvas.sortingOrder = 10;
                    var rt = trainingCanvas.GetComponent<RectTransform>();
                    if (rt && rt.localScale.sqrMagnitude < 0.0001f) rt.localScale = Vector3.one;
                    Canvas.ForceUpdateCanvases();
                }
                DumpCanvasDiagnostics();
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Local mic test / stop", GUILayout.Height(24))) voiceInput?.TestMicLocally();
            if (GUILayout.Button("Next mic", GUILayout.Height(24)) && voiceInput) assistant?.SetStatus(voiceInput.CycleMicrophone());
            if (GUILayout.Button("Mic V", GUILayout.Height(24))) voiceInput?.ToggleRecording();
            if (GUILayout.Button("Fault 2", GUILayout.Height(24))) faults?.TriggerFault(2);
            GUILayout.EndHorizontal();

            // 5. Independent text input + Send button (bypasses Canvas AND Microphone!)
            GUILayout.Space(4);
            GUILayout.Label("<b>Test Agnes directly (no mic / no Canvas needed):</b>", RichLabel());
            GUILayout.BeginHorizontal();
            questionInput = GUILayout.TextField(questionInput, GUILayout.Height(26));
            if (GUILayout.Button("Send", GUILayout.Width(64), GUILayout.Height(26)))
            {
                if (assistant && !string.IsNullOrWhiteSpace(questionInput))
                {

                    assistant.SubmitWords(questionInput);
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Why?", GUILayout.Height(22))) assistant?.AskWhy();
            if (GUILayout.Button("Changed?", GUILayout.Height(22))) assistant?.AskWhatChanged();
            if (GUILayout.Button("Show Me", GUILayout.Height(22))) assistant?.ShowLastTarget();
            if (GUILayout.Button("Check", GUILayout.Height(22))) assistant?.AskCheckUnderstanding();
            if (GUILayout.Button("New Topic", GUILayout.Height(22))) assistant?.ResetConversation(true);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Ask: Why jam?", GUILayout.Height(22))) assistant?.SubmitWords("Why has the sheet stopped if the motor is still running?");
            if (GUILayout.Button("Ask: RPM?", GUILayout.Height(22))) assistant?.SubmitWords("What does RPM mean?");
            if (GUILayout.Button("Ask: Lever?", GUILayout.Height(22))) assistant?.SubmitWords("What is the yellow lever?");
            GUILayout.EndHorizontal();

            // 6. Scrollable status / recognized question / Agnes reply / errors
            GUILayout.Space(4);
            scrollPos = GUILayout.BeginScrollView(scrollPos, GUILayout.ExpandHeight(true));
            if (assistant)
            {
                GUILayout.Label("<b>Status:</b> " + (assistant.statusText ? assistant.statusText.text : ""), RichLabel());
                GUILayout.Label("<b>Origin / Validation / Reason:</b> " + assistant.LastOrigin + " / " + assistant.LastValidation + " / " + assistant.LastReason, RichLabel());
                GUILayout.Label("<b>Whisper transcript:</b> " + (string.IsNullOrEmpty(assistant.DiagLastTranscript) ? "(none)" : assistant.DiagLastTranscript) +
                    " [HTTP " + assistant.DiagLastTranscribeHttp + "]", RichLabel());
                GUILayout.Label("<b>Question / Transcript:</b> " + (assistant.transcriptText ? assistant.transcriptText.text.Replace("\n", " ") : ""), RichLabel());
                GUILayout.Label("<b>Agnes Response:</b> " + (string.IsNullOrEmpty(assistant.DiagLastResponseText) ? (assistant.responseText ? assistant.responseText.text : "") : assistant.DiagLastResponseText), RichLabel());
                GUILayout.Label("<b>Instructor Panel Visible:</b> " + (safetyGate && safetyGate.HasActiveInstructorPanel) +
                    " | <b>Focus:</b> " + (string.IsNullOrEmpty(assistant.LastFocusTarget) ? "(none)" : assistant.LastFocusTarget) +
                    " | <b>Cue:</b> " + assistant.LastDeterministicCue + " " + assistant.LastDeterministicRule, RichLabel());
                if (!string.IsNullOrEmpty(assistant.DiagLastError))
                    GUILayout.Label("<color=#ff7766><b>Last Error:</b> " + assistant.DiagLastError + "</color>", RichLabel());
            }
            if (voiceInput && !string.IsNullOrEmpty(voiceInput.DiagLastMicStatus))
                GUILayout.Label("<b>Mic Diag:</b> " + voiceInput.DiagLastMicStatus, RichLabel());
            GUILayout.EndScrollView();

            GUILayout.EndArea();
        }

        static GUIStyle cachedRichLabel;
        static GUIStyle RichLabel()
        {
            if (cachedRichLabel == null)
            {
                cachedRichLabel = new GUIStyle(GUI.skin.label)
                {
                    richText = true,
                    wordWrap = true,
                    fontSize = 11,
                };
                cachedRichLabel.normal.textColor = new Color(0.92f, 0.96f, 1f);
            }
            return cachedRichLabel;
        }
    }
}
