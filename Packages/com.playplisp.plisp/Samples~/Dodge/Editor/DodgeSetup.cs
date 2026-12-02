using System.IO;
using PLisp;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PLisp.Samples.Dodge
{
    /// <summary>Builds the Dodge scene from code, next to this sample's scripts, the first time the sample is
    /// imported, and opens it. The sample holds no hand-written scene file, so it works in any Unity from
    /// 2021.3 on. p'lisp > Rebuild Dodge demo scene builds it again.</summary>
    [InitializeOnLoad]
    static class DodgeSetup
    {
        static DodgeSetup() => EditorApplication.delayCall += Ensure;

        /// <summary>The sample's folder, wherever the Package Manager put it.</summary>
        static string Root()
        {
            foreach (var g in AssetDatabase.FindAssets("DodgeSetup t:MonoScript"))
            {
                var p = AssetDatabase.GUIDToAssetPath(g);
                if (p.EndsWith("/Editor/DodgeSetup.cs")) return p.Substring(0, p.Length - "/Editor/DodgeSetup.cs".Length);
            }
            return null;
        }

        static string ScenePath(string root) => root + "/Dodge.unity";

        static void Ensure()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            var root = Root();
            if (root == null || root.StartsWith("Packages/")) return;
            if (!File.Exists(ScenePath(root))) Build();
        }

        [MenuItem("p'lisp/Rebuild Dodge demo scene")]
        static void Build()
        {
            var root = Root();
            if (root == null) { Debug.LogError("p'lisp: the Dodge sample's folder was not found"); return; }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            AssetDatabase.Refresh();
            // The game keeps running while you type in another editor.
            PlayerSettings.runInBackground = true;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 5;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.07f, 0.07f, 0.09f);
            camGo.transform.position = new Vector3(0, 0, -10);

            var ship = Quad("Ship", Colour(root, "Ship", Color.white), 0.6f);
            ship.transform.rotation = Quaternion.Euler(0, 0, 45);
            Attach(root, ship, "ship");

            var spawner = new GameObject("Spawner");
            Attach(root, spawner, "spawner");
            var rock = Quad("Rock", Colour(root, "Rock", new Color(1f, 0.55f, 0.2f)), 0.45f);
            rock.transform.SetParent(spawner.transform, false);
            Attach(root, rock, "rock");
            rock.SetActive(false);

            EditorSceneManager.SaveScene(scene, ScenePath(root));
            Debug.Log("p'lisp Dodge: press Play, steer with the arrow keys, then edit " + root +
                      "/Scripts/ship.plisp while it runs and save.");
        }

        static GameObject Quad(string name, Material m, float size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            go.transform.localScale = Vector3.one * size;
            return go;
        }

        static Material Colour(string root, string name, Color c)
        {
            var path = root + "/Materials/" + name + ".mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m != null) return m;
            Directory.CreateDirectory(root + "/Materials");
            // Sprites/Default is built in under every render pipeline; Unlit/Color is the fallback.
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
            m = new Material(shader) { color = c };
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static void Attach(string root, GameObject go, string script)
        {
            var b = go.AddComponent<PlispBehaviour>();
            var path = root + "/Scripts/" + script + ".plisp";
            b.Script = AssetDatabase.LoadAssetAtPath<PlispScript>(path);
            if (b.Script == null) Debug.LogError("p'lisp Dodge: " + path + " did not import");
        }
    }
}
