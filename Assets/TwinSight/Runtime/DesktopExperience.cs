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
        SelectablePart selected;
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
        public void ResetView() { yaw = 140f; pitch = 23f; distance = 8f; PlaceCamera(); }

        void PlaceCamera()
        {
            if (xrMode || !viewCamera) return;
            var rotation = Quaternion.Euler(pitch, yaw, 0);
            viewCamera.transform.position = orbitTarget + rotation * new Vector3(0, 0, -distance);
            viewCamera.transform.rotation = rotation;
        }

        void Update()
        {
            if (xrMode)
            {
                Refresh();
                return;
            }
            bool overUi = EventSystem.current && EventSystem.current.IsPointerOverGameObject();
            if (!overUi)
            {
                var mouse = Mouse.current;
                if (mouse != null && mouse.rightButton.isPressed)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    yaw += delta.x * .15f;
                    pitch = Mathf.Clamp(pitch - delta.y * .15f, 5f, 75f);
                }
                if (mouse != null) distance = Mathf.Clamp(distance - mouse.scroll.ReadValue().y / 90f, 2.2f, 14f);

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
                if (mouse != null && mouse.leftButton.wasReleasedThisFrame && activeInteraction)
                {
                    activeInteraction.PointerUp(machine);
                    activeInteraction = null;
                }
            }
            if (Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame) ResetView();
            PlaceCamera();
            Refresh();
            RefreshInteractionHint();
        }

        void RefreshInteractionHint()
        {
            if (xrMode || !interactionText || !viewCamera) return;
            RaycastHit hit;
            var mouse = Mouse.current;
            if (mouse != null && Physics.Raycast(viewCamera.ScreenPointToRay(mouse.position.ReadValue()), out hit, 100f))
            {
                var target = hit.collider.GetComponentInParent<MachineInteractable>();
                interactionText.text = target ? target.interactionHint : "";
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
