# TwinSight Quest Setup

1. Open the repository in **Unity `6000.6.8f1`** and allow packages to resolve and scripts to compile.
2. Switch the build platform to **Android**.
3. Run `TwinSight > Configure Quest OpenXR`.
4. Open `Project Settings > XR Plug-in Management > Project Validation`, select **Android**, and apply `Fix All` where applicable.
5. Under Android OpenXR features, confirm **Hand Tracking**, **Meta Hand Tracking Aim**, **Oculus Touch Controller Profile**, and **Meta/Oculus Quest support** are enabled.
6. Set `IXR_GATEWAY_URL` to your single reachable HTTPS gateway base URL (see [gateway/QUEST_APK_TUNNEL.md](gateway/QUEST_APK_TUNNEL.md) and [BUILD_QUEST_APK.md](BUILD_QUEST_APK.md)). `TwinSightQuestApk.Build()` bakes that single URL into `SessionTelemetry`, `SafetyGateUi`, and `GroqAssistantController` (clearing legacy `proxyEndpoint`), then restores the scene URLs afterward.
7. Never store `AGNES_API_KEY` or any provider secret in Unity scenes, scripts, or APKs — keep keys strictly on the Node.js gateway (`gateway/server.js`).

## Runtime Controls

- **Left thumbstick:** move.
- **Right thumbstick:** turn.
- **Thumb + index pinch beside a part:** grab/operate; separate fingers: release.
- **Left controller `X` / `Y`:** open / close the AI Assistant popup.
- **Voice input (`V` key / mic gesture / `X` button):** routes recorded WAV audio through the unified gateway (`POST <gatewayBaseUrl>/transcribe`), which proxies server-side to the Cloudflare Worker hosting Groq Whisper (`TRANSCRIBE_UPSTREAM_URL`). Live reachability is unverified until tested on network; if disabled (`501`), voice is visibly disabled and the VR preset bar (`Stop?`, `Power?`, `Part?`, `Guide`, `Retry`) remains visible inside the popup so headset users can ask, revise, and retry without voice or a keyboard.
