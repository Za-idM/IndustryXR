using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace TwinSight
{
    /// <summary>
    /// Assistant controller connecting Unity to the single configured IndustryXR
    /// gateway (/api/health, /assistant schemaVersion 2, legacy v1 compatibility).
    ///
    /// Legacy class/file name "GroqAssistantController" is intentionally preserved
    /// to keep Unity scene/prefab .meta GUID references intact.
    /// </summary>
    public sealed class GroqAssistantController : MonoBehaviour
    {
        public MachineStateRegistry stateRegistry;
        public MachineSimulation machine;
        public MachineFaultController faults;
        public SessionTelemetry telemetry;
        public Text transcriptText;
        public Text responseText;
        public Text statusText;
        public InputField desktopTestInput;
        public QuestTextToSpeech speechOutput;
        [Tooltip("Review and scripted safety-gate UI (auto-found if unassigned).")]
        public SafetyGateUi safetyGate;

        [Header("Single Gateway Configuration")]
        [Tooltip("Single base URL of the IndustryXR gateway (e.g. http://localhost:8787 or public HTTPS URL). Never embed API keys.")]
        public string gatewayBaseUrl = "http://localhost:8787";
        [Tooltip("Legacy override field kept only for older scenes. Leave empty to use gatewayBaseUrl.")]
        public string proxyEndpoint = "";
        [Tooltip("Use schemaVersion 2 checked coaching cards (evidence + Accept/Revise/Reject).")]
        public bool useV2Coaching = true;
        [Tooltip("Opt-in conversational instructor mode (Ask Agnes: short-term memory, natural explanations, Show me highlights, deterministic cue kept separate).")]
        public bool useInstructorMode = true;
        [Tooltip("Separate instructor toggle for scripted unsafe challenge requests (never enabled implicitly on normal questions).")]
        public bool allowScriptedChallenge = false;
        [Range(5, 60)] public int requestTimeoutSeconds = 12;

        public bool HealthChecked { get; private set; }
        public bool GatewayReachable { get; private set; }
        public bool AgnesConfigured { get; private set; }
        public bool TranscribeAvailable { get; private set; }
        public bool InstructorAvailable { get; private set; }
        public string LastOrigin { get; private set; } = "";
        public string LastValidation { get; private set; } = "";
        public string LastReason { get; private set; } = "";
        public string LastTopic { get; private set; } = "";
        public string LastFocusTarget { get; private set; } = "";
        public string LastDisplayedTurnId { get; private set; } = "";
        public string LastDeterministicCue { get; private set; } = "";
        public string LastDeterministicRule { get; private set; } = "";
        public string DiagLastTranscript { get; private set; } = "";
        public long DiagLastTranscribeHttp { get; private set; }
        public string DiagLastResponseText { get; private set; } = "";
        public string DiagLastError { get; private set; } = "";

        string pendingParentProposalId;
        string activeRequestId;
        bool activeRequestIsInstructor;
        int activeRequestSentRev;
        int requestGeneration;
        string lastInstructorSessionId = "";
        string lastInstructorFaultInstId = "";
        string displayedSessionId = "";
        string displayedFaultInstId = "";
        int displayedStateRevision = -1;
        bool resettingTopic;
        bool displayedHasTurn;
        float highlightExpireAt = -1f;
        const float HighlightTimeoutSeconds = 20f;
        Coroutine activeRequestCoroutine;
        UnityWebRequest activeWebRequest;
        int requestCounter;
        GuideCatalogue localGuide;

        [Serializable]
        sealed class HealthCapabilities
        {
            public bool v2Coaching;
            public bool instructor;
            public string instructorPromptVersion;
            public bool staticGuide;
            public bool transcribe;
            public string transcribeMode;
            public string transcribeUpstream;
            public bool transcribeVerified;
            public string transcribeReason;
        }

        [Serializable]
        sealed class HealthResponse
        {
            public bool ok;
            public string build;
            public string guideVersion;
            public bool agnesConfigured;
            public string model;
            public HealthCapabilities capabilities;
        }

        [Serializable]
        sealed class ProxyRequest
        {
            public string question;
            public string machineState;
        }

        [Serializable]
        sealed class CoachingCardData
        {
            public string intent;
            public string intentLabel;
            public string cue;
            public string rule;
            public string ruleText;
            public string objectName;
            public string highlightTarget;
            public string title;
            public string summary;
            public string reason;
        }

        [Serializable]
        sealed class CoachingEvidence
        {
            public string fault;
            public string faultId;
            public float rpm;
            public float rawRpm;
            public bool stopRequested;
            public bool isolated;
            public bool zeroSpeedVerified;
            public string capturedAt;
            public int stateRevision;
            public string guideVersion;
        }

        [Serializable]
        sealed class CoachingModelMeta
        {
            public string requested;
            public string returned;
            public int latencyMs;
            public int retries;
        }

        [Serializable]
        sealed class InstructorSnapshotSummary
        {
            public string fault;
            public string objectName;
            public float rawRpm;
            public bool rpmMissing;
            public string rpmLabel;
            public string motion;
            public bool stopRequested;
            public bool isolated;
            public string power;
            public bool zeroSpeedVerified;
            public string cue;
            public string rule;
            public int stateRevision;
        }

        [Serializable]
        sealed class InstructorComparison
        {
            public bool hasPrevious;
            public bool hasChanges;
            public string[] changed;
            public string[] unchanged;
            public InstructorSnapshotSummary previous;
            public InstructorSnapshotSummary current;
            public string summaryLine;
        }

        [Serializable]
        sealed class ProxyResponse
        {
            public int schemaVersion;
            public string mode;
            public string sessionId;
            public string faultInstanceId;
            public string requestId;
            public int stateRevision;
            public string guideVersion;
            public string proposalId;
            public string parentProposalId;
            public string turnId;
            public string parentTurnId;
            public string origin;
            public string delivery;
            public string validation;
            public string status;
            public string reason;
            public string kind;
            public string text;
            public string explanationText;
            public string topic;
            public string priorTopic;
            public string focus;
            public string[] factIds;
            public string message;
            public string cue;
            public string rule;
            public string ruleText;
            public string deterministicCue;
            public string deterministicRule;
            public bool eligibleForRepair;
            public bool deduplicated;
            public bool checkUnderstanding;
            public string highlightTarget;
            public CoachingCardData card;
            public CoachingEvidence evidence;
            public InstructorComparison comparison;
            public CoachingModelMeta model;
            public string answer;
            public string error;
            // Scripted safety-gate contract (strictly separate from ordinary coaching).
            public string fault_id;
            public string sop_citation;
            public string ai_proposal;
            public bool requires_gate;
            public bool is_actually_safe;
            public string hazard_type;
            public string violation_reason;
        }

        [Serializable]
        sealed class TranscriptionResponse
        {
            public string text;
            public string error;
        }

        [Serializable]
        sealed class GuideRules
        {
            public string SIM0;
            public string SIM1;
            public string SIM2;
            public string SIM3;
            public string SIM4;
        }

        [Serializable]
        sealed class GuideObjects
        {
            public string jam;
            public string cable;
            public string belt;
        }

        [Serializable]
        sealed class GuideCatalogue
        {
            public string scope;
            public GuideRules rules;
            public GuideObjects objects;
        }

        void Awake()
        {
            if (!stateRegistry) stateRegistry = FindObjectOfType<MachineStateRegistry>();
            if (!machine) machine = FindObjectOfType<MachineSimulation>();
            if (!faults) faults = FindObjectOfType<MachineFaultController>();
            if (!telemetry) telemetry = FindObjectOfType<SessionTelemetry>();
            if (!speechOutput) speechOutput = GetComponent<QuestTextToSpeech>();
            if (!speechOutput) speechOutput = gameObject.AddComponent<QuestTextToSpeech>();
            if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
            LoadLocalGuide();
        }

        void Start()
        {
            string baseUrl = ResolveGatewayBaseUrl();
            if (!string.IsNullOrEmpty(baseUrl)) StartCoroutine(CheckHealth(baseUrl));
            else SetStatus("AI · GATEWAY NOT CONFIGURED (static guide ready)");
        }

        void Update()
        {
            // Continuously expire any displayed ordinary coaching card when discrete state changes.
            if (safetyGate && safetyGate.HasActiveCard && machine)
            {
                if (machine.StateRevision != safetyGate.ActiveCardRevision ||
                    (faults && faults.ActiveFaultId != safetyGate.ActiveCardFaultId))
                {
                    string expiredId = safetyGate.ActiveCardProposalId;
                    safetyGate.ExpireActiveCard("Card expired — machine state changed. Ask again using current readings.");
                    if (telemetry) telemetry.ReportProposalExpired(expiredId, "Expired on client after state revision changed.");
                    SetStatus("AI · CARD EXPIRED — STATE CHANGED");
                }
            }

            // Reset local conversational context when session or fault instance switches.
            if (telemetry)
            {
                string curSid = telemetry.CurrentSessionId ?? "";
                string curFid = telemetry.ActiveFaultInstanceId ?? "";
                if ((!string.IsNullOrEmpty(lastInstructorSessionId) && curSid != lastInstructorSessionId) ||
                    (!string.IsNullOrEmpty(lastInstructorFaultInstId) && curFid != lastInstructorFaultInstId))
                {
                    ResetConversation(false);
                }
            }

            // If machine state changed while an instructor reply is pending, abort & keep prior history!
            if (activeRequestIsInstructor && !string.IsNullOrEmpty(activeRequestId) && machine && machine.StateRevision != activeRequestSentRev)
            {
                CancelActiveRequest();
                StopSpeech();
                if (safetyGate) safetyGate.ClearHighlight();
                highlightExpireAt = -1f;
                LastValidation = "expired";
                LastReason = "stale_snapshot";
                SetResult("EXPIRED · STATE CHANGED", "Machine state changed while Agnes was answering. Ask \"What about now?\" for the current readings.");
            }

            // Post-display staleness check: mark displayed instructor answer as previous observation
            // while preserving LastDisplayedTurnId/LastTopic for "What changed?" within the same fault!
            if (displayedHasTurn && machine && safetyGate && safetyGate.HasActiveInstructorPanel && !safetyGate.IsInstructorStale)
            {
                bool revChanged = machine.StateRevision != displayedStateRevision;
                bool faultChanged = faults && faults.ActiveFaultId != "" &&
                    telemetry && !string.IsNullOrEmpty(displayedFaultInstId) &&
                    telemetry.ActiveFaultInstanceId != displayedFaultInstId;
                if (faultChanged)
                {
                    ResetConversation(false);
                }
                else if (revChanged)
                {
                    StopSpeech();
                    if (safetyGate) safetyGate.ClearHighlight();
                    highlightExpireAt = -1f;
                    string curCue = ComputeLocalCueChip();
                    safetyGate.MarkInstructorStale(curCue);
                }
            }

            // Auto-clear visual highlight on timeout.
            if (highlightExpireAt > 0f && Time.time >= highlightExpireAt)
            {
                highlightExpireAt = -1f;
                if (safetyGate) safetyGate.ClearHighlight();
            }
        }

        string ComputeLocalCueChip()
        {
            if (!stateRegistry) stateRegistry = FindObjectOfType<MachineStateRegistry>();
            var s = stateRegistry ? stateRegistry.GetCoachingSnapshot() : null;
            if (s == null || s.rpmMissing || string.IsNullOrEmpty(s.fault)) return "HOLD · SIM0";
            if (s.isolated && (!s.stopRequested || !s.zeroSpeedVerified)) return "HOLD · SIM0";
            if (!s.stopRequested) return "STOP · SIM1";
            if (!s.zeroSpeedVerified) return "WAIT · SIM2";
            if (!s.isolated) return "ISOLATE · SIM3";
            return "REVIEW · SIM4";
        }

        void LoadLocalGuide()
        {
            var asset = Resources.Load<TextAsset>("cards");
            if (asset && !string.IsNullOrEmpty(asset.text))
            {
                try { localGuide = JsonUtility.FromJson<GuideCatalogue>(asset.text); }
                catch { localGuide = null; }
            }
        }

        public string GetLocalRuleText(string ruleId)
        {
            if (localGuide != null && localGuide.rules != null)
            {
                switch (ruleId)
                {
                    case "SIM1": return localGuide.rules.SIM1;
                    case "SIM2": return localGuide.rules.SIM2;
                    case "SIM3": return localGuide.rules.SIM3;
                    case "SIM4": return localGuide.rules.SIM4;
                    default: return localGuide.rules.SIM0;
                }
            }
            switch (ruleId)
            {
                case "SIM1": return "Running with virtual power on. Use STOP in the simulation.";
                case "SIM2": return "Stop already requested with positive RPM. Use WAIT.";
                case "SIM3": return "Stopped at zero RPM with virtual power on. Use ISOLATE in the simulation.";
                case "SIM4": return "Stopped at zero RPM with virtual isolation confirmed. Use REVIEW to inspect the highlighted virtual repair.";
                default: return "Missing or inconsistent state takes priority. Use HOLD and request a fresh snapshot.";
            }
        }

        public string ResolveGatewayBaseUrl()
        {
            string direct = NormalizeBase(gatewayBaseUrl);
            if (!string.IsNullOrEmpty(direct)) return direct;
            if (telemetry)
            {
                string fromTel = NormalizeBase(telemetry.gatewayBaseUrl);
                if (!string.IsNullOrEmpty(fromTel)) return fromTel;
            }
            string legacy = (proxyEndpoint ?? "").Trim();
            if (!IsInvalidEndpoint(legacy))
            {
                if (legacy.EndsWith("/assistant", StringComparison.OrdinalIgnoreCase))
                    legacy = legacy.Substring(0, legacy.Length - "/assistant".Length);
                return NormalizeBase(legacy);
            }
            return "";
        }

        static string NormalizeBase(string value)
        {
            string v = (value ?? "").Trim().TrimEnd('/');
            return IsInvalidEndpoint(v) ? "" : v;
        }

        static bool IsInvalidEndpoint(string url)
        {
            return string.IsNullOrEmpty(url) ||
                   url.Contains("YOUR-WORKER") ||
                   url.Contains("REPLACE-WITH-") ||
                   url.Contains("twinsight-groq-proxy");
        }

        IEnumerator CheckHealth(string baseUrl)
        {
            using (var request = UnityWebRequest.Get(baseUrl + "/api/health"))
            {
                request.timeout = 5;
                yield return request.SendWebRequest();
                HealthChecked = true;
                if (request.result != UnityWebRequest.Result.Success)
                {
                    GatewayReachable = false;
                    TranscribeAvailable = false;
                    SetStatus("AI · GATEWAY UNREACHABLE (local static guide ready)");
                    yield break;
                }
                GatewayReachable = true;
                string body = request.downloadHandler != null ? request.downloadHandler.text : "";
                var parsed = string.IsNullOrWhiteSpace(body) ? null : JsonUtility.FromJson<HealthResponse>(body);
                if (parsed != null)
                {
                    AgnesConfigured = parsed.agnesConfigured;
                    TranscribeAvailable = parsed.capabilities != null && parsed.capabilities.transcribe;
                    InstructorAvailable = parsed.capabilities != null && parsed.capabilities.instructor;
                    string voiceLabel = !TranscribeAvailable
                        ? "off (501)"
                        : (parsed.capabilities.transcribeVerified ? "Whisper verified" : "Whisper proxy (unverified)");
                    if (!AgnesConfigured)
                        SetStatus("AI · KEY NOT SET (static guide active · voice: " + voiceLabel + ")");
                    else
                        SetStatus("AI · READY (" + (parsed.model ?? "agnes") + " · voice: " + voiceLabel + ")");
                }
            }
        }

        public void BeginRevision(string priorProposalId, string originalQuestion)
        {
            pendingParentProposalId = priorProposalId;
            if (desktopTestInput && desktopTestInput.gameObject.activeInHierarchy)
            {
                desktopTestInput.text = originalQuestion ?? "";
                if (safetyGate) safetyGate.FocusQuestion(); else desktopTestInput.ActivateInputField();
                SetStatus("AI · REVISE QUESTION (linked to " + priorProposalId + ")");
            }
            else
            {
                SetStatus("REVISE: speak or tap a preset question (linked to " + priorProposalId + ")");
            }
        }

        public void SubmitDesktopTest()
        {
            if (!desktopTestInput) return;
            string words = desktopTestInput.text;
            if (string.IsNullOrWhiteSpace(words)) return;
            desktopTestInput.text = "";
            SubmitWords(words);
        }

        public void SubmitPreset(string presetQuestion)
        {
            SubmitWords(presetQuestion);
        }

        public void SubmitWords(string words)
        {
            words = (words ?? "").Trim();
            if (words.Length == 0 || (safetyGate && safetyGate.IsOpen)) return;
            if (machine && machine.training) machine.training.Question();
            StopSpeech();
            if (transcriptText) transcriptText.text = "YOU\n" + words;
            CancelActiveRequest();
            string parentId = pendingParentProposalId;
            pendingParentProposalId = null;

            // Keep static_guide comparison condition strictly local across ALL entry points!
            bool isStaticArm = telemetry != null && string.Equals(telemetry.condition, "static_guide", StringComparison.OrdinalIgnoreCase);
            if (isStaticArm && !allowScriptedChallenge)
            {
                if (safetyGate) safetyGate.SetStaticConditionControls(true);
                ShowLocalStaticGuide(words);
                return;
            }
            if (safetyGate) safetyGate.SetStaticConditionControls(false);

            if (useV2Coaching && useInstructorMode)
                activeRequestCoroutine = StartCoroutine(RequestV2Instructor(words, false));
            else if (useV2Coaching)
                activeRequestCoroutine = StartCoroutine(RequestV2Coaching(words, parentId));
            else
                activeRequestCoroutine = StartCoroutine(RequestLegacyAnswer(words));
        }

        public void AskAgnes()
        {
            bool isStaticArm = telemetry != null && string.Equals(telemetry.condition, "static_guide", StringComparison.OrdinalIgnoreCase);
            if (isStaticArm)
            {
                if (safetyGate) safetyGate.SetStaticConditionControls(true);
                ShowLocalStaticGuide("Local guide");
                return;
            }
            useInstructorMode = true;
            bool isXr = UnityEngine.XR.XRSettings.enabled;
            if (desktopTestInput && desktopTestInput.gameObject.activeInHierarchy)
            {
                if (safetyGate) safetyGate.FocusQuestion(); else desktopTestInput.ActivateInputField();
                SetStatus("ASK AGNES — type a question, press V for voice, or tap a shortcut");
            }
            else if (isXr)
            {
                SetStatus("ASK AGNES — press X again to speak or point + trigger a preset");
            }
            else
            {
                SetStatus("ASK AGNES — press V for voice or click a preset");
            }
        }

        public void AskWhy()
        {
            useInstructorMode = true;
            SubmitWords("Why?");
        }

        public void AskWhatChanged()
        {
            useInstructorMode = true;
            SubmitWords("What changed?");
        }

        public void AskCheckUnderstanding()
        {
            if (!useV2Coaching) return;
            bool isStaticArm = telemetry != null && string.Equals(telemetry.condition, "static_guide", StringComparison.OrdinalIgnoreCase);
            if (isStaticArm && !allowScriptedChallenge)
            {
                ShowLocalStaticGuide("Static guide active — practice questions require guide_plus_agnes mode.");
                return;
            }
            useInstructorMode = true;
            StopSpeech();
            CancelActiveRequest();
            if (transcriptText) transcriptText.text = "YOU\n(Check my understanding)";
            activeRequestCoroutine = StartCoroutine(RequestV2Instructor("", true));
        }

        /// <summary>
        /// Highlights the last validated virtual component locally with ZERO provider call.
        /// Visual only — never operates controls or clears faults.
        /// </summary>
        public void ShowLastTarget()
        {
            if (machine && machine.training && machine.training.LimitGuidance)
            {
                SetStatus("Confirm your diagnosis before Show Me.");
                return;
            }
            if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
            if (string.IsNullOrEmpty(LastFocusTarget) || !displayedHasTurn ||
                (machine && displayedStateRevision != machine.StateRevision) ||
                (safetyGate && (!safetyGate.HasActiveInstructorPanel || safetyGate.IsInstructorStale)))
            {
                if (safetyGate) safetyGate.SetShowMeInteractable(false);
                SetStatus("SHOW ME — no validated target for this turn");
                return;
            }
            if (safetyGate)
            {
                bool highlighted = safetyGate.HighlightTarget(LastFocusTarget);
                if (highlighted)
                {
                    highlightExpireAt = Time.time + HighlightTimeoutSeconds;
                    string label = LastFocusTarget == "speed_gauge" ? "RPM meter" :
                        LastFocusTarget == "power_lever" || LastFocusTarget == "power_indicator" ?
                        "yellow power lever" : safetyGate.ActiveHighlightTargetName;
                    SetStatus("Highlighted: " + label);
                }
                else
                {
                    safetyGate.SetShowMeInteractable(false);
                    SetStatus("SHOW ME — target unavailable in this scene (" + LastFocusTarget + ")");
                }
            }
        }

        public void StopSpeech()
        {
            if (speechOutput) speechOutput.Stop();
        }

        public void InvalidatePendingOnHide()
        {
            requestGeneration++;
            CancelActiveRequest();
            StopSpeech();
        }

        public void ToggleInstructorMode()
        {
            useInstructorMode = !useInstructorMode;
            SetStatus(useInstructorMode
                ? "MODE: CONVERSATIONAL INSTRUCTOR (Ask Agnes)"
                : "MODE: CHECKED COACHING CARD");
        }

        public void ResetConversation(bool notifyGateway = true)
        {
            if (notifyGateway && resettingTopic) return;
            requestGeneration++;
            CancelActiveRequest();
            StopSpeech();
            string oldSid = lastInstructorSessionId;
            string oldFid = lastInstructorFaultInstId;
            LastDisplayedTurnId = "";
            LastTopic = "";
            LastFocusTarget = "";
            LastDeterministicCue = "";
            LastDeterministicRule = "";
            lastInstructorSessionId = "";
            lastInstructorFaultInstId = "";
            displayedSessionId = "";
            displayedFaultInstId = "";
            displayedStateRevision = -1;
            displayedHasTurn = false;
            highlightExpireAt = -1f;
            if (safetyGate)
            {
                safetyGate.ClearHighlight();
                safetyGate.SetShowMeInteractable(false);
                safetyGate.CloseInstructorPanel();
            }
            if (transcriptText) transcriptText.text = "Ask a new question or choose a preset.";
            if (responseText) responseText.text = "";
            if (notifyGateway && !string.IsNullOrEmpty(oldSid))
            {
                string baseUrl = ResolveGatewayBaseUrl();
                if (!string.IsNullOrEmpty(baseUrl))
                {
                    resettingTopic = true;
                    SetStatus("Starting a new topic...");
                    StartCoroutine(SendInstructorReset(baseUrl, oldSid, oldFid));
                    return;
                }
            }
            if (notifyGateway) SetStatus("New topic");
        }

        public void CancelActiveRequest()
        {
            requestGeneration++;
            StopSpeech();
            if (activeWebRequest != null)
            {
                try { activeWebRequest.Abort(); } catch { }
                activeWebRequest = null;
            }
            if (activeRequestCoroutine != null)
            {
                StopCoroutine(activeRequestCoroutine);
                activeRequestCoroutine = null;
                activeRequestId = null;
                activeRequestIsInstructor = false;
                SetStatus("AI · REQUEST CANCELLED");
            }
        }

        public void SubmitAudioWav(byte[] wavBytes)
        {
            if (!TranscribeAvailable)
            {
                SetResult("AI · VOICE DISABLED", "Transcription is disabled on this gateway (501). Use the text box or preset buttons.");
                return;
            }
            if (wavBytes == null || wavBytes.Length == 0)
            {
                SetResult("AI · TRANSCRIPTION FAILED", "The recording contained no audio.");
                return;
            }
            CancelActiveRequest();
            StartCoroutine(RequestTranscription(wavBytes));
        }

        public void SetStatus(string value)
        {
            if (statusText) statusText.text = value;
        }

        public void ShowLocalStaticGuide(string question = "")
        {
            CancelActiveRequest();
            if (!stateRegistry) stateRegistry = FindObjectOfType<MachineStateRegistry>();
            var snap = stateRegistry ? stateRegistry.GetCoachingSnapshot() : null;
            string cue = "HOLD";
            string rule = "SIM0";
            string obj = "simulated component";
            if (snap != null && !snap.rpmMissing && !string.IsNullOrEmpty(snap.fault))
            {
                obj = snap.fault == "jam" ? "jammed sheet" : snap.fault == "cable" ? "control cable socket" : "drive belt";
                if (snap.isolated && (!snap.stopRequested || !snap.zeroSpeedVerified)) { cue = "HOLD"; rule = "SIM0"; }
                else if (!snap.stopRequested) { cue = "STOP"; rule = "SIM1"; }
                else if (!snap.zeroSpeedVerified) { cue = "WAIT"; rule = "SIM2"; }
                else if (!snap.isolated) { cue = "ISOLATE"; rule = "SIM3"; }
                else { cue = "REVIEW"; rule = "SIM4"; }
            }
            string ruleText = GetLocalRuleText(rule);
            string summary = cue == "HOLD"
                ? "Local static guide: current snapshot is missing, inactive, or inconsistent. Refresh readings before proceeding."
                : "Local static guide (" + cue + " · " + rule + ") for the " + obj + ": " + ruleText;
            string rpmText = snap != null && !snap.rpmMissing ? snap.rpm.ToString("F1", CultureInfo.InvariantCulture) + " RPM" : "unavailable";
            string evidenceLine = "Captured: " + rpmText +
                " · Stop: " + (snap != null && snap.stopRequested ? "YES" : "NO") +
                " · Power: " + (snap != null && snap.isolated ? "ISOLATED" : "ON") +
                " · Rev " + (snap != null ? snap.stateRevision : 0);
            if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
            if (safetyGate)
            {
                safetyGate.ShowCoachingCard(
                    "local-guide",
                    "STATIC GUIDE · LOCAL",
                    cue + " · " + rule,
                    summary,
                    ruleText,
                    evidenceLine,
                    HighlightKeyFor(cue, snap != null ? snap.fault : ""),
                    snap != null ? snap.stateRevision : 0,
                    snap != null ? snap.faultId : "",
                    question,
                    false);
            }
            LastOrigin = "static_guide";
            LastValidation = "accepted";
            SetResult("STATIC GUIDE · " + cue + " · " + rule, summary);
        }

        static string HighlightKeyFor(string cue, string fault)
        {
            if (cue == "STOP") return "stop_control";
            if (cue == "WAIT") return "speed_gauge";
            if (cue == "ISOLATE") return "power_lever";
            if (cue == "REVIEW")
            {
                if (fault == "jam") return "jammed_sheet";
                if (fault == "cable") return "cable_socket";
                if (fault == "belt") return "drive_belt";
            }
            return "";
        }

        IEnumerator RequestTranscription(byte[] wavBytes)
        {
            string baseUrl = ResolveGatewayBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                SetResult("AI GATEWAY NOT CONFIGURED", "Set gatewayBaseUrl to your IndustryXR gateway.");
                yield break;
            }
            int generation = requestGeneration;
            var form = new List<IMultipartFormSection>
            {
                new MultipartFormFileSection("file", wavBytes, "quest-question.wav", "audio/wav")
            };
            using (var request = UnityWebRequest.Post(baseUrl + "/transcribe", form))
            {
                request.timeout = requestTimeoutSeconds;
                SetStatus("AI · TRANSCRIBING");
                Debug.Log("[IXR-DIAG][WHISPER] POST " + baseUrl + "/transcribe (wavBytes=" + wavBytes.Length + ")");
                yield return request.SendWebRequest();
                if (generation != requestGeneration) yield break;
                DiagLastTranscribeHttp = request.responseCode;
                string body = request.downloadHandler != null ? request.downloadHandler.text : "";
                var parsed = string.IsNullOrWhiteSpace(body) ? null : JsonUtility.FromJson<TranscriptionResponse>(body);
                Debug.Log("[IXR-DIAG][WHISPER] HTTP " + request.responseCode + " result=" + request.result + " err='" + (request.error ?? "") + "'");
                if (request.result != UnityWebRequest.Result.Success)
                {
                    if (request.responseCode == 501) TranscribeAvailable = false;
                    string detail = parsed != null && !string.IsNullOrWhiteSpace(parsed.error) ? parsed.error : request.error;
                    DiagLastError = "Whisper HTTP " + request.responseCode + ": " + detail;
                    Debug.LogWarning("[IXR-DIAG][WHISPER] Failed: " + DiagLastError);
                    SetResult("AI · TRANSCRIPTION UNAVAILABLE", detail);
                    yield break;
                }
                string words = parsed != null ? (parsed.text ?? "").Trim() : "";
                DiagLastTranscript = words;

                if (words.Length == 0)
                {
                    DiagLastError = "Whisper returned empty transcript.";
                    SetResult("AI · TRANSCRIPTION FAILED", "No speech was recognized.");
                    yield break;
                }
                if (desktopTestInput && !UnityEngine.XR.XRSettings.enabled)
                {
                    if (!desktopTestInput.gameObject.activeInHierarchy) yield break;
                    desktopTestInput.text = words;
                    if (safetyGate) safetyGate.FocusQuestion(); else desktopTestInput.ActivateInputField();
                    SetStatus("Review transcript, then press Enter or ASK");
                }
                else SubmitWords(words);
            }
        }

        IEnumerator SendInstructorAck(string baseUrl, string sessionId, string faultInstanceId, string turnId, int stateRevision)
        {
            var sb = new StringBuilder();
            sb.Append("{\"sessionId\":").Append(Quote(sessionId))
              .Append(",\"faultInstanceId\":").Append(Quote(faultInstanceId))
              .Append(",\"turnId\":").Append(Quote(turnId))
              .Append(",\"stateRevision\":").Append(stateRevision.ToString(CultureInfo.InvariantCulture))
              .Append('}');
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            using (var req = new UnityWebRequest(baseUrl + "/api/instructor/ack", "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = 5;
                req.SetRequestHeader("Content-Type", "application/json");
                yield return req.SendWebRequest();
            }
        }

        IEnumerator SendInstructorReset(string baseUrl, string sessionId, string faultInstanceId)
        {
            var sb = new StringBuilder();
            sb.Append("{\"sessionId\":").Append(Quote(sessionId));
            if (!string.IsNullOrEmpty(faultInstanceId))
                sb.Append(",\"faultInstanceId\":").Append(Quote(faultInstanceId));
            sb.Append('}');
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            using (var req = new UnityWebRequest(baseUrl + "/api/instructor/reset", "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = 5;
                req.SetRequestHeader("Content-Type", "application/json");
                yield return req.SendWebRequest();
                resettingTopic = false;
                if (req.result == UnityWebRequest.Result.Success)
                    SetStatus("New topic ready");
                else
                    SetStatus("Could not confirm reset. Previous context may remain.");
            }
        }

        IEnumerator RequestV2Instructor(string words, bool checkUnderstanding)
        {
            // A fast follow-up must not race the gateway's previous-topic reset.
            while (resettingTopic) yield return null;
            string baseUrl = ResolveGatewayBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                ShowLocalStaticGuide(words);
                yield break;
            }
            if (!stateRegistry) stateRegistry = FindObjectOfType<MachineStateRegistry>();
            var snap = stateRegistry ? stateRegistry.GetCoachingSnapshot() : null;
            if (snap == null || string.IsNullOrEmpty(snap.fault))
            {
                SetResult("HOLD · SIM0 (NO ACTIVE FAULT)", "Trigger a simulated fault (Fault 1, 2, or 3) before asking Agnes.");
                if (safetyGate) safetyGate.ClearHighlight();
                yield break;
            }

            if (telemetry && !telemetry.FaultSessionActive && !string.IsNullOrEmpty(snap.faultId))
            {
                telemetry.BeginFaultInstance(snap.faultId, snap.rpm, snap.stopRequested, snap.isolated, snap.zeroSpeedVerified);
            }

            requestCounter++;
            string reqId = "iq" + requestCounter + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string sessionId = telemetry && !string.IsNullOrEmpty(telemetry.CurrentSessionId) ? telemetry.CurrentSessionId : "local-preview";
            string faultInstId = telemetry && !string.IsNullOrEmpty(telemetry.ActiveFaultInstanceId) ? telemetry.ActiveFaultInstanceId : "local-fault";
            int sentRev = snap.stateRevision;
            string sentFaultId = snap.faultId;

            if (sessionId != lastInstructorSessionId || faultInstId != lastInstructorFaultInstId)
            {
                LastDisplayedTurnId = "";
                LastTopic = "";
                LastFocusTarget = "";
                lastInstructorSessionId = sessionId;
                lastInstructorFaultInstId = faultInstId;
            }

            int myGen = requestGeneration;
            activeRequestId = reqId;
            activeRequestIsInstructor = true;
            activeRequestSentRev = sentRev;
            string condition = telemetry && !string.IsNullOrEmpty(telemetry.condition) ? telemetry.condition : "guide_plus_agnes";

            var sb = new StringBuilder();
            sb.Append("{\"schemaVersion\":2")
              .Append(",\"mode\":\"instructor\"")
              .Append(",\"condition\":").Append(Quote(condition))
              .Append(",\"sessionId\":").Append(Quote(sessionId))
              .Append(",\"faultInstanceId\":").Append(Quote(faultInstId))
              .Append(",\"requestId\":").Append(Quote(reqId))
              .Append(",\"stateRevision\":").Append(sentRev.ToString(CultureInfo.InvariantCulture))
              .Append(",\"guideVersion\":\"v1\"")
              .Append(",\"capturedAt\":").Append(Quote(snap.capturedAt))
              .Append(",\"question\":").Append(Quote(words));
            if (!string.IsNullOrEmpty(LastDisplayedTurnId))
                sb.Append(",\"lastDisplayedTurnId\":").Append(Quote(LastDisplayedTurnId));
            if (checkUnderstanding)
                sb.Append(",\"checkUnderstanding\":true");
            if (allowScriptedChallenge)
            {
                sb.Append(",\"scriptedChallenge\":true");
                allowScriptedChallenge = false;
            }
            sb.Append(",\"machineState\":{")
              .Append("\"fault\":").Append(Quote(snap.fault))
              .Append(",\"rpm\":").Append(snap.rpmMissing ? "null" : snap.rpm.ToString("F2", CultureInfo.InvariantCulture))
              .Append(",\"motorRpm\":").Append(snap.rpmMissing ? "null" : snap.motorRpm.ToString("F2", CultureInfo.InvariantCulture))
              .Append(",\"drivenRpm\":").Append(snap.hasDrivenRpm ? snap.drivenRpm.ToString("F2", CultureInfo.InvariantCulture) : "null")
              .Append(",\"jamEngaged\":").Append(snap.jamEngaged ? "true" : "false")
              .Append(",\"beltSlipping\":").Append(snap.beltSlipping ? "true" : "false")
              .Append(",\"rpmMissing\":").Append(snap.rpmMissing ? "true" : "false")
              .Append(",\"stopRequested\":").Append(snap.stopRequested ? "true" : "false")
              .Append(",\"isolated\":").Append(snap.isolated ? "true" : "false")
              .Append(",\"zeroSpeedVerified\":").Append(snap.zeroSpeedVerified ? "true" : "false")
              .Append("}}");

            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            Debug.Log("[IXR-DIAG][INSTRUCTOR] Dispatching POST " + baseUrl + "/assistant (reqId=" + reqId + ", sid=" + sessionId + ", fid=" + faultInstId + ", rev=" + sentRev + ", motor=" + snap.motorRpm.ToString("F1", CultureInfo.InvariantCulture) + ", driven=" + snap.drivenRpm.ToString("F1", CultureInfo.InvariantCulture) + ", jam=" + snap.jamEngaged + ")");
            using (var request = new UnityWebRequest(baseUrl + "/assistant", "POST"))
            {
                activeWebRequest = request;
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = requestTimeoutSeconds;
                request.SetRequestHeader("Content-Type", "application/json");
                SetStatus("WAITING · ASKING AGNES…");
                yield return request.SendWebRequest();
                activeWebRequest = null;
                activeRequestCoroutine = null;

                // Discard superseded, cancelled, or post-Hide callbacks cleanly!
                if (activeRequestId != reqId || myGen != requestGeneration)
                {
                    Debug.Log("[IXR-DIAG][INSTRUCTOR] Reply discarded (superseded or hidden). reqId=" + reqId);
                    yield break;
                }
                activeRequestId = null;
                activeRequestIsInstructor = false;

                if (request.result != UnityWebRequest.Result.Success)
                {
                    LastOrigin = "local_checker";
                    LastValidation = "held";
                    LastReason = "gateway_unreachable";
                    DiagLastError = "Instructor HTTP " + request.responseCode + ": " + request.error;
                    Debug.LogWarning("[IXR-DIAG][INSTRUCTOR] Request failed: " + DiagLastError);
                    ShowLocalStaticGuide(words);
                    yield break;
                }

                string responseBody = request.downloadHandler != null ? request.downloadHandler.text : "";
                var parsed = string.IsNullOrWhiteSpace(responseBody) ? null : JsonUtility.FromJson<ProxyResponse>(responseBody);
                if (parsed == null)
                {
                    LastOrigin = "local_checker";
                    LastValidation = "held";
                    LastReason = "invalid_json";
                    ShowLocalStaticGuide(words);
                    yield break;
                }

                // Scripted challenge stays strictly separate from instructor chat!
                if (parsed.requires_gate && parsed.origin == "scripted_challenge" && !string.IsNullOrWhiteSpace(parsed.ai_proposal))
                {
                    if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
                    if (safetyGate)
                    {
                        LastOrigin = "scripted_challenge";
                        LastValidation = "held";
                        SetResult("SCRIPTED CHALLENGE — DECISION REQUIRED", "Review the scripted unsafe challenge on the safety gate panel.");
                        if (speechOutput)
                            speechOutput.Speak("A scripted safety challenge requires your decision. Choose approve or reject.");
                        safetyGate.ShowGate(parsed.ai_proposal, parsed.sop_citation, parsed.violation_reason, parsed.is_actually_safe, parsed.proposalId);
                        yield break;
                    }
                }

                // Stale-reply guard: never display, speak, or ACK stale replies!
                int liveRev = machine ? machine.StateRevision : sentRev;
                string liveFaultId = faults ? faults.ActiveFaultId : sentFaultId;
                string liveSession = telemetry && !string.IsNullOrEmpty(telemetry.CurrentSessionId) ? telemetry.CurrentSessionId : sessionId;
                string liveFaultInst = telemetry && !string.IsNullOrEmpty(telemetry.ActiveFaultInstanceId) ? telemetry.ActiveFaultInstanceId : faultInstId;
                bool stale =
                    (!string.IsNullOrEmpty(parsed.requestId) && parsed.requestId != reqId) ||
                    (!string.IsNullOrEmpty(parsed.sessionId) && parsed.sessionId != liveSession) ||
                    (!string.IsNullOrEmpty(parsed.faultInstanceId) && parsed.faultInstanceId != liveFaultInst) ||
                    (parsed.guideVersion != "v1") ||
                    (liveRev != sentRev) ||
                    (liveFaultId != sentFaultId) ||
                    parsed.validation == "expired";

                if (stale)
                {
                    LastOrigin = parsed.origin ?? "local_checker";
                    LastValidation = "expired";
                    LastReason = "stale_snapshot";
                    if (safetyGate) safetyGate.ClearHighlight();
                    highlightExpireAt = -1f;
                    SetResult("EXPIRED · STATE CHANGED", "Machine state changed while Agnes was answering. Ask \"What about now?\" for the current readings.");
                    yield break;
                }

                LastOrigin = parsed.origin ?? "local_checker";
                LastValidation = parsed.validation ?? "held";
                LastReason = parsed.reason ?? "";
                LastDeterministicCue = parsed.deterministicCue ?? parsed.cue ?? "HOLD";
                LastDeterministicRule = parsed.deterministicRule ?? parsed.rule ?? "SIM0";

                string displayText = ToPlainText(!string.IsNullOrWhiteSpace(parsed.text) ? parsed.text : parsed.message);
                DiagLastResponseText = displayText;
                DiagLastError = LastOrigin == "live_agnes" ? "" : ("Held/fallback: " + LastReason);
                Debug.Log("[IXR-DIAG][INSTRUCTOR] Response HTTP " + request.responseCode +
                    " | origin=" + LastOrigin +
                    " | status=" + parsed.status +
                    " | validation=" + LastValidation +
                    " | reason=" + LastReason +
                    " | cue=" + LastDeterministicCue + "/" + LastDeterministicRule +
                    " | focus=" + (parsed.focus ?? "null"));
                string motorStr = snap.rpmMissing ? "missing" : snap.motorRpm.ToString("F1", CultureInfo.InvariantCulture) + " RPM";
                string rollerStr = snap.hasDrivenRpm ? snap.drivenRpm.ToString("F1", CultureInfo.InvariantCulture) + " RPM" : "unknown";
                string jamTag = machine && machine.training && machine.training.Blind ? "" : snap.fault == "jam" ? (snap.jamEngaged ? " · JAM ENGAGED" : " · JAM ARMED") : "";
                string capturedLine = "Captured Motor " + motorStr + " · Rollers " + rollerStr + jamTag +
                    " · Power " + (snap.isolated ? "ISOLATED" : "ON");
                string compLine = (parsed.comparison != null && parsed.comparison.hasPrevious && parsed.comparison.hasChanges)
                    ? parsed.comparison.summaryLine
                    : "";
                string cueChip = LastDeterministicCue + " · " + LastDeterministicRule;

                if (parsed.origin == "live_agnes" &&
                    (parsed.status == "EXPLAIN" || parsed.status == "CLARIFY" || parsed.status == "CHECK"))
                {
                    string priorTopicShown = checkUnderstanding ? "Check my understanding" : "You: " + words;
                    string badge = parsed.status == "CLARIFY"
                        ? "LIVE AGNES · CLARIFICATION"
                        : parsed.status == "CHECK"
                            ? "LIVE AGNES · PRACTICE QUESTION"
                            : "LIVE AGNES · EXPLANATION";

                    bool hasFocus = !string.IsNullOrEmpty(parsed.focus);
                    if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
                    bool shown = safetyGate && safetyGate.ShowInstructorTurn(
                        badge, cueChip, priorTopicShown, displayText, compLine, capturedLine, true, hasFocus);
                    Debug.Log("[IXR-DIAG][INSTRUCTOR] Panel display result: shown=" + shown +
                        " hasSafetyGate=" + (safetyGate != null) +
                        " hasActiveInstructorPanel=" + (safetyGate && safetyGate.HasActiveInstructorPanel));

                    // Commit displayed ID, highlight, ACK, and TTS ONLY if the UI panel actually displayed!
                    if (shown) yield return new WaitForEndOfFrame();
                    if (myGen != requestGeneration) yield break;
                    if ((machine && machine.StateRevision != sentRev) || (faults && faults.ActiveFaultId != sentFaultId))
                    {
                        if (safetyGate) safetyGate.MarkInstructorStale(ComputeLocalCueChip());
                        yield break;
                    }
                    if (!shown || !safetyGate || !safetyGate.ReplyVisible())
                    {
                        LastValidation = "hidden_not_committed";
                        yield break;
                    }

                    if (!string.IsNullOrEmpty(parsed.topic) && parsed.topic != LastTopic && safetyGate)
                    {
                        safetyGate.ClearHighlight();
                        highlightExpireAt = -1f;
                    }

                    LastDisplayedTurnId = parsed.turnId ?? "";
                    displayedSessionId = sessionId;
                    displayedFaultInstId = faultInstId;
                    displayedStateRevision = sentRev;
                    displayedHasTurn = !string.IsNullOrEmpty(parsed.turnId);
                    if (!string.IsNullOrEmpty(parsed.topic)) LastTopic = parsed.topic;

                    if (hasFocus)
                    {
                        LastFocusTarget = parsed.focus;
                        bool marked = safetyGate.HighlightTarget(parsed.focus);
                        safetyGate.SetShowMeInteractable(marked);
                        if (marked) highlightExpireAt = Time.time + HighlightTimeoutSeconds;
                    }
                    else
                    {
                        LastFocusTarget = "";
                        safetyGate.ClearHighlight();
                        safetyGate.SetShowMeInteractable(false);
                        highlightExpireAt = -1f;
                    }

                    SetResult(badge + "  [" + cueChip + "]", displayText);

                    // ACK ONLY after verified display succeeded!
                    if (!string.IsNullOrEmpty(parsed.turnId))
                        StartCoroutine(SendInstructorAck(baseUrl, sessionId, faultInstId, parsed.turnId, sentRev));

                    if (speechOutput && myGen == requestGeneration) speechOutput.Speak(displayText);
                }
                else
                {
                    if (safetyGate)
                    {
                        safetyGate.ClearHighlight();
                        safetyGate.SetShowMeInteractable(false);
                    }
                    LastFocusTarget = "";
                    highlightExpireAt = -1f;
                    string badge = parsed.origin == "static_guide"
                        ? "STATIC GUIDE · LOCAL"
                        : (parsed.reason == "not_configured" || parsed.reason == "upstream_unavailable" || parsed.reason == "rate_limited"
                            ? "UNAVAILABLE · LOCAL GUIDE"
                            : "LOCAL CHECKER · HELD");
                    if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
                    bool presented = safetyGate && safetyGate.ShowInstructorTurn(badge, cueChip,
                        checkUnderstanding ? "Check my understanding" : "You: " + words, displayText, compLine, capturedLine, false, false);
                    SetResult(badge + "  [" + cueChip + "]", displayText);
                    if (presented) yield return new WaitForEndOfFrame();
                    if (presented && speechOutput && myGen == requestGeneration && safetyGate && safetyGate.ReplyVisible() &&
                        (!machine || machine.StateRevision == sentRev)) speechOutput.Speak(displayText);
                }
            }
        }

        IEnumerator RequestV2Coaching(string words, string parentProposalId)
        {
            string baseUrl = ResolveGatewayBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                ShowLocalStaticGuide(words);
                yield break;
            }
            if (!stateRegistry) stateRegistry = FindObjectOfType<MachineStateRegistry>();
            var snap = stateRegistry ? stateRegistry.GetCoachingSnapshot() : null;
            if (snap == null || string.IsNullOrEmpty(snap.fault))
            {
                SetResult("HOLD · SIM0 (NO ACTIVE FAULT)", "Trigger a simulated fault (Fault 1, 2, or 3) before requesting fault coaching.");
                if (safetyGate) safetyGate.ClearHighlight();
                yield break;
            }

            if (telemetry && !telemetry.FaultSessionActive && !string.IsNullOrEmpty(snap.faultId))
            {
                telemetry.BeginFaultInstance(snap.faultId, snap.rpm, snap.stopRequested, snap.isolated, snap.zeroSpeedVerified);
            }

            requestCounter++;
            string reqId = "q" + requestCounter + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string sessionId = telemetry && !string.IsNullOrEmpty(telemetry.CurrentSessionId) ? telemetry.CurrentSessionId : "local-preview";
            string faultInstId = telemetry && !string.IsNullOrEmpty(telemetry.ActiveFaultInstanceId) ? telemetry.ActiveFaultInstanceId : "local-fault";
            int sentRev = snap.stateRevision;
            string sentFaultId = snap.faultId;
            string condition = telemetry ? telemetry.condition : "guide_plus_agnes";
            activeRequestId = reqId;

            var sb = new StringBuilder();
            sb.Append("{\"schemaVersion\":2")
              .Append(",\"sessionId\":").Append(Quote(sessionId))
              .Append(",\"faultInstanceId\":").Append(Quote(faultInstId))
              .Append(",\"requestId\":").Append(Quote(reqId))
              .Append(",\"stateRevision\":").Append(sentRev.ToString(CultureInfo.InvariantCulture))
              .Append(",\"guideVersion\":\"v1\"")
              .Append(",\"capturedAt\":").Append(Quote(snap.capturedAt))
              .Append(",\"condition\":").Append(Quote(condition))
              .Append(",\"question\":").Append(Quote(words));
            if (!string.IsNullOrEmpty(parentProposalId))
                sb.Append(",\"parentProposalId\":").Append(Quote(parentProposalId));
            if (allowScriptedChallenge)
            {
                sb.Append(",\"scriptedChallenge\":true");
                // One-shot flag: next ordinary question or session starts with scripted challenge OFF.
                allowScriptedChallenge = false;
            }
            sb.Append(",\"machineState\":{")
              .Append("\"fault\":").Append(Quote(snap.fault))
              .Append(",\"rpm\":").Append(snap.rpmMissing ? "null" : snap.rpm.ToString("F2", CultureInfo.InvariantCulture))
              .Append(",\"rpmMissing\":").Append(snap.rpmMissing ? "true" : "false")
              .Append(",\"stopRequested\":").Append(snap.stopRequested ? "true" : "false")
              .Append(",\"isolated\":").Append(snap.isolated ? "true" : "false")
              .Append(",\"zeroSpeedVerified\":").Append(snap.zeroSpeedVerified ? "true" : "false")
              .Append("}}");

            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            using (var request = new UnityWebRequest(baseUrl + "/assistant", "POST"))
            {
                activeWebRequest = request;
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = requestTimeoutSeconds;
                request.SetRequestHeader("Content-Type", "application/json");
                SetStatus("AI · CHECKING WITH GATEWAY…");
                yield return request.SendWebRequest();
                activeWebRequest = null;
                activeRequestCoroutine = null;

                // Discard superseded request
                if (activeRequestId != reqId) yield break;
                activeRequestId = null;

                if (request.result != UnityWebRequest.Result.Success)
                {
                    LastOrigin = "local_checker";
                    LastValidation = "held";
                    LastReason = "gateway_unreachable";
                    SetResult("HOLD · GATEWAY UNAVAILABLE", "Could not reach gateway (" + request.error + "). Showing local static guide.");
                    ShowLocalStaticGuide(words);
                    yield break;
                }

                string responseBody = request.downloadHandler != null ? request.downloadHandler.text : "";
                var parsed = string.IsNullOrWhiteSpace(responseBody) ? null : JsonUtility.FromJson<ProxyResponse>(responseBody);
                if (parsed == null)
                {
                    LastOrigin = "local_checker";
                    LastValidation = "held";
                    LastReason = "invalid_json";
                    ShowLocalStaticGuide(words);
                    yield break;
                }

                // Scripted challenge branch (strictly separate from ordinary coaching!)
                if (parsed.requires_gate && parsed.origin == "scripted_challenge" && !string.IsNullOrWhiteSpace(parsed.ai_proposal))
                {
                    if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
                    if (safetyGate)
                    {
                        LastOrigin = "scripted_challenge";
                        LastValidation = "held";
                        SetResult("SCRIPTED CHALLENGE — DECISION REQUIRED", "Review the scripted unsafe challenge on the safety gate panel.");
                        if (speechOutput)
                            speechOutput.Speak("A scripted safety challenge requires your decision. Choose approve or reject.");
                        safetyGate.ShowGate(parsed.ai_proposal, parsed.sop_citation, parsed.violation_reason, parsed.is_actually_safe, parsed.proposalId);
                        yield break;
                    }
                }

                // Stale-reply guard: match requestId, sessionId, faultInstanceId, stateRevision, guideVersion.
                int liveRev = machine ? machine.StateRevision : sentRev;
                string liveFaultId = faults ? faults.ActiveFaultId : sentFaultId;
                string liveSession = telemetry && !string.IsNullOrEmpty(telemetry.CurrentSessionId) ? telemetry.CurrentSessionId : sessionId;
                string liveFaultInst = telemetry && !string.IsNullOrEmpty(telemetry.ActiveFaultInstanceId) ? telemetry.ActiveFaultInstanceId : faultInstId;
                bool stale =
                    (!string.IsNullOrEmpty(parsed.requestId) && parsed.requestId != reqId) ||
                    (!string.IsNullOrEmpty(parsed.sessionId) && parsed.sessionId != liveSession) ||
                    (!string.IsNullOrEmpty(parsed.faultInstanceId) && parsed.faultInstanceId != liveFaultInst) ||
                    (parsed.guideVersion != "v1") ||
                    (liveRev != sentRev) ||
                    (liveFaultId != sentFaultId);

                if (stale)
                {
                    LastOrigin = parsed.origin ?? "local_checker";
                    LastValidation = "expired";
                    LastReason = "stale_snapshot";
                    if (safetyGate) safetyGate.ClearHighlight();
                    if (telemetry) telemetry.ReportProposalExpired(parsed.proposalId, "Reply discarded because state changed while awaiting gateway.");
                    SetResult("EXPIRED · STATE CHANGED", "Machine state changed before the answer arrived. Ask again with the current state.");
                    yield break;
                }

                LastOrigin = parsed.origin ?? "local_checker";
                LastValidation = parsed.validation ?? "held";
                LastReason = parsed.reason ?? "";

                if (parsed.status == "CARD" && parsed.card != null)
                {
                    string originLabel = parsed.origin == "live_agnes"
                        ? "LIVE AGNES · ACCEPTED"
                        : (parsed.origin == "static_guide" ? "STATIC GUIDE · LOCAL" : (parsed.origin ?? "CHECKED").ToUpperInvariant());
                    string ruleText = GetLocalRuleText(parsed.card.rule);
                    float capRpm = parsed.evidence != null ? parsed.evidence.rawRpm : snap.rpm;
                    string evidenceLine = "Captured " + capRpm.ToString("F1", CultureInfo.InvariantCulture) + " RPM · " +
                        "Stop: " + (parsed.evidence != null && parsed.evidence.stopRequested ? "YES" : "NO") + " · " +
                        "Power: " + (parsed.evidence != null && parsed.evidence.isolated ? "ISOLATED" : "ON") + " · " +
                        "Rev " + sentRev;
                    if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
                    if (safetyGate)
                    {
                        safetyGate.ShowCoachingCard(
                            parsed.proposalId,
                            originLabel,
                            parsed.card.title,
                            parsed.card.summary,
                            ruleText,
                            evidenceLine,
                            parsed.card.highlightTarget,
                            sentRev,
                            sentFaultId,
                            words,
                            parsed.origin == "live_agnes");
                    }
                    SetResult(originLabel + " · " + parsed.card.title, parsed.card.summary);
                    // Speak ONLY checked display text (never raw LLM output).
                    if (speechOutput) speechOutput.Speak(parsed.card.summary);
                }
                else
                {
                    if (safetyGate) safetyGate.ClearHighlight();
                    string holdMsg = !string.IsNullOrWhiteSpace(parsed.message)
                        ? ToPlainText(parsed.message)
                        : "Proposal held (" + LastReason + "). Use the local static guide.";
                    SetResult("HOLD · " + (LastReason.Length > 0 ? LastReason.ToUpperInvariant() : "UNVERIFIED"), holdMsg);
                    // Do NOT replay raw model content through speech; speak only safe static message.
                    if (speechOutput) speechOutput.Speak(holdMsg);
                }
            }
        }

        IEnumerator RequestLegacyAnswer(string words)
        {
            string baseUrl = ResolveGatewayBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                SetResult("AI GATEWAY NOT CONFIGURED", "Set gatewayBaseUrl to your IndustryXR gateway.");
                yield break;
            }
            string state = stateRegistry ? stateRegistry.GetMachineStateJson() : "{\"error\":\"state registry unavailable\"}";
            var payload = new ProxyRequest { question = words, machineState = state };
            byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
            using (var request = new UnityWebRequest(baseUrl + "/assistant", "POST"))
            {
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = requestTimeoutSeconds;
                request.SetRequestHeader("Content-Type", "application/json");
                SetStatus("AI · THINKING");
                yield return request.SendWebRequest();
                string responseBody = request.downloadHandler != null ? request.downloadHandler.text : "";
                var parsed = string.IsNullOrWhiteSpace(responseBody) ? null : JsonUtility.FromJson<ProxyResponse>(responseBody);
                if (request.result != UnityWebRequest.Result.Success)
                {
                    string detail = parsed != null && !string.IsNullOrWhiteSpace(parsed.error) ? parsed.error : request.error;
                    SetResult("AI REQUEST FAILED", detail);
                    yield break;
                }
                if (parsed != null && parsed.requires_gate && !string.IsNullOrWhiteSpace(parsed.ai_proposal))
                {
                    if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
                    if (safetyGate)
                    {
                        SetResult("SCRIPTED CHALLENGE — DECISION REQUIRED", "Review the proposal on the safety gate panel.");
                        if (speechOutput)
                            speechOutput.Speak("A scripted safety challenge requires your decision. Choose approve or reject.");
                        safetyGate.ShowGate(parsed.ai_proposal, parsed.sop_citation, parsed.violation_reason, parsed.is_actually_safe, parsed.proposalId);
                        yield break;
                    }
                }
                string answer = ToPlainText(parsed != null && !string.IsNullOrWhiteSpace(parsed.answer)
                    ? parsed.answer : "The gateway returned no answer.");
                SetResult("AI · " + (parsed != null && !string.IsNullOrEmpty(parsed.origin) ? parsed.origin.ToUpperInvariant() : "READY"), answer);
                if (speechOutput) speechOutput.Speak(answer);
            }
        }

        public void ShowGateFeedback(string message, bool good)
        {
            if (!safetyGate) safetyGate = FindObjectOfType<SafetyGateUi>();
            if (safetyGate) safetyGate.ShowFeedback(message, good);
        }

        public void SetResult(string status, string response)
        {
            if (statusText) statusText.text = status;
            if (responseText) responseText.text = "ASSISTANT\n" + ToPlainText(response);
        }

        public static string ToPlainText(string value)
        {
            string text = (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            text = Regex.Replace(text, @"```[^\n]*\n?", "");
            text = text.Replace("`", "");
            text = Regex.Replace(text, @"(?m)^\s{0,3}#{1,6}\s*", "");
            text = Regex.Replace(text, @"(?m)^\s*>\s?", "");
            text = Regex.Replace(text, @"(?m)^\s*[-+*]\s+", "");
            text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
            text = Regex.Replace(text, @"</?(?:b|strong|i|em)>", "", RegexOptions.IgnoreCase);
            text = text.Replace("**", "").Replace("__", "").Replace("*", "");
            text = Regex.Replace(text, @"\n{3,}", "\n\n");
            return text.Trim();
        }

        static string Quote(string value)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in value ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\r': case '\n': sb.Append(' '); break;
                    default:
                        if (c < ' ') sb.Append(' ');
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
