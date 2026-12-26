using UnityEngine;

namespace TwinSight
{
    public sealed class MachineMountedReadouts : MonoBehaviour
    {
        public MachineSimulation machine;
        public TextMesh rpmText;
        public TextMesh gripText;

        int lastActual = int.MinValue;
        int lastSet = int.MinValue;
        int lastGrip = int.MinValue;
        Material lettering;

        void Awake()
        {
            if (!machine) machine = GetComponent<MachineSimulation>();
            PrepareLettering();
            Refresh(true);
        }

        public static void AlignButtonVisual(Transform visual)
        {
            // The button projects from its mounting origin along mesh X. glTF
            // import can reverse X. The existing collider extends along local -Y.
            var mesh = visual.GetComponentInChildren<MeshFilter>();
            if (!mesh || !mesh.sharedMesh) return;
            var center = visual.InverseTransformPoint(mesh.transform.TransformPoint(mesh.sharedMesh.bounds.center));
            visual.localRotation = Quaternion.Euler(0, 0, 90) *
                (center.x > 0 ? Quaternion.Euler(0, 180, 0) : Quaternion.identity);
        }

        void PlaceButtonLegend(TextMesh label, Renderer renderer)
        {
            var button = label.transform.parent;
            var visual = button.Find("Industrial Control Visual");
            if (visual) AlignButtonVisual(visual);
            var fault = button.GetComponent<FaultTriggerButton>();
            var plate = transform.Find(fault ? "Instructor Fault Panel" : "Operator Control Plate");
            if (!plate) return;

            // Keep the legend on the plate, independent of the moving cap and
            // clear of its silhouette when viewed from an angle.
            Vector3 normal = plate.right * (fault ? -1f : 1f);
            Vector3 face = plate.position + normal * (plate.lossyScale.x * .5f + .002f);
            Quaternion rotation = Quaternion.LookRotation(-normal, plate.up);
            label.transform.SetParent(transform, false);
            label.transform.rotation = rotation;
            label.offsetZ = 0;
            if (fault)
            {
                label.transform.position = face + Vector3.Project(button.position - plate.position, plate.up)
                    + rotation * Vector3.right * .207f;
                label.text = "FAULT " + fault.faultNumber;
                Fit(label, renderer, .195f, .046f);
            }
            else
            {
                label.transform.position = face + plate.up * (plate.lossyScale.y * .5f - .049f);
                label.text = "START / STOP";
                label.color = new Color(.045f, .065f, .085f);
                Fit(label, renderer, .285f, .045f);
            }
        }

        void PrepareLettering()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var shader = Resources.Load<Shader>("MachineLettering");
            if (shader && shader.isSupported)
                lettering = new Material(shader) { mainTexture = font.material.mainTexture };

            foreach (var label in GetComponentsInChildren<TextMesh>(true))
            {
                bool meter = label == rpmText || label == gripText;
                if (!meter && label.name != "Engraved Label") continue;
                var renderer = label.GetComponent<MeshRenderer>();
                label.font = font;
                renderer.sharedMaterial = lettering ? lettering : font.material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                label.fontStyle = FontStyle.Bold;
                label.color = meter ? new Color(.54f, 1f, .86f) : Color.white;
                if (meter)
                {
                    // Size once against the widest values so digits never jump in scale.
                    label.text = label == rpmText ? "RPM 88  SET 88" : "GRIP 100%";
                    var screen = label.transform.parent.Find(label == rpmText ? "RPM Meter Screen" : "Grip Meter Screen");
                    if (screen) Fit(label, renderer, screen.localScale.z * .92f, screen.localScale.y * .78f);
                }
                else if (label.text == "RPM") Fit(label, renderer, .074f, .065f);
                else PlaceButtonLegend(label, renderer);
            }
        }

        static void Fit(TextMesh label, Renderer renderer, float width, float height)
        {
            var bounds = renderer.localBounds.size;
            if (bounds.x > 0 && bounds.y > 0)
                label.characterSize *= Mathf.Min(width / bounds.x, height / bounds.y);
        }

        void OnDestroy()
        {
            if (lettering) Destroy(lettering);
        }

        void Update() { Refresh(false); }

        void Refresh(bool force)
        {
            if (!machine) return;
            int actual = machine.HasValidRpmReading ? Mathf.RoundToInt(machine.CurrentRpm) : -1;
            int requested = Mathf.RoundToInt(machine.RequestedRpm);
            int grip = Mathf.RoundToInt(machine.GripSetting01 * 100f);

            if (rpmText && (force || actual != lastActual || requested != lastSet))
                rpmText.text = "RPM " + (actual < 0 ? "--" : actual.ToString("00")) + "  SET " + requested.ToString("00");
            if (gripText && (force || grip != lastGrip))
                gripText.text = "GRIP " + grip.ToString("00") + "%";

            lastActual = actual;
            lastSet = requested;
            lastGrip = grip;
        }
    }
}
