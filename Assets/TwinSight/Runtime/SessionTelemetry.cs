using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace TwinSight
{
    /// <summary>
    /// Round 3 fault-scoped session telemetry bridge.
    ///
    /// Emits structured, sequenced events (v: 1, sessionId, faultInstanceId,
    /// seq, eventId, monotonic elapsedMs, stateRevision, type, payload) to
    /// POST /api/log-event with a bounded local retry queue.
    ///
    /// Pre-fault power cycling is strictly ignored (no LOTO/zero credit before
    /// a fault instance opens). Power restoration invalidates readiness.
    /// Retries open a brand-new sessionId with parentSessionId set so prior
    /// session history remains immutable on the gateway.
    /// </summary>
    public sealed class SessionTelemetry : MonoBehaviour
    {
        [Tooltip("Single base URL of the IndustryXR gateway, e.g. https://HOST or http://localhost:8787")]
        public string gatewayBaseUrl = "http://localhost:8787";
        [Tooltip("Display name recorded on the session report.")]
        public string traineeName = "Demo Operator (Judge-in-the-Loop)";
        [Tooltip("Session mode: assessment (uses timeLimitSec) or practice (no deadline).")]
        public string sessionMode = "assessment";
        [Tooltip("Comparison condition: guide_plus_agnes or static_guide.")]
        public string condition = "guide_plus_agnes";
        [Tooltip("Proposed pilot time limit in seconds for assessment mode (0 disables).")]
        public int timeLimitSec = 180;
        [Tooltip("Guide version matched with gateway/eval/cards.json.")]
        public string guideVersion = "v1";
        [Tooltip("Build identifier stamped on new sessions.")]
        public string buildId = "round3-unity-dev";
        [Tooltip("Log every event to the Unity console.")]
        public bool verboseLogs = true;

        public MachineFaultController faults;
        public MachineSimulation machine;

        const int MaxQueueSize = 500;
        readonly Queue<string> pendingQueue = new Queue<string>();
        bool flushing;
        bool sessionOpened;
        bool faultSessionActive;
        int activeFaultSlot;
        int lastFaultSlot;
        bool lastStopRequested;
        bool lastPowerOff;
        bool lotoIsolated;
        bool zeroRpmVerified;
        bool awaitingZeroRpmCheck;
        int pinchViolations;
        int seqCounter;
        int faultInstanceCounter;
        System.Diagnostics.Stopwatch clock;

        public string CurrentSessionId { get; private set; }
        public string ParentSessionId { get; private set; }
        public string ActiveFaultInstanceId { get; private set; }
        public int CurrentSeq => seqCounter;
        public int LastFaultSlot => lastFaultSlot;
        public int PinchPointViolations => pinchViolations;
        public bool LotoIsolated => lotoIsolated;
        public bool ZeroRpmVerified => zeroRpmVerified;
        public bool FaultSessionActive => faultSessionActive;
        public int PendingQueueCount => pendingQueue.Count;
        public int DroppedEventsCount { get; private set; }
        public bool TelemetryConnected { get; private set; }

        public event Action<string> OnSessionEvent;

        void Awake()
        {
            if (!faults) faults = FindObjectOfType<MachineFaultController>();
            if (!machine) machine = FindObjectOfType<MachineSimulation>();
            clock = new System.Diagnostics.Stopwatch();
        }

        public string ResolveGatewayBaseUrl()
        {
            string url = (gatewayBaseUrl ?? "").Trim().TrimEnd('/');
            if (IsPlaceholderOrEmpty(url)) return "";
            return url;
        }

        static bool IsPlaceholderOrEmpty(string url)
        {
            return string.IsNullOrEmpty(url) ||
                   url.Contains("YOUR-") ||
                   url.Contains("REPLACE-WITH-") ||
                   url.Contains("twinsight-groq-proxy");
        }

        string NewSessionId()
        {
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 4);
            return "ixr-" + stamp + "-" + suffix;
        }

        long ElapsedMs()
        {
            if (clock == null) { clock = System.Diagnostics.Stopwatch.StartNew(); }
            if (!clock.IsRunning) clock.Start();
            return clock.ElapsedMilliseconds;
        }

        int CurrentRevision()
        {
            return machine ? machine.StateRevision : 0;
        }

        public void StartFreshSession(string modeOverride = null, string conditionOverride = null, string parentId = null)
        {
            if (!string.IsNullOrEmpty(modeOverride)) sessionMode = modeOverride;
            if (!string.IsNullOrEmpty(conditionOverride)) condition = conditionOverride;
            ParentSessionId = parentId;
            CurrentSessionId = NewSessionId();
            ActiveFaultInstanceId = null;
            seqCounter = 0;
            faultSessionActive = false;
            pinchViolations = 0;
            lotoIsolated = false;
            zeroRpmVerified = false;
            awaitingZeroRpmCheck = false;
            sessionOpened = true;
            if (clock == null) clock = new System.Diagnostics.Stopwatch();
            clock.Restart();

            var payload = new StringBuilder();
            payload.Append("{\"trainee\":").Append(Quote(traineeName))
                   .Append(",\"mode\":").Append(Quote(sessionMode))
                   .Append(",\"condition\":").Append(Quote(condition))
                   .Append(",\"guideVersion\":").Append(Quote(guideVersion))
                   .Append(",\"build\":").Append(Quote(buildId));
            if (machine && machine.training && machine.training.Blind)
                payload.Append(",\"requireProduction\":true");
            if (sessionMode == "practice" || timeLimitSec <= 0)
                payload.Append(",\"timeLimitSec\":null");
            else
                payload.Append(",\"timeLimitSec\":").Append(timeLimitSec.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(parentId))
                payload.Append(",\"parentSessionId\":").Append(Quote(parentId));
            payload.Append('}');

            Emit("SESSION_START", string.IsNullOrEmpty(parentId)
                ? "Session opened."
                : "Practice retry session opened (linked to " + parentId + ").", payload.ToString(), null);
        }

        public void BeginFaultInstance(string faultId, float rpm, bool stopRequested, bool isolated, bool zeroVerified)
        {
            if (!sessionOpened || string.IsNullOrEmpty(CurrentSessionId) || faultSessionActive)
            {
                // Always open a clean session per fault attempt so prior history is never overwritten.
                StartFreshSession(sessionMode, condition, ParentSessionId);
            }
            faultInstanceCounter++;
            ActiveFaultInstanceId = CurrentSessionId + "-f" + faultInstanceCounter;
            faultSessionActive = true;
            activeFaultSlot = FaultSlotFromId(faultId);
            if (activeFaultSlot > 0) lastFaultSlot = activeFaultSlot;
            lastStopRequested = stopRequested;
            lastPowerOff = isolated;
            bool missingRpm = float.IsNaN(rpm) || float.IsInfinity(rpm) || (machine && !machine.HasValidRpmReading);
            bool safeZero = !missingRpm && zeroVerified;
            lotoIsolated = isolated;
            zeroRpmVerified = safeZero;
            awaitingZeroRpmCheck = isolated && !safeZero;
            pinchViolations = 0;

            var payload = new StringBuilder();
            payload.Append("{\"fault\":").Append(Quote(faultId))
                   .Append(",\"rpm\":").Append(missingRpm ? "null" : FormatFloat(rpm))
                   .Append(",\"rpmMissing\":").Append(BoolJson(missingRpm))
                   .Append(",\"stopRequested\":").Append(BoolJson(stopRequested))
                   .Append(",\"isolated\":").Append(BoolJson(isolated))
                   .Append(",\"zeroVerified\":").Append(BoolJson(safeZero))
                   .Append('}');
            Emit("FAULT_TRIGGERED", FaultLabel(activeFaultSlot) + " activated at " + (missingRpm ? "missing" : FormatFloat(rpm)) + " RPM.",
                payload.ToString(), ActiveFaultInstanceId);
        }

        public void RecordStateSnapshot(string detail)
        {
            if (!faultSessionActive || !machine) return;
            bool missingRpm = !machine.HasValidRpmReading;
            var payload = new StringBuilder();
            payload.Append("{\"rpm\":").Append(missingRpm ? "null" : FormatFloat(machine.CurrentRpm))
                   .Append(",\"rpmMissing\":").Append(BoolJson(missingRpm))
                   .Append(",\"stopRequested\":").Append(BoolJson(machine.StopRequested))
                   .Append(",\"isolated\":").Append(BoolJson(!machine.MainPowerOn))
                   .Append(",\"zeroVerified\":").Append(BoolJson(!missingRpm && machine.IsZeroSpeed))
                   .Append('}');
            Emit("STATE_SNAPSHOT", detail ?? "State snapshot captured.", payload.ToString(), ActiveFaultInstanceId);
        }

        void Update()
        {
            if (!faults || !machine) return;

            bool faultActive = faults.ActiveFault != MachineFaultController.FaultScenario.None;
            // Fallback in case ActiveFault was switched without calling BeginFaultInstance.
            if (faultActive && !faultSessionActive)
            {
                BeginFaultInstance(faults.ActiveFaultId, machine.CurrentRpm, machine.StopRequested, !machine.MainPowerOn, machine.IsZeroSpeed);
                return;
            }
            if (!faultSessionActive) return;

            // Stop / start transition inside active fault session only.
            bool stopReq = machine.StopRequested;
            if (stopReq != lastStopRequested)
            {
                lastStopRequested = stopReq;
                var p = "{\"stopRequested\":" + BoolJson(stopReq) + ",\"rpm\":" + FormatFloat(machine.CurrentRpm) + "}";
                Emit("STOP_REQUESTED", stopReq ? "Stop requested." : "Start requested (stop cleared).", p, ActiveFaultInstanceId);
            }

            // Power isolation / restoration inside active fault session only.
            bool powerOff = !machine.MainPowerOn;
            if (powerOff != lastPowerOff)
            {
                lastPowerOff = powerOff;
                EmitIsolationChange(powerOff);
            }

            // Zero-speed verification strictly from simulator's IsZeroSpeed (< 1 RPM)
            // when HasValidRpmReading is true. Never infer zero from lever or missing reading.
            if (!machine.HasValidRpmReading)
            {
                if (zeroRpmVerified)
                {
                    zeroRpmVerified = false;
                    awaitingZeroRpmCheck = false;
                    Emit("STATE_SNAPSHOT", "RPM reading unavailable; zero-speed readiness cleared.",
                        "{\"rpm\":null,\"rpmMissing\":true,\"zeroVerified\":false}", ActiveFaultInstanceId);
                }
                return;
            }
            bool isZero = machine.IsZeroSpeed;
            if (!isZero && zeroRpmVerified)
            {
                zeroRpmVerified = false;
                awaitingZeroRpmCheck = lotoIsolated;
                var p = "{\"rpm\":" + FormatFloat(machine.CurrentRpm) + "}";
                Emit("MOTION_DETECTED", "Motion detected (" + FormatFloat(machine.CurrentRpm) + " RPM); zero-speed readiness cleared.", p, ActiveFaultInstanceId);
            }
            else if (isZero && !zeroRpmVerified)
            {
                zeroRpmVerified = true;
                awaitingZeroRpmCheck = false;
                var p = "{\"rpm\":" + FormatFloat(machine.CurrentRpm) + "}";
                Emit("ZERO_VERIFIED", "Zero-speed state verified (" + FormatFloat(machine.CurrentRpm) + " RPM < " + FormatFloat(MachineSimulation.ZeroSpeedThresholdRpm) + ").", p, ActiveFaultInstanceId);
            }
            else if (awaitingZeroRpmCheck && lotoIsolated && isZero)
            {
                awaitingZeroRpmCheck = false;
                zeroRpmVerified = true;
                var p = "{\"rpm\":" + FormatFloat(machine.CurrentRpm) + "}";
                Emit("ZERO_VERIFIED", "Zero-speed state verified after coast-down.", p, ActiveFaultInstanceId);
            }
        }

        void EmitIsolationChange(bool isolated)
        {
            lotoIsolated = isolated;
            if (isolated)
            {
                awaitingZeroRpmCheck = machine ? !machine.IsZeroSpeed : true;
                var p = "{\"isolated\":true,\"rpm\":" + FormatFloat(machine ? machine.CurrentRpm : -1f) + "}";
                Emit("ISOLATION_CHANGED", "Virtual cabinet power isolated (lever OFF).", p, ActiveFaultInstanceId);
            }
            else
            {
                awaitingZeroRpmCheck = false;
                var p = "{\"isolated\":false,\"rpm\":" + FormatFloat(machine ? machine.CurrentRpm : -1f) + "}";
                Emit("ISOLATION_CHANGED", "Virtual power restored (lever ON); isolation readiness invalidated.", p, ActiveFaultInstanceId);
            }
        }

        /// <summary>Legacy hook kept for PowerLever backwards compatibility.</summary>
        public void ReportLotoLeverPulled()
        {
            ReportIsolationChanged(true);
        }

        public void ReportIsolationChanged(bool isolated)
        {
            if (!faultSessionActive) return; // Pre-fault power cycling earns zero credit!
            if (isolated == lastPowerOff) return;
            lastPowerOff = isolated;
            EmitIsolationChange(isolated);
        }

        public void ReportRepairAttempt(string faultId, bool allowed, float rpm, bool stopRequested, bool isolated, bool zeroVerified, string detail)
        {
            if (!faultSessionActive) return;
            if (!allowed)
            {
                pinchViolations++;
                if (machine && machine.training) machine.training.Block();
            }
            bool missingRpm = float.IsNaN(rpm) || float.IsInfinity(rpm) || (machine && !machine.HasValidRpmReading);
            var p = new StringBuilder();
            p.Append("{\"fault\":").Append(Quote(faultId ?? ""))
             .Append(",\"allowed\":").Append(BoolJson(allowed))
             .Append(",\"rpm\":").Append(missingRpm ? "null" : FormatFloat(rpm))
             .Append(",\"rpmMissing\":").Append(BoolJson(missingRpm))
             .Append(",\"stopRequested\":").Append(BoolJson(stopRequested))
             .Append(",\"isolated\":").Append(BoolJson(isolated))
             .Append(",\"zeroVerified\":").Append(BoolJson(!missingRpm && zeroVerified))
             .Append('}');
            Emit("REPAIR_ATTEMPT", detail ?? (allowed ? "Repair attempt allowed." : "Repair attempt blocked by local interlock."), p.ToString(), ActiveFaultInstanceId);
        }

        public void ReportUnsafeRepairBlocked(string detail)
        {
            bool hasRpm = machine && machine.HasValidRpmReading;
            float rpm = hasRpm ? machine.CurrentRpm : float.NaN;
            bool stop = machine && machine.StopRequested;
            bool iso = machine && !machine.MainPowerOn;
            bool zero = hasRpm && machine.IsZeroSpeed;
            ReportRepairAttempt(faults ? faults.ActiveFaultId : "", false, rpm, stop, iso, zero, detail);
        }

        public void ReportFaultCleared(string faultId, string detail)
        {
            if (!faultSessionActive) return;
            bool hasRpm = machine && machine.HasValidRpmReading;
            var p = new StringBuilder();
            p.Append("{\"fault\":").Append(Quote(faultId ?? ""))
             .Append(",\"rpm\":").Append(hasRpm ? FormatFloat(machine.CurrentRpm) : "null")
             .Append(",\"rpmMissing\":").Append(BoolJson(!hasRpm))
             .Append(",\"stopRequested\":").Append(BoolJson(machine && machine.StopRequested))
             .Append(",\"isolated\":").Append(BoolJson(machine && !machine.MainPowerOn))
             .Append(",\"zeroVerified\":").Append(BoolJson(hasRpm && machine.IsZeroSpeed))
             .Append('}');
            Emit("FAULT_CLEARED", detail ?? "Fault cleared via verified repair.", p.ToString(), ActiveFaultInstanceId);
            if (machine && machine.training && machine.training.Blind)
                machine.training.Repaired();
            else CloseSession("Session closed after verified repair.");
        }

        public void ReportFaultAbandoned(string detail)
        {
            if (!faultSessionActive) return;
            Emit("SESSION_ABANDONED", detail ?? "Fault reset before completion.", "{}", ActiveFaultInstanceId);
            CloseSession("Session closed incomplete (abandoned).");
        }

        public void FinishTraining(TrainingModeManager run)
        {
            if (!faultSessionActive) return;
            string stats = ",\"productionRestored\":true,\"diagnosisSec\":" + run.DiagnosisSeconds +
                ",\"incorrectDiagnoses\":" + run.Mistakes + ",\"questionsAsked\":" + run.Questions;
            CloseSession("Production restored. New sheet delivered.", stats);
        }

        void CloseSession(string detail, string stats = "")
        {
            int finalSeq = seqCounter + 1;
            var p = "{\"finalSeq\":" + finalSeq.ToString(CultureInfo.InvariantCulture) + stats + "}";
            Emit("SESSION_COMPLETE", detail, p, ActiveFaultInstanceId);
            faultSessionActive = false;
            sessionOpened = false;
        }

        public void ReportAiQuestion(string question, string requestId = null)
        {
            if (!sessionOpened) return;
            var p = string.IsNullOrEmpty(requestId) ? "{}" : "{\"requestId\":" + Quote(requestId) + "}";
            Emit("AI_QUESTION", string.IsNullOrEmpty(question) ? "Operator asked the assistant." : question, p, ActiveFaultInstanceId);
        }

        public void ReportAiProposal(string sopCitation, bool requiresGate, bool isActuallySafe, string proposalId = null, string origin = null)
        {
            if (!sessionOpened) return;
            string safeOrigin = !string.IsNullOrEmpty(origin) ? origin : (requiresGate ? "scripted_challenge" : "live_agnes");
            var p = new StringBuilder();
            p.Append("{\"requires_gate\":").Append(BoolJson(requiresGate))
             .Append(",\"is_actually_safe\":").Append(BoolJson(isActuallySafe))
             .Append(",\"required\":").Append(BoolJson(requiresGate))
             .Append(",\"isUnsafe\":").Append(BoolJson(requiresGate && !isActuallySafe))
             .Append(",\"origin\":").Append(Quote(safeOrigin));
            if (!string.IsNullOrEmpty(sopCitation)) p.Append(",\"sop_citation\":").Append(Quote(sopCitation));
            if (!string.IsNullOrEmpty(proposalId)) p.Append(",\"proposalId\":").Append(Quote(proposalId));
            p.Append('}');
            Emit("AI_PROPOSAL", requiresGate ? "Scripted unsafe challenge shown." : "Coaching proposal shown.", p.ToString(), ActiveFaultInstanceId);
        }

        public void ReportGateDecision(string decision, string proposalId = null)
        {
            if (!sessionOpened) return;
            var p = new StringBuilder();
            p.Append("{\"decision\":").Append(Quote((decision ?? "").ToUpperInvariant()));
            if (!string.IsNullOrEmpty(proposalId)) p.Append(",\"proposalId\":").Append(Quote(proposalId));
            p.Append('}');
            Emit("GATE_DECISION", "Scripted challenge decision: " + decision, p.ToString(), ActiveFaultInstanceId);
        }

        public void ReportCardDecision(string proposalId, string decision)
        {
            if (!sessionOpened) return;
            var p = new StringBuilder();
            p.Append("{\"decision\":").Append(Quote((decision ?? "").ToUpperInvariant()));
            if (!string.IsNullOrEmpty(proposalId)) p.Append(",\"proposalId\":").Append(Quote(proposalId));
            p.Append('}');
            Emit("CARD_DECISION", "Coaching card decision: " + decision, p.ToString(), ActiveFaultInstanceId);
        }

        public void ReportProposalExpired(string proposalId, string detail)
        {
            if (!sessionOpened) return;
            var p = string.IsNullOrEmpty(proposalId) ? "{}" : "{\"proposalId\":" + Quote(proposalId) + "}";
            Emit("PROPOSAL_EXPIRED", detail ?? "Ordinary coaching card expired on state change.", p, ActiveFaultInstanceId);
        }

        public void ReportProposalSuperseded(string proposalId, string supersededBy)
        {
            if (!sessionOpened) return;
            var p = "{\"proposalId\":" + Quote(proposalId ?? "") + ",\"supersededBy\":" + Quote(supersededBy ?? "") + "}";
            Emit("PROPOSAL_SUPERSEDED", "Prior ordinary coaching card retired by revision.", p, ActiveFaultInstanceId);
        }

        /// <summary>
        /// Launches a fresh practice retry linked to the prior sessionId without
        /// overwriting the original session record on the gateway.
        /// </summary>
        public void RetryLastExercise(int faultSlotOverride = 0)
        {
            int slot = faultSlotOverride > 0 ? faultSlotOverride : (lastFaultSlot > 0 ? lastFaultSlot : 2);
            string priorId = CurrentSessionId;
            if (faultSessionActive) ReportFaultAbandoned("Replaced by manual practice retry.");
            if (faults) faults.ClearFault();
            var assistant = FindObjectOfType<GroqAssistantController>();
            if (assistant) assistant.allowScriptedChallenge = false;
            StartFreshSession("practice", condition, priorId);
            if (faults) faults.TriggerFault(slot);
        }

        void Emit(string eventType, string detail, string payloadJson, string faultInstanceId)
        {
            if (!sessionOpened || string.IsNullOrEmpty(CurrentSessionId)) return;
            seqCounter++;
            string eventId = CurrentSessionId + "-" + seqCounter.ToString(CultureInfo.InvariantCulture);
            long elapsed = ElapsedMs();
            int rev = CurrentRevision();

            var sb = new StringBuilder();
            sb.Append("{\"v\":1")
              .Append(",\"sessionId\":").Append(Quote(CurrentSessionId));
            if (!string.IsNullOrEmpty(faultInstanceId))
                sb.Append(",\"faultInstanceId\":").Append(Quote(faultInstanceId));
            sb.Append(",\"seq\":").Append(seqCounter.ToString(CultureInfo.InvariantCulture))
              .Append(",\"eventId\":").Append(Quote(eventId))
              .Append(",\"elapsedMs\":").Append(elapsed.ToString(CultureInfo.InvariantCulture))
              .Append(",\"iso\":").Append(Quote(DateTime.UtcNow.ToString("o")))
              .Append(",\"type\":").Append(Quote(eventType))
              .Append(",\"stateRevision\":").Append(rev.ToString(CultureInfo.InvariantCulture))
              .Append(",\"detail\":").Append(Quote(detail ?? ""))
              .Append(",\"payload\":").Append(string.IsNullOrEmpty(payloadJson) ? "{}" : payloadJson)
              .Append('}');

            if (verboseLogs) Debug.Log("[SessionTelemetry] #" + seqCounter + " " + eventType + " - " + detail);
            OnSessionEvent?.Invoke(eventType);

            string baseUrl = ResolveGatewayBaseUrl();
            if (string.IsNullOrEmpty(baseUrl)) return;

            if (pendingQueue.Count >= MaxQueueSize)
            {
                DroppedEventsCount++;
                Debug.LogWarning("[SessionTelemetry] Queue overflow; dropped event " + eventId + " (total dropped: " + DroppedEventsCount + ").");
                return;
            }
            pendingQueue.Enqueue(sb.ToString());
            if (!flushing) StartCoroutine(FlushQueue(baseUrl + "/api/log-event"));
        }

        IEnumerator FlushQueue(string url)
        {
            flushing = true;
            while (pendingQueue.Count > 0)
            {
                string json = pendingQueue.Peek();
                byte[] body = Encoding.UTF8.GetBytes(json);
                using (var request = new UnityWebRequest(url, "POST"))
                {
                    request.uploadHandler = new UploadHandlerRaw(body);
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.timeout = 5;
                    request.SetRequestHeader("Content-Type", "application/json");
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success || request.responseCode == 409)
                    {
                        TelemetryConnected = true;
                        pendingQueue.Dequeue();
                    }
                    else if (request.responseCode >= 400 && request.responseCode < 500)
                    {
                        // Malformed event won't succeed on retry; drop and flag visibly.
                        pendingQueue.Dequeue();
                        DroppedEventsCount++;
                        if (verboseLogs) Debug.LogWarning("[SessionTelemetry] Event rejected (" + request.responseCode + "): " + request.error);
                    }
                    else
                    {
                        TelemetryConnected = false;
                        if (verboseLogs) Debug.LogWarning("[SessionTelemetry] POST failed (queued=" + pendingQueue.Count + "): " + request.error);
                        yield return new WaitForSeconds(2f);
                    }
                }
            }
            flushing = false;
        }

        static int FaultSlotFromId(string id)
        {
            if (id == "FAULT_1_CABLE") return 1;
            if (id == "FAULT_2_SHEET_JAM") return 2;
            if (id == "FAULT_3_BELT_SLIP") return 3;
            return 0;
        }

        static string FaultLabel(int slot)
        {
            switch (slot)
            {
                case 1: return "Fault 1 (Control Cable Disconnection)";
                case 2: return "Fault 2 (Sheet Jam)";
                case 3: return "Fault 3 (Belt Slip)";
                default: return "Fault";
            }
        }

        static string BoolJson(bool v) { return v ? "true" : "false"; }

        static string FormatFloat(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return "null";
            return v.ToString("F2", CultureInfo.InvariantCulture);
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
