using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TwinSight.Editor
{
    public static class IndustrialControlsInstaller
    {
        const string ButtonAssetPath = "Assets/industrial-switches-and-buttons-free-sample/source/switches_and_buttons_sample.glb";
        const string KnobAssetPath = "Assets/rotary-knob/source/Rotary Knob.glb";

        [MenuItem("TwinSight/Install Industrial Control Models")]
        public static void InstallInOpenScene()
        {
            var machine = UnityEngine.Object.FindObjectsByType<MachineSimulation>(FindObjectsInactive.Include).FirstOrDefault();
            if (!machine) throw new InvalidOperationException("Open BulankotronLab before installing the industrial controls.");
            InstallInto(machine.transform);
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
            Debug.Log("TwinSight industrial pushbuttons and RPM knob installed and mounted.");
        }

        public static void InstallInto(Transform machineRoot)
        {
            GameObject buttonAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ButtonAssetPath);
            GameObject knobAsset = AssetDatabase.LoadAssetAtPath<GameObject>(KnobAssetPath);
            if (!buttonAsset || !knobAsset)
                throw new InvalidOperationException(
                    "Unity has not imported the downloaded GLB files as model prefabs. " +
                    "Wait for the Unity glTFast package to finish installing, right-click both GLB files and choose Reimport, then retry.");

            Transform startStop = Find(machineRoot, "Physical START STOP");
            Transform rpm = Find(machineRoot, "Physical RPM Control Knob");
            Transform fault1 = Find(machineRoot, "Fault 1");
            Transform fault2 = Find(machineRoot, "Fault 2");
            Transform fault3 = Find(machineRoot, "Fault 3");

            RemoveFloatingLabel(machineRoot, "START / STOP Label");
            RemoveFloatingLabel(machineRoot, "LINE SPEED / RPM Label");
            RemoveFloatingLabel(machineRoot, "FAULT 1 Label");
            RemoveFloatingLabel(machineRoot, "FAULT 2 Label");
            RemoveFloatingLabel(machineRoot, "FAULT 3 Label");

            CreateOperatorPlate(machineRoot, startStop, rpm);
            InstallButton(startStop, buttonAsset, "Button_05.002", .145f, "START\nSTOP", .009f);
            InstallKnob(rpm, knobAsset, .18f);
            InstallButton(fault1, buttonAsset, "Button_05.002", .115f, "FAULT\n1", .0075f);
            InstallButton(fault2, buttonAsset, "Button_05.002", .115f, "FAULT\n2", .0075f);
            InstallButton(fault3, buttonAsset, "Button_05.002", .115f, "FAULT\n3", .0075f);
            InstallMachineReadouts(machineRoot, rpm);
        }

        static void InstallMachineReadouts(Transform machineRoot, Transform rpmControl)
        {
            MachineSimulation machine = machineRoot.GetComponent<MachineSimulation>();
            if (!machine || !machine.handwheelPivot)
                throw new InvalidOperationException("The machine or loading handwheel was not available for the local readouts.");

            Transform old = FindOptional(machineRoot, "Machine Local Readouts");
            if (old) UnityEngine.Object.DestroyImmediate(old.gameObject);

            Transform root = new GameObject("Machine Local Readouts").transform;
            root.SetParent(machineRoot, false);
            TextMesh rpmText = CreateReadout(
                root, "RPM Meter",
                rpmControl.localPosition + new Vector3(-.021f, .145f, 0f),
                new Vector3(.03f, .078f, .34f));
            TextMesh gripText = CreateReadout(
                root, "Grip Meter",
                machine.handwheelPivot.localPosition + new Vector3(.06f, .35f, 0f),
                new Vector3(.03f, .10f, .26f));

            MachineMountedReadouts readouts = machine.GetComponent<MachineMountedReadouts>();
            if (!readouts) readouts = machine.gameObject.AddComponent<MachineMountedReadouts>();
            readouts.machine = machine;
            readouts.rpmText = rpmText;
            readouts.gripText = gripText;
            EditorUtility.SetDirty(readouts);
        }

        static TextMesh CreateReadout(Transform parent, string name, Vector3 localPosition, Vector3 localSize)
        {
            GameObject housing = GameObject.CreatePrimitive(PrimitiveType.Cube);
            housing.name = name;
            housing.transform.SetParent(parent, false);
            housing.transform.localPosition = localPosition;
            housing.transform.localScale = localSize;
            Collider collider = housing.GetComponent<Collider>();
            if (collider) UnityEngine.Object.DestroyImmediate(collider);
            housing.GetComponent<Renderer>().sharedMaterial = ReadoutFrameMaterial();

            GameObject screen = GameObject.CreatePrimitive(PrimitiveType.Cube);
            screen.name = name + " Screen";
            screen.transform.SetParent(parent, false);
            screen.transform.localPosition = localPosition + new Vector3(localSize.x * .54f, 0f, 0f);
            screen.transform.localScale = new Vector3(.006f, localSize.y * .78f, localSize.z * .90f);
            Collider screenCollider = screen.GetComponent<Collider>();
            if (screenCollider) UnityEngine.Object.DestroyImmediate(screenCollider);
            screen.GetComponent<Renderer>().sharedMaterial = ReadoutScreenMaterial();

            GameObject display = new GameObject(name + " Text", typeof(TextMesh));
            display.transform.SetParent(parent, false);
            display.transform.localPosition = localPosition + new Vector3(localSize.x * .68f, 0f, 0f);
            // TextMesh faces local -Z. Both meter faces point along machine +X.
            display.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
            display.transform.localScale = Vector3.one;
            TextMesh text = display.GetComponent<TextMesh>();
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.fontSize = 80;
            text.characterSize = .012f;
            text.color = new Color(.25f, 1f, .68f, 1f);
            text.text = name == "RPM Meter" ? "RPM 00  SET 55" : "GRIP 00%";
            return text;
        }

        static Material ReadoutFrameMaterial()
        {
            return ReadoutMaterial(
                "Assets/TwinSight/Materials/MachineReadoutFrame.mat",
                "MachineReadoutFrame", new Color(.14f, .18f, .20f, 1f), .65f, .5f);
        }

        static Material ReadoutScreenMaterial()
        {
            return ReadoutMaterial(
                "Assets/TwinSight/Materials/MachineReadoutScreen.mat",
                "MachineReadoutScreen", new Color(.008f, .025f, .032f, 1f), .1f, .35f);
        }

        static Material ReadoutMaterial(string path, string name, Color color, float metallic, float smoothness)
        {
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material)
            {
                material = new Material(Shader.Find("Standard"));
                material.name = name;
                AssetDatabase.CreateAsset(material, path);
            }
            material.color = color;
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Glossiness", smoothness);
            EditorUtility.SetDirty(material);
            return material;
        }

        static void CreateOperatorPlate(Transform machineRoot, Transform startStop, Transform rpm)
        {
            Transform old = FindOptional(machineRoot, "Operator Control Plate");
            if (old) UnityEngine.Object.DestroyImmediate(old.gameObject);
            GameObject plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plate.name = "Operator Control Plate";
            plate.transform.SetParent(machineRoot, false);
            Vector3 a = startStop.localPosition;
            Vector3 b = rpm.localPosition;
            plate.transform.localPosition = new Vector3(Mathf.Min(a.x, b.x) - .052f, (a.y + b.y) * .5f, (a.z + b.z) * .5f);
            plate.transform.localScale = new Vector3(.035f, Mathf.Abs(a.y - b.y) + .34f, .38f);
            Material material = AssetDatabase.LoadAssetAtPath<Material>("Assets/TwinSight/Materials/Controls.mat");
            if (material) plate.GetComponent<Renderer>().sharedMaterial = material;
        }

        static void InstallButton(Transform target, GameObject asset, string nodeName, float diameter, string engraving, float characterSize)
        {
            ClearInstalledVisual(target);
            DisablePrimitive(target);
            // The instructor panel faces the opposite aisle from the operator plate.
            if (target.GetComponent<FaultTriggerButton>())
                target.localRotation = Quaternion.Euler(0f, 180f, 90f);
            target.localScale = Vector3.one;

            Transform visual = new GameObject("Industrial Control Visual").transform;
            visual.SetParent(target, false);
            GameObject instance = UnityEngine.Object.Instantiate(asset, visual);
            instance.name = "Imported Button Source";
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;
            Transform selected = instance.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == nodeName);
            if (!selected) selected = instance.GetComponentsInChildren<Renderer>(true).Select(r => r.transform).FirstOrDefault();
            if (!selected) throw new InvalidOperationException("No rendered button node was found in " + asset.name);
            selected.SetParent(visual, false);
            selected.localPosition = Vector3.zero; // Remove the sample sheet's gallery/layout offset.
            UnityEngine.Object.DestroyImmediate(instance);

            Bounds bounds = LocalBounds(visual);
            // The downloaded switch model is authored with X as its push/depth axis.
            float across = Mathf.Max(bounds.size.y, bounds.size.z);
            float scale = across > .0001f ? diameter / across : 1f;
            visual.localScale = Vector3.one * scale;
            visual.localPosition = Vector3.zero;
            MachineMountedReadouts.AlignButtonVisual(visual);

            float depth = Mathf.Max(.02f, bounds.size.x * scale);

            var collider = target.gameObject.AddComponent<BoxCollider>();
            collider.center = new Vector3(0f, -depth * .5f, 0f);
            collider.size = new Vector3(diameter * 1.06f, depth, diameter * 1.06f);
            AddEngraving(target, engraving, depth + .0015f, characterSize);
        }

        static void InstallKnob(Transform target, GameObject asset, float diameter)
        {
            ClearInstalledVisual(target);
            DisablePrimitive(target);
            target.localScale = Vector3.one;

            Transform visual = new GameObject("Industrial Control Visual").transform;
            visual.SetParent(target, false);
            visual.localRotation = Quaternion.Euler(180f, 0f, 0f);
            GameObject instance = UnityEngine.Object.Instantiate(asset, visual);
            instance.name = "Imported Knob Source";
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;

            Transform fixedBase = FindOptional(instance.transform, "Knob base");
            Transform grip = FindOptional(instance.transform, "Grip");
            Transform top = FindOptional(instance.transform, "Top face");
            Transform index = FindOptional(instance.transform, "Index line");
            if (!fixedBase || !grip || !top || !index) throw new InvalidOperationException("The rotary-knob GLB hierarchy did not contain the expected separated parts.");

            Vector3 pivot = fixedBase.localPosition;
            fixedBase.SetParent(visual, false);
            fixedBase.localPosition -= pivot;
            Transform rotating = new GameObject("RPM Rotating Visual").transform;
            rotating.SetParent(visual, false);
            grip.SetParent(rotating, false);
            top.SetParent(rotating, false);
            index.SetParent(rotating, false);
            grip.localPosition -= pivot;
            top.localPosition -= pivot;
            index.localPosition -= pivot;
            UnityEngine.Object.DestroyImmediate(instance);

            Bounds bounds = LocalBounds(visual);
            float across = Mathf.Max(bounds.size.x, bounds.size.z);
            float scale = across > .0001f ? diameter / across : 1f;
            visual.localScale = Vector3.one * scale;
            visual.localPosition = Vector3.zero;

            var collider = target.gameObject.AddComponent<BoxCollider>();
            collider.center = new Vector3(0f, -.055f, 0f);
            collider.size = new Vector3(diameter * 1.08f, .12f, diameter * 1.08f);
            var knob = target.GetComponent<RpmControlKnob>();
            if (knob)
            {
                knob.rotatingVisual = rotating;
                knob.localAxis = Vector3.up;
                EditorUtility.SetDirty(knob);
            }
            AddEngraving(target, "RPM", .08f, .009f);
        }

        static void AddEngraving(Transform target, string value, float surfaceDistance, float characterSize)
        {
            GameObject label = new GameObject("Engraved Label", typeof(TextMesh));
            label.transform.SetParent(target, false);
            Vector3 outward = -target.up.normalized;
            label.transform.position = target.position + outward * surfaceDistance;
            label.transform.rotation = Quaternion.LookRotation(-outward, Vector3.up);
            TextMesh text = label.GetComponent<TextMesh>();
            text.text = value;
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.fontSize = 80;
            text.characterSize = characterSize;
            text.color = new Color(.055f, .06f, .065f, 1f);
            text.offsetZ = -.0005f;
        }

        static void ClearInstalledVisual(Transform target)
        {
            foreach (Transform child in target.Cast<Transform>().Where(t => t.name == "Industrial Control Visual" || t.name == "Engraved Label").ToArray())
                UnityEngine.Object.DestroyImmediate(child.gameObject);
            foreach (Collider collider in target.GetComponents<Collider>()) UnityEngine.Object.DestroyImmediate(collider);
        }

        static void DisablePrimitive(Transform target)
        {
            var renderer = target.GetComponent<Renderer>();
            if (renderer) renderer.enabled = false;
        }

        static void RemoveFloatingLabel(Transform root, string name)
        {
            Transform label = FindOptional(root, name);
            if (label) UnityEngine.Object.DestroyImmediate(label.gameObject);
        }

        static Bounds LocalBounds(Transform root)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return new Bounds(Vector3.zero, Vector3.one);
            Matrix4x4 worldToLocal = root.worldToLocalMatrix;
            bool initialized = false;
            Bounds result = new Bounds();
            foreach (Renderer renderer in renderers)
            {
                Bounds b = renderer.bounds;
                for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 point = worldToLocal.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3(x, y, z)));
                    if (!initialized) { result = new Bounds(point, Vector3.zero); initialized = true; }
                    else result.Encapsulate(point);
                }
            }
            return result;
        }

        static Transform Find(Transform root, string name)
        {
            Transform value = FindOptional(root, name);
            if (!value) throw new InvalidOperationException("Required control was not found: " + name);
            return value;
        }

        static Transform FindOptional(Transform root, string name)
        {
            return root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name);
        }
    }
}
