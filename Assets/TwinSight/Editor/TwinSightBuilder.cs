using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace TwinSight.Editor
{
    [InitializeOnLoad]
    public static class TwinSightBuilder
    {
        const string Root = "Assets/TwinSight";
        const string ScenePath = Root + "/Scenes/BulankotronLab.unity";
        const string BuildVersionPath = Root + "/BuildVersion.txt";
        const string BuildVersion = "13-wall-screen-poke-fault1";
        static Font font;

        static TwinSightBuilder() { EditorApplication.delayCall += AutoBuild; }
        static void AutoBuild()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) { EditorApplication.delayCall += AutoBuild; return; }
            if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorApplication.delayCall += AutoBuild; return; }
            if (File.Exists(ScenePath) && File.Exists(BuildVersionPath) && File.ReadAllText(BuildVersionPath) == BuildVersion) return;
            try { Build(); } catch (Exception ex) { File.WriteAllText(Root + "/BuildError.txt", ex.ToString()); Debug.LogException(ex); }
        }

        [MenuItem("TwinSight/Build Sheet Straightener Lab")]
        public static void Build()
        {
            Directory.CreateDirectory(Root + "/Scenes");
            Directory.CreateDirectory(Root + "/Prefabs");
            Directory.CreateDirectory(Root + "/Materials");
            Directory.CreateDirectory(Root + "/MaterialProfiles");
            string modelPath = Root + "/Models/Bulankotron.fbx";
            var importer = AssetImporter.GetAtPath(modelPath) as ModelImporter;
            if (importer == null) throw new Exception("Missing Bulankotron FBX.");
            importer.importAnimation = false;
            importer.animationType = ModelImporterAnimationType.None;
            importer.materialImportMode = ModelImporterMaterialImportMode.None;
            importer.SaveAndReimport();
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            Scene prior = SceneManager.GetActiveScene();
            Scene loadedTarget = default(Scene);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene candidate = SceneManager.GetSceneAt(i);
                if (candidate.path == ScenePath) { loadedTarget = candidate; break; }
            }

            bool replacingLoadedTarget = loadedTarget.IsValid() && loadedTarget.isLoaded;
            if (replacingLoadedTarget && loadedTarget.isDirty && !Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                Debug.Log("TwinSight build cancelled; the open lab scene has unsaved changes.");
                return;
            }

            Scene scene;
            if (replacingLoadedTarget && SceneManager.sceneCount == 1)
            {
                // Replace the only open generated scene in-place. A new untitled
                // scene must exist before Unity allows the asset path to be reused.
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                prior = default(Scene);
            }
            else
            {
                if (replacingLoadedTarget)
                {
                    bool priorWasTarget = prior.handle == loadedTarget.handle;
                    EditorSceneManager.CloseScene(loadedTarget, true);
                    if (priorWasTarget) prior = SceneManager.GetSceneAt(0);
                }
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, Application.isBatchMode ? NewSceneMode.Single : NewSceneMode.Additive);
            }
            SceneManager.SetActiveScene(scene);
            try
            {
                var model = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(modelPath));
                model.name = "Bulankotron Sheet Straightener";
                // The roller, reel, door, and lever meshes are re-parented under runtime pivots.
                // Unpack the imported model instance first so those hierarchy changes serialize cleanly.
                if (PrefabUtility.IsPartOfPrefabInstance(model))
                    PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                var machine = model.AddComponent<MachineSimulation>();
                var faults = model.AddComponent<MachineFaultController>();
                faults.machine = machine;
                machine.faults = faults;
                machine.motorPivot = Find(model, "ANIM_MotorShaftAndPulley");
                machine.drivenPulleyPivot = Find(model, "ANIM_LargeDrivenPulley");

                machine.handwheelPivot = Pivot(model, "INTERACT_LoadingHandwheel", "Wheel_SheetMetal_Low",
                    "Wheel_SheetMetal_Low", "Wheel_SheetMetal_Grip_Low");
                machine.coilPivot = Pivot(model, "ANIM_SheetCoilAndReel", "Disc_Low",
                    "Disc_Low", "Support_SheetMetal_1_Low", "Support_SheetMetal_2_Low", "Support_SheetMetal_3_Low");
                machine.disc2Pivot = Pivot(model, "ANIM_Disc2", "Disc_2_Low", "Disc_2_Low");
                faults.disc2Visual = machine.disc2Pivot;
                faults.beltVisual = FindOptional(model, "Belt_Low");
                machine.loadedMaterial = SheetProfile("MildSteel", "mild-steel", "Mild steel", 1.5f, .3f, .55f, 25f, 55f, 70f, 1f,
                    "General simulation profile. Replace limits with the machine manufacturer's verified process data.");
                SheetProfile("Aluminium", "aluminium", "Aluminium", 1.2f, .22f, .4f, 20f, 45f, 60f, 1.05f,
                    "Lower simulated grip range; excessive pressure may mark the sheet.");
                SheetProfile("StainlessSteel", "stainless-steel", "Stainless steel", 1.2f, .45f, .7f, 15f, 40f, 55f, .85f,
                    "Higher simulated grip and lower line-speed range.");
                var materialCarrier = machine.coilPivot.gameObject.AddComponent<MaterialProfileCarrier>();
                materialCarrier.profile = machine.loadedMaterial;
                machine.rollerPivots = new[]
                {
                    Pivot(model,"ANIM_StraightenerRoller_Top","RollerOrCylinder_01_Low","RollerOrCylinder_01_Low","Gear_RollerOrCylinder_1_Low","Gear_RollerOrCylinder_1.003_Low"),
                    Pivot(model,"ANIM_StraightenerRoller_LowerA","RollerOrCylinder_02_Low","RollerOrCylinder_02_Low","Gear_RollerOrCylinder_1.002_Low","Gear_RollerOrCylinder_1.005_Low"),
                    Pivot(model,"ANIM_StraightenerRoller_LowerB","RollerOrCylinder_02.001_Low","RollerOrCylinder_02.001_Low","Gear_RollerOrCylinder_1.001_Low","Gear_RollerOrCylinder_1.004_Low")
                };
                machine.pressHeads = new[]
                {
                    Find(model,"PunchCandidate_Low"), Find(model,"raz.001_Low"),
                    Find(model,"raz.002_Low"), Find(model,"raz.003_Low")
                };
                machine.pressTool = Find(model, "Press_Middle_Low");

                var leverShaft = Find(model, "Lever_Shaft_Low");
                Vector3 leverShaftAxisWorld = LongestMeshAxisWorld(leverShaft);
                var leverPivot = Pivot(model, "INTERACT_CabinetPowerLever", "Lever_Shaft_Low", "Lever_Low", "Lever_Grip_Low");
                var lever = leverPivot.gameObject.AddComponent<PowerLever>();
                lever.interactionHint = "CLICK · switch cabinet power ON / OFF";
                lever.localAxis = leverPivot.InverseTransformDirection(leverShaftAxisWorld).normalized;
                lever.onAngle = -58f;
                var doorPivot = Pivot(model, "INTERACT_CabinetDoor", "Cabinet_Door_Hinge_Left_Low", "Cabinet_Door_Left_Low", "Cabinet_Handle_Left_Low");
                var door = doorPivot.gameObject.AddComponent<CabinetDoor>();
                door.interactionHint = "CLICK · open / close electrical cabinet";
                var wheel = machine.handwheelPivot.gameObject.AddComponent<LoadingHandwheel>();
                wheel.interactionHint = "CLICK + DRAG · tighten / loosen sheet loading grip";

                string[] groups = { "ElectricalCabinet", "Motor", "Drive", "Press", "MaterialFeed", "Controls", "CablesAndPipes", "StructureAndFasteners" };
                Color[] colors =
                {
                    new Color(.23f,.42f,.62f), new Color(.21f,.48f,.35f), new Color(.8f,.4f,.09f), new Color(.43f,.3f,.52f),
                    new Color(.45f,.53f,.59f), new Color(.85f,.64f,.14f), new Color(.12f,.15f,.18f), new Color(.32f,.37f,.42f)
                };
                for (int i = 0; i < groups.Length; i++)
                {
                    var group = FindOptional(model, groups[i]);
                    if (!group) continue;
                    var material = Material(groups[i], colors[i], .25f);
                    foreach (var renderer in group.GetComponentsInChildren<MeshRenderer>())
                        renderer.sharedMaterials = Enumerable.Repeat(material, renderer.sharedMaterials.Length).ToArray();
                }
                Paint(machine.handwheelPivot, Material("Controls", colors[5], .25f));
                Paint(machine.coilPivot, Material("MaterialFeed", colors[4], .25f));
                Paint(machine.disc2Pivot, Material("MaterialFeed", colors[4], .25f));
                foreach (var roller in machine.rollerPivots) Paint(roller, Material("Drive", colors[2], .25f));
                Paint(leverPivot, Material("Controls", colors[5], .25f));
                Paint(doorPivot, Material("ElectricalCabinet", colors[0], .25f));

                foreach (var mesh in model.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (!mesh.GetComponent<Collider>())
                    {
                        var collider = mesh.gameObject.AddComponent<MeshCollider>();
                        collider.sharedMesh = mesh.sharedMesh;
                    }
                    if (mesh.GetComponentInParent<SelectablePart>()) continue;
                    string assembly = AssemblyOf(mesh.transform);
                    var part = mesh.gameObject.AddComponent<SelectablePart>();
                    part.assembly = assembly;
                    part.partName = Clean(mesh.name);
                    part.description = Describe(assembly, part.partName);
                    part.reading = Reading(assembly, mesh.name);
                }

                AddPart(machine.motorPivot, "Motor shaft, fan and drive pulley", "Motor", "The electric motor drives the belt and roller train. Its generated 3D hum follows actual simulated RPM.", SelectablePart.Reading.Motor);
                AddPart(machine.drivenPulleyPivot, "Large roller-drive pulley", "Drive", "The large pulley reduces motor speed and transfers torque to the straightening rollers.", SelectablePart.Reading.Driven);
                AddPart(machine.handwheelPivot, "Sheet loading grip wheel", "MaterialFeed", "Drag this handwheel while stopped to clamp the coil before starting.", SelectablePart.Reading.Handwheel);
                AddPart(machine.coilPivot, "Sheet metal coil and reel", "MaterialFeed", "The stock coil unwinds as the powered rollers pull sheet through the machine.", SelectablePart.Reading.Feed);
                AddPart(machine.disc2Pivot, "Disc 2 fixed surface", "MaterialFeed", "This secondary disc remains fixed while the driven feed components move.", SelectablePart.Reading.Feed);
                foreach (var roller in machine.rollerPivots)
                    AddPart(roller, Clean(roller.name), "Drive", "This powered cylinder and its end gears rotate as part of the straightening roller train.", SelectablePart.Reading.Roller);
                if (faults.beltVisual)
                {
                    var beltTarget = new GameObject("Drive Belt Correct Seating Target").transform;
                    beltTarget.SetParent(model.transform, true);
                    beltTarget.position = faults.beltVisual.position;
                    beltTarget.rotation = faults.beltVisual.rotation;
                    var beltRepair = faults.beltVisual.gameObject.AddComponent<BeltRepairPart>();
                    beltRepair.faults = faults;
                    beltRepair.seatingTarget = beltTarget;
                    beltRepair.interactionHint = "CLICK + DRAG · place loose belt back over pulleys";
                    var beltSource = faults.beltVisual.GetComponentInChildren<MeshFilter>();
                    var beltSourceRenderer = beltSource ? beltSource.GetComponent<Renderer>() : null;
                    if (beltSource && beltSource.sharedMesh && beltSourceRenderer)
                    {
                        var ghost = new GameObject("Glowing Belt Seating Ghost", typeof(MeshFilter), typeof(MeshRenderer));
                        ghost.transform.SetParent(beltTarget, true);
                        ghost.transform.position = beltSource.transform.position;
                        ghost.transform.rotation = beltSource.transform.rotation;
                        ghost.transform.localScale = beltSource.transform.lossyScale;
                        ghost.GetComponent<MeshFilter>().sharedMesh = beltSource.sharedMesh;
                        int slots = Mathf.Max(1, beltSourceRenderer.sharedMaterials.Length);
                        ghost.GetComponent<MeshRenderer>().sharedMaterials = Enumerable.Repeat(GhostMaterial("BeltSnapGhost"), slots).ToArray();
                        var beltZone = beltTarget.gameObject.AddComponent<SnapZoneVisual>();
                        beltZone.candidate = faults.beltVisual;
                        beltZone.targetRenderers = new Renderer[] { ghost.GetComponent<Renderer>() };
                        beltZone.nearDistance = beltRepair.handSnapDistance;
                        beltRepair.snapZone = beltZone;
                        beltTarget.gameObject.SetActive(false);
                    }
                    faults.beltRepair = beltRepair;
                    AddInteractionHitbox(faults.beltVisual, .07f);
                    AddPart(faults.beltVisual, "Drive belt", "Drive", "When slipped, grab the actual belt and place it back over the motor and driven pulley grooves.", SelectablePart.Reading.Belt);
                    AddHandBridge(faults.beltVisual, machine);
                }
                AddPart(leverPivot, "Cabinet main-power lever", "Controls", "Physical isolator for machine power. The start button is rejected while this lever is off.", SelectablePart.Reading.Power);
                AddPart(doorPivot, "Electrical cabinet door", "ElectricalCabinet", "Click to inspect the cabinet and reach its operating controls.", SelectablePart.Reading.Power);
                AddHandBridge(machine.handwheelPivot, machine);
                AddHandBridge(leverPivot, machine);
                AddHandBridge(doorPivot, machine);

                Bounds bounds = BoundsOf(model);
                Bounds cabinetBounds = BoundsOf(Find(model, "ElectricalCabinet").gameObject);
                float controlX = cabinetBounds.max.x + .06f;
                float controlY = cabinetBounds.center.y + .25f;
                var startStop = CreatePhysicalButton(model.transform, "Physical START STOP", new Vector3(controlX, controlY, cabinetBounds.center.z), new Color(.78f, .06f, .06f), PhysicalMachineButton.ButtonAction.StartStop, .09f);
                AddPart(startStop, "Red START / STOP pushbutton", "Controls", "A single raised operating button. Press once to start and again to stop the machine.", SelectablePart.Reading.Power);
                AddHandBridge(startStop, machine);

                var rpmKnob = CreateRpmKnob(model.transform, machine, new Vector3(controlX, cabinetBounds.center.y - .02f, cabinetBounds.center.z));
                AddPart(rpmKnob, "Line-speed RPM control", "Controls", "Grab and rotate this physical VFD potentiometer to set requested machine RPM.", SelectablePart.Reading.Power);
                AddHandBridge(rpmKnob, machine);

                var faultPanel = GameObject.CreatePrimitive(PrimitiveType.Cube);
                faultPanel.name = "Instructor Fault Panel";
                faultPanel.transform.SetParent(model.transform, true);
                faultPanel.transform.position = new Vector3(bounds.min.x - .22f, bounds.min.y + .72f, bounds.center.z);
                faultPanel.transform.localScale = new Vector3(.08f, .62f, .72f);
                faultPanel.GetComponent<Renderer>().sharedMaterial = Material("FaultPanel", new Color(.12f, .15f, .18f), .35f);
                for (int i = 1; i <= 3; i++)
                {
                    Vector3 position = faultPanel.transform.position + new Vector3(-.065f, .18f - (i - 1) * .18f, 0f);
                    var faultButton = CreateFaultButton(model.transform, faults, i, position);
                    AddPart(faultButton, "Fault " + i, "ScenarioControls", "Raised instructor control that arms Fault " + i + " without revealing its diagnosis.", SelectablePart.Reading.Power);
                    AddHandBridge(faultButton, machine);
                }
                IndustrialControlsInstaller.InstallInto(model.transform);

                var connectedCable = FindOptional(model, "Cable_Low");
                if (connectedCable)
                {
                    var looseCable = UnityEngine.Object.Instantiate(connectedCable.gameObject, connectedCable.parent).transform;
                    looseCable.name = "Fault Loose Control Cable";
                    looseCable.position += Vector3.down * .18f;
                    looseCable.rotation *= Quaternion.Euler(0f, 0f, 18f);
                    var replacementCable = UnityEngine.Object.Instantiate(connectedCable.gameObject, model.transform).transform;
                    replacementCable.name = "Replacement Control Cable";
                    replacementCable.position = new Vector3(bounds.center.x - .8f, bounds.min.y + 1.05f, bounds.center.z + .65f);
                    var socket = new GameObject("Control Cable Socket Target").transform;
                    socket.SetParent(model.transform, true);
                    socket.position = connectedCable.position;
                    socket.rotation = connectedCable.rotation;
                    var socketGlow = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    socketGlow.name = "Glowing Cable Socket";
                    socketGlow.transform.SetParent(socket, true);
                    socketGlow.transform.position = connectedCable.GetComponentInChildren<Renderer>().bounds.center;
                    socketGlow.transform.localScale = Vector3.one * .14f;
                    socketGlow.GetComponent<Renderer>().sharedMaterial = GhostMaterial("CableSnapGhost");
                    UnityEngine.Object.DestroyImmediate(socketGlow.GetComponent<Collider>());
                    var cableZone = socket.gameObject.AddComponent<SnapZoneVisual>();
                    cableZone.candidate = replacementCable;
                    cableZone.targetRenderers = new Renderer[] { socketGlow.GetComponent<Renderer>() };
                    var repair = replacementCable.gameObject.AddComponent<CableRepairPart>();
                    repair.faults = faults;
                    repair.socketTarget = socket;
                    repair.snapDistance = .32f;
                    repair.snapZone = cableZone;
                    repair.interactionHint = "CLICK + DRAG · install replacement control cable";
                    AddInteractionHitbox(replacementCable, .16f);
                    AddHandBridge(replacementCable, machine);
                    faults.connectedCable = connectedCable;
                    faults.looseCable = looseCable;
                    faults.replacementCable = replacementCable;
                    faults.cableSocket = socket;
                    socket.gameObject.SetActive(false);
                    looseCable.gameObject.SetActive(false);
                    replacementCable.gameObject.SetActive(false);
                }

                var sheetMaterial = Material("StraightenedSheet", new Color(.47f, .62f, .7f), .82f);
                var output = GameObject.CreatePrimitive(PrimitiveType.Cube);
                output.name = "Moving straightened sheet";
                output.transform.SetParent(model.transform, false);
                output.GetComponent<Renderer>().sharedMaterial = sheetMaterial;
                UnityEngine.Object.DestroyImmediate(output.GetComponent<Collider>());
                machine.outputSheet = output.transform;
                var finishedParent = new GameObject("Finished Sheet Stack");
                finishedParent.transform.SetParent(model.transform, false);
                machine.finishedSheetParent = finishedParent.transform;
                machine.sheetMaterial = sheetMaterial;

                // Derive the process path from the actual model rather than using
                // hand-entered axes. Sheet exits across Press_Top_Low and finished
                // blanks land inside Box_Low regardless of FBX axis conversion.
                Bounds rollerBounds = Find(model, "RollerOrCylinder_01_Low").GetComponentInChildren<Renderer>().bounds;
                Bounds pressOutletBounds = Find(model, "Press_Middle_Low").GetComponentInChildren<Renderer>().bounds;
                Bounds boxBounds = Find(model, "Box_Low").GetComponentInChildren<Renderer>().bounds;
                Vector3 processDirection = boxBounds.center - rollerBounds.center;
                processDirection.y = 0f;
                processDirection.Normalize();
                float outletExtent = Mathf.Abs(processDirection.x) * pressOutletBounds.extents.x + Mathf.Abs(processDirection.z) * pressOutletBounds.extents.z;
                machine.sheetStartWorld = new Vector3(pressOutletBounds.center.x, pressOutletBounds.center.y, pressOutletBounds.center.z) + processDirection * (outletExtent + .018f);
                machine.sheetDirectionWorld = processDirection;
                Vector3 collectionHorizontal = new Vector3(boxBounds.center.x, machine.sheetStartWorld.y, boxBounds.center.z);
                machine.sheetPathLength = Mathf.Max(.35f, Vector3.Distance(machine.sheetStartWorld, collectionHorizontal));
                machine.sheetWidth = Mathf.Min(pressOutletBounds.size.x * .82f, boxBounds.size.x * .78f);
                machine.collectedSheetLength = boxBounds.size.z * .68f;
                machine.sheetThickness = .014f;
                machine.collectionCenterWorld = new Vector3(boxBounds.center.x, boxBounds.center.y + boxBounds.size.y * .12f, boxBounds.center.z);

                Vector3 sheetSide = Vector3.Cross(Vector3.up, processDirection).normalized;
                var jamTarget = new GameObject("Jammed Sheet Alignment Target").transform;
                jamTarget.SetParent(model.transform, true);
                jamTarget.position = rollerBounds.center + processDirection * .16f + Vector3.up * (rollerBounds.extents.y * .2f);
                jamTarget.rotation = Quaternion.LookRotation(processDirection, Vector3.up);
                var jamGuide = GameObject.CreatePrimitive(PrimitiveType.Cube);
                jamGuide.name = "Jammed Sheet Green Alignment Guide";
                jamGuide.transform.SetParent(model.transform, true);
                jamGuide.transform.position = jamTarget.position + Vector3.down * .012f;
                jamGuide.transform.rotation = jamTarget.rotation;
                jamGuide.transform.localScale = new Vector3(machine.sheetWidth * .76f, .008f, .38f);
                jamGuide.GetComponent<Renderer>().sharedMaterial = GhostMaterial("JamAlignmentGuide");
                UnityEngine.Object.DestroyImmediate(jamGuide.GetComponent<Collider>());
                var jammedSheet = GameObject.CreatePrimitive(PrimitiveType.Cube);
                jammedSheet.name = "Interactive Jammed Sheet";
                jammedSheet.transform.SetParent(model.transform, true);
                jammedSheet.transform.localScale = new Vector3(machine.sheetWidth * .72f, machine.sheetThickness * 1.7f, .36f);
                jammedSheet.GetComponent<Renderer>().sharedMaterial = sheetMaterial;
                var jamRepair = jammedSheet.AddComponent<JammedSheetRepairPart>();
                jamRepair.faults = faults;
                jamRepair.alignmentTarget = jamTarget;
                jamRepair.alignmentGuide = jamGuide;
                var jamZone = jamGuide.AddComponent<SnapZoneVisual>();
                jamZone.candidate = jammedSheet.transform;
                jamZone.targetRenderers = new Renderer[] { jamGuide.GetComponent<Renderer>() };
                jamZone.nearDistance = jamRepair.snapDistance;
                jamRepair.snapZone = jamZone;
                jamRepair.faultOffsetWorld = sheetSide * .19f + Vector3.up * .035f;
                jamRepair.interactionHint = "CLICK + DRAG · align jammed sheet with green guide";
                faults.jammedSheetRepair = jamRepair;
                AddPart(jammedSheet.transform, "Skewed jammed sheet", "MaterialFeed", "Stop the drive, isolate power, then drag this sheet into the green alignment guide to clear the feed path.", SelectablePart.Reading.Feed);
                AddHandBridge(jammedSheet.transform, machine);
                jamRepair.ShowJammed(false);

                var motorBody = Find(model, "Motor_Body_Low").gameObject;
                var audio = motorBody.AddComponent<AudioSource>();
                audio.dopplerLevel = 0f;
                var motorAudio = motorBody.AddComponent<MachineAudio>();
                motorAudio.machine = machine;

                var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
                ground.name = "Workshop Floor";
                ground.transform.position = new Vector3(bounds.center.x, bounds.min.y - .13f, bounds.center.z);
                ground.transform.localScale = new Vector3(24, .2f, 24);
                ground.GetComponent<Renderer>().sharedMaterial = Material("Floor", new Color(.115f, .145f, .18f), 0);
                var platform = GameObject.CreatePrimitive(PrimitiveType.Cube);
                platform.name = "Machine Platform";
                platform.transform.position = new Vector3(bounds.center.x, bounds.min.y - .035f, bounds.center.z);
                platform.transform.localScale = new Vector3(bounds.size.x + .5f, .05f, bounds.size.z + .5f);
                platform.GetComponent<Renderer>().sharedMaterial = Material("Platform", new Color(.23f, .28f, .33f), .15f);

                var cameraObject = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
                cameraObject.tag = "MainCamera";
                var cam = cameraObject.GetComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(.075f, .105f, .14f);
                cam.nearClipPlane = .05f;
                cam.farClipPlane = 80;
                cam.fieldOfView = 40;
                Light("Key Light", new Vector3(45, -40, 0), 1.2f, new Color(1f, .96f, .90f), true);
                Light("Fill Light", new Vector3(30, 140, 0), .65f, new Color(.78f, .88f, 1f), false);
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.55f, .6f, .67f);

                var host = new GameObject("Desktop Experience");
                var experience = host.AddComponent<DesktopExperience>();
                experience.machine = machine;
                experience.viewCamera = cam;
                experience.orbitTarget = bounds.center;
                var stateRegistry = host.AddComponent<MachineStateRegistry>();
                stateRegistry.machine = machine;
                stateRegistry.faults = faults;
                var assistant = host.AddComponent<GroqAssistantController>();
                assistant.stateRegistry = stateRegistry;
                assistant.machine = machine;
                assistant.faults = faults;
                assistant.gatewayBaseUrl = "http://localhost:8787";
                assistant.proxyEndpoint = "";
                var telemetry = host.AddComponent<SessionTelemetry>();
                telemetry.machine = machine;
                telemetry.faults = faults;
                telemetry.gatewayBaseUrl = "http://localhost:8787";
                var safetyGate = host.AddComponent<SafetyGateUi>();
                safetyGate.assistant = assistant;
                safetyGate.telemetry = telemetry;
                safetyGate.machine = machine;
                safetyGate.gatewayBaseUrl = "http://localhost:8787";
                assistant.telemetry = telemetry;
                assistant.safetyGate = safetyGate;
                var assistantGesture = host.AddComponent<AssistantGestureBridge>();
                assistantGesture.assistant = assistant;
                experience.assistant = assistant;
                experience.ResetView();
                Canvas trainingCanvas = BuildUI(experience, assistant, safetyGate);

                Vector3 wallToViewer = Vector3.ProjectOnPlane(cam.transform.position - bounds.center, Vector3.up).normalized;
                if (wallToViewer.sqrMagnitude < .01f) wallToViewer = Vector3.back;
                float wallDistance = Mathf.Max(bounds.extents.x, bounds.extents.z) + 1.25f;
                float workshopFloorY = ground.transform.position.y + ground.transform.localScale.y * .5f;
                var displayWall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                displayWall.name = "Training Display Wall";
                displayWall.transform.position = new Vector3(bounds.center.x, workshopFloorY + 1.35f, bounds.center.z) - wallToViewer * wallDistance;
                displayWall.transform.rotation = Quaternion.LookRotation(wallToViewer, Vector3.up);
                displayWall.transform.localScale = new Vector3(3.2f, 1.75f, .12f);
                displayWall.GetComponent<Renderer>().sharedMaterial = Material("TrainingDisplayWall", new Color(.035f, .045f, .058f), .05f);
                var panelAnchor = new GameObject("Wall Screen Anchor").transform;
                panelAnchor.position = displayWall.transform.position + wallToViewer * .07f;
                panelAnchor.rotation = Quaternion.LookRotation(-wallToViewer, Vector3.up);

                var xrOrigin = new GameObject("Quest XR Origin").transform;
                xrOrigin.position = new Vector3(cam.transform.position.x, workshopFloorY, cam.transform.position.z);
                xrOrigin.rotation = Quaternion.Euler(0f, cam.transform.eulerAngles.y, 0f);
                cameraObject.transform.SetParent(xrOrigin, true);

                var voiceInput = host.AddComponent<QuestVoiceInput>();
                voiceInput.assistant = assistant;
                var handDriver = host.AddComponent<QuestHandInteractionDriver>();
                handDriver.xrOrigin = xrOrigin;
                handDriver.voiceInput = voiceInput;
                var handVisual = host.AddComponent<QuestTrackedHandVisual>();
                handVisual.xrOrigin = xrOrigin;
                handVisual.voiceInput = voiceInput;
                var questMode = host.AddComponent<QuestXRMode>();
                questMode.originRoot = xrOrigin;
                questMode.xrCamera = cam;
                questMode.desktopExperience = experience;
                questMode.trainingCanvas = trainingCanvas;
                questMode.panelAnchor = panelAnchor;
                questMode.voiceInput = voiceInput;

                PrefabUtility.SaveAsPrefabAsset(model, Root + "/Prefabs/BulankotronInteractive.prefab");
                EditorSceneManager.SaveScene(scene, ScenePath);
                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

                machine.SetMainPower(true);
                machine.TurnLoadingHandwheel(180f);
                machine.StartMachine();
                machine.Advance(2f);
                if (Mathf.Abs(machine.CurrentRpm - machine.operatingRpm) > .01f) throw new Exception("Physical power/grip/start sequence failed.");
                if (Mathf.Abs(machine.DrivenRpm - machine.operatingRpm * MachineSimulation.PulleyRatio) > .01f) throw new Exception("Pulley ratio check failed.");
                machine.Advance(2f);
                if (machine.FinishedSheetCount < 1) throw new Exception("Sheet output cycle failed.");
                machine.StopMachine();
                machine.Advance(2f);
                if (machine.CurrentRpm != 0) throw new Exception("Physical stop check failed.");

                int parts = model.GetComponentsInChildren<SelectablePart>().Length;
                int colliders = model.GetComponentsInChildren<Collider>().Length;
                int interactions = model.GetComponentsInChildren<MachineInteractable>().Length;
                if (parts < 10 || colliders < 100 || interactions < 8) throw new Exception("Interactive setup incomplete.");
                File.WriteAllText(Root + "/BuildReport.txt",
                    "Built " + DateTime.Now + "\nScene: " + ScenePath + "\nSelectable components: " + parts + "\nColliders: " + colliders +
                    "\nPhysical interactions: " + interactions + "\nModel bounds: " + bounds.size +
                    "\nPASS: Quest XR origin, hand pinch bridges, voice capture, lever, grip wheel, combined start/stop, RPM knob, three fault triggers, cable reconnection, jammed-sheet alignment, direct belt reseating, checked assistant recovery state, SafetyGateUi, SessionTelemetry, drive animation, sheet output and motor audio configured.\n");
                File.WriteAllText(BuildVersionPath, BuildVersion);
                Debug.Log("TwinSight sheet-straightener lab built successfully.");
            }
            finally
            {
                if (SceneManager.sceneCount > 1) EditorSceneManager.CloseScene(scene, true);
                if (prior.IsValid() && prior.isLoaded) SceneManager.SetActiveScene(prior);
                AssetDatabase.Refresh();
            }
        }

        [MenuItem("TwinSight/Open Sheet Straightener Lab")]
        static void OpenLab() { if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EditorSceneManager.OpenScene(ScenePath); }

        public static void BuildPlayer()
        {
            Build();
            // Build() also runs edit-time behavioral checks that temporarily move the
            // mechanism. Reload the clean saved scene before player serialization.
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            AssetDatabase.SaveAssets();
            var result = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath }, locationPathName = "Build/TwinSightLab.exe",
                target = BuildTarget.StandaloneWindows64, options = BuildOptions.None
            });
            if (result.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) throw new Exception("Player build failed: " + result.summary.result);
        }

        static Transform Pivot(GameObject model, string pivotName, string centerName, params string[] childNames)
        {
            var center = Find(model, centerName).GetComponentInChildren<Renderer>().bounds.center;
            var go = new GameObject(pivotName);
            go.transform.SetParent(model.transform, false);
            go.transform.position = center;
            foreach (string childName in childNames)
            {
                var child = Find(model, childName);
                child.SetParent(go.transform, true);
            }
            return go.transform;
        }

        static Transform Find(GameObject root, string name)
        {
            var found = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name);
            if (!found) throw new Exception("Required model object not found: " + name);
            return found;
        }
        static Transform FindOptional(GameObject root, string name) { return root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name); }
        static Bounds BoundsOf(GameObject root)
        {
            var renderers = root.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) throw new Exception("No renderers below " + root.name);
            var bounds = renderers[0].bounds;
            foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
            return bounds;
        }
        static Transform CreatePhysicalButton(Transform parent, string name, Vector3 worldPosition, Color color, PhysicalMachineButton.ButtonAction action, float radius = .055f)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, true);
            go.transform.position = worldPosition;
            go.transform.rotation = Quaternion.Euler(0, 0, 90);
            go.transform.localScale = new Vector3(radius, .045f, radius);
            go.GetComponent<Renderer>().sharedMaterial = Material(name, color, .2f);
            var button = go.AddComponent<PhysicalMachineButton>();
            button.action = action;
            button.interactionHint = action == PhysicalMachineButton.ButtonAction.StartStop ? "CLICK · physical machine START / STOP" :
                action == PhysicalMachineButton.ButtonAction.Start ? "CLICK · physical machine START" : "CLICK · physical machine STOP";
            return go.transform;
        }
        static Transform CreateRpmKnob(Transform parent, MachineSimulation machine, Vector3 worldPosition)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "Physical RPM Control Knob";
            go.transform.SetParent(parent, true);
            go.transform.position = worldPosition;
            go.transform.rotation = Quaternion.Euler(0, 0, 90);
            go.transform.localScale = new Vector3(.072f, .052f, .072f);
            go.GetComponent<Renderer>().sharedMaterial = Material("RpmKnob", new Color(.08f, .1f, .12f), .45f);
            var knob = go.AddComponent<RpmControlKnob>();
            knob.machine = machine;
            knob.localAxis = Vector3.up;
            knob.interactionHint = "CLICK + DRAG · adjust requested RPM";
            return go.transform;
        }
        static Transform CreateFaultButton(Transform parent, MachineFaultController faults, int faultNumber, Vector3 worldPosition)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "Fault " + faultNumber;
            go.transform.SetParent(parent, true);
            go.transform.position = worldPosition;
            go.transform.rotation = Quaternion.Euler(0, 180, 90);
            go.transform.localScale = new Vector3(.065f, .052f, .065f);
            go.GetComponent<Renderer>().sharedMaterial = Material("FaultButton" + faultNumber, new Color(.82f, .58f, .08f), .25f);
            var button = go.AddComponent<FaultTriggerButton>();
            button.faultNumber = faultNumber;
            button.faults = faults;
            button.interactionHint = "CLICK · arm FAULT " + faultNumber;
            return go.transform;
        }
        static void AddHandBridge(Transform target, MachineSimulation machine)
        {
            var interaction = target.GetComponent<MachineInteractable>();
            if (!interaction) return;
            var bridge = target.GetComponent<HandInteractionBridge>();
            if (!bridge) bridge = target.gameObject.AddComponent<HandInteractionBridge>();
            bridge.machine = machine;
            bridge.target = interaction;
        }
        static void AddInteractionHitbox(Transform target, float padding)
        {
            Bounds bounds = BoundsOf(target.gameObject);
            var hitbox = new GameObject("Hand Interaction Hitbox", typeof(BoxCollider));
            hitbox.transform.position = bounds.center;
            hitbox.transform.rotation = Quaternion.identity;
            hitbox.transform.localScale = Vector3.one;
            hitbox.transform.SetParent(target, true);
            hitbox.GetComponent<BoxCollider>().size = bounds.size + Vector3.one * padding;
        }
        static void WorldLabel(Transform parent, string value, Vector3 worldPosition, Vector3 facing, float size, Color color)
        {
            var go = new GameObject(value + " Label", typeof(TextMesh));
            go.transform.SetParent(parent, true);
            go.transform.position = worldPosition;
            go.transform.rotation = Quaternion.LookRotation(facing, Vector3.up);
            var text = go.GetComponent<TextMesh>();
            text.text = value;
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.fontSize = 64;
            text.characterSize = size;
            text.color = color;
        }
        static void Paint(Transform root, Material material)
        {
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>())
                renderer.sharedMaterials = Enumerable.Repeat(material, renderer.sharedMaterials.Length).ToArray();
        }
        static Vector3 LongestMeshAxisWorld(Transform root)
        {
            var filter = root.GetComponentInChildren<MeshFilter>();
            if (!filter || !filter.sharedMesh) return root.forward;
            Vector3 size = filter.sharedMesh.bounds.size;
            Vector3 localAxis = size.x >= size.y && size.x >= size.z ? Vector3.right :
                                size.y >= size.z ? Vector3.up : Vector3.forward;
            return filter.transform.TransformDirection(localAxis).normalized;
        }
        static string AssemblyOf(Transform t)
        {
            string[] names = { "ElectricalCabinet", "Motor", "Drive", "Press", "MaterialFeed", "Controls", "CablesAndPipes", "StructureAndFasteners" };
            for (Transform p = t; p; p = p.parent) if (names.Contains(p.name)) return p.name;
            return "Machine";
        }
        static string Clean(string n) { return System.Text.RegularExpressions.Regex.Replace(n.Replace("_Low", "").Replace("_low", "").Replace('_', ' '), @"\.\d+", ""); }
        static SelectablePart.Reading Reading(string group, string n)
        {
            if (n.Contains("Belt")) return SelectablePart.Reading.Belt;
            if (n.Contains("RollerOrCylinder") || n.Contains("Gear_Roller")) return SelectablePart.Reading.Roller;
            if (group == "Press") return SelectablePart.Reading.Press;
            if (group == "MaterialFeed") return SelectablePart.Reading.Feed;
            if (group == "ElectricalCabinet" || group == "Controls") return SelectablePart.Reading.Power;
            return SelectablePart.Reading.Static;
        }
        static string Describe(string group, string name)
        {
            switch (group)
            {
                case "ElectricalCabinet": return name + " is part of the electrical cabinet and machine-control system.";
                case "Motor": return name + " is part of the powered motor assembly.";
                case "Drive": return name + " transfers motion through the belt, pulleys, rollers, and meshing gears.";
                case "Press": return name + " belongs to the finishing head after the straightening rollers.";
                case "MaterialFeed": return name + " guides or feeds sheet metal from the coil into the straightener.";
                default: return name + " belongs to " + group + ".";
            }
        }
        static void AddPart(Transform t, string name, string assembly, string description, SelectablePart.Reading reading)
        {
            var existing = t.GetComponent<SelectablePart>();
            var part = existing ? existing : t.gameObject.AddComponent<SelectablePart>();
            part.partName = name; part.assembly = assembly; part.description = description; part.reading = reading;
        }
        static Material Material(string name, Color color, float metallic)
        {
            string path = Root + "/Materials/" + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material) { material = new Material(Shader.Find("Standard")); AssetDatabase.CreateAsset(material, path); }
            material.color = color;
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Glossiness", .38f);
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", Color.black);
            return material;
        }
        static Material GhostMaterial(string name)
        {
            var material = Material(name, new Color(1f, .65f, .08f, .35f), .05f);
            material.SetFloat("_Mode", 3f);
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
            material.DisableKeyword("_ALPHATEST_ON");
            material.EnableKeyword("_ALPHABLEND_ON");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.EnableKeyword("_EMISSION");
            material.renderQueue = 3000;
            return material;
        }
        static SheetMaterialProfile SheetProfile(string assetName, string id, string displayName, float thicknessMm,
            float gripMin, float gripMax, float rpmMin, float rpmMax, float maximumRpm, float feedScale, string notes)
        {
            string path = Root + "/MaterialProfiles/" + assetName + ".asset";
            var profile = AssetDatabase.LoadAssetAtPath<SheetMaterialProfile>(path);
            if (!profile)
            {
                profile = ScriptableObject.CreateInstance<SheetMaterialProfile>();
                AssetDatabase.CreateAsset(profile, path);
            }
            profile.materialId = id;
            profile.displayName = displayName;
            profile.thicknessMm = thicknessMm;
            profile.recommendedGripMin = gripMin;
            profile.recommendedGripMax = gripMax;
            profile.recommendedRpmMin = rpmMin;
            profile.recommendedRpmMax = rpmMax;
            profile.maximumRpm = maximumRpm;
            profile.feedScale = feedScale;
            profile.notes = notes;
            EditorUtility.SetDirty(profile);
            return profile;
        }
        static void Light(string name, Vector3 rotation, float power, Color color, bool castShadows)
        {
            var go = new GameObject(name, typeof(UnityEngine.Light));
            go.transform.eulerAngles = rotation;
            var light = go.GetComponent<UnityEngine.Light>();
            light.type = LightType.Directional;
            light.intensity = power;
            light.color = color;
            light.shadows = castShadows ? LightShadows.Soft : LightShadows.None;
            light.shadowStrength = .72f;
        }

        static RectTransform Rect(string name, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = anchor; rect.pivot = pivot; rect.anchoredPosition = pos; rect.sizeDelta = size;
            return rect;
        }
        static Text Label(Transform parent, string text, int size, Vector2 pos, Vector2 dimensions, Color? color = null)
        {
            var rect = Rect("Label", parent, new Vector2(0, 1), new Vector2(0, 1), pos, dimensions);
            var label = rect.gameObject.AddComponent<Text>();
            label.font = font; label.text = text; label.fontSize = size; label.color = color ?? new Color(.88f, .92f, .97f);
            label.supportRichText = true; label.raycastTarget = false;
            return label;
        }
        static RectTransform Panel(string name, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var rect = Rect(name, parent, anchor, pivot, pos, size);
            rect.gameObject.AddComponent<Image>().color = new Color(.045f, .067f, .095f, .94f);
            return rect;
        }
        static Canvas BuildUI(DesktopExperience e, GroqAssistantController assistant, SafetyGateUi safetyGate)
        {
            var canvasObject = new GameObject("Training UI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = canvasObject.GetComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasObject.GetComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; scaler.referenceResolution = new Vector2(1600, 900); scaler.matchWidthOrHeight = .5f;
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            Label(canvas.transform, "TWINSIGHT  /  SHEET STRAIGHTENER", 26, new Vector2(28, -24), new Vector2(760, 40));
            Label(canvas.transform, "PHYSICAL MACHINE CONTROLS · INTERACTIVE PROCESS", 14, new Vector2(30, -67), new Vector2(900, 30), new Color(.53f, .66f, .77f));

            var status = Panel("Machine Status", canvas.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(24, -120), new Vector2(285, 210));
            Label(status, "LIVE MACHINE STATUS", 13, new Vector2(20, -18), new Vector2(245, 24), new Color(.45f, .78f, .95f));
            e.stateText = Label(status, "POWER ISOLATED", 19, new Vector2(20, -55), new Vector2(245, 32));
            e.actualText = Label(status, "0.0 RPM", 38, new Vector2(20, -92), new Vector2(245, 58));
            e.productionText = Label(status, "GRIP 0% · TARGET 55 RPM · SHEETS 0\nMILD STEEL", 12, new Vector2(20, -154), new Vector2(245, 48), new Color(.58f, .72f, .82f));

            var right = Panel("Component Inspector", canvas.transform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-24, -120), new Vector2(300, 470));
            e.partAssembly = Label(right, "PHYSICAL CONTROL WORKFLOW", 13, new Vector2(20, -20), new Vector2(260, 40), new Color(.45f, .78f, .95f));
            e.partTitle = Label(right, "Operate the machine", 24, new Vector2(20, -75), new Vector2(260, 90));
            e.partDescription = Label(right, "", 16, new Vector2(20, -175), new Vector2(260, 165));
            e.partStatus = Label(right, "", 16, new Vector2(20, -350), new Vector2(260, 100), new Color(.45f, .9f, .74f));

            var footer = Panel("Status Message", canvas.transform, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 18), new Vector2(1160, 58));
            e.actionText = Label(footer, "Open the cabinet and switch the yellow power lever ON.", 16, new Vector2(20, -17), new Vector2(1120, 30));
            e.interactionText = Label(canvas.transform, "", 16, new Vector2(610, -760), new Vector2(380, 34), new Color(1f, .8f, .3f));
            e.interactionText.alignment = TextAnchor.MiddleCenter;
            var hint = Rect("View Help", canvas.transform, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 85), new Vector2(1000, 28));
            var text = hint.gameObject.AddComponent<Text>();
            text.font = font; text.text = "VR: INDEX FINGERTIP press buttons  ·  THUMB + INDEX grab  ·  LEFT THUMB + MIDDLE voice     |     DESKTOP: CLICK / DRAG controls  ·  RIGHT DRAG orbit";
            text.fontSize = 14; text.alignment = TextAnchor.MiddleCenter; text.color = new Color(.65f, .76f, .86f); text.raycastTarget = false;

            var aiPanel = Panel("AI Assistant", canvas.transform, new Vector2(0, 0), new Vector2(0, 0), new Vector2(24, 100), new Vector2(460, 356));
            if (safetyGate) safetyGate.assistantPanel = aiPanel;
            assistant.statusText = Label(aiPanel, "AI · WAITING FOR WORDS", 13, new Vector2(18, -16), new Vector2(394, 24), new Color(.45f, .78f, .95f));
            assistant.transcriptText = Label(aiPanel, "YOU\nPerform the assistant gesture and speak.", 14, new Vector2(18, -52), new Vector2(394, 65), new Color(.72f, .78f, .84f));
            assistant.responseText = Label(aiPanel, "ASSISTANT\nMachine state is ready. Configure the secure proxy URL, then type a test question below.", 14, new Vector2(18, -122), new Vector2(394, 110), new Color(.45f, .9f, .74f));

            var inputRect = Rect("Desktop AI Test Input", aiPanel, new Vector2(0, 1), new Vector2(0, 1), new Vector2(18, -252), new Vector2(300, 42));
            inputRect.gameObject.AddComponent<Image>().color = new Color(.02f, .03f, .045f, 1f);
            var inputTextRect = Rect("Text", inputRect, new Vector2(0, .5f), new Vector2(0, .5f), new Vector2(12, 0), new Vector2(276, 30));
            var inputText = inputTextRect.gameObject.AddComponent<Text>();
            inputText.font = font; inputText.fontSize = 14; inputText.color = Color.white; inputText.supportRichText = false;
            var placeholderRect = Rect("Placeholder", inputRect, new Vector2(0, .5f), new Vector2(0, .5f), new Vector2(12, 0), new Vector2(276, 30));
            var placeholder = placeholderRect.gameObject.AddComponent<Text>();
            placeholder.font = font; placeholder.fontSize = 14; placeholder.fontStyle = FontStyle.Italic;
            placeholder.color = new Color(.55f, .62f, .68f); placeholder.text = "Ask about the machine or current fault...";
            var input = inputRect.gameObject.AddComponent<InputField>();
            input.textComponent = inputText; input.placeholder = placeholder; input.lineType = InputField.LineType.SingleLine;
            assistant.desktopTestInput = input;

            var askRect = Rect("Ask", aiPanel, new Vector2(0, 1), new Vector2(0, 1), new Vector2(330, -252), new Vector2(82, 42));
            var askImage = askRect.gameObject.AddComponent<Image>(); askImage.color = new Color(.12f, .48f, .62f, 1f);
            var askButton = askRect.gameObject.AddComponent<Button>(); askButton.targetGraphic = askImage;
            var submit = askRect.gameObject.AddComponent<AssistantSubmitButton>(); submit.assistant = assistant;
            var askLabel = Label(askRect, "ASK", 15, new Vector2(0, 0), new Vector2(82, 42), Color.white);
            askLabel.alignment = TextAnchor.MiddleCenter;
            e.Refresh();
            return canvas;
        }
    }
}
