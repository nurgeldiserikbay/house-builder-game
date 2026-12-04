using UnityEngine;
using UnityEngine.SceneManagement;

namespace HouseBuilder.Presentation.Unity
{
    /// <summary>
    /// Development start menu, shown when the app is launched from the icon (no hbmode extra, no hb-mode.txt).
    /// Picks a mode in-process and reloads the Boot scene so MeshProbe / BootSmoke start as if launched by a script.
    /// </summary>
    public sealed class StartMenu : MonoBehaviour
    {
        private GUIStyle _button;
        private GUIStyle _title;

        private void Start()
        {
            if (HbLaunchMode.Mode != HbLaunchMode.Menu)
            {
                enabled = false;
                return;
            }
            Debug.Log("[HB-MENU] shown source=" + HbLaunchMode.Source);
        }

        private void OnGUI()
        {
            if (_button == null)
            {
                int font = Mathf.Max(24, Mathf.Min(Screen.width, Screen.height) / 18);
                _button = new GUIStyle(GUI.skin.button) { fontSize = font, alignment = TextAnchor.MiddleCenter };
                _title = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(font * 1.2f), alignment = TextAnchor.MiddleCenter };
            }

            float w = Mathf.Min(Screen.width * 0.8f, Screen.height * 1.6f);
            float h = Mathf.Min(Screen.height * 0.16f, Mathf.Min(Screen.width, Screen.height) * 0.2f);
            float gap = Screen.height * 0.04f;
            float x = (Screen.width - w) / 2f;
            float y = Screen.height * 0.12f;

            GUI.Label(new Rect(0, y, Screen.width, h), "House Builder — прототип", _title);
            y += h + gap;
            if (GUI.Button(new Rect(x, y, w, h), "Дом — обычная сцена", _button)) Open(HbLaunchMode.Mesh, "base");
            y += h + gap;
            if (GUI.Button(new Rect(x, y, w, h), "Дом — большая сцена", _button)) Open(HbLaunchMode.Mesh, "stress");
            y += h + gap;
            if (GUI.Button(new Rect(x, y, w, h), "Технические проверки", _button)) Open(HbLaunchMode.Smoke, null);
        }

        private static void Open(string mode, string scene)
        {
            HbLaunchMode.Select(mode, scene);
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }

        // ---- shared "Меню" button for the screens opened from here ----

        private static GUIStyle _small;

        /// <summary>Screen-space (GUI coordinates, y down) rect of the small top-right "Меню" button.</summary>
        public static Rect MenuButtonRect()
        {
            float u = Mathf.Min(Screen.width, Screen.height);
            float bw = u * 0.28f;
            float bh = u * 0.11f;
            return new Rect(Screen.width - bw - 30f, 30f, bw, bh);
        }

        /// <summary>True if a touch position (screen coordinates, y up) lies on the "Меню" button.</summary>
        public static bool IsOnMenuButton(Vector2 touch) => MenuButtonRect().Contains(new Vector2(touch.x, Screen.height - touch.y));

        /// <summary>Draws the "Меню" button (call from OnGUI); returns to the start menu when pressed.</summary>
        public static void DrawMenuButton()
        {
            if (_small == null) _small = new GUIStyle(GUI.skin.button) { fontSize = Mathf.Max(22, Mathf.RoundToInt(Mathf.Min(Screen.width, Screen.height) / 24f)) };
            if (GUI.Button(MenuButtonRect(), "Меню", _small)) HbLaunchMode.BackToMenu();
        }
    }
}
