# IndustryXR Gateway — Public HTTPS Tunnel Guide (Meta Quest)

When the Quest headset runs on a different Wi-Fi network from your PC, `localhost` refers to the headset itself. Expose the local gateway over an approved HTTPS tunnel and bake that **single** base URL into the APK via `IXR_GATEWAY_URL`.

## Option A — Cloudflare Quick Tunnel

```powershell
# Terminal 1 (set IXR_ADMIN_TOKEN if exposing publicly!)
$env:IXR_ADMIN_TOKEN = "<strong-random-token>"
node gateway\server.js

# Terminal 2
.\cloudflared.exe tunnel --url http://localhost:8787
```

Copy the printed `https://...trycloudflare.com` URL (no trailing `/assistant`).

## Option B — ngrok

```powershell
ngrok config add-authtoken <YOUR_TOKEN>
ngrok http 8787
```

## Bake the Single URL into the Quest APK

`Assets/TwinSight/Editor/TwinSightQuestApk.cs` reads `IXR_GATEWAY_URL` and writes it into all three scene components (`SessionTelemetry.gatewayBaseUrl`, `SafetyGateUi.gatewayBaseUrl`, `GroqAssistantController.gatewayBaseUrl`), clears legacy `proxyEndpoint`, builds `Build/TwinSightQuest.apk`, and restores the working scene URLs in a `finally` block so the repo stays clean.

See [BUILD_QUEST_APK.md](../BUILD_QUEST_APK.md) for the exact Unity `6000.6.8f1` batchmode command and Android toolchain variables.

> **Do not overwrite your known-good APK.** Copy `Build/TwinSightQuest.apk` to a safe rollback location before rebuilding.

## Verify Before Demoing

- Open `<public-url>/api/health` in a phone browser — confirm `ok: true`, `capabilities.transcribe` / `transcribeMode`, and your expected `agnesConfigured` state (no keys appear in the response).
- Open `<public-url>/report` in a browser — confirm styles load with no CDN requests.
- Remember quick-tunnel URLs change on restart; rebuild the APK after any tunnel URL change.
- If `IXR_ADMIN_TOKEN` is set, pass `-H "X-Admin-Token: <token>"` when toggling `/api/toggle-adversarial` remotely.

## Security Notes

- Never bake `AGNES_API_KEY` into Unity or the APK.
- Avoid leaving an unauthenticated tunnel open after testing.
- Keep private `gateway/sessions/*.jsonl` logs out of public commits.
