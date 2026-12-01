using System.IO;
using PLisp;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Builds the demo scene from code the first time the project opens, so the repo holds no
/// hand-written scene file. p'lisp > Rebuild demo scene builds it again.</summary>
[InitializeOnLoad]
static class DemoSetup
{
    const string ScenePath = "Assets/Scenes/Demo.unity";

    static DemoSetup() => EditorApplication.delayCall += Ensure;

    static void Ensure()
    {
        // The game keeps running while you type in another editor.
        PlayerSettings.runInBackground = true;
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (!File.Exists(ScenePath)) Build();
        else if (string.IsNullOrEmpty(EditorSceneManager.GetActiveScene().path)) EditorSceneManager.OpenScene(ScenePath);
    }

    [MenuItem("p'lisp/Rebuild demo scene")]
    static void Build()
    {
        AssetDatabase.Refresh();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var camGo = new GameObject("Main Camera");
        camGo.tag = "MainCamera";
        var cam = camGo.AddComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = 5;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.07f, 0.07f, 0.09f);
        camGo.transform.position = new Vector3(0, 0, -10);

        var ship = Quad("Ship", Colour("Ship", Color.white), 0.6f);
        ship.transform.rotation = Quaternion.Euler(0, 0, 45);
        Attach(ship, "ship");

        var spawner = new GameObject("Spawner");
        Attach(spawner, "spawner");
        var rock = Quad("Rock", Colour("Rock", new Color(1f, 0.55f, 0.2f)), 0.45f);
        rock.transform.SetParent(spawner.transform, false);
        Attach(rock, "rock");
        rock.SetActive(false);

        Directory.CreateDirectory("Assets/Scenes");
        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        Debug.Log("p'lisp demo: scene built. Press Play, move with the arrow keys, then edit Assets/Scripts/ship.plisp and save.");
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

    static Material Colour(string name, Color c)
    {
        var path = "Assets/Materials/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;
        Directory.CreateDirectory("Assets/Materials");
        m = new Material(Shader.Find("Sprites/Default")) { color = c };
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    static void Attach(GameObject go, string script)
    {
        var b = go.AddComponent<PlispBehaviour>();
        b.Script = AssetDatabase.LoadAssetAtPath<PlispScript>("Assets/Scripts/" + script + ".plisp");
        if (b.Script == null) Debug.LogError("p'lisp demo: Assets/Scripts/" + script + ".plisp did not import");
    }
}
