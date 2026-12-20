# IndustryXR — Build the Quest APK (Meta Quest 3S)

One-command APK build using Unity **6000.6.8f1** (exact project version).

> **STATUS:** An earlier Round 2 `Build/TwinSightQuest.apk` (118,939,374 bytes, ARM64, IL2CPP) was built on 13 Dec 2026 and left intact for rollback. **Round 3 C# edits have NOT yet been rebuilt into a fresh APK** — back up the existing APK before running the command below.

## The working build command (batchmode, one shot)

```powershell
$env:IXR_AUTOBUILD   = '1'
$env:IXR_GATEWAY_URL = 'https://REPLACE-WITH-YOUR-GATEWAY-URL.invalid'   # or your real gateway
$env:IXR_JDK_PATH    = "$env:LOCALAPPDATA\jdk-17"
$env:IXR_ANDROID_SDK = "$env:LOCALAPPDATA\Android\Sdk"
$env:ANDROID_HOME    = "$env:LOCALAPPDATA\Android\Sdk"
$env:ANDROID_SDK_ROOT= "$env:LOCALAPPDATA\Android\Sdk"
$env:ANDROID_NDK_HOME= "$env:LOCALAPPDATA\Android\Sdk\ndk\27.2.12479018"
$env:ANDROID_NDK_ROOT= "$env:LOCALAPPDATA\Android\Sdk\ndk\27.2.12479018"
$env:CMAKE_PREFIX_PATH = "$env:LOCALAPPDATA\Android\Sdk\cmake\3.22.1"

& "D:\6000.6.8f1\Editor\Unity.exe" `
  -projectPath "C:\Users\Zaid Mujawar\Desktop\industryXR\IndustryXR-repo" `
  -batchmode -logFile "C:\Users\Zaid Mujawar\Desktop\industryXR\build.log"
```

**Do NOT pass `-quit` or `-executeMethod`.** Unity 6000.6.8f1 batchmode exits
during the first script-compilation domain reload before `-executeMethod`
fires. Instead the build is auto-triggered by `[InitializeOnLoadMethod]
AutoBuildIfRequested` when `IXR_AUTOBUILD=1`, and the script calls
`EditorApplication.Exit()` itself when done.

## Prerequisites (already on this machine)

- Unity 6000.6.8f1 → `D:\6000.6.8f1\Editor\Unity.exe`
- **Android Build Support module** → installed into the editor
  (`Editor/Data/PlaybackEngines/AndroidPlayer`)
- **JDK 17** → `%LOCALAPPDATA%\jdk-17` (Unity 6 requires OpenJDK 17, not 21/25)
- **Android SDK** → `%LOCALAPPDATA%\Android\Sdk` (platform-tools, platforms;android-34,
  build-tools;34.0.0, provisioned via `cmdline-tools/latest/bin/sdkmanager`)
- **Android NDK r27c** → `%LOCALAPPDATA%\Android\Sdk\ndk\27.2.12479018`
- **CMake 3.22.1** → `%LOCALAPPDATA%\Android\Sdk\cmake\3.22.1`
- adb → `%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe`

## What the build does (`Assets/TwinSight/Editor/TwinSightQuestApk.cs`)

1. Auto-triggers via `IXR_AUTOBUILD=1` (InitializeOnLoadMethod, avoids the
   batchmode `-executeMethod` domain-reload bug).
2. Configures JDK / SDK / NDK paths for batchmode (reads `IXR_*` / `ANDROID_*`
   env vars; sets `EditorPrefs` `AndroidSdkRoot`/`AndroidNdkRoot` + env).
3. Runs `QuestOpenXRConfigurator.Configure()` (OpenXR loader + Meta Quest /
   hand-tracking features).
4. **Regenerates the scene via `TwinSightBuilder.Build()` if the Round 2/3
   components (`SessionTelemetry`, `SafetyGateUi`) are missing**, then bakes
   `IXR_GATEWAY_URL` into `SessionTelemetry`, `SafetyGateUi`, and
   `GroqAssistantController` (clearing legacy `proxyEndpoint`) for the build
   and restores the original scene URLs in a `finally` block afterward.
5. Builds `Build/TwinSightQuest.apk` (ARM64, IL2CPP) and exits.

## Critical fixes that made this build work

- **OVRPlugin.dll crash:** the Meta XR SDK's `Plugins/Win64OpenXR/OVRPlugin.dll`
  crashes Unity 6000.6.8f1 editor on load (`0xc0000409` in `OVRPlugin.dll`),
  killing the editor before any build method runs. Fixed by disabling it for
  Editor + Win64 in its `.meta` (it is only needed for the Android build, which
  uses the Android OpenXR loader). The `.meta` lives in `Library/PackageCache`
  and is regenerated on package re-import — **re-apply if you clear Library.**
- **AGP 8.x namespace:** Unity 6's Gradle generation omits `namespace` in the
  `TwinSightQuest.androidlib` module, causing "Namespace not specified". Fixed
  by adding `Assets/Plugins/Android/TwinSightQuest.androidlib/build.gradle`
  with `namespace 'com.DefaultCompany.vrsimV1.twinwrightlib'`.
- **Obsolete-API errors (CS0619):** several transitive XR packages
  (legacyinputhelpers, core-utils) use APIs Unity 6.6 marks obsolete-as-error.
  Patched in-place under `Packages/` (embedded copies) + `.editorconfig`.

## Install on the Quest

1. Enable **Developer Mode** on the Quest (meta.com → Devices → Developer Mode).
2. Connect the Quest via USB-C (or `adb connect <quest-ip>:5555` over Wi-Fi
   with wireless debugging enabled).
3. ```powershell
   & "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe" install -r Build\TwinSightQuest.apk
   ```
   Or side-load through **SideQuest** / **Meta Quest Developer Hub**.

## Gateway (for the safety-gate + compliance-report features)

See `gateway/QUEST_APK_TUNNEL.md`. Short version: the Quest is on a different
Wi-Fi than the dev PC, so the gateway must be reachable at a **public HTTPS
URL** (cloudflared quick tunnel, ngrok, or the deployed Cloudflare Worker /
Vercel function). Set `IXR_GATEWAY_URL` to that URL before building. With the
placeholder URL, the VR simulation still works fully offline; only the
adversarial-AI proposal + compliance-report telemetry no-op.

## Demo-day checklist

- [ ] `IXR_GATEWAY_URL` set to the real public gateway URL (or accept the
      offline placeholder).
- [ ] APK rebuilt after the last gateway-URL change.
- [ ] Gateway running and `/report` reachable from a phone browser.
- [ ] Quest in Developer Mode, adb sees the device.
- [ ] `adb install -r Build\TwinSightQuest.apk` succeeds.