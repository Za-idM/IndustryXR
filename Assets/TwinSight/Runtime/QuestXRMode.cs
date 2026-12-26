using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR;

namespace TwinSight
{
    public sealed class QuestXRMode : MonoBehaviour
    {
        public Transform originRoot;
        public Camera xrCamera;
        public DesktopExperience desktopExperience;
        public Canvas trainingCanvas;
        public Transform panelAnchor;
        public Transform displayWall;
        public QuestVoiceInput voiceInput;
        public QuestAssistantPopup assistantPopup;
        public float fallbackPanelScale = .00145f;
        public float wallFill = .92f;
        public Vector3 wallUiLocalOffset = Vector3.zero;
        public Vector3 wallUiLocalEuler = Vector3.zero;
        public float wallUiScaleMultiplier = 1f;
        public Vector3 assistantPanelPosition = new Vector3(-.38f, .20f, 1.05f);
        public Vector3 assistantPanelEuler = Vector3.zero;
        public float assistantPanelScale = .00125f;
        public float wallSurfaceOffset = .07f;
        public bool previewXRUiInEditor = false;
        public bool previewAssistantInEditor = false;
        public float moveSpeed = 1.6f;
        public float turnSpeed = 65f;
        public float deadZone = .15f;

        InputDevice head;
        InputDevice leftController;
        InputDevice rightController;
        bool xrActive;
        bool voiceButtonWasPressed;
        bool closeButtonWasPressed;
        bool triggerWasPressed;
        LineRenderer uiRay;
        Transform uiCursor;

        void Start()
        {
            xrActive = XRSettings.enabled;
#if UNITY_EDITOR
            if (!xrActive && previewXRUiInEditor)
            {
                PlaceCanvasInWorld();
                SetupAssistantPopup();
                if (previewAssistantInEditor && assistantPopup) assistantPopup.ShowPreview();
                return;
            }
#endif
            if (!xrActive) return;

            if (desktopExperience) desktopExperience.SetXRMode(true);
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var display in displays) if (!display.running) display.Start();

            var inputs = new List<XRInputSubsystem>();
            SubsystemManager.GetSubsystems(inputs);
            foreach (var input in inputs)
            {
                if (!input.running) input.Start();
                input.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);
            }

            head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            leftController = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            PlaceCanvasInWorld();
            SetupAssistantPopup();
        }

        void SetupAssistantPopup()
        {
            if (!assistantPopup) assistantPopup = GetComponent<QuestAssistantPopup>();
            if (!assistantPopup) assistantPopup = gameObject.AddComponent<QuestAssistantPopup>();
            assistantPopup.headLocalPosition = assistantPanelPosition;
            assistantPopup.headLocalEuler = assistantPanelEuler;
            assistantPopup.worldScale = assistantPanelScale;
            assistantPopup.Initialize(xrCamera, trainingCanvas, voiceInput);
        }

        void Update()
        {
            if (!xrActive || !originRoot || !xrCamera) return;
            RefreshDevices();

            Vector2 move;
            if (leftController.TryGetFeatureValue(CommonUsages.primary2DAxis, out move) && move.magnitude > deadZone)
            {
                Vector3 forward = Vector3.ProjectOnPlane(xrCamera.transform.forward, Vector3.up).normalized;
                Vector3 right = Vector3.ProjectOnPlane(xrCamera.transform.right, Vector3.up).normalized;
                originRoot.position += (forward * move.y + right * move.x) * moveSpeed * Time.deltaTime;
            }

            Vector2 turn;
            if (rightController.TryGetFeatureValue(CommonUsages.primary2DAxis, out turn) && Mathf.Abs(turn.x) > deadZone)
                originRoot.RotateAround(xrCamera.transform.position, Vector3.up, turn.x * turnSpeed * Time.deltaTime);

            bool voiceButton;
            bool voicePressed = leftController.TryGetFeatureValue(CommonUsages.primaryButton, out voiceButton) && voiceButton;
            if (voicePressed && !voiceButtonWasPressed)
            {
                if (assistantPopup) assistantPopup.HandleXButton();
                else if (voiceInput) voiceInput.ToggleRecording();
            }
            voiceButtonWasPressed = voicePressed;

            bool closeButton;
            bool closePressed = leftController.TryGetFeatureValue(CommonUsages.secondaryButton, out closeButton) && closeButton;
            if (closePressed && !closeButtonWasPressed && assistantPopup) assistantPopup.Hide();
            closeButtonWasPressed = closePressed;

            UpdateRightControllerUiPointer();
        }

        void UpdateRightControllerUiPointer()
        {
            Vector3 localPos = Vector3.zero;
            Quaternion localRot = Quaternion.identity;
            if (!rightController.isValid ||
                !rightController.TryGetFeatureValue(CommonUsages.devicePosition, out localPos) ||
                !rightController.TryGetFeatureValue(CommonUsages.deviceRotation, out localRot) ||
                !originRoot)
            {
                if (uiRay) uiRay.enabled = false;
                if (uiCursor) uiCursor.gameObject.SetActive(false);
                triggerWasPressed = false;
                return;
            }
            Vector3 rayOrigin = originRoot.TransformPoint(localPos);
            Vector3 rayDir = (originRoot.rotation * localRot) * Vector3.forward;

            Button hitBtn = null;
            Vector3 hitPoint = rayOrigin + rayDir * 2.2f;
            float bestDist = 4.5f;

            var safety = FindObjectOfType<SafetyGateUi>();
            var roots = new List<Transform>();
            if (safety && safety.ModalRoot && safety.ModalRoot.gameObject.activeInHierarchy)
                roots.Add(safety.ModalRoot);
            else if (assistantPopup && assistantPopup.IsVisible)
                roots.Add(assistantPopup.AssistantPanelRect);
            else if (trainingCanvas)
            {
                roots.Add(trainingCanvas.transform);
                bestDist = Mathf.Max(bestDist, Vector3.Distance(rayOrigin, trainingCanvas.transform.position) + 2f);
            }

            for (int r = 0; r < roots.Count; r++)
            {
                if (!roots[r] || !roots[r].gameObject.activeInHierarchy) continue;
                var buttons = roots[r].GetComponentsInChildren<Button>(false);
                for (int i = 0; i < buttons.Length; i++)
                {
                    var btn = buttons[i];
                    if (!btn || !btn.interactable || !btn.gameObject.activeInHierarchy) continue;
                    var rt = btn.transform as RectTransform;
                    if (!rt) continue;
                    Plane plane = new Plane(rt.forward, rt.position);
                    float enter;
                    if (!plane.Raycast(new Ray(rayOrigin, rayDir), out enter) || enter <= 0.05f || enter >= bestDist) continue;
                    Vector3 worldHit = rayOrigin + rayDir * enter;
                    Vector3 localHit = rt.InverseTransformPoint(worldHit);
                    if (rt.rect.Contains(new Vector2(localHit.x, localHit.y)))
                    {
                        bestDist = enter;
                        hitPoint = worldHit;
                        hitBtn = btn;
                    }
                }
            }

            if (hitBtn != null)
            {
                EnsureUiRayVisual();
                uiRay.enabled = true;
                uiRay.SetPosition(0, rayOrigin);
                uiRay.SetPosition(1, hitPoint);
                uiCursor.gameObject.SetActive(true);
                uiCursor.position = hitPoint;
            }
            else
            {
                if (uiRay) uiRay.enabled = false;
                if (uiCursor) uiCursor.gameObject.SetActive(false);
            }

            bool trig;
            bool trigPressed = rightController.TryGetFeatureValue(CommonUsages.triggerButton, out trig) && trig;
            if (trigPressed && !triggerWasPressed && hitBtn != null)
            {
                var ev = new PointerEventData(EventSystem.current);
                ExecuteEvents.Execute(hitBtn.gameObject, ev, ExecuteEvents.pointerClickHandler);
            }
            triggerWasPressed = trigPressed;
        }

        void EnsureUiRayVisual()
        {
            if (uiRay && uiCursor) return;
            var go = new GameObject("VR UI Pointer Ray");
            go.transform.SetParent(transform, false);
            uiRay = go.AddComponent<LineRenderer>();
            uiRay.positionCount = 2;
            uiRay.startWidth = 0.004f;
            uiRay.endWidth = 0.002f;
            uiRay.useWorldSpace = true;
            uiRay.material = new Material(Shader.Find("Sprites/Default"));
            uiRay.startColor = new Color(.35f, .92f, .82f, .9f);
            uiRay.endColor = new Color(.35f, .92f, .82f, .9f);
            var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dot.name = "VR UI Pointer Cursor";
            dot.transform.SetParent(transform, false);
            dot.transform.localScale = Vector3.one * 0.012f;
            Destroy(dot.GetComponent<Collider>());
            dot.GetComponent<Renderer>().material = new Material(Shader.Find("Sprites/Default")) { color = new Color(1f, .85f, .3f) };
            uiCursor = dot.transform;
        }

        void LateUpdate()
        {
            if (!xrActive || !xrCamera) return;
            Vector3 position;
            Quaternion rotation;
            if (head.TryGetFeatureValue(CommonUsages.devicePosition, out position)) xrCamera.transform.localPosition = position;
            if (head.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation)) xrCamera.transform.localRotation = rotation;
        }

        void RefreshDevices()
        {
            if (!head.isValid) head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!leftController.isValid) leftController = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (!rightController.isValid) rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        }

        void PlaceCanvasInWorld()
        {
            if (!trainingCanvas || !xrCamera) return;
            var rect = trainingCanvas.GetComponent<RectTransform>();
            trainingCanvas.renderMode = RenderMode.WorldSpace;
            trainingCanvas.worldCamera = xrCamera;
            if (!displayWall)
            {
                var wallObject = GameObject.Find("Training Display Wall");
                if (wallObject) displayWall = wallObject.transform;
            }
            if (panelAnchor && displayWall)
            {
                panelAnchor.position = displayWall.position + displayWall.forward * wallSurfaceOffset;
                panelAnchor.rotation = displayWall.rotation * Quaternion.Euler(0f, 180f, 0f);
            }
            rect.SetParent(panelAnchor ? panelAnchor : null, false);
            rect.sizeDelta = new Vector2(1600f, 900f);
            rect.anchorMin = new Vector2(.5f, .5f);
            rect.anchorMax = new Vector2(.5f, .5f);
            rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = Vector2.zero;
            float panelScale = fallbackPanelScale;
            if (displayWall)
            {
                Vector3 wallSize = displayWall.lossyScale;
                panelScale = Mathf.Min(
                    Mathf.Abs(wallSize.x) / rect.sizeDelta.x,
                    Mathf.Abs(wallSize.y) / rect.sizeDelta.y) * Mathf.Clamp(wallFill, .1f, 1f);
            }
            rect.localScale = Vector3.one * Mathf.Max(.0001f, panelScale * Mathf.Max(.1f, wallUiScaleMultiplier));
            rect.localPosition = wallUiLocalOffset;
            rect.localEulerAngles = wallUiLocalEuler;
        }
    }
}
