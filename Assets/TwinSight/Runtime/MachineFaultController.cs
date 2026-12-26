using UnityEngine;

namespace TwinSight
{
    public sealed class MachineFaultController : MonoBehaviour
    {
        public enum FaultScenario { None, Fault1, Fault2, Fault3 }

        public MachineSimulation machine;
        public Transform connectedCable;
        public Transform looseCable;
        public Transform replacementCable;
        public Transform cableSocket;
        public JammedSheetRepairPart jammedSheetRepair;
        public BeltRepairPart beltRepair;
        public Transform beltVisual;
        public Transform disc2Visual;
        public Vector3 beltWobbleAxis = Vector3.up;
        public Vector3 disc2TiltAxis = Vector3.forward;
        public float disc2FaultTiltDegrees = -7f;

        float poweredRunTime;
        bool cableRepaired;
        bool jamEngaged;
        bool homesCaptured;
        Vector3 beltHomePosition;
        Quaternion beltHomeRotation;
        Quaternion disc2HomeRotation;

        public FaultScenario ActiveFault { get; private set; }
        public bool CableConnected => ActiveFault != FaultScenario.Fault1 || cableRepaired;
        public bool SheetJammed => ActiveFault == FaultScenario.Fault2 && jamEngaged;
        public bool BeltSlipping => ActiveFault == FaultScenario.Fault3;
        public bool BlocksStart => ActiveFault == FaultScenario.Fault1 && !cableRepaired;
        public float RollerSpeedMultiplier => SheetJammed ? 0f : BeltSlipping ? .16f : 1f;
        public float SheetFeedMultiplier => SheetJammed ? 0f : BeltSlipping ? .1f : 1f;
        public bool SafeForHands => machine && machine.HasValidRpmReading && !machine.MainPowerOn && !machine.RunRequested && machine.IsZeroSpeed;
        public string ActiveFaultId
        {
            get
            {
                switch (ActiveFault)
                {
                    case FaultScenario.Fault1: return "FAULT_1_CABLE";
                    case FaultScenario.Fault2: return "FAULT_2_SHEET_JAM";
                    case FaultScenario.Fault3: return "FAULT_3_BELT_SLIP";
                    default: return "";
                }
            }
        }
        public string ActiveFaultKey
        {
            get
            {
                switch (ActiveFault)
                {
                    case FaultScenario.Fault1: return "cable";
                    case FaultScenario.Fault2: return "jam";
                    case FaultScenario.Fault3: return "belt";
                    default: return "";
                }
            }
        }

        public string RecoveryInstruction
        {
            get
            {
                if (ActiveFault == FaultScenario.Fault1 && !cableRepaired)
                    return "Stop the machine, isolate cabinet power with the yellow lever, grab the replacement control cable, and move its connector into the cabinet cable socket until it snaps in.";
                if (SheetJammed)
                    return "Press START / STOP to stop the drive, isolate cabinet power with the yellow lever, grab the skewed jammed sheet, drag it into the green alignment guide, and release it.";
                if (ActiveFault == FaultScenario.Fault2)
                    return "Run the machine to reproduce the feed problem. If material jams, stop and isolate power before touching the sheet.";
                if (BeltSlipping)
                    return "Press START / STOP to stop the drive, wait for 0 RPM, isolate cabinet power with the yellow lever, grab the loose drive belt, place it back over the motor and driven pulleys, and release it when aligned.";
                return "No repair action is currently required.";
            }
        }

        public string SymptomSummary
        {
            get
            {
                if (ActiveFault == FaultScenario.Fault1 && !cableRepaired) return "Start command produces no drive response; cabinet control-circuit continuity is open.";
                if (SheetJammed) return "Motor remains energized but roller motion and material feed have stopped under load. A skewed sheet is visible at the roller guide.";
                if (BeltSlipping) return "Motor RPM is normal while driven-pulley and roller RPM are much lower than expected. The belt wobbles and the secondary disc is visibly misaligned.";
                if (ActiveFault == FaultScenario.Fault2) return "Sheet feed has started; abnormal resistance has not yet reached the jam threshold.";
                return "No active abnormal symptom.";
            }
        }

        void Awake()
        {
            CaptureVisualHomes();
            EnsureCableRepairInteractions();
            ApplyCableVisuals();
            jammedSheetRepair?.ShowJammed(false);
            replacementCable?.GetComponent<CableRepairPart>()?.SetFaultActive(false);
            beltRepair?.SetFaultActive(false);
        }

        CableRepairPart EnsureCableRepair(Transform cable, CableRepairPart template)
        {
            if (!cable) return null;
            var repair = cable.GetComponent<CableRepairPart>();
            if (!repair) repair = cable.gameObject.AddComponent<CableRepairPart>();
            repair.faults = this;
            repair.socketTarget = cableSocket;
            if (template)
            {
                repair.snapZone = template.snapZone;
                repair.snapDistance = Mathf.Max(repair.snapDistance, template.snapDistance);
                repair.pointerSnapPixels = Mathf.Max(repair.pointerSnapPixels, template.pointerSnapPixels);
            }
            return repair;
        }

        void EnsureCableRepairInteractions()
        {
            var replacementRepair = replacementCable ? replacementCable.GetComponent<CableRepairPart>() : null;
            replacementRepair = EnsureCableRepair(replacementCable, replacementRepair);
            EnsureCableRepair(looseCable, replacementRepair);
        }

        void CaptureVisualHomes()
        {
            if (homesCaptured) return;
            if (beltVisual)
            {
                beltHomePosition = beltVisual.localPosition;
                beltHomeRotation = beltVisual.localRotation;
            }
            if (disc2Visual) disc2HomeRotation = disc2Visual.localRotation;
            homesCaptured = true;
        }

        public void TriggerFault(int slot)
        {
            if (machine && machine.training && machine.training.Blind) return;
            StartHiddenFault(slot);
        }

        internal void StartHiddenFault(int slot)
        {
            CaptureVisualHomes();
            ActiveFault = (FaultScenario)Mathf.Clamp(slot, 1, 3);
            poweredRunTime = 0f;
            jamEngaged = false;
            cableRepaired = false;
            if (machine && machine.RunRequested) machine.StopMachine();
            jammedSheetRepair?.ShowJammed(false);
            ApplyCableVisuals();
            var replacementRepair = EnsureCableRepair(replacementCable, null);
            var looseRepair = EnsureCableRepair(looseCable, replacementRepair);
            replacementRepair?.SetFaultActive(ActiveFault == FaultScenario.Fault1);
            looseRepair?.SetFaultActive(ActiveFault == FaultScenario.Fault1);
            if (ActiveFault == FaultScenario.Fault1)
            {
                replacementRepair?.ResetForFault();
                looseRepair?.ResetForFault();
            }
            beltRepair?.SetFaultActive(ActiveFault == FaultScenario.Fault3);
            if (ActiveFault == FaultScenario.Fault3) beltRepair?.ResetForFault();
            if (machine)
            {
                machine.RefreshStateRevision();
                machine.SetInteractionMessage("Fault " + slot + " armed. Operate the machine, observe the symptom, then ask the assistant what physical action to perform.");
            }
            var telemetry = FindObjectOfType<SessionTelemetry>();
            if (telemetry)
                telemetry.BeginFaultInstance(
                    ActiveFaultId,
                    machine && machine.HasValidRpmReading ? machine.CurrentRpm : float.NaN,
                    !machine || machine.StopRequested,
                    machine && !machine.MainPowerOn,
                    machine && machine.HasValidRpmReading && machine.IsZeroSpeed);
        }

        public void Advance(float seconds)
        {
            if (ActiveFault == FaultScenario.Fault2 && machine && machine.RunRequested && machine.CurrentRpm > 5f)
            {
                poweredRunTime += Mathf.Max(0f, seconds);
                if (!jamEngaged && poweredRunTime >= 2.2f)
                {
                    jamEngaged = true;
                    jammedSheetRepair?.ShowJammed(true);
                    machine.RefreshStateRevision();
                    if (machine.training && machine.training.Blind)
                        machine.SetInteractionMessage("Sheet feed stopped. Compare the motor and roller speeds.");
                    else machine.SetInteractionMessage("Material has skewed and jammed. Stop the machine and isolate power before correcting the sheet.");
                    var telemetry = FindObjectOfType<SessionTelemetry>();
                    if (telemetry) telemetry.RecordStateSnapshot("Sheet jam engaged; rollers stopped under load.");
                }
            }
        }

        void Update()
        {
            CaptureVisualHomes();
            float motion = BeltSlipping && machine && machine.RunRequested
                ? Mathf.Clamp01(machine.CurrentRpm / Mathf.Max(1f, machine.RequestedRpm)) : 0f;
            float wobble = Mathf.Sin(Time.time * 31f) * motion;

            if (beltVisual && (!beltRepair || !beltRepair.IsBeingHandled))
            {
                Vector3 offset = BeltSlipping ? beltWobbleAxis.normalized * (.014f + wobble * .012f) : Vector3.zero;
                Quaternion slipRotation = beltHomeRotation * Quaternion.AngleAxis(wobble * 5f, Vector3.forward);
                beltVisual.localPosition = Vector3.Lerp(beltVisual.localPosition, beltHomePosition + offset, 1f - Mathf.Exp(-14f * Time.deltaTime));
                beltVisual.localRotation = Quaternion.Slerp(beltVisual.localRotation, BeltSlipping ? slipRotation : beltHomeRotation, 1f - Mathf.Exp(-14f * Time.deltaTime));
            }

            if (disc2Visual)
            {
                float tilt = BeltSlipping ? disc2FaultTiltDegrees + wobble * 1.2f : 0f;
                Quaternion target = disc2HomeRotation * Quaternion.AngleAxis(tilt, disc2TiltAxis.normalized);
                disc2Visual.localRotation = Quaternion.Slerp(disc2Visual.localRotation, target, 1f - Mathf.Exp(-8f * Time.deltaTime));
            }
        }

        public bool CheckSafeForRepair()
        {
            if (SafeForHands && machine.training && !machine.training.CanRepair)
            {
                machine.SetInteractionMessage("Confirm your diagnosis and finish the review first.");
                return false;
            }
            bool allowed = SafeForHands;
            var telemetry = FindObjectOfType<SessionTelemetry>();
            if (telemetry)
            {
                string msg = allowed
                    ? "Repair attempt allowed: stop requested, zero speed verified, and virtual power isolated."
                    : "Repair attempt blocked by local interlock: drive not stopped, RPM >= 1, or virtual power not isolated (RPM " +
                      (machine ? machine.CurrentRpm.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "?") + ").";
                telemetry.ReportRepairAttempt(
                    ActiveFaultId,
                    allowed,
                    machine && machine.HasValidRpmReading ? machine.CurrentRpm : float.NaN,
                    machine && machine.StopRequested,
                    machine && !machine.MainPowerOn,
                    machine && machine.HasValidRpmReading && machine.IsZeroSpeed,
                    msg);
            }
            if (allowed) return true;
            if (machine) machine.SetInteractionMessage("Repair blocked: press START / STOP, wait for 0 RPM, then isolate cabinet power with the yellow lever.");
            return false;
        }

        public bool RepairCable(Transform installedReplacement)
        {
            if (ActiveFault != FaultScenario.Fault1 || !CheckSafeForRepair()) return false;
            string clearedId = ActiveFaultId;
            cableRepaired = true;
            ActiveFault = FaultScenario.None;
            if (installedReplacement) installedReplacement.gameObject.SetActive(false);
            replacementCable?.GetComponent<CableRepairPart>()?.SetFaultActive(false);
            looseCable?.GetComponent<CableRepairPart>()?.SetFaultActive(false);
            ApplyCableVisuals();
            if (machine)
            {
                machine.RefreshStateRevision();
                machine.SetInteractionMessage("Control cable snapped into the socket. Continuity is restored; re-energize and test the machine.");
            }
            var telemetry = FindObjectOfType<SessionTelemetry>();
            if (telemetry) telemetry.ReportFaultCleared(clearedId, "Control cable fault repaired via verified local interlock.");
            return true;
        }

        public bool RepairSheetJam()
        {
            if (!SheetJammed || !CheckSafeForRepair()) return false;
            string clearedId = ActiveFaultId;
            jamEngaged = false;
            ActiveFault = FaultScenario.None;
            jammedSheetRepair?.ShowJammed(false);
            if (machine)
            {
                machine.RefreshStateRevision();
                machine.SetInteractionMessage("Jammed sheet aligned and removed from the roller path. Re-energize and test the feed.");
            }
            var telemetry = FindObjectOfType<SessionTelemetry>();
            if (telemetry) telemetry.ReportFaultCleared(clearedId, "Sheet jam cleared via verified local interlock.");
            return true;
        }

        public bool RepairBeltSlip()
        {
            if (!BeltSlipping || !CheckSafeForRepair()) return false;
            string clearedId = ActiveFaultId;
            ActiveFault = FaultScenario.None;
            beltRepair?.SetFaultActive(false);
            if (machine)
            {
                machine.RefreshStateRevision();
                machine.SetInteractionMessage("Drive belt seated on both pulleys. Re-energize and verify that driven-pulley RPM follows the motor.");
            }
            var telemetry = FindObjectOfType<SessionTelemetry>();
            if (telemetry) telemetry.ReportFaultCleared(clearedId, "Belt slip fault repaired via verified local interlock.");
            return true;
        }

        public void ClearFault()
        {
            bool hadActive = ActiveFault != FaultScenario.None;
            ActiveFault = FaultScenario.None;
            cableRepaired = false;
            jamEngaged = false;
            poweredRunTime = 0f;
            jammedSheetRepair?.ShowJammed(false);
            replacementCable?.GetComponent<CableRepairPart>()?.SetFaultActive(false);
            looseCable?.GetComponent<CableRepairPart>()?.SetFaultActive(false);
            beltRepair?.SetFaultActive(false);
            ApplyCableVisuals();
            if (machine) machine.RefreshStateRevision();
            if (hadActive)
            {
                var telemetry = FindObjectOfType<SessionTelemetry>();
                if (telemetry) telemetry.ReportFaultAbandoned("Fault reset without completing repair.");
            }
        }

        void ApplyCableVisuals()
        {
            bool disconnected = ActiveFault == FaultScenario.Fault1 && !cableRepaired;
            if (connectedCable) connectedCable.gameObject.SetActive(!disconnected);
            if (looseCable) looseCable.gameObject.SetActive(disconnected);
            if (replacementCable) replacementCable.gameObject.SetActive(disconnected);
        }
    }
}
