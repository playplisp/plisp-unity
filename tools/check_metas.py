#!/usr/bin/env python3
"""Unity needs a .meta file beside every file and folder of a package installed by Git URL (an immutable
package). Write missing ones with GUIDs made from the path, so they never change; --check fails instead."""
import hashlib, os, sys

ROOT = os.path.join(os.path.dirname(__file__), "..", "Packages", "com.playplisp.plisp")
SKIP_DIRS = {"Plugins", "Samples~"}  # Plugins: tools/plugin_metas.py; Samples~: Unity never imports it in place


def guid(rel):
    return hashlib.md5(("com.playplisp.plisp/" + rel).encode()).hexdigest()


def meta_text(rel, is_dir):
    if is_dir:
        return f"fileFormatVersion: 2\nguid: {guid(rel)}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
    if rel.endswith(".cs"):
        return f"fileFormatVersion: 2\nguid: {guid(rel)}\nMonoImporter:\n  externalObjects: {{}}\n  serializedVersion: 2\n  defaultReferences: []\n  executionOrder: 0\n  icon: {{instanceID: 0}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
    if rel.endswith(".asmdef"):
        return f"fileFormatVersion: 2\nguid: {guid(rel)}\nAssemblyDefinitionImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
    if rel.endswith(".txt") or rel.endswith(".md") or rel.endswith(".json"):
        return f"fileFormatVersion: 2\nguid: {guid(rel)}\nTextScriptImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
    return f"fileFormatVersion: 2\nguid: {guid(rel)}\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"


def main():
    check = "--check" in sys.argv or os.environ.get("CI")
    missing = []
    for d, dirs, files in os.walk(ROOT):
        dirs[:] = [x for x in dirs if x not in SKIP_DIRS and not x.startswith(".")]
        for name in dirs + files:
            if name.endswith(".meta") or name.startswith("."):
                continue
            full = os.path.join(d, name)
            rel = os.path.relpath(full, ROOT).replace(os.sep, "/")
            meta = full + ".meta"
            if not os.path.exists(meta):
                missing.append(rel)
                if not check:
                    with open(meta, "w") as f:
                        f.write(meta_text(rel, os.path.isdir(full)))
    if missing and check:
        print("missing .meta files:\n  " + "\n  ".join(missing) + "\nrun: python3 tools/check_metas.py")
        sys.exit(1)
    print(f"metas: {'wrote ' + str(len(missing)) if missing else 'all present'}")


if __name__ == "__main__":
    main()
