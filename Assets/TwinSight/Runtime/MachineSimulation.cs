using System.Collections.Generic;
using UnityEngine;

namespace TwinSight
{
    public sealed class MachineSimulation : MonoBehaviour
    {
        [System.NonSerialized] public TrainingModeManager training;
        public Transform motorPivot;
        public Transform drivenPulleyPivot;
        public Transform coilPivot;
        public Transform disc2Pivot;
        public Transform handwheelPivot;
        public Transform[] rollerPivots;
        public Transform[] pressHeads;
        public Transform pressTool;
        public Transform outputSheet;
        public Transform finishedSheetParent;
        public Material sheetMaterial;
        public MachineFaultController faults;
        public SheetMaterialProfile loadedMaterial;
        public Vector3 sheetStartWorld;
        public Vector3 sheetDirectionWorld = Vector3.forward;
        public Vector3 collectionCenterWorld;
        public float sheetPathLength = .65f;
        public float sheetWidth = 1.18f;
        public float collectedSheetLength = .45f;
        public float sheetThickness = .014f;
        [Range(20, 90)] public float operatingRpm = 55f;
        public float acceleration = 32f;
        public float sheetSpeed = .34f;
        public const float PulleyRatio = 0.35512799f / 1.026288f;
        public const float ZeroSpeedThresholdRpm = 1f;

        readonly List<GameObject> finishedSheets = new List<GameObject>();
        Vector3[] pressHeadHomeWorld;
        Vector3 pressToolHomeWorld;
        float outputLength;
        float processPhase;
        bool revInitialized;
        bool lastRevZero;
        bool lastRevStop;
        bool lastRevPower;
        int lastRevFault;
        bool lastRevJam;
        bool lastRevBelt;
        bool lastRevCable;

        public float CurrentRpm { get; private set; }
        public bool MainPowerOn { get; private set; }
        public bool RunRequested { get; private set; }
        public bool StopRequested => !RunRequested;
        public bool IsZeroSpeed => CurrentRpm < ZeroSpeedThresholdRpm;
        public bool HasValidRpmReading { get; private set; } = true;
        public int StateRevision { get; private set; }
        public float GripSetting01 { get; private set; }
        public int FinishedSheetCount { get; private set; }
        public float DrivenRpm => CurrentRpm * PulleyRatio * (faults ? faults.RollerSpeedMultiplier : 1f);
        public float RequestedRpm => operatingRpm;
        public bool SpeedOutsideRecommendedRange => loadedMaterial && (operatingRpm < loadedMaterial.recommendedRpmMin || operatingRpm > loadedMaterial.recommendedRpmMax);
        public string State
        {
            get
            {
                if (!MainPowerOn) return !IsZeroSpeed ? "POWER OFF · COASTING" : "POWER ISOLATED";
                if (RunRequested)
                {
                    if (faults && faults.SheetJammed) return "MATERIAL FEED STOPPED";
                    if (faults && faults.BeltSlipping) return "DRIVE SPEED ABNORMAL";
                    return Mathf.Abs(CurrentRpm - operatingRpm) < .2f ? "STRAIGHTENING" : "DRIVE STARTING";
                }
                return !IsZeroSpeed ? "STOPPING" : "READY";
            }
        }
        public string LastAction { get; private set; } = "Open the cabinet and switch the yellow power lever ON.";

        void Awake() { EnsureInitialized(); }

        void EnsureInitialized()
        {
            if (pressHeads == null) pressHeads = new Transform[0];
            if (pressHeadHomeWorld != null && pressHeadHomeWorld.Length == pressHeads.Length) return;
            pressHeadHomeWorld = new Vector3[pressHeads.Length];
            for (int i = 0; i < pressHeads.Length; i++) if (pressHeads[i]) pressHeadHomeWorld[i] = pressHeads[i].position;
            if (pressTool) pressToolHomeWorld = pressTool.position;
            SetOutputSheet(0f);
        }

        public void SetMainPower(bool enabled)
        {
            MainPowerOn = enabled;
            if (!enabled) RunRequested = false;
            RefreshStateRevision();
            LastAction = enabled
                ? "Main power ON. Set grip and RPM, then press the red START / STOP button."
                : "Main power isolated. The drive is coasting to a safe stop.";
        }

        public void StartMachine()
        {
            if (!MainPowerOn) { LastAction = "Start rejected: switch the cabinet power lever ON first."; return; }
            float requiredGrip = loadedMaterial ? loadedMaterial.recommendedGripMin : .18f;
            if (GripSetting01 < requiredGrip) { LastAction = "Start rejected: increase loading grip for the installed material."; return; }
            if (faults && faults.BlocksStart && training && training.Blind)
            {
                training.ObserveSymptom();
                LastAction = "Start requested. The drive did not energize.";
                return;
            }
            if (faults && faults.BlocksStart) { LastAction = "Start command received, but the drive did not energize. Diagnose the control circuit."; return; }
            RunRequested = true;
            RefreshStateRevision();
            LastAction = "START / STOP pressed. Motor, belt, rollers and sheet feed are accelerating.";
        }

        public void StopMachine()
        {
            RunRequested = false;
            RefreshStateRevision();
            LastAction = "START / STOP pressed. Sheet feed stopped and the drive is slowing to rest.";
        }

        public int RefreshStateRevision()
        {
            bool zero = IsZeroSpeed;
            bool stop = StopRequested;
            bool power = MainPowerOn;
            int fault = faults ? (int)faults.ActiveFault : 0;
            bool jam = faults && faults.SheetJammed;
            bool belt = faults && faults.BeltSlipping;
            bool cable = !faults || faults.CableConnected;
            if (!revInitialized)
            {
                revInitialized = true;
                lastRevZero = zero;
                lastRevStop = stop;
                lastRevPower = power;
                lastRevFault = fault;
                lastRevJam = jam;
                lastRevBelt = belt;
                lastRevCable = cable;
                return StateRevision;
            }
            if (zero != lastRevZero || stop != lastRevStop || power != lastRevPower ||
                fault != lastRevFault || jam != lastRevJam || belt != lastRevBelt || cable != lastRevCable)
            {
                StateRevision++;
                lastRevZero = zero;
                lastRevStop = stop;
                lastRevPower = power;
                lastRevFault = fault;
                lastRevJam = jam;
                lastRevBelt = belt;
                lastRevCable = cable;
            }
            return StateRevision;
        }

        public void SetRpmReadingValid(bool valid)
        {
            HasValidRpmReading = valid;
            StateRevision++;
        }

        public void ToggleMachine() { if (RunRequested || CurrentRpm > 1f) StopMachine(); else StartMachine(); }

        public void SetRequestedRpm(float rpm)
        {
            operatingRpm = Mathf.Clamp(rpm, 10f, 90f);
            string materialRange = loadedMaterial ? " · recommended for " + loadedMaterial.displayName + ": " + loadedMaterial.recommendedRpmMin.ToString("F0") + "–" + loadedMaterial.recommendedRpmMax.ToString("F0") : "";
            LastAction = "Line speed set to " + operatingRpm.ToString("F0") + " RPM" + materialRange + ".";
        }

        public void SetLoadedMaterial(SheetMaterialProfile profile)
        {
            loadedMaterial = profile;
            LastAction = profile ? profile.displayName + " stock loaded. Adjust grip and line RPM for this material." : "No sheet material is loaded.";
        }

        public void TurnLoadingHandwheel(float degrees)
        {
            if (CurrentRpm > 1f) { LastAction = "Loading wheel locked while the machine is moving."; return; }
            GripSetting01 = Mathf.Clamp01(GripSetting01 + degrees / 540f);
            if (handwheelPivot) handwheelPivot.Rotate(Vector3.right, degrees, Space.Self);
            LastAction = "Sheet grip set to " + Mathf.RoundToInt(GripSetting01 * 100f) + "%.";
        }

        public void SetInteractionMessage(string message) { LastAction = message; }

        public void Advance(float seconds)
        {
            EnsureInitialized();
            if (faults) faults.Advance(seconds);
            float target = MainPowerOn && RunRequested ? operatingRpm : 0f;
            CurrentRpm = Mathf.MoveTowards(CurrentRpm, target, acceleration * Mathf.Max(0f, seconds));
            RefreshStateRevision();
            float motorDegrees = CurrentRpm * 6f * seconds;
            float drivenDegrees = DrivenRpm * 6f * seconds;
            if (motorPivot) motorPivot.Rotate(Vector3.right, motorDegrees, Space.Self);
            if (drivenPulleyPivot) drivenPulleyPivot.Rotate(Vector3.right, drivenDegrees, Space.Self);
            if (coilPivot) coilPivot.Rotate(Vector3.right, -drivenDegrees * .42f, Space.Self);
            if (rollerPivots != null)
                for (int i = 0; i < rollerPivots.Length; i++)
                    if (rollerPivots[i]) rollerPivots[i].Rotate(Vector3.right, drivenDegrees * (i % 2 == 0 ? 1f : -1f), Space.Self);

            float expectedDrivenRpm = operatingRpm * PulleyRatio;
            float speed01 = expectedDrivenRpm <= 0f ? 0f : DrivenRpm / expectedDrivenRpm;
            processPhase += seconds * speed01 * 4.4f;
            float verticalStroke = (.5f + .5f * Mathf.Sin(processPhase)) * .065f * speed01;
            for (int i = 0; i < pressHeads.Length; i++)
                if (pressHeads[i])
                    pressHeads[i].position = pressHeadHomeWorld[i] + Vector3.down * verticalStroke;
            if (pressTool) pressTool.position = pressToolHomeWorld + Vector3.down * verticalStroke * .42f;

            if (speed01 > .02f)
            {
                float feedMultiplier = faults ? faults.SheetFeedMultiplier : 1f;
                float materialFeedScale = loadedMaterial ? loadedMaterial.feedScale : 1f;
                outputLength += sheetSpeed * speed01 * feedMultiplier * materialFeedScale * seconds;
                if (outputLength >= sheetPathLength)
                {
                    CompleteSheet();
                    outputLength = .04f;
                }
            }
            SetOutputSheet(outputLength);
        }

        void SetOutputSheet(float length)
        {
            if (!outputSheet) return;
            length = Mathf.Max(.01f, length);
            Vector3 direction = sheetDirectionWorld.sqrMagnitude < .01f ? Vector3.forward : sheetDirectionWorld.normalized;
            outputSheet.position = sheetStartWorld + direction * (length * .5f);
            outputSheet.rotation = Quaternion.LookRotation(direction, Vector3.up);
            outputSheet.localScale = new Vector3(sheetWidth, sheetThickness, length);
        }

        void CompleteSheet()
        {
            var sheet = GameObject.CreatePrimitive(PrimitiveType.Cube);
            sheet.name = "Straightened Sheet " + (FinishedSheetCount + 1).ToString("00");
            if (finishedSheetParent) sheet.transform.SetParent(finishedSheetParent, false);
            Vector3 direction = sheetDirectionWorld.sqrMagnitude < .01f ? Vector3.forward : sheetDirectionWorld.normalized;
            sheet.transform.position = collectionCenterWorld + Vector3.up * (Mathf.Min(FinishedSheetCount, 9) * (sheetThickness + .004f));
            sheet.transform.rotation = Quaternion.LookRotation(direction, Vector3.up);
            sheet.transform.localScale = new Vector3(sheetWidth, sheetThickness, collectedSheetLength);
            if (sheetMaterial) sheet.GetComponent<Renderer>().sharedMaterial = sheetMaterial;
            var interaction = sheet.AddComponent<FinishedSheetInteractable>();
            interaction.interactionHint = "CLICK + DRAG · remove finished sheet from box";
            var part = sheet.AddComponent<SelectablePart>();
            part.partName = "Finished straightened sheet";
            part.assembly = "Output";
            part.description = "A completed rectangular blank. Click and drag to remove it from the collection box.";
            part.reading = SelectablePart.Reading.Output;
            var handBridge = sheet.AddComponent<HandInteractionBridge>();
            handBridge.machine = this;
            handBridge.target = interaction;
            finishedSheets.Add(sheet);
            FinishedSheetCount++;
            if (finishedSheets.Count > 24)
            {
                if (Application.isPlaying) Destroy(finishedSheets[0]); else DestroyImmediate(finishedSheets[0]);
                finishedSheets.RemoveAt(0);
            }
            LastAction = "A straightened sheet was delivered into the output box. Total: " + FinishedSheetCount + ".";
        }

        void Update() { Advance(Time.deltaTime); }
    }
}
