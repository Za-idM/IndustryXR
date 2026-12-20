// Unity EditMode test fixture for MachineSimulation, MachineFaultController,
// and MachineStateRegistry rules. Not executed in this environment because
// Unity Editor is unavailable inside the sandbox; run via Unity Test Runner
// (Window > General > Test Runner > EditMode).
#if UNITY_EDITOR
using NUnit.Framework;
using UnityEngine;

namespace TwinSight.Tests
{
    public sealed class SimulationInterlockTests
    {
        GameObject root;
        MachineSimulation machine;
        MachineFaultController faults;
        MachineStateRegistry registry;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("TestMachine");
            machine = root.AddComponent<MachineSimulation>();
            faults = root.AddComponent<MachineFaultController>();
            registry = root.AddComponent<MachineStateRegistry>();
            machine.faults = faults;
            faults.machine = machine;
            registry.machine = machine;
            registry.faults = faults;
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(root);
        }

        [Test]
        public void StartBlockedWithoutPowerOrGrip()
        {
            machine.StartMachine();
            Assert.IsFalse(machine.RunRequested);
            machine.SetMainPower(true);
            machine.StartMachine();
            Assert.IsFalse(machine.RunRequested);
        }

        [Test]
        public void Fault2JamRequiresStopZeroSpeedAndIsolationBeforeRepair()
        {
            machine.SetMainPower(true);
            machine.TurnLoadingHandwheel(180f);
            faults.TriggerFault(2);
            machine.StartMachine();
            Assert.IsTrue(machine.RunRequested, "Start was rejected: " + machine.LastAction);
            machine.Advance(2.5f);
            Assert.IsTrue(machine.RunRequested, "Run cleared during advance: " + machine.LastAction);
            // Diagnostic: report observed internals so a failure names the root cause.
            Debug.Log("[ixr-test] after Advance(2.5): rpm=" + machine.CurrentRpm + " run=" + machine.RunRequested + " fault=" + faults.ActiveFault + " jammed=" + faults.SheetJammed);
            // The jam engages after 2.2 s of powered run above 5 RPM. A single 2.5 s
            // step only accumulates poweredRunTime once the RPM gate passes inside
            // the same call, so advance in realistic per-frame steps.
            for (int i = 0; i < 40 && !faults.SheetJammed; i++) machine.Advance(0.1f);
            Assert.AreEqual(MachineFaultController.FaultScenario.Fault2, faults.ActiveFault, "ActiveFault=" + faults.ActiveFault + " msg=" + machine.LastAction);
            Assert.IsTrue(faults.SheetJammed, "SheetJammed=false rpm=" + machine.CurrentRpm + " state=" + machine.State + " run=" + machine.RunRequested);
            Assert.IsFalse(faults.RepairSheetJam()); // running

            machine.StopMachine();
            machine.Advance(0.2f);
            Assert.IsFalse(machine.IsZeroSpeed);
            Assert.IsFalse(faults.RepairSheetJam()); // coasting

            machine.Advance(3.0f);
            Assert.IsTrue(machine.IsZeroSpeed);
            Assert.IsFalse(faults.RepairSheetJam()); // still powered

            machine.SetMainPower(false);
            Assert.IsTrue(faults.RepairSheetJam()); // eligible
            Assert.AreEqual(MachineFaultController.FaultScenario.None, faults.ActiveFault);
        }

        [Test]
        public void RestoringPowerInvalidatesSafeForHands()
        {
            machine.SetMainPower(false);
            Assert.IsTrue(machine.IsZeroSpeed);
            Assert.IsTrue(faults.SafeForHands);
            machine.SetMainPower(true);
            Assert.IsFalse(faults.SafeForHands);
        }

        [Test]
        public void CoachingSnapshotReportsMissingRpmWithoutInferringZero()
        {
            machine.SetMainPower(false);
            machine.SetRpmReadingValid(false);
            var snap = registry.GetCoachingSnapshot();
            Assert.IsTrue(snap.rpmMissing);
            Assert.IsFalse(snap.zeroSpeedVerified);
            Assert.IsFalse(faults.SafeForHands);
            Assert.Less(snap.rpm, 0f);
        }
    }
}
#endif
