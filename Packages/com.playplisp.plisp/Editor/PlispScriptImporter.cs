using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace PLisp.Editor
{
    /// <summary>.plisp files become PlispScript assets. Importing reads the namespace name only and never runs
    /// the script.</summary>
    [ScriptedImporter(1, "plisp")]
    public class PlispScriptImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            var src = File.ReadAllText(ctx.assetPath);
            var ns = PlispScript.ReadNamespace(src);
            var asset = PlispScript.Create(src, ns);
            if (string.IsNullOrEmpty(ns))
                ctx.LogImportWarning("p'lisp: " + ctx.assetPath + " has no (ns ...) form, so no GameObject can run it");
            ctx.AddObjectToAsset("script", asset);
            ctx.SetMainObject(asset);
        }
    }

    /// <summary>Hot reload: a .plisp file saved while the game plays is evaluated again at once, even when the
    /// save comes from another editor and Unity is not focused.</summary>
    [InitializeOnLoad]
    static class PlispHotReload
    {
        static FileSystemWatcher watcher;
        static readonly System.Collections.Concurrent.ConcurrentQueue<string> changed = new System.Collections.Concurrent.ConcurrentQueue<string>();

        static PlispHotReload()
        {
            AssemblyReloadEvents.beforeAssemblyReload += PlispRuntime.Shutdown;
            EditorApplication.playModeStateChanged += s =>
            {
                // Play and edit mode each get a fresh instance. Objects add themselves again as they wake.
                if (s == PlayModeStateChange.ExitingPlayMode || s == PlayModeStateChange.ExitingEditMode) PlispRuntime.Shutdown();
                if (s == PlayModeStateChange.EnteredEditMode) EditorApplication.delayCall += Wake;
            };
            EditorApplication.update += Drain;
            EditorApplication.update += Tick;
            EditorApplication.delayCall += Wake;
            // A field saved from code (u/set-field!) marks its scene or prefab changed, selected or not.
            PlispRuntime.SavedFieldsChanged += PlispBehaviourEditor.MarkChanged;
            // A prefab apply, revert or change gives running objects their saved values again.
            PrefabUtility.prefabInstanceUpdated += root =>
            {
                if (root == null) return;
                foreach (var b in root.GetComponentsInChildren<PlispBehaviour>(true)) PlispRuntime.ResyncFields(b);
            };
            try
            {
                watcher = new FileSystemWatcher(Application.dataPath, "*.plisp")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                watcher.Changed += (_, e) => changed.Enqueue(e.FullPath);
                watcher.Created += (_, e) => changed.Enqueue(e.FullPath);
                watcher.Renamed += (_, e) => changed.Enqueue(e.FullPath);
                watcher.EnableRaisingEvents = true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("p'lisp: no file watcher (" + e.Message + "); scripts reload when Unity has focus");
            }
        }

        static double last;

        /// <summary>Edit mode: start the instance (live eval from Calva, CIDER or the REPL window) and add the
        /// objects already in the open scenes; those with (def execute-always true) start running.</summary>
        static void Wake()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            PlispRuntime.StartInEditor();
            foreach (var b in Resources.FindObjectsOfTypeAll<PLisp.PlispBehaviour>())
                if (b != null && b.isActiveAndEnabled && !EditorUtility.IsPersistent(b)) PlispRuntime.Add(b);
        }

        static void Tick()
        {
            var now = EditorApplication.timeSinceStartup;
            var dt = (float)System.Math.Min(0.1, now - last);
            last = now;
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (PlispRuntime.EditorTick(dt))
            {
                EditorApplication.QueuePlayerLoopUpdate();
                SceneView.RepaintAll();
            }
        }

        static void Drain()
        {
            if (changed.IsEmpty) return;
            var root = Path.GetDirectoryName(Application.dataPath);
            var seen = new System.Collections.Generic.HashSet<string>();
            while (changed.TryDequeue(out var full))
            {
                var rel = full.Substring(root.Length + 1).Replace('\\', '/');
                if (seen.Add(rel)) AssetDatabase.ImportAsset(rel, ImportAssetOptions.ForceUpdate);
            }
        }

        class Post : AssetPostprocessor
        {
            static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                if (!PlispRuntime.Running) return;
                foreach (var path in imported)
                {
                    if (!path.EndsWith(".plisp")) continue;
                    var s = AssetDatabase.LoadAssetAtPath<PlispScript>(path);
                    if (s != null) PlispRuntime.Reload(s);
                }
            }
        }
    }

    /// <summary>Window > p'lisp > REPL: evaluate forms in the running game. Ctrl or Cmd + Enter evaluates.</summary>
    public class PlispReplWindow : EditorWindow
    {
        string input = "(+ 1 2)";
        string output = "";
        Vector2 scroll;

        [MenuItem("Window/p'lisp/REPL")]
        static void Open() => GetWindow<PlispReplWindow>("p'lisp REPL");

        void OnGUI()
        {
            var e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Return && (e.command || e.control))
            {
                Run();
                e.Use();
            }
            EditorGUILayout.LabelField(EditorApplication.isPlaying ? "Evaluates in the running game." : "Press Play: the REPL evaluates in the running game.", EditorStyles.miniLabel);
            input = EditorGUILayout.TextArea(input, GUILayout.MinHeight(60));
            using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                if (GUILayout.Button("Evaluate (Ctrl/Cmd+Enter)")) Run();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.SelectableLabel(output, EditorStyles.textArea, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }

        void Run()
        {
            if (!EditorApplication.isPlaying) return;
            string result;
            try { result = PlispRuntime.Eval(input); }
            catch (System.Exception ex) { result = "error: " + ex.Message; }
            output = "=> " + result + "\n" + output;
            Repaint();
        }
    }

    [CustomEditor(typeof(PlispBehaviour))]
    public class PlispBehaviourEditor : UnityEditor.Editor
    {
        void OnEnable() => Undo.undoRedoPerformed += AfterUndo;

        void OnDisable() => Undo.undoRedoPerformed -= AfterUndo;

        void AfterUndo()
        {
            foreach (var t in targets) PlispRuntime.ResyncFields((PlispBehaviour)t);
            SceneView.RepaintAll();
            Repaint();
        }

        internal static void MarkChanged(PlispBehaviour b)
        {
            if (b == null || EditorApplication.isPlaying) return;
            EditorUtility.SetDirty(b);
            PrefabUtility.RecordPrefabInstancePropertyModifications(b);
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("script"));
            serializedObject.ApplyModifiedProperties();
            var b = (PlispBehaviour)target;
            if (b.Script == null) return;
            EditorGUILayout.LabelField("Namespace", b.Script.Namespace);
            var rows = PlispRuntime.Fields(b);
            if (rows.Count > 0) EditorGUILayout.Space();
            foreach (var t in rows)
            {
                object changed = null;
                bool revert = false;
                // The schema picks the control: speed 7 with [:double ...] gets a float slider, not an int one.
                if (t.Type == "double" && t.Value is long asLong) t.Value = (double)asLong;
                if (t.Type == "int" && t.Value is double asDouble && asDouble == System.Math.Floor(asDouble)) t.Value = (long)asDouble;
                var label = ObjectNames.NicifyVariableName(t.Name.Replace('-', '_'));
                EditorGUILayout.BeginHorizontal();
                var bold = EditorStyles.label.fontStyle;
                if (t.Overridden) EditorStyles.label.fontStyle = FontStyle.Bold;
                EditorGUI.BeginChangeCheck();
                switch (t.Value)
                {
                    case bool on:
                    {
                        var nb = EditorGUILayout.Toggle(label, on);
                        if (EditorGUI.EndChangeCheck()) changed = nb;
                        break;
                    }
                    case long l:
                    {
                        var nl = t.Min.HasValue && t.Max.HasValue
                            ? EditorGUILayout.IntSlider(label, (int)l, (int)t.Min.Value, (int)t.Max.Value)
                            : EditorGUILayout.LongField(label, l);
                        if (EditorGUI.EndChangeCheck()) changed = (long)nl;
                        break;
                    }
                    case double d:
                    {
                        var nd = t.Min.HasValue && t.Max.HasValue
                            ? EditorGUILayout.Slider(label, (float)d, (float)t.Min.Value, (float)t.Max.Value)
                            : EditorGUILayout.DoubleField(label, d);
                        if (EditorGUI.EndChangeCheck()) changed = (double)nd;
                        break;
                    }
                    case double[] v:
                    {
                        var nv = VectorField(label, t.Name, v);
                        if (EditorGUI.EndChangeCheck()) changed = nv;
                        break;
                    }
                    case string str:
                    {
                        var ns = EditorGUILayout.TextField(label, str);
                        if (EditorGUI.EndChangeCheck()) changed = ns;
                        break;
                    }
                    default:
                        // Keywords, maps and the like: shown, not edited here (edit the def, or u/set-field!).
                        EditorGUI.EndChangeCheck();
                        EditorGUILayout.LabelField(label, t.Value == null ? "nil" : t.Value.ToString());
                        break;
                }
                EditorStyles.label.fontStyle = bold;
                if (t.Overridden && GUILayout.Button(new GUIContent("\u21ba", "Revert to the script's default"), GUILayout.Width(24)))
                    revert = true;
                EditorGUILayout.EndHorizontal();
                if (changed != null || revert)
                {
                    Undo.RecordObject(b, "Change " + label);
                    if (revert) PlispRuntime.RevertField(b, t.Name);
                    else PlispRuntime.SetField(b, t.Name, changed);
                    MarkChanged(b);
                    SceneView.RepaintAll();
                }
            }
            if (rows.Count == 0)
                EditorGUILayout.HelpBox("Add ^{:export [:double {:min 0 :max 30}]} to a def to make it a field of this object, with a slider. "
                    + "The script reads it as (:speed state).", MessageType.None);
            if (EditorApplication.isPlaying)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("State", EditorStyles.boldLabel);
                EditorGUILayout.SelectableLabel(b.State, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(40));
                Repaint();
            }
        }

        static double[] VectorField(string label, string name, double[] v)
        {
            if (v.Length == 4 && name.Contains("colo"))
            {
                var c = EditorGUILayout.ColorField(label, new Color((float)v[0], (float)v[1], (float)v[2], (float)v[3]));
                return new double[] { c.r, c.g, c.b, c.a };
            }
            Vector4 x = v.Length switch
            {
                2 => EditorGUILayout.Vector2Field(label, new Vector2((float)v[0], (float)v[1])),
                3 => EditorGUILayout.Vector3Field(label, new Vector3((float)v[0], (float)v[1], (float)v[2])),
                _ => EditorGUILayout.Vector4Field(label, new Vector4((float)v[0], (float)v[1], (float)v[2], (float)v[3])),
            };
            var r = new double[v.Length];
            for (int i = 0; i < r.Length; i++) r[i] = x[i];
            return r;
        }
    }
}
