using UnityEngine;

namespace TwinSight
{
    public sealed class QuestTextToSpeech : MonoBehaviour
    {
        [Range(.5f, 1.5f)] public float speechRate = .95f;
        [Range(.5f, 1.5f)] public float pitch = 1f;

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject activity;
        AndroidJavaObject engine;
        TtsListener listener;
        bool ready;
        string queuedText;

        sealed class TtsListener : AndroidJavaProxy
        {
            readonly QuestTextToSpeech owner;
            public TtsListener(QuestTextToSpeech target) : base("android.speech.tts.TextToSpeech$OnInitListener") { owner = target; }
            public void onInit(int status) { owner.OnInitialized(status); }
        }

        void Start()
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
            if (activity == null) return;
            listener = new TtsListener(this);
            activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
            {
                engine = new AndroidJavaObject("android.speech.tts.TextToSpeech", activity, listener);
            }));
        }

        void OnInitialized(int status)
        {
            ready = status == 0 && engine != null;
            if (!ready) return;
            engine.Call<int>("setSpeechRate", speechRate);
            engine.Call<int>("setPitch", pitch);
            if (!string.IsNullOrWhiteSpace(queuedText))
            {
                string text = queuedText;
                queuedText = null;
                Speak(text);
            }
        }

        public void Speak(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            if (!ready || engine == null) { queuedText = text; return; }
            activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
                engine.Call<int>("speak", text, 0, null, "twinsight-answer")));
        }

        public void Stop()
        {
            queuedText = null;
            if (activity == null || engine == null) return;
            activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
                engine.Call<int>("stop")));
        }

        void OnDestroy()
        {
            if (activity == null || engine == null) return;
            activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
            {
                engine.Call("stop");
                engine.Call("shutdown");
            }));
        }
#else
        public void Speak(string text) { Debug.Log("TwinSight TTS: " + text); }
        public void Stop() { }
#endif
    }
}
