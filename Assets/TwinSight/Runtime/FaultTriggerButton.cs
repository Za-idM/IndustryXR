using UnityEngine;

namespace TwinSight
{
    public sealed class FaultTriggerButton : MachineInteractable
    {
        [Range(1, 3)] public int faultNumber = 1;
        public MachineFaultController faults;
        Vector3 home;
        float releaseAt;
        int lastFrame = -1;

        void Awake()
        {
            home = transform.localPosition;
            if (!faults) faults = FindObjectOfType<MachineFaultController>();
        }

        public override void PointerDown(MachineSimulation machine) { Activate(); }
        public override void HandBegin(MachineSimulation machine, Vector3 worldPoint) { Activate(); }
        void OnMouseDown() { Activate(); }

        void Activate()
        {
            if (!faults || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            transform.localPosition = home + transform.localRotation * Vector3.up * .018f;
            releaseAt = Time.time + .16f;
            faults.TriggerFault(faultNumber);
        }

        void Update()
        {
            if (releaseAt > 0f && Time.time >= releaseAt)
            {
                transform.localPosition = home;
                releaseAt = 0f;
            }
        }
    }
}
