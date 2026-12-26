using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TwinSight
{
    public sealed class QuestVoiceInput : MonoBehaviour
    {
        public GroqAssistantController assistant;
        public int sampleRate = 16000;
        public int maximumSeconds = 15;
        AudioClip recording;
        string activeDevice;
        int deviceIndex;
        bool localTest;
        int lastPosition;

        public void TestMicLocally()
        {
            if (recordingNow)
            {
                if (localTest) StopAndSubmit();
                return;
            }
            if (waitingForPermission) return;
            localTest = true;
            StartCoroutine(BeginRecording(++recordingGeneration));
        }

        public string CycleMicrophone()
        {
            var devices = Microphone.devices;
            if (devices.Length == 0) return "No microphone";
            if (!recordingNow) deviceIndex = (deviceIndex + 1) % devices.Length;
            return DiagLastMicStatus = devices[deviceIndex % devices.Length];
        }
        bool recordingNow;
        bool waitingForPermission;
        int recordingGeneration;
        public bool IsRecording => recordingNow;
        public string DiagLastMicStatus { get; private set; } = "";

        void Update()
        {
            if (Keyboard.current != null && Keyboard.current.vKey.wasPressedThisFrame &&
                !(assistant && assistant.safetyGate && assistant.safetyGate.DesktopTyping) &&
                !(assistant && assistant.desktopTestInput && (assistant.desktopTestInput.isFocused ||
                  !assistant.desktopTestInput.gameObject.activeInHierarchy)))
            {
                Debug.Log("[IXR-DIAG][VOICE] V key detected (recordingNow=" + recordingNow + ", waitingForPermission=" + waitingForPermission + ", micCount=" + Microphone.devices.Length + ")");
                ToggleRecording();
            }
            if (recordingNow && recording)
            {
                int position = Microphone.GetPosition(activeDevice);
                lastPosition = Mathf.Max(lastPosition, position);
                if (position >= recording.samples - 128 || (lastPosition > 0 && !Microphone.IsRecording(activeDevice)))
                    StopAndSubmit();
            }
        }

        public void ToggleRecording()
        {
            string[] devs = Microphone.devices;
            Debug.Log("[IXR-DIAG][VOICE] ToggleRecording called. Available mics (" + devs.Length + "): " + (devs.Length == 0 ? "NONE" : string.Join(", ", devs)));
            if (recordingNow) { StopAndSubmit(); return; }
            if (assistant && !assistant.TranscribeAvailable)
            {
                DiagLastMicStatus = "Voice disabled (health transcribe=false)";
                Debug.LogWarning("[IXR-DIAG][VOICE] Blocked: assistant.TranscribeAvailable == false");
                assistant.SetStatus("AI · VOICE DISABLED (no /transcribe STT) — use text or presets");
                return;
            }
            if (waitingForPermission) return;
            localTest = false;
            assistant?.CancelActiveRequest();
            StartCoroutine(BeginRecording(++recordingGeneration));
        }

        IEnumerator BeginRecording(int gen)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                waitingForPermission = true;
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
                float timeout = Time.realtimeSinceStartup + 12f;
                while (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone) && Time.realtimeSinceStartup < timeout) yield return null;
                waitingForPermission = false;
                if (gen != recordingGeneration) yield break;
                if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
                {
                    if (assistant) assistant.SetStatus("AI · MICROPHONE PERMISSION REQUIRED");
                    yield break;
                }
            }
#else
            yield return null;
#endif
            if (gen != recordingGeneration) yield break;
            if (Microphone.devices.Length == 0)
            {
                DiagLastMicStatus = "No microphone devices found";
                Debug.LogWarning("[IXR-DIAG][VOICE] Microphone.devices is empty — cannot record.");
                if (assistant) assistant.SetStatus("AI · NO MICROPHONE FOUND");
                yield break;
            }
            var devices = Microphone.devices;
            activeDevice = devices[deviceIndex % devices.Length];
            lastPosition = 0;
            recording = Microphone.Start(activeDevice, false, maximumSeconds, sampleRate);
            recordingNow = recording != null;
            DiagLastMicStatus = recordingNow ? ("Recording started on '" + activeDevice + "' (" + sampleRate + " Hz)") : "Microphone.Start returned null";
            Debug.Log("[IXR-DIAG][VOICE] Recording start: success=" + recordingNow + " device='" + activeDevice + "' sampleRate=" + sampleRate);
            if (recordingNow && assistant) assistant.StopSpeech();
            bool isXr = UnityEngine.XR.XRSettings.enabled;
            if (assistant) assistant.SetStatus(recordingNow
                ? (isXr ? "LISTENING — PRESS X AGAIN TO SEND" : "LISTENING — PRESS V AGAIN TO SEND")
                : "AI · MICROPHONE COULD NOT START");
        }

        public void CancelRecording()
        {
            recordingGeneration++;
            waitingForPermission = false;
            if (!recordingNow) return;
            Microphone.End(activeDevice);
            recordingNow = false;
            if (recording) Destroy(recording);
            recording = null;
            if (assistant) assistant.SetStatus("AI · CLOSED");
        }

        void StopAndSubmit()
        {
            if (!recordingNow || !recording) return;
            int samplePosition = Mathf.Max(lastPosition, Microphone.GetPosition(activeDevice));
            int freq = recording.frequency;
            int ch = recording.channels;
            float durationSec = freq > 0 ? (float)samplePosition / freq : 0f;
            Microphone.End(activeDevice);
            recordingNow = false;
            DiagLastMicStatus = "Stopped: " + samplePosition + " samples (" + durationSec.ToString("F2") + "s, " + ch + "ch @ " + freq + "Hz)";
            Debug.Log("[IXR-DIAG][VOICE] Recording stop: " + DiagLastMicStatus);
            if (samplePosition < freq / 4)
            {
                DiagLastMicStatus += " — TOO SHORT (<0.25s)";
                Debug.LogWarning("[IXR-DIAG][VOICE] Recording discarded (too short): " + samplePosition + " samples");
                if (assistant) assistant.SetStatus("AI · RECORDING TOO SHORT");
                Destroy(recording); recording = null; return;
            }
            float[] samples = new float[samplePosition * ch];
            recording.GetData(samples, 0);
            byte[] wav = EncodeWav(samples, ch, freq);
            Destroy(recording); recording = null;
            if (localTest)
            {
                // Decode our PCM16 WAV payload in memory. No upload or disk copy.
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = BitConverter.ToInt16(wav, 44 + 2 * i) / 32768f;
                var preview = AudioClip.Create("Mic test", samplePosition, ch, freq, false);
                preview.SetData(samples, 0);
                var player = gameObject.AddComponent<AudioSource>();
                player.spatialBlend = 0;
                player.PlayOneShot(preview);
                Destroy(player, preview.length + .25f);
                Destroy(preview, preview.length + .25f);
                DiagLastMicStatus = "Local playback: " + activeDevice;
                return;
            }
            Debug.Log("[IXR-DIAG][VOICE] Uploading WAV metadata only (bytes=" + wav.Length + ", duration=" + durationSec.ToString("F2") + "s) — raw audio NOT logged.");
            if (assistant) assistant.SubmitAudioWav(wav);
        }

        static byte[] EncodeWav(float[] samples, int channels, int frequency)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                int dataLength = samples.Length * 2;
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + dataLength);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1);
                writer.Write((short)channels); writer.Write(frequency); writer.Write(frequency * channels * 2);
                writer.Write((short)(channels * 2)); writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write(dataLength);
                for (int i = 0; i < samples.Length; i++) writer.Write((short)Mathf.RoundToInt(Mathf.Clamp(samples[i], -1f, 1f) * 32767f));
                return stream.ToArray();
            }
        }
    }
}
