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
                if (s == PlayModeStateChange.ExitingPlayMode) PlispRuntime.Shutdown();
            };
            EditorApplication.update += Drain;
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
                if (!EditorApplication.isPlaying) return;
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
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var b = (PlispBehaviour)target;
            if (b.Script != null) EditorGUILayout.LabelField("Namespace", b.Script.Namespace);
            if (EditorApplication.isPlaying)
            {
                EditorGUILayout.LabelField("State", EditorStyles.boldLabel);
                EditorGUILayout.SelectableLabel(b.State, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(40));
                Repaint();
            }
        }
    }
}
