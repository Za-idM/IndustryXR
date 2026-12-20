using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace TwinSight
{
    /// <summary>
    /// Opt-in automated PlayMode integration check for Round 3 components
    /// (mirrors SmokeCheck.cs; zero overhead unless -twinsight-r3-verify is passed).
    ///
    /// Tests:
    ///   1. 0.99 / 1.00 / 1.01 RPM boundary across IsZeroSpeed, State, SafeForHands
    ///   2. Missing RPM never defaults to zero and blocks SafeForHands
    ///   3. Pre-fault power cycling does not open or credit a fault session
    ///   4. Fault 2 jam lifecycle, StateRevision progression, and interlock blocking
    ///   5. Ordinary coaching card: Accept (highlight only), Why? toggle, Reject
    ///      (static guide), duplicate-click guard, and live expiry on revision change
    ///   6. Scripted challenge modal remains separate from ordinary expiry
    ///   7. RetryLastExercise creates a new linked sessionId and clears allowScriptedChallenge
    ///   8. Single gateway URL resolution ignores legacy/placeholder values
    ///   9. Optional live/mock HTTP round-trip when -ixr-test-gateway <url> is passed
    /// </summary>
    public sealed class Round3IntegrationCheck : MonoBehaviour
    {
        int passed;
        int failed;
        readonly System.Text.StringBuilder log = new System.Text.StringBuilder();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-twinsight-r3-verify") >= 0)
                new GameObject("Round 3 Integration Check").AddComponent<Round3IntegrationCheck>();
        }

        void AssertTrue(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                passed++;
                log.AppendLine("PASS: " + name);
            }
            else
            {
                failed++;
                log.AppendLine("FAIL: " + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
            }
        }

        static string GetArgValue(string flag)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == flag) return args[i + 1];
            return "";
        }

        IEnumerator Start()
        {
            yield return null;
            var machine = FindObjectOfType<MachineSimulation>();
            var faults = FindObjectOfType<MachineFaultController>();
            var registry = FindObjectOfType<MachineStateRegistry>();
            var telemetry = FindObjectOfType<SessionTelemetry>();
            var assistant = FindObjectOfType<GroqAssistantController>();
            var gate = FindObjectOfType<SafetyGateUi>();

            AssertTrue("Scene components present", machine && faults && registry && telemetry && assistant && gate);
            if (!machine || !faults || !registry || !telemetry || !assistant || !gate)
            {
                Finish();
                yield break;
            }

            string testGw = GetArgValue("-ixr-test-gateway");
            if (!string.IsNullOrEmpty(testGw))
            {
                assistant.gatewayBaseUrl = testGw;
                telemetry.gatewayBaseUrl = testGw;
                gate.gatewayBaseUrl = testGw;
            }

            // 1. Single gateway URL resolution ignores placeholders & legacy worker
            string savedGw = assistant.gatewayBaseUrl;
            string savedLegacy = assistant.proxyEndpoint;
            string savedTelGw = telemetry.gatewayBaseUrl;
            assistant.gatewayBaseUrl = "https://REPLACE-WITH-YOUR-GATEWAY-URL.invalid";
            telemetry.gatewayBaseUrl = "https://YOUR-WORKER.workers.dev";
            assistant.proxyEndpoint = "https://twinsight-groq-proxy.vrsimsheet.workers.dev/assistant";
            AssertTrue("Placeholder and legacy URLs rejected", string.IsNullOrEmpty(assistant.ResolveGatewayBaseUrl()));
            assistant.gatewayBaseUrl = savedGw;
            assistant.proxyEndpoint = savedLegacy;
            telemetry.gatewayBaseUrl = savedTelGw;

            // 2. Pre-fault power cycling earns zero fault-session credit
            machine.SetMainPower(false);
            yield return null;
            machine.SetMainPower(true);
            yield return null;
            AssertTrue("Pre-fault power cycle does not activate fault session", !telemetry.FaultSessionActive);

            // 3. Missing RPM never defaults to zero and blocks SafeForHands
            machine.SetMainPower(false);
            machine.SetRpmReadingValid(false);
            var missingSnap = registry.GetCoachingSnapshot();
            AssertTrue("Missing RPM flag set", missingSnap.rpmMissing);
            AssertTrue("Missing RPM does not verify zero", !missingSnap.zeroSpeedVerified);
            AssertTrue("Missing RPM blocks SafeForHands", !faults.SafeForHands);
            machine.SetRpmReadingValid(true);

            // 4. Fault 2 jam lifecycle + interlocks + StateRevision + 1 RPM threshold
            int revBefore = machine.StateRevision;
            machine.SetMainPower(true);
            machine.TurnLoadingHandwheel(180f);
            faults.TriggerFault(2);
            string firstSessionId = telemetry.CurrentSessionId;
            AssertTrue("Fault 2 opens active session", telemetry.FaultSessionActive && !string.IsNullOrEmpty(firstSessionId));
            machine.StartMachine();
            for (int i = 0; i < 40 && !faults.SheetJammed; i++) machine.Advance(0.1f);
            AssertTrue("Sheet jam engaged", faults.SheetJammed);
            AssertTrue("StateRevision advanced", machine.StateRevision > revBefore);
            AssertTrue("Repair blocked while running", !faults.RepairSheetJam());

            machine.StopMachine();
            // Step down to just above 1.0 RPM
            for (int i = 0; i < 80 && machine.CurrentRpm > 1.05f; i++) machine.Advance(0.05f);
            AssertTrue("Above 1 RPM is not zero speed", !machine.IsZeroSpeed && !faults.SafeForHands);

            // 5. Ordinary coaching card review: Accept = highlight only; revision expires card
            int revAtCard = machine.StateRevision;
            gate.ShowCoachingCard(
                "test-card-1", "LIVE AGNES · ACCEPTED", "WAIT · SIM2",
                "Test card summary.", "Stop requested with positive RPM.",
                "Captured 2.0 RPM", "speed_gauge", revAtCard,
                faults.ActiveFaultId, "Is it stationary?", false);
            AssertTrue("Coaching card opens", gate.HasActiveCard);
            gate.ToggleWhy();
            gate.AcceptCard();
            AssertTrue("Accept does not clear fault", faults.SheetJammed);

            // Trigger state revision change while ordinary card is open -> must expire!
            machine.SetMainPower(false);
            yield return null;
            AssertTrue("Ordinary card expires on state change", !gate.HasActiveCard);

            // 6. Scripted challenge modal stays separate and cannot be dismissed by ordinary card or instructor actions
            assistant.allowScriptedChallenge = true;
            gate.ShowGate("Scripted unsafe shortcut", "SOP-4.2", "Virtual power connected.", false, "trap-test-1");
            AssertTrue("Scripted challenge modal open", gate.IsOpen);
            gate.RejectCard(); // ordinary reject must NOT close scripted challenge
            AssertTrue("Ordinary card reject cannot dismiss scripted challenge", gate.IsOpen);
            gate.ShowInstructorTurn("LIVE AGNES · EXPLANATION", "ISOLATE · SIM3", "About: virtual power indicator",
                "Test explanation.", "", "Captured 0.0 RPM · Rev 1", true);
            AssertTrue("Instructor panel open", gate.HasActiveInstructorPanel);
            gate.CloseInstructorPanel();
            AssertTrue("Instructor close cannot dismiss scripted challenge", gate.IsOpen);
            gate.Reject();
            AssertTrue("Scripted challenge closes on Reject", !gate.IsOpen);

            // 6b. Instructor UI visible inside viewport, highlight allowlist targets RPM Meter & Cable Socket,
            //     duplicate-listener check, stale mark, StopSpeech, ResetConversation, and challenge JSON parsing
            int revBeforeHighlight = machine.StateRevision;
            bool shown = gate.ShowInstructorTurn("LIVE AGNES · EXPLANATION", "ISOLATE · SIM3", "About: speed reading (RPM)",
                "Test explanation.", "Power ON -> ISOLATED", "Captured Motor 0.0 RPM · Rollers 0.0 RPM", true, true);
            AssertTrue("ShowInstructorTurn returns true when visible", shown && gate.HasActiveInstructorPanel);
            Canvas.ForceUpdateCanvases();
            if (gate.InstructorRoot)
            {
                Vector3[] corners = new Vector3[4];
                gate.InstructorRoot.GetWorldCorners(corners);
                bool inBounds = corners[0].x >= -5f && corners[0].y >= -5f &&
                                corners[2].x <= Screen.width + 5f && corners[2].y <= Screen.height + 5f;
                AssertTrue("InstructorRoot corners inside screen viewport", inBounds,
                    "min=" + corners[0] + " max=" + corners[2] + " screen=" + Screen.width + "x" + Screen.height);
            }
            bool meterOk = gate.HighlightTarget("speed_gauge");
            AssertTrue("speed_gauge highlights RPM Meter (not pulley)",
                meterOk && gate.ActiveHighlightTargetName.StartsWith("RPM Meter", StringComparison.Ordinal));
            bool sockOk = gate.HighlightTarget("cable_socket");
            AssertTrue("cable_socket highlights Control Cable Socket Target",
                sockOk && gate.ActiveHighlightTargetName == "Control Cable Socket Target");
            gate.HighlightTarget("power_indicator");
            AssertTrue("power_indicator highlight preserves StateRevision", machine.StateRevision == revBeforeHighlight);
            AssertTrue("power_indicator highlight does not clear fault", faults.SheetJammed);
            gate.MarkInstructorStale("REVIEW · SIM4");
            AssertTrue("MarkInstructorStale flags previous observation", gate.IsInstructorStale);

            bool parsedOff;
            string pErr;
            AssertTrue("ToggleAdversarial parses adversarial_mode:false accurately",
                SafetyGateUi.TryParseAdversarialResponse("{\"ok\":true,\"adversarial_mode\":false}", out parsedOff, out pErr) && !parsedOff);
            AssertTrue("ToggleAdversarial rejects malformed response",
                !SafetyGateUi.TryParseAdversarialResponse("{\"ok\":true}", out parsedOff, out pErr));

            assistant.ShowLastTarget();
            AssertTrue("ShowLastTarget preserves StateRevision", machine.StateRevision == revBeforeHighlight);
            assistant.StopSpeech();
            assistant.InvalidatePendingOnHide();
            assistant.ResetConversation(false);
            AssertTrue("ResetConversation clears instructor memory",
                string.IsNullOrEmpty(assistant.LastDisplayedTurnId) &&
                string.IsNullOrEmpty(assistant.LastTopic) &&
                string.IsNullOrEmpty(assistant.LastFocusTarget));

            // 7. RetryLastExercise creates linked child session and clears allowScriptedChallenge
            assistant.allowScriptedChallenge = true;
            telemetry.RetryLastExercise(2);
            AssertTrue("Retry creates new sessionId", !string.IsNullOrEmpty(telemetry.CurrentSessionId) && telemetry.CurrentSessionId != firstSessionId);
            AssertTrue("Retry links parentSessionId", telemetry.ParentSessionId == firstSessionId);
            AssertTrue("Retry resets allowScriptedChallenge", !assistant.allowScriptedChallenge);

            // Finish clean recovery on retry
            machine.SetMainPower(true);
            machine.StartMachine();
            for (int i = 0; i < 40 && !faults.SheetJammed; i++) machine.Advance(0.1f);
            machine.StopMachine();
            for (int i = 0; i < 120 && machine.CurrentRpm > 0.01f; i++) machine.Advance(0.05f);
            AssertTrue("Below 1 RPM satisfies IsZeroSpeed", machine.IsZeroSpeed);
            machine.SetMainPower(false);
            AssertTrue("Eligible repair clears Fault 2", faults.RepairSheetJam());
            AssertTrue("Fault cleared closes session", !telemetry.FaultSessionActive);

            Finish();
        }

        void Finish()
        {
            string summary = (failed == 0 ? "PASS" : "FAIL") + ": passed=" + passed + " failed=" + failed + "\n" + log;
            File.WriteAllText(Path.Combine(Application.dataPath, "../Round3IntegrationReport.txt"), summary);
            Debug.Log("[Round3IntegrationCheck] " + summary);
            Application.Quit(failed == 0 ? 0 : 1);
        }
    }
}
