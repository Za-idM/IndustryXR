using System.Collections;
using UnityEngine;

namespace TwinSight
{
    public sealed class CableRepairPart : MachineInteractable
    {
        public MachineFaultController faults;
        public Transform socketTarget;
        public float snapDistance = .45f;
        public float autoSnapDistance = .18f;
        public float handGrabRadius = .22f;
        public float pointerSnapPixels = 95f;
        public float desktopSensitivity = .0045f;
        public float snapDuration = .18f;
        public SnapZoneVisual snapZone;
        bool moved;
        bool dragging;
        bool snapping;
        Vector3 spawnPosition;
        Quaternion spawnRotation;
        Vector3 handOffset;

        void Awake()
        {
            if (!faults) faults = FindObjectOfType<MachineFaultController>();
            snapDistance = Mathf.Max(.45f, snapDistance);
            autoSnapDistance = Mathf.Max(.18f, autoSnapDistance);
            handGrabRadius = Mathf.Max(.22f, handGrabRadius);
            spawnPosition = transform.position;
            spawnRotation = transform.rotation;
            EnsureHandGrabVolume();
        }

        void OnEnable() { EnsureHandGrabVolume(); }

        void EnsureHandGrabVolume()
        {
            var bridge = GetComponent<HandInteractionBridge>();
            if (!bridge) bridge = gameObject.AddComponent<HandInteractionBridge>();
            bridge.target = this;

            Transform proxy = transform.Find("Fault 1 Cable Grab Volume");
            if (!proxy)
            {
                var proxyObject = new GameObject("Fault 1 Cable Grab Volume");
                proxy = proxyObject.transform;
                proxy.SetParent(transform, false);
            }

            proxy.position = VisibleCableCenter();
            Vector3 scale = transform.lossyScale;
            proxy.localScale = new Vector3(
                1f / Mathf.Max(.0001f, Mathf.Abs(scale.x)),
                1f / Mathf.Max(.0001f, Mathf.Abs(scale.y)),
                1f / Mathf.Max(.0001f, Mathf.Abs(scale.z)));

            var grabCollider = proxy.GetComponent<SphereCollider>();
            if (!grabCollider) grabCollider = proxy.gameObject.AddComponent<SphereCollider>();
            grabCollider.isTrigger = true;
            grabCollider.radius = handGrabRadius;
        }

        public void ResetForFault()
        {
            StopAllCoroutines();
            transform.position = spawnPosition;
            transform.rotation = spawnRotation;
            moved = false;
            dragging = false;
            snapping = false;
            snapZone?.SetVisible(true);
        }

        public void SetFaultActive(bool active) { snapZone?.SetVisible(active); }

        public override void PointerDown(MachineSimulation machine)
        {
            moved = false;
            dragging = !snapping && faults && faults.ActiveFault == MachineFaultController.FaultScenario.Fault1;
            if (dragging && snapZone) snapZone.candidate = transform;
            if (dragging) machine.SetInteractionMessage("Replacement cable selected. Move its connector to the cabinet socket.");
        }

        public override void PointerDrag(MachineSimulation machine, Vector2 screenDelta)
        {
            if (!dragging) return;
            var camera = Camera.main;
            if (!camera) return;
            transform.position += (camera.transform.right * screenDelta.x + camera.transform.up * screenDelta.y) * desktopSensitivity;
            moved = true;
        }

        public override void PointerUp(MachineSimulation machine) { if (dragging) TrySnap(machine, true); dragging = false; }
        public override void HandBegin(MachineSimulation machine, Vector3 worldPoint)
        {
            moved = false;
            dragging = faults && faults.ActiveFault == MachineFaultController.FaultScenario.Fault1;
            handOffset = transform.position - worldPoint;
            if (dragging && snapZone) snapZone.candidate = transform;
            if (dragging) machine.SetInteractionMessage("Replacement cable grabbed by hand. Move its connector into the cabinet socket.");
        }
        public override void HandMove(MachineSimulation machine, Vector3 worldPoint)
        {
            if (!dragging) return;
            transform.position = worldPoint + handOffset;
            moved = true;
            if (!snapping && DistanceToSocket() <= autoSnapDistance && faults && faults.SafeForHands && (!faults.machine.training || faults.machine.training.CanRepair))
                StartCoroutine(SnapIntoSocket());
        }
        public override void HandEnd(MachineSimulation machine, Vector3 worldPoint) { if (dragging) { transform.position = worldPoint + handOffset; TrySnap(machine, false); } dragging = false; }

        void TrySnap(MachineSimulation machine, bool allowScreenSnap)
        {
            bool close = moved && socketTarget && DistanceToSocket() <= snapDistance;
            var camera = Camera.main;
            if (!close && moved && socketTarget && allowScreenSnap && camera)
            {
                Vector3 cableScreen = camera.WorldToScreenPoint(transform.position);
                Vector3 targetScreen = camera.WorldToScreenPoint(socketTarget.position);
                close = cableScreen.z > 0f && targetScreen.z > 0f && Vector2.Distance(cableScreen, targetScreen) <= pointerSnapPixels;
            }
            if (close)
            {
                if (!faults || !faults.CheckSafeForRepair()) return;
                StartCoroutine(SnapIntoSocket());
            }
            else machine.SetInteractionMessage("Cable not connected. Align the connector with the correct cabinet socket.");
        }

        float DistanceToSocket()
        {
            if (!socketTarget) return float.MaxValue;
            Vector3 targetPoint = socketTarget.position;
            float closest = Vector3.Distance(transform.position, targetPoint);
            var renderers = GetComponentsInChildren<Renderer>(true);
            foreach (var cableRenderer in renderers)
            {
                if (!cableRenderer) continue;
                closest = Mathf.Min(closest, Vector3.Distance(cableRenderer.bounds.ClosestPoint(targetPoint), targetPoint));
            }
            return closest;
        }

        Vector3 VisibleCableCenter()
        {
            var renderers = GetComponentsInChildren<Renderer>(true);
            bool hasBounds = false;
            Bounds bounds = new Bounds(transform.position, Vector3.zero);
            foreach (var cableRenderer in renderers)
            {
                if (!cableRenderer) continue;
                if (!hasBounds) { bounds = cableRenderer.bounds; hasBounds = true; }
                else bounds.Encapsulate(cableRenderer.bounds);
            }
            return hasBounds ? bounds.center : transform.position;
        }

        IEnumerator SnapIntoSocket()
        {
            snapping = true;
            dragging = false;
            Vector3 startPosition = transform.position;
            Quaternion startRotation = transform.rotation;
            float elapsed = 0f;
            while (elapsed < snapDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(.01f, snapDuration)));
                transform.position = Vector3.Lerp(startPosition, socketTarget.position, t);
                transform.rotation = Quaternion.Slerp(startRotation, socketTarget.rotation, t);
                yield return null;
            }
            transform.position = socketTarget.position;
            transform.rotation = socketTarget.rotation;
            snapZone?.SetVisible(false);
            faults.RepairCable(transform);
            snapping = false;
        }
    }
}
