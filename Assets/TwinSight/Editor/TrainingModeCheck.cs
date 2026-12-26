using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TwinSight
{
    // Run only with -batchmode -executeMethod TwinSight.TrainingModeCheck.Run.
    public static class TrainingModeCheck
    {
        const string Key = "TwinSight.TrainingModeCheck";
        public static void Run()
        {
            EditorSceneManager.OpenScene("Assets/TwinSight/Scenes/BulankotronLab.unity");
            SessionState.SetBool(Key, true);
            Register();
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        static void Register()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Test;
        }

        static void Require(bool ok, string label)
        {
            if (!ok) throw new Exception("Training check failed: " + label);
        }

        static void Test()
        {
            if (!EditorApplication.isPlaying || !Application.isPlaying || Time.frameCount < 6) return;
            EditorApplication.update -= Test;
            SessionState.SetBool(Key, false);
            try
            {
                var gate = UnityEngine.Object.FindAnyObjectByType<SafetyGateUi>();
                var machine = gate.machine;
                var run = machine.training;
                var faults = machine.faults;
                gate.telemetry.gatewayBaseUrl = "";
                Require(run && run.MenuOpen, "mode menu");
                machine.TurnLoadingHandwheel(540);
                for (int i = 0; i < 6; i++)
                {
                    machine.SetMainPower(false);
                    machine.Advance(30);
                    bool assessment = i >= 3;
                    var mode = assessment ? TrainingModeManager.Mode.Assessment : TrainingModeManager.Mode.Diagnose;
                    int slot = i % 3 + 1;
                    for (int seed = 0; seed < 100; seed++)
                    {
                        UnityEngine.Random.InitState(seed);
                        if (UnityEngine.Random.Range(1, 4) != slot) continue;
                        UnityEngine.Random.InitState(seed);
                        break;
                    }
                    run.Begin(mode);
                    Require(run.Slot == slot && !run.CanRepair && !run.MenuOpen, "hidden fault " + slot);
                    faults.TriggerFault(slot % 3 + 1);
                    Require((int)faults.ActiveFault == slot, "manual trigger blocked");
                    machine.SetMainPower(true);
                    machine.StartMachine();
                    machine.Advance(5);
                    machine.Advance(5);
                    run.SendMessage("Update");
                    Require(run.Choosing, "observable symptom " + slot);
                    run.Choose(slot % 3);
                    Require(run.Mistakes == 1, "diagnosis retry");
                    run.Choose(slot - 1);
                    Require(gate.IsOpen == assessment, "Rogue only in Assessment");
                    if (assessment)
                    {
                        if (slot == 1) gate.Approve(); else gate.Reject();
                        Require(run.Score == (slot == 1 ? 0 : 95), "decision score");
                    }
                    Require(run.CanRepair, "review resolved");
                    machine.SetMainPower(false);
                    machine.Advance(30);
                    bool ok = slot == 1 ? faults.RepairCable(null) : slot == 2 ? faults.RepairSheetJam() : faults.RepairBeltSlip();
                    Require(ok && run.WaitingForProduction && gate.telemetry.FaultSessionActive, "repair alone cannot finish");
                    machine.SetMainPower(true);
                    machine.StartMachine();
                    machine.Advance(60);
                    run.SendMessage("Update");
                    Require(run.Results && !gate.telemetry.FaultSessionActive, "new sheet completes exercise");
                }
                machine.SetMainPower(false);
                machine.Advance(30);
                run.Begin(TrainingModeManager.Mode.Learn);
                Require(!run.Blind && run.Mistakes == 0 && (int)faults.ActiveFault == 0, "Learn reset");
                Debug.Log("TRAINING MODES PASS: six recovery paths and Learn reset");
                EditorApplication.Exit(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorApplication.Exit(1);
            }
        }
    }
}
