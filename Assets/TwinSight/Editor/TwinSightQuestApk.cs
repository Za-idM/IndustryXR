using System.IO;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace TwinSight.Editor
{
    /// <summary>
    /// Quest APK builder for the Round 2 demo.
    ///
    /// Mirrors TwinSightAndroidCli.BuildApk but additionally:
    ///   1. Runs the Quest OpenXR configuration (loader + feature flags)
    ///      so a cold checkout builds correctly in one command.
    ///   2. Bakes the Round 2 gateway URL (safety gate telemetry +
    ///      adversarial toggle) into the rebuilt scene's SessionTelemetry
    ///      and SafetyGateUi components before building.
    ///
    /// Usage (batchmode):
    ///   Unity.exe -projectPath <repo> -executeMethod TwinSight.Editor.TwinSightQuestApk.Build -quit -batchmode -logFile build.log
    ///
    /// Optional: set the environment variable IXR_GATEWAY_URL to override
    /// the baked gateway base URL (default: http://localhost:8787).
    /// </summary>
    public static class TwinSightQuestApk
    {
        const string ScenePath = "Assets/TwinSight/Scenes/BulankotronLab.unity";
        const string OutputPath = "Build/TwinSightQuest.apk";
        const string DefaultGatewayUrl = "http://localhost:8787";
        // Placeholder baked when IXR_GATEWAY_URL is not set. Clearly invalid
        // so a mis-built APK fails loudly (telemetry no-ops) instead of
        // silently posting to localhost on the headset.
        const string PlaceholderGatewayUrl = "https://REPLACE-WITH-YOUR-GATEWAY-URL.invalid";

        // Auto-trigger the build when IXR_AUTOBUILD=1 is set, via
        // InitializeOnLoadMethod. This runs AFTER scripts load and any
        // pending domain reload completes, which avoids the Unity 6
        // batchmode issue where -executeMethod is dropped when the editor
        // exits during the first reload. Set IXR_AUTOBUILD=1 and launch
        // Unity with -batchmode (no -executeMethod needed).
        [UnityEditor.InitializeOnLoadMethod]
        static void AutoBuildIfRequested()
        {
            string flag = (System.Environment.GetEnvironmentVariable("IXR_AUTOBUILD") ?? "").Trim();
            if (flag != "1") return;
            Debug.Log("TwinSightQuestApk: IXR_AUTOBUILD=1 detected - starting APK build via InitializeOnLoadMethod.");
            // Defer one frame so the editor finishes initializing before we
            // switch platforms / build (avoids re-entrant reload during build).
            UnityEditor.EditorApplication.CallbackFunction deferred = null;
            deferred = () =>
            {
                UnityEditor.EditorApplication.delayCall -= deferred;
                try { Build(); }
                catch (System.Exception ex)
                {
                    Debug.LogException(ex);
                    UnityEditor.EditorApplication.Exit(1);
                }
            };
            UnityEditor.EditorApplication.delayCall += deferred;
        }

        /// <summary>
        /// Warmup pass: forces a full script compile + domain reload so the
        /// subsequent Build() invocation starts from clean compiled scripts.
        /// Batchmode -quit can otherwise exit during the first reload before
        /// executeMethod fires.
        /// </summary>
        public static void Warmup()
        {
            Debug.Log("TwinSightQuestApk.Warmup() invoked - scripts compiled, exiting for clean reload.");
            EditorApplication.Exit(0);
        }

        public static void Build()
        {
            Debug.Log("TwinSightQuestApk.Build() invoked at " + System.DateTime.Now.ToString("o"));
            string gatewayUrl = (System.Environment.GetEnvironmentVariable("IXR_GATEWAY_URL") ?? "").Trim();
            if (gatewayUrl.Length == 0)
            {
                gatewayUrl = PlaceholderGatewayUrl;
                Debug.LogWarning("TwinSightQuestApk: IXR_GATEWAY_URL not set - baking placeholder '" + gatewayUrl + "'. Telemetry/safety-gate reporting will no-op until a real gateway URL is provided. The VR simulation itself works offline.");
            }

            // The project's active build target is already Android (set in
            // EditorUserBuildSettings), so no runtime platform switch is
            // needed - switching here would trigger a disruptive domain
            // reload that can abort the batchmode executeMethod before it runs.
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android))
                    throw new System.Exception("Failed to switch the active build target to Android.");
            }

            // Point Unity at the local JDK 17 / Android SDK / NDK so the
            // batchmode build does not depend on the Interactive External
            // Tools preferences (which batchmode does not read).
            ConfigureAndroidExternalTools();

            // Quest OpenXR loader + feature configuration (idempotent).
            QuestOpenXRConfigurator.Configure();

            // Ensure the scene contains the Round 2 components. The saved
            // scene predates SessionTelemetry/SafetyGateUi, so regenerate it
            // via TwinSightBuilder when they are missing (idempotent: the
            // builder is a no-op rebuild that re-adds all components).
            var probeScene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(ScenePath, UnityEditor.SceneManagement.OpenSceneMode.Single);
            bool hasTelemetry = Object.FindObjectsByType<SessionTelemetry>(FindObjectsSortMode.None).Length > 0;
            bool hasGate = Object.FindObjectsByType<SafetyGateUi>(FindObjectsSortMode.None).Length > 0;
            if (!hasTelemetry || !hasGate)
            {
                Debug.Log("TwinSightQuestApk: scene missing Round 2 components - regenerating via TwinSightBuilder.Build().");
                TwinSightBuilder.Build();
            }

            // Bake the single configured gateway URL into all Round 3 scene
            // components for the duration of the APK build, then restore the
            // working scene URLs so placeholder builds do not pollute git.
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(ScenePath, UnityEditor.SceneManagement.OpenSceneMode.Single);
            var savedTelemetryUrls = new System.Collections.Generic.Dictionary<SessionTelemetry, string>();
            var savedGateUrls = new System.Collections.Generic.Dictionary<SafetyGateUi, string>();
            var savedAssistantUrls = new System.Collections.Generic.Dictionary<GroqAssistantController, string>();
            var savedLegacyUrls = new System.Collections.Generic.Dictionary<GroqAssistantController, string>();
            int telemetryCount = 0, gateCount = 0, assistantCount = 0;
            foreach (var telemetry in Object.FindObjectsByType<SessionTelemetry>(FindObjectsSortMode.None))
            {
                savedTelemetryUrls[telemetry] = telemetry.gatewayBaseUrl;
                telemetry.gatewayBaseUrl = gatewayUrl;
                EditorUtility.SetDirty(telemetry);
                telemetryCount++;
            }
            foreach (var gate in Object.FindObjectsByType<SafetyGateUi>(FindObjectsSortMode.None))
            {
                savedGateUrls[gate] = gate.gatewayBaseUrl;
                gate.gatewayBaseUrl = gatewayUrl;
                EditorUtility.SetDirty(gate);
                gateCount++;
            }
            foreach (var assistant in Object.FindObjectsByType<GroqAssistantController>(FindObjectsSortMode.None))
            {
                savedAssistantUrls[assistant] = assistant.gatewayBaseUrl;
                savedLegacyUrls[assistant] = assistant.proxyEndpoint;
                assistant.gatewayBaseUrl = gatewayUrl;
                assistant.proxyEndpoint = "";
                EditorUtility.SetDirty(assistant);
                assistantCount++;
            }
            if (telemetryCount == 0)
                Debug.LogWarning("TwinSightQuestApk: no SessionTelemetry component found in the scene even after regeneration. The safety-gate/compliance-report features will not be present in this APK (the VR simulation itself still works).");
            AssetDatabase.SaveAssets();

            BuildReport report;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(OutputPath) ?? "Build");
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = OutputPath,
                    target = BuildTarget.Android,
                    options = BuildOptions.None
                });
            }
            finally
            {
                foreach (var kv in savedTelemetryUrls) { if (kv.Key) { kv.Key.gatewayBaseUrl = kv.Value; EditorUtility.SetDirty(kv.Key); } }
                foreach (var kv in savedGateUrls) { if (kv.Key) { kv.Key.gatewayBaseUrl = kv.Value; EditorUtility.SetDirty(kv.Key); } }
                foreach (var kv in savedAssistantUrls) { if (kv.Key) { kv.Key.gatewayBaseUrl = kv.Value; EditorUtility.SetDirty(kv.Key); } }
                foreach (var kv in savedLegacyUrls) { if (kv.Key) { kv.Key.proxyEndpoint = kv.Value; EditorUtility.SetDirty(kv.Key); } }
                AssetDatabase.SaveAssets();
            }

            if (report.summary.result == BuildResult.Succeeded)
            {
                Debug.Log("TwinSight Quest APK build succeeded (gateway: " + gatewayUrl + ", telemetry: " + telemetryCount + ", gate: " + gateCount + ", assistant: " + assistantCount + "): " + Path.GetFullPath(OutputPath));
                EditorApplication.Exit(0);
            }
            else
            {
                Debug.LogError("TwinSight Quest APK build failed: " + report.summary.result + " errors=" + report.summary.totalErrors);
                EditorApplication.Exit(1);
            }
        }

        /// <summary>
        /// Configures the Android JDK / SDK / NDK paths for batchmode builds.
        /// Batchmode does not read the Interactive External Tools preferences,
        /// so we set them programmatically. Each path is resolved from (in
        /// order): an IXR_* environment variable, then the well-known local
        /// install locations. Empty/missing values fall back to Unity's
        /// "Installed with Unity" defaults.
        /// </summary>
        static void ConfigureAndroidExternalTools()
        {
            string jdk = ResolveFirstNonEmpty(
                System.Environment.GetEnvironmentVariable("IXR_JDK_PATH"),
                System.Environment.GetEnvironmentVariable("JAVA_HOME"),
                Path.Combine(System.Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "jdk-17"),
                @"C:\Program Files\Eclipse Adoptium\jdk-17");
            if (Directory.Exists(jdk) && File.Exists(Path.Combine(jdk, "bin", "java.exe")))
            {
                UnityEditor.Android.AndroidExternalToolsSettings.jdkRootPath = jdk;
                Debug.Log("TwinSightQuestApk: JDK set to " + jdk);
            }
            else
            {
                Debug.LogWarning("TwinSightQuestApk: no valid JDK 17 found (set IXR_JDK_PATH or JAVA_HOME); using Unity default.");
            }

            string sdk = ResolveFirstNonEmpty(
                System.Environment.GetEnvironmentVariable("IXR_ANDROID_SDK"),
                System.Environment.GetEnvironmentVariable("ANDROID_HOME"),
                System.Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
                Path.Combine(System.Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "Android", "Sdk"));
            if (Directory.Exists(sdk))
            {
                // Set the SDK root the way the Meta XR SDK and Unity's own
                // build pipeline read it (EditorPrefs "AndroidSdkRoot"). We
                // avoid AndroidExternalToolsSettings.sdkRootPath here because
                // its strict validator rejects SDK roots that lack a top-level
                // package.xml repository manifest, even when the SDK is fully
                // functional (platform-tools, platforms, build-tools present).
                UnityEditor.EditorPrefs.SetString("AndroidSdkRoot", sdk);
                System.Environment.SetEnvironmentVariable("ANDROID_HOME", sdk);
                System.Environment.SetEnvironmentVariable("ANDROID_SDK_ROOT", sdk);
                Debug.Log("TwinSightQuestApk: Android SDK set to " + sdk + " (via AndroidSdkRoot pref + env)");
            }

            string ndk = ResolveFirstNonEmpty(
                System.Environment.GetEnvironmentVariable("IXR_ANDROID_NDK"),
                System.Environment.GetEnvironmentVariable("ANDROID_NDK_HOME"),
                FindNdkUnder(Path.Combine(sdk ?? "", "ndk")));
            if (!string.IsNullOrEmpty(ndk) && Directory.Exists(ndk))
            {
                UnityEditor.EditorPrefs.SetString("AndroidNdkRoot", ndk);
                System.Environment.SetEnvironmentVariable("ANDROID_NDK_HOME", ndk);
                Debug.Log("TwinSightQuestApk: Android NDK set to " + ndk);
            }
            else
            {
                Debug.LogWarning("TwinSightQuestApk: no Android NDK found (install ndk;27.2.12479018 via sdkmanager or set IXR_ANDROID_NDK).");
            }
        }

        /// <summary>Returns the single versioned subdirectory under the SDK's ndk folder, if present.</summary>
        static string FindNdkUnder(string ndkParent)
        {
            try
            {
                if (string.IsNullOrEmpty(ndkParent) || !Directory.Exists(ndkParent)) return "";
                foreach (var dir in Directory.GetDirectories(ndkParent))
                    if (File.Exists(Path.Combine(dir, "source.properties")))
                        return dir;
                var any = Directory.GetDirectories(ndkParent);
                return any.Length > 0 ? any[0] : "";
            }
            catch { return ""; }
        }

        static string ResolveFirstNonEmpty(params string[] candidates)
        {
            foreach (var candidate in candidates)
                if (!string.IsNullOrWhiteSpace(candidate))
                    return candidate.Trim();
            return "";
        }
    }
}