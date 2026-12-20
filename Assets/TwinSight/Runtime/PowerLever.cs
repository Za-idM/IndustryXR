using UnityEngine;

namespace TwinSight
{
    public sealed class PowerLever : MachineInteractable
    {
        public bool isOn;
        public Vector3 localAxis = Vector3.forward;
        public float onAngle = -58f;
        public SessionTelemetry telemetry;
        Quaternion offRotation;
        Quaternion targetRotation;

        void Awake() { offRotation = transform.localRotation; targetRotation = offRotation; }

        public override void PointerDown(MachineSimulation machine)
        {
            isOn = !isOn;
            targetRotation = offRotation * Quaternion.AngleAxis(isOn ? onAngle : 0f, localAxis.normalized);
            machine.SetMainPower(isOn);
            if (!telemetry) telemetry = FindObjectOfType<SessionTelemetry>();
            if (telemetry) telemetry.ReportIsolationChanged(!isOn);
        }

        void Update()
        {
            transform.localRotation = Quaternion.Slerp(transform.localRotation, targetRotation, 1f - Mathf.Exp(-12f * Time.deltaTime));
        }
    }
}
