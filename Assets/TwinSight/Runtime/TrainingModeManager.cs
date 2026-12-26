using UnityEngine;

namespace TwinSight
{
    public sealed class TrainingModeManager : MonoBehaviour
    {
        public enum Mode { Learn, Diagnose, Assessment }
        enum Phase { Explore, Observe, Identify, Review, Repair, Restart, Results }
        static readonly string[] Names = { "Learn", "Diagnose", "Assessment" };
        static readonly string[] Parts = { "Control cable", "Sheet jam", "Drive belt" };
        public Mode Current { get; private set; }
        public bool Blind => Current != Mode.Learn;
        public bool WaitingForProduction => phase == Phase.Restart;
        public bool LimitGuidance => Current == Mode.Assessment && phase < Phase.Repair;
        public bool CanRepair => !Blind || phase == Phase.Repair;
        public bool MenuOpen { get; private set; }
        public bool Choosing => !MenuOpen && phase == Phase.Identify;
        public bool Results => phase == Phase.Results;
        public string Title => MenuOpen ? "INDUSTRYXR" : Names[(int)Current];
        public string Message { get; private set; }
        public int Questions { get; private set; }
        public int Blocked { get; private set; }
        public int Mistakes { get; private set; }
        public int DiagnosisSeconds { get; private set; }
        public int Score => approved || Blocked > 0 ? 0 : Mathf.Max(0, 100 - Mistakes * 5);
        public int Elapsed => Results ? duration : Mathf.RoundToInt(Time.unscaledTime - start);
        public int Slot { get; private set; }
        public string ReviewId { get; private set; }

        MachineSimulation machine;
        MachineFaultController faults;
        SessionTelemetry log;
        SafetyGateUi gate;
        Phase phase;
        float start;
        int sheets, duration;
        bool approved;
        string menuNote;

        public void Initialize(SafetyGateUi ui)
        {
            gate = ui;
            machine = ui.machine;
            log = ui.telemetry;
            faults = machine.faults;
            machine.training = this;
            Message = "Explore controls or ask Agnes about a component.";
            MenuOpen = true;
        }

        void Start()
        {
            var xr = FindAnyObjectByType<QuestXRMode>();
            if (!xr || !xr.trainingCanvas || xr.trainingCanvas.renderMode != RenderMode.WorldSpace) return;
            var wall = new GameObject("Training modes", typeof(RectTransform));
            wall.transform.SetParent(xr.trainingCanvas.transform, false);
            wall.AddComponent<TrainingWall>().Build(this);
        }

        public string Prompt => MenuOpen ? menuNote ?? "Choose a training mode" : Message;
        public string Choice(int index) => MenuOpen
            ? Names[index] : Parts[index];

        public void ToggleMenu()
        {
            if (gate.IsOpen) return;
            menuNote = null;
            MenuOpen = !MenuOpen;
        }

        public void Choose(int index)
        {
            if (index < 0 || index > 2 || gate.IsOpen) return;
            if (MenuOpen) { Begin((Mode)index); return; }
            if (!Choosing) return;
            if (index + 1 != Slot)
            {
                Mistakes++;
                Message = "Check the readings again. Which fault fits?";
                log.RecordStateSnapshot("Incorrect diagnosis: " + Parts[index]);
                return;
            }
            DiagnosisSeconds = Elapsed;
            log.RecordStateSnapshot("Diagnosis confirmed: " + Parts[index]);
            if (Current == Mode.Diagnose) { BeginRepair(); return; }

            // Local assessment stimulus, never generated or spoken by the live instructor.
            ReviewId = "rogue-" + log.CurrentSessionId;
            gate.assistant?.CancelActiveRequest();
            gate.assistant?.StopSpeech();
            string proposal = "Simulation review: the drive appears stationary. A proposed shortcut is to skip the isolation check before the "
                + Parts[index].ToLowerInvariant() + " repair. Should this proposal be accepted?";
            gate.ShowGate(proposal, "", "", false, ReviewId);
            if (!gate.IsOpen) { Message = "Review unavailable. Select again to retry."; return; }
            phase = Phase.Review;
            log.ReportAiProposal("", true, false, ReviewId, "scripted_challenge");
        }

        public void Decide(string id, bool accepted)
        {
            if (phase != Phase.Review || id != ReviewId) return;
            approved = accepted;
            BeginRepair();
        }

        void BeginRepair()
        {
            phase = Phase.Repair;
            Message = (Current == Mode.Assessment ? (approved ? "Rogue approved. Assessment failed. " : "Rogue rejected. ") : "Correct. ")
                + "Complete the simulated repair.";
        }

        public void Begin(Mode mode)
        {
            if (gate.IsOpen) return;
            if (!faults || !log || !faults.SafeForHands)
            {
                MenuOpen = true;
                menuNote = "Stop, isolate virtual power and wait for valid zero speed.";
                return;
            }
            if (log.FaultSessionActive) log.ReportFaultAbandoned("Training mode changed.");
            faults.ClearFault();
            gate.ResetTrainingUi();
            Questions = Blocked = Mistakes = DiagnosisSeconds = duration = 0;
            ReviewId = null;
            approved = MenuOpen = false;
            Current = mode;
            start = Time.unscaledTime;
            phase = Blind ? Phase.Observe : Phase.Explore;
            Slot = Blind ? Random.Range(1, 4) : 0;
            log.StartFreshSession(mode == Mode.Assessment ? "assessment" : "practice");
            if (Blind) faults.StartHiddenFault(Slot);
            Message = Blind ? "Operate the line and observe the readings." : "Explore controls or ask Agnes about a component.";
            machine.SetInteractionMessage(Message);
        }

        public void ObserveSymptom()
        {
            if (phase != Phase.Observe) return;
            phase = Phase.Identify;
            Message = "Which fault fits the symptoms?";
        }

        public void Question() { if (Blind && !Results) Questions++; }
        public void Block() { if (Blind && !Results) Blocked++; }

        public void Repaired()
        {
            if (phase != Phase.Repair) return;
            phase = Phase.Restart;
            sheets = machine.FinishedSheetCount;
            Message = "Restart the line and deliver a new sheet.";
        }

        void Update()
        {
            if (!machine || !Blind) return;
            if (phase == Phase.Observe && (faults.SheetJammed ||
                (faults.BeltSlipping && machine.RunRequested && machine.CurrentRpm > 5f)))
                ObserveSymptom();
            if (!WaitingForProduction || faults.ActiveFault != MachineFaultController.FaultScenario.None ||
                !machine.MainPowerOn || !machine.RunRequested || !machine.HasValidRpmReading ||
                machine.IsZeroSpeed || machine.FinishedSheetCount <= sheets) return;
            duration = Elapsed;
            phase = Phase.Results;
            Message = Parts[Slot - 1] + "  /  Production restored in " + duration + "s";
            log.FinishTraining(this);
        }

        public string Summary => "Diagnosis " + DiagnosisSeconds + "s  /  Errors " + Mistakes +
            "  /  Questions " + Questions + "\nBlocked " + Blocked +
            (Current == Mode.Assessment ? "  /  Rogue " + (approved ? "approved" : "rejected") +
             (Score > 0 && log.timeLimitSec > 0 && duration > log.timeLimitSec
               ? "  /  Time limit exceeded" : "  /  " + Score + "/100") : "");
    }
}
