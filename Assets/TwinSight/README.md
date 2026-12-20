# TwinSight Bulankotron Sheet-Straightener Simulation

Open `Assets/TwinSight/Scenes/BulankotronLab.unity` in Unity `6000.6.8f1` and enter Play mode.

## Controls

- Click the electrical-cabinet door to open or close it.
- Click the yellow cabinet lever to switch virtual main power ON or OFF.
- Drag the yellow sheet-loading handwheel while stopped to tighten the coil grip.
- Press the raised red `START / STOP` button to toggle the machine.
- Drag the physical `LINE SPEED / RPM` knob to change requested motor speed (`10–90 RPM`).
- The instructor panel exposes `FAULT 1`, `FAULT 2`, and `FAULT 3`.
- Click a machine component to highlight it and inspect its live status.
- Right-drag to orbit, mouse wheel to zoom, `F` to reset camera, `F9` to toggle scripted challenge mode on the gateway.

## Implemented Components

- Physical operating interlocks (`MachineSimulation`): power and loading grip required before start; authoritative zero-speed predicate (`CurrentRpm < 1f`); discrete `StateRevision` tracking across fault, stop, zero-speed, power, and clearance changes.
- Synchronized motion across motor shaft, fan, small/large pulleys, coil, three straightening rollers, six roller gears, cycling finishing heads, sheet feed, output stack, and procedural 3D motor sound.
- Material profiles: Mild Steel, Aluminium, and Stainless Steel (`Assets/TwinSight/MaterialProfiles/`).
- Three fault scenarios (`MachineFaultController`): Fault 1 (control cable disconnection), Fault 2 (delayed sheet jam — primary Round 3 coaching demo path), and Fault 3 (belt slip). All repairs log `REPAIR_ATTEMPT` before state mutation and require `CheckSafeForRepair()` (`!MainPowerOn && !RunRequested && IsZeroSpeed`). `ClearFault()` records `SESSION_ABANDONED`, not a repair clear.
- Single gateway configuration (`gatewayBaseUrl` on `GroqAssistantController`, `SessionTelemetry`, and `SafetyGateUi`): calls `GET /api/health` on startup and `POST /assistant` (`schemaVersion: 2`) for checked coaching cards using bundled `Assets/TwinSight/Resources/cards.json`.
  - Legacy class/file name `GroqAssistantController.cs` is intentionally kept to preserve Unity `.meta` GUID serialization.
- Separate review UI (`SafetyGateUi`): ordinary coaching cards (Accept = highlight only, Revise = linked question chain, Reject = local static guide, Why? rule foldout, live expiry on state revision change) are kept strictly separate from scripted unsafe challenges (`Approve` = sticky FAIL, `Reject` = catch).
- Fault-scoped sequenced telemetry (`SessionTelemetry`): monotonic `elapsedMs`, bounded retry queue, pre-fault power cycling ignored, power restoration invalidates readiness, and manual `RetryLastExercise()` creates a new `sessionId` with `parentSessionId`.
- Last recorded Unity build (`Assets/TwinSight/BuildReport.txt`, 13 Dec 2026): **364 selectable components, 360 colliders, 11 physical interactions**.
- Voice capture (`QuestVoiceInput`): routes through the unified gateway `POST /transcribe` proxy to the configured Cloudflare Worker (Groq Whisper). Disabled visibly only if `/api/health` reports `transcribe: false` (`501`). `QuestAssistantPopup` also keeps the VR preset bar (`Stop?`, `Power?`, `Part?`, `Guide`, `Retry`) visible so headset users can ask and revise without voice.

## Disclaimer

Simulation training prototype only — not a manufacturer-certified operating manual or workplace safety/LOTO procedure. Component identification is inferred from the source model's geometry and naming.
