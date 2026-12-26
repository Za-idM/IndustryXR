using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.XR;
using UnityEngine.InputSystem;

namespace TwinSight
{
    public sealed class DesktopExperience : MonoBehaviour
    {
        public MachineSimulation machine;
        public GroqAssistantController assistant;
        public Camera viewCamera;
        public Vector3 orbitTarget = new Vector3(0, 1, 0);
        public Text stateText, actualText, productionText, actionText, partTitle, partDescription, partStatus, partAssembly, interactionText;
        float yaw = 140f, pitch = 23f, distance = 8f;
        Transform focusedPanel;
        SelectablePart selected;
        public bool HasSelection => selected;
        MachineInteractable activeInteraction;
        Vector2 lastPointer;
        bool xrMode;

        void Start()
        {
            if (XRSettings.enabled) SetXRMode(true);
            else ResetView();
        }
        public void SetXRMode(bool enabled)
        {
            xrMode = enabled;
            if (activeInteraction)
            {
                activeInteraction.PointerUp(machine);
                activeInteraction = null;
            }
            if (interactionText) interactionText.text = "";
        }
        public void ResetView()
        {
            focusedPanel = null;
            // The scene builder uses the original pose to place the XR rig and wall.
            yaw = Application.isPlaying ? -112f : 140f;
            pitch = Application.isPlaying ? 18f : 23f;
            distance = 8f;
            PlaceCamera();
        }

        public void ViewPanel(bool instructor)
        {
            if (xrMode || !machine) return;
            var panel = machine.transform.Find(instructor ? "Instructor Fault Panel" : "Operator Control Plate");
            if (!panel) return;
            focusedPanel = panel;
            yaw = instructor ? 90f : -90f;
            pitch = 5f;
            distance = 1.35f;
            PlaceCamera();
        }

        void PlaceCamera()
        {
            if (xrMode || !viewCamera) return;
            var rotation = Quaternion.Euler(pitch, yaw, 0);
            float offset = 0f;
            if (Application.isPlaying && assistant && assistant.safetyGate)
            {
                float halfHeight = distance * Mathf.Tan(viewCamera.fieldOfView * Mathf.Deg2Rad * .5f);
                // Leave room for the plate lettering beside the top-left status card.
                float shift = focusedPanel ? .67f : .8f;
                offset = halfHeight * assistant.safetyGate.DesktopPanelWidth * shift / Mathf.Max(1, Screen.height);
            }
            Vector3 center = focusedPanel ? focusedPanel.position : orbitTarget;
            viewCamera.transform.position = center + rotation * new Vector3(offset, 0, -distance);
            viewCamera.transform.rotation = rotation;
        }

        void Update()
        {
            if (xrMode)
            {
                Refresh();
                return;
            }
            var mouse = Mouse.current;
            bool overUi = EventSystem.current && EventSystem.current.IsPointerOverGameObject();
            if (mouse != null && assistant && assistant.safetyGate)
                overUi |= assistant.safetyGate.CapturesPointer(mouse.position.ReadValue());
            if (mouse != null && EventSystem.current && mouse.leftButton.wasPressedThisFrame)
            {
                // EventSystem.Update can run later than this component.
                var hits = new System.Collections.Generic.List<RaycastResult>();
                EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current)
                    { position = mouse.position.ReadValue() }, hits);
                overUi |= hits.Exists(hit => hit.module is GraphicRaycaster);
            }
            if (activeInteraction && (mouse == null || !mouse.leftButton.isPressed))
            {
                activeInteraction.PointerUp(machine);
                activeInteraction = null;
            }
            if (!overUi)
            {
                if (mouse != null && mouse.rightButton.isPressed)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    yaw += delta.x * .15f;
                    pitch = Mathf.Clamp(pitch - delta.y * .15f, 5f, 75f);
                }
                if (mouse != null) distance = Mathf.Clamp(distance - mouse.scroll.ReadValue().y / 90f, focusedPanel ? .85f : 2.2f, 14f);

                if (mouse != null && mouse.leftButton.wasPressedThisFrame)
                {
                    lastPointer = mouse.position.ReadValue();
                    RaycastHit hit;
                    if (Physics.Raycast(viewCamera.ScreenPointToRay(lastPointer), out hit, 100f))
                    {
                        activeInteraction = hit.collider.GetComponentInParent<MachineInteractable>();
                        if (activeInteraction) activeInteraction.PointerDown(machine);
                        Select(hit.collider.GetComponentInParent<SelectablePart>());
                    }
                    else Select(null);
                }
                if (mouse != null && mouse.leftButton.isPressed && activeInteraction)
                {
                    Vector2 pointer = mouse.position.ReadValue();
                    activeInteraction.PointerDrag(machine, pointer - lastPointer);
                    lastPointer = pointer;
                }
            }
            if (!(assistant && assistant.safetyGate && assistant.safetyGate.DesktopTyping) && !(assistant && assistant.desktopTestInput && assistant.desktopTestInput.isFocused) && Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame) ResetView();
            PlaceCamera();
            Refresh();
            if (overUi) interactionText.text = "";
            else RefreshInteractionHint();
        }

        void RefreshInteractionHint()
        {
            if (xrMode || !interactionText || !viewCamera) return;
            RaycastHit hit;
            var mouse = Mouse.current;
            if (mouse != null && Physics.Raycast(viewCamera.ScreenPointToRay(mouse.position.ReadValue()), out hit, 100f))
            {
                var target = hit.collider.GetComponentInParent<MachineInteractable>();
                if (machine && machine.training && machine.training.Blind && target is FaultTriggerButton)
                    interactionText.text = "Manual fault controls are disabled during this exercise.";
                else if (machine && machine.training && machine.training.LimitGuidance &&
                         (target is CableRepairPart || target is BeltRepairPart || target is JammedSheetRepairPart))
                    interactionText.text = "Confirm the diagnosis before attempting a repair.";
                else interactionText.text = target ? target.interactionHint : "";
            }
            else interactionText.text = "";
        }

        public void Select(SelectablePart part)
        {
            if (selected) selected.Highlight(false);
            selected = part;
            if (selected) selected.Highlight(true);
        }

        public void Refresh()
        {
            stateText.text = machine.State;
            stateText.color = machine.RunRequested ? new Color(.35f, .94f, .72f) : new Color(.8f, .86f, .94f);
            actualText.text = machine.CurrentRpm.ToString("F1") + " <size=18>RPM</size>";
            string material = machine.loadedMaterial ? machine.loadedMaterial.displayName.ToUpperInvariant() : "UNKNOWN MATERIAL";
            productionText.text = "GRIP " + Mathf.RoundToInt(machine.GripSetting01 * 100f) + "%  ·  TARGET " + machine.RequestedRpm.ToString("F0") + " RPM  ·  SHEETS " + machine.FinishedSheetCount + "\n" + material;
            actionText.text = machine.LastAction;
            partTitle.text = selected ? selected.partName : "Operate the machine";
            partAssembly.text = selected ? selected.assembly.ToUpperInvariant() : "PHYSICAL CONTROL WORKFLOW";
            partDescription.text = selected ? selected.description : "Set cabinet power, adjust material grip and line RPM, then operate the physical red START / STOP button.";
            partStatus.text = selected ? selected.LiveStatus(machine) : xrMode
                ? "Index fingertip: press buttons\nThumb + index: grab / rotate\nX: open / send AI voice · Y: close AI"
                : "Red button: start / stop\nRPM knob: click-drag\nRight drag: orbit\nF: reset view";
        }
    }
}
