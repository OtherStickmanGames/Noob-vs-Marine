using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Legacy.Voxel
{
    public sealed class MapSelectionWindow : EditorWindow
    {
        Vector2 scroll;
        WorldGeneratorInit world;
        GUIStyle header;
        GUIStyle margins;
        static readonly string[] Counts = { "1", "2", "3" };

        [MenuItem("Legacy/Выбор карты")]
        public static void Open()
        {
            bool firstOpen = !HasOpenInstances<MapSelectionWindow>();
            var window = GetWindow<MapSelectionWindow>("Выбор карты");
            window.minSize = new Vector2(366, 216);
            if (firstOpen)
            {
                var center = EditorGUIUtility.GetMainWindowPosition().center;
                var world = FindFirstObjectByType<WorldGeneratorInit>();
                float height = 100 + 42 * Mathf.Clamp(world ? world.maps?.Length ?? 0 : 0, 3, 10);
                window.position = new Rect(center.x - 220, center.y - height * .5f, 440, height + 32);
            }
        }

        [InitializeOnLoadMethod]
        static void RegisterReset()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredEditMode)
                {
                    WorldGeneratorInit.EditorMapIndex = -1;
                    WorldGeneratorInit.EditorPrevMapIndex = -1;
                }
            };
        }

        void OnInspectorUpdate() => Repaint();

        void OnGUI()
        {
            if (!world)
                world = FindFirstObjectByType<WorldGeneratorInit>();

            margins ??= new GUIStyle { padding = new RectOffset(10, 10, 0, 8) };
            using var panel = new EditorGUILayout.VerticalScope(margins);
            GUILayout.Space(12);
            header ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 15 };
            bool playing = EditorApplication.isPlaying;
            EditorGUILayout.LabelField(playing ? "Сменить карту" : "Запустить карту", header, GUILayout.Height(24));
            if (!world || !world.isActiveAndEnabled || world.gameObject.scene != SceneManager.GetActiveScene() ||
                world.gameObject.scene.buildIndex < 0)
            {
                EditorGUILayout.HelpBox("Открой сцену Game с генератором мира.", MessageType.Info);
                return;
            }

            var maps = world.maps;
            if (maps == null || maps.Length == 0)
            {
                EditorGUILayout.HelpBox("В генераторе мира нет карт.", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField(playing ? "Смена карты начнёт матч заново." :
                "Выбор действует до выхода из Play Mode.", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField(playing ? "Машин на команду · менять до запуска матча" :
                "Машин на команду · сохраните изменения в сцене", EditorStyles.miniLabel);
            GUILayout.Space(8);
            using var list = new EditorGUILayout.ScrollViewScope(scroll);
            scroll = list.scrollPosition;
            int active = playing ? WorldGeneratorInit.MapIdx : -1;
            bool busy = EditorApplication.isCompiling || EditorApplication.isUpdating ||
                        playing != EditorApplication.isPlayingOrWillChangePlaymode;
            for (int i = 0; i < maps.Length; i++)
            {
                var map = maps[i];
                bool valid = map != null && map.map && map.spawnTeamOne && map.spawnTeamTwo;
                bool current = i == active;
                using var row = new EditorGUILayout.HorizontalScope(EditorStyles.helpBox, GUILayout.Height(40));
                if (current)
                    EditorGUI.DrawRect(new Rect(row.rect.x, row.rect.y, 3, row.rect.height), new Color(.18f, .75f, .52f));
                GUILayout.Space(4);
                GUILayout.Label((i + 1).ToString("00"), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(22), GUILayout.Height(32));
                GUILayout.Label(string.IsNullOrWhiteSpace(map?.name) ? "Без названия" : map.name,
                    current ? EditorStyles.boldLabel : EditorStyles.label, GUILayout.Height(32));
                using (new EditorGUI.DisabledScope(busy || !valid || playing))
                {
                    int count = Mathf.Clamp(map?.vehiclesPerTeam ?? 1, 1, 3);
                    int picked = GUILayout.Toolbar(count - 1, Counts, GUILayout.Width(100), GUILayout.Height(30)) + 1;
                    if (map != null && picked != count)
                    {
                        using var settings = new SerializedObject(world);
                        settings.FindProperty(nameof(WorldGeneratorInit.maps)).GetArrayElementAtIndex(i)
                            .FindPropertyRelative(nameof(WorldGeneratorInit.MapData.vehiclesPerTeam)).intValue = picked;
                        settings.ApplyModifiedProperties();
                    }
                }
                using var disabled = new EditorGUI.DisabledScope(busy || !valid || current);
                string action = !valid ? "Нет данных" : current ? "В игре" : playing ? "Перейти" : "Запустить";
                if (GUILayout.Button(action, GUILayout.Width(92), GUILayout.Height(30)))
                    Launch(i);
            }
        }

        static void Launch(int index)
        {
            if (EditorApplication.isPlaying)
            {
                WorldGeneratorInit.EditorPrevMapIndex = WorldGeneratorInit.MapIdx;
                WorldGeneratorInit.EditorMapIndex = index;
                SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
            }
            else
            {
                WorldGeneratorInit.EditorPrevMapIndex = -1;
                WorldGeneratorInit.EditorMapIndex = index;
                EditorApplication.EnterPlaymode();
            }
        }
    }
}
