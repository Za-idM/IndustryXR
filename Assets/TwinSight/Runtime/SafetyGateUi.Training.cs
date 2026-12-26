using UnityEngine;
using UnityEngine.UI;

namespace TwinSight
{
    public sealed partial class SafetyGateUi
    {
        Rect trainingArea;

        void DrawTraining(TrainingModeManager run)
        {
            bool choices = run.MenuOpen || run.Choosing;
            bool summary = run.Results && !run.MenuOpen;
            float left = StatusArea.xMax + 8;
            float width = Mathf.Min(490, PanelArea.x - left - 8);
            float top = 10;
            if (width < 276)
            {
                width = Mathf.Min(Screen.width - 20, 320);
                left = 10;
                top = StatusArea.yMax + 6;
            }
            float height = summary ? 176 : choices ? 116 : run.Blind ? 84 : 42;
            trainingArea = new Rect(left, top, width, height);
            GUI.BeginGroup(trainingArea);
            Fill(new Rect(0, 0, width, height), Ink);
            Fill(new Rect(0, 0, 3, height), Mint);
            Label(new Rect(12, 9, width - 94, 26), run.Title, heading, Mint);
            if (Press(new Rect(width - 78, 6, 70, 30), run.MenuOpen ? "Back" : "Modes"))
                run.ToggleMenu();
            if (height > 42)
                Label(new Rect(12, 39, width - 20, 36), run.Prompt, caption, Color.white);
            if (choices)
            {
                float step = (width - 16) / 3;
                for (int i = 0; i < 3; i++)
                    if (Press(new Rect(10 + step * i, 76, step - 4, 32), run.Choice(i), true))
                    {
                        run.Choose(i);
                        break;
                    }
            }
            else if (summary)
            {
                Label(new Rect(12, 70, width - 20, 68), run.Summary, caption, Sky);
                if (Press(new Rect(10, 140, width - 20, 30), "Try again", true))
                    run.Begin(run.Current);
            }
            GUI.EndGroup();
        }
    }

    // The XR controller already raycasts Buttons under the wall's Training UI canvas.
    public sealed class TrainingWall : MonoBehaviour
    {
        TrainingModeManager run;
        Text title, prompt, summary, modes;
        readonly Text[] choices = new Text[3];
        Text retry;
        Font font;

        public void Build(TrainingModeManager manager)
        {
            run = manager;
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var rect = (RectTransform)transform;
            rect.sizeDelta = new Vector2(940, 370);
            rect.anchoredPosition = new Vector2(0, 65);
            gameObject.AddComponent<Image>().color = new Color(.025f,.065f,.10f,.98f);
            title = Line(0, 135, 690, 66, 40);
            title.color = new Color(.32f,1f,.83f);
            prompt = Line(0, 47, 900, 100, 33);
            summary = Line(0, -52, 910, 88, 29);
            for (int i = 0; i < 3; i++)
            {
                int slot = i;
                choices[i] = Key((i-1)*300, -87, 285, () => run.Choose(slot));
            }
            modes = Key(368, 131, 165, run.ToggleMenu);
            retry = Key(0, -137, 290, () => run.Begin(run.Current));
            retry.text = "Try again";
            LateUpdate();
        }

        Text Key(float x, float y, float width, UnityEngine.Events.UnityAction click)
        {
            var rt = Box("Action", x, y, width, 76);
            var image = rt.gameObject.AddComponent<Image>();
            image.color = new Color(.075f,.29f,.36f);
            var button = rt.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(click);
            var label = Line(0, 0, width, 74, 30);
            label.rectTransform.SetParent(rt, false);
            return label;
        }

        RectTransform Box(string name, float x, float y, float w, float h)
        {
            var rt = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rt.SetParent(transform, false);
            rt.sizeDelta = new Vector2(w,h);
            rt.anchoredPosition = new Vector2(x,y);
            return rt;
        }

        Text Line(float x, float y, float w, float h, int size)
        {
            var t = Box("Label", x, y, w, h).gameObject.AddComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.alignment = TextAnchor.MiddleCenter;
            t.raycastTarget = false;
            return t;
        }

        void LateUpdate()
        {
            if (!run) return;
            title.text = run.Title;
            prompt.text = run.Prompt;
            modes.text = run.MenuOpen ? "Back" : "Modes";
            bool results = run.Results && !run.MenuOpen;
            retry.transform.parent.gameObject.SetActive(results);
            summary.text = results ? run.Summary : "";
            for (int i = 0; i < choices.Length; i++)
            {
                choices[i].transform.parent.gameObject.SetActive(run.MenuOpen || run.Choosing);
                choices[i].text = run.Choice(i);
            }
        }
    }
}
