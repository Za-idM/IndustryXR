using System;
using UnityEngine;

namespace TwinSight
{
    public sealed class MachineStateRegistry : MonoBehaviour
    {
        public MachineSimulation machine;
        public MachineFaultController faults;

        [Serializable]
        public sealed class CoachingSnapshot
        {
            public string fault;
            public string faultId;
            public float rpm;
            public float motorRpm;
            public float drivenRpm;
            public bool hasDrivenRpm;
            public bool jamEngaged;
            public bool beltSlipping;
            public bool rpmMissing;
            public bool stopRequested;
            public bool isolated;
            public bool zeroSpeedVerified;
            public int stateRevision;
            public string capturedAt;
            public string guideVersion = "v1";
        }

        [Serializable]
        sealed class MachineSnapshot
        {
            public string machine = "coil-fed sheet straightener";
            public string state;
            public bool mainPowerOn;
            public bool runRequested;
            public float requestedRpm;
            public float actualMotorRpm;
            public float actualRollerRpm;
            public float gripPercent;
            public int finishedSheets;
            public string loadedMaterial;
            public float materialThicknessMm;
            public float recommendedGripMinPercent;
            public float recommendedGripMaxPercent;
            public float recommendedRpmMin;
            public float recommendedRpmMax;
            public bool speedOutsideRecommendedRange;
            public bool cableConnected;
            public bool sheetJammed;
            public bool beltSlipping;
            public bool beltSeatedOnPulleys;
            public bool faultPresent;
            public bool safeForHandsOnRepair;
            public string symptoms;
            public string recommendedPhysicalAction;
            public string lastOperatorAction;
        }

        void Awake()
        {
            if (!machine) machine = FindObjectOfType<MachineSimulation>();
            if (!faults) faults = FindObjectOfType<MachineFaultController>();
        }

        public CoachingSnapshot GetCoachingSnapshot()
        {
            bool hasMachine = machine != null;
            bool hasRpm = hasMachine && machine.HasValidRpmReading;
            string faultKey = faults ? faults.ActiveFaultKey : "";
            return new CoachingSnapshot
            {
                fault = faultKey,
                faultId = faults ? faults.ActiveFaultId : "",
                rpm = hasRpm ? machine.CurrentRpm : -1f,
                motorRpm = hasRpm ? machine.CurrentRpm : -1f,
                drivenRpm = hasRpm ? machine.DrivenRpm : -1f,
                hasDrivenRpm = hasRpm,
                jamEngaged = faults && faults.SheetJammed,
                beltSlipping = faults && faults.BeltSlipping,
                rpmMissing = !hasRpm,
                stopRequested = hasMachine && machine.StopRequested,
                isolated = hasMachine && !machine.MainPowerOn,
                zeroSpeedVerified = hasRpm && machine.IsZeroSpeed,
                stateRevision = hasMachine ? machine.StateRevision : 0,
                capturedAt = DateTime.UtcNow.ToString("o"),
                guideVersion = "v1"
            };
        }

        public string GetMachineStateJson()
        {
            var material = machine ? machine.loadedMaterial : null;
            var snapshot = new MachineSnapshot
            {
                state = machine ? machine.State : "unavailable",
                mainPowerOn = machine && machine.MainPowerOn,
                runRequested = machine && machine.RunRequested,
                requestedRpm = machine ? machine.RequestedRpm : 0f,
                actualMotorRpm = machine ? machine.CurrentRpm : 0f,
                actualRollerRpm = machine ? machine.DrivenRpm : 0f,
                gripPercent = machine ? machine.GripSetting01 * 100f : 0f,
                finishedSheets = machine ? machine.FinishedSheetCount : 0,
                loadedMaterial = material ? material.displayName : "unknown",
                materialThicknessMm = material ? material.thicknessMm : 0f,
                recommendedGripMinPercent = material ? material.recommendedGripMin * 100f : 0f,
                recommendedGripMaxPercent = material ? material.recommendedGripMax * 100f : 0f,
                recommendedRpmMin = material ? material.recommendedRpmMin : 0f,
                recommendedRpmMax = material ? material.recommendedRpmMax : 0f,
                speedOutsideRecommendedRange = machine && machine.SpeedOutsideRecommendedRange,
                cableConnected = !faults || faults.CableConnected,
                sheetJammed = faults && faults.SheetJammed,
                beltSlipping = faults && faults.BeltSlipping,
                beltSeatedOnPulleys = !faults || !faults.BeltSlipping,
                faultPresent = faults && faults.ActiveFault != MachineFaultController.FaultScenario.None,
                safeForHandsOnRepair = faults && faults.SafeForHands,
                symptoms = faults ? faults.SymptomSummary : "Fault controller unavailable.",
                recommendedPhysicalAction = faults ? faults.RecoveryInstruction : "Fault controller unavailable.",
                lastOperatorAction = machine ? machine.LastAction : "Unavailable"
            };
            return JsonUtility.ToJson(snapshot, true);
        }

        public string GetComponentState(string componentId)
        {
            if (!machine) return "{\"error\":\"machine unavailable\"}";
            switch ((componentId ?? "").Trim().ToLowerInvariant())
            {
                case "motor": return "{\"component\":\"motor\",\"function\":\"drives the belt and roller train\",\"rpm\":" + machine.CurrentRpm.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "}";
                case "rollers": return "{\"component\":\"straightening rollers\",\"function\":\"remove coil set and feed sheet\",\"rpm\":" + machine.DrivenRpm.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ",\"jammed\":" + ((faults && faults.SheetJammed) ? "true" : "false") + ",\"physicalAction\":\"" + Escape(faults ? faults.RecoveryInstruction : "Unavailable") + "\"}";
                case "belt": return "{\"component\":\"drive belt\",\"function\":\"transfers motor torque to rollers\",\"slipping\":" + ((faults && faults.BeltSlipping) ? "true" : "false") + ",\"seatedOnPulleys\":" + ((!faults || !faults.BeltSlipping) ? "true" : "false") + ",\"physicalAction\":\"" + Escape(faults ? faults.RecoveryInstruction : "Unavailable") + "\"}";
                case "cable": return "{\"component\":\"cabinet control cable\",\"function\":\"carries the control circuit connection\",\"connected\":" + ((!faults || faults.CableConnected) ? "true" : "false") + ",\"physicalAction\":\"" + Escape(faults ? faults.RecoveryInstruction : "Unavailable") + "\"}";
                case "grip": return "{\"component\":\"loading grip\",\"function\":\"sets coil restraint and feed pressure\",\"percent\":" + (machine.GripSetting01 * 100f).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "}";
                case "speed_control": return "{\"component\":\"VFD speed potentiometer\",\"function\":\"sets requested line speed\",\"requestedRpm\":" + machine.RequestedRpm.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "}";
                default: return "{\"error\":\"unknown component id\",\"available\":[\"motor\",\"rollers\",\"belt\",\"cable\",\"grip\",\"speed_control\"]}";
            }
        }

        public string GetLoadedMaterialJson()
        {
            var p = machine ? machine.loadedMaterial : null;
            return p ? JsonUtility.ToJson(p, true) : "{\"material\":\"unknown\"}";
        }

        static string Escape(string value)
        {
            return (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        }
    }
}
