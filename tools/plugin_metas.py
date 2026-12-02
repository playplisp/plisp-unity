#!/usr/bin/env python3
"""Write the .meta files of the native libraries under Runtime/Plugins. A package installed from a Git URL is
read-only to Unity, so it cannot make these itself, and without them it ignores the libraries. Each library
is set to load in the editor and in a player on its own platform only. GUIDs come from the path."""
import hashlib, os

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Packages", "com.playplisp.plisp", "Runtime")

# file -> (editor OS, editor CPU, the standalone build target that may include it)
LIBS = {
    "Plugins/Windows/x86_64/plisp_capi.dll": ("Windows", "x86_64", "Win64"),
    "Plugins/Linux/x86_64/libplisp_capi.so": ("Linux", "x86_64", "Linux64"),
    "Plugins/macOS/libplisp_capi.dylib": ("OSX", "AnyCPU", "OSXUniversal"),
}
TARGETS = ["Win", "Win64", "Linux64", "OSXUniversal"]


def guid(rel):
    return hashlib.md5(("com.playplisp.plisp/Runtime/" + rel).encode()).hexdigest()


def folder_meta(rel):
    return (f"fileFormatVersion: 2\nguid: {guid(rel)}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {{}}\n"
            "  userData: \n  assetBundleName: \n  assetBundleVariant: \n")


def platform(name, enabled, settings):
    s = "".join(f"        {k}: {v}\n" for k, v in settings.items())
    body = "      settings:\n" + s if s else "      settings: {}\n"
    return f"  - first:\n      {name}\n    second:\n      enabled: {1 if enabled else 0}\n" + body


def lib_meta(rel, os_name, cpu, target):
    entries = [
        platform(": Any", False, {"Exclude Editor": 0, "Exclude Linux64": 0 if target == "Linux64" else 1,
                                  "Exclude OSXUniversal": 0 if target == "OSXUniversal" else 1,
                                  "Exclude Win": 1, "Exclude Win64": 0 if target == "Win64" else 1}),
        platform("Any: ", False, {}),
        platform("Editor: Editor", True, {"CPU": cpu, "DefaultValueInitialized": "true", "OS": os_name}),
    ]
    for t in TARGETS:
        entries.append(platform(f"Standalone: {t}", t == target, {"CPU": (cpu if t == target else "None")}))
    return (f"fileFormatVersion: 2\nguid: {guid(rel)}\nPluginImporter:\n  externalObjects: {{}}\n"
            "  serializedVersion: 2\n  iconMap: {}\n  executionOrder: {}\n  defineConstraints: []\n"
            "  isPreloaded: 0\n  isOverridable: 1\n  isExplicitlyReferenced: 0\n  validateReferences: 1\n"
            "  platformData:\n" + "".join(entries) + "  userData: \n  assetBundleName: \n  assetBundleVariant: \n")


def write(path, text):
    with open(path, "w", newline="\n") as f:
        f.write(text)


def main():
    n = 0
    for rel, (os_name, cpu, target) in LIBS.items():
        full = os.path.join(ROOT, rel)
        if not os.path.exists(full):
            continue
        write(full + ".meta", lib_meta(rel, os_name, cpu, target))
        n += 1
        d = os.path.dirname(rel)
        while d:
            write(os.path.join(ROOT, d) + ".meta", folder_meta(d))
            d = os.path.dirname(d)
    print(f"plugin metas: {n} libraries")


if __name__ == "__main__":
    main()
