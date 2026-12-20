using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Saves the builders' generated assets (Art/Ships/*/Generated, not in git) with ids that are the same on every
    /// machine, so the committed scenes and materials that reference them don't change when the assets are rebuilt.
    /// A reference is {guid, fileID}: the GUID comes from the path (MD5 of it) and every object is the only one of its
    /// own file, so its fileID is the fixed main-object one (a mesh is always 4300000).
    ///
    /// Unity can't be told which GUID AssetDatabase.CreateAsset should give, so each object is created in a temp folder,
    /// its file copied to the real path next to a .meta written here, and imported from there; then every reference to
    /// the in-memory object in the open scenes is pointed at the imported asset and the temp files are removed.
    /// </summary>
    public static class GeneratedAssets
    {
        const string TempFolder = "Assets/_GeneratedTmp";

        /// <summary>The GUID of a generated asset: 32 hex digits of the MD5 of its project path.</summary>
        public static string GuidFor(string assetPath)
        {
            using var md5 = MD5.Create();
            var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(assetPath.Replace('\\', '/')));
            var sb = new StringBuilder(32);
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Saves one object as the asset at path (see the class). Returns the saved asset.</summary>
        public static T Save<T>(T obj, string path) where T : Object => SaveEach(new[] { obj }, new[] { path })[0];

        /// <summary>
        /// Saves each mesh to its own file in folder, named after the mesh (a repeated name gets _2, _3..: the builders
        /// make meshes in a fixed order, so names stay the same from run to run). Files in the folder that this run
        /// doesn't write are deleted, as are legacy files (the old one-file-for-all-meshes assets).
        /// Scene references to the meshes are pointed at the saved assets; the list is updated in place.
        /// </summary>
        public static void SaveMeshes(List<Mesh> meshes, string folder, params string[] legacyFiles)
        {
            foreach (var f in legacyFiles) AssetDatabase.DeleteAsset(f);
            EnsureFolder(folder);
            var paths = new string[meshes.Count];
            var used = new HashSet<string>();
            for (int i = 0; i < meshes.Count; i++)
            {
                string baseName = SafeFileName(meshes[i].name);
                string name = baseName;
                for (int n = 2; !used.Add(name.ToLowerInvariant()); n++) name = baseName + "_" + n;
                paths[i] = folder + "/" + name + ".asset";
            }
            var keep = new HashSet<string>(paths);
            var pending = new List<Mesh>();
            var destinations = new List<string>();
            var indices = new List<int>();
            for (int i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                // A cached detail already at its destination needs no serialization or import.
                if (AssetDatabase.GetAssetPath(mesh) == paths[i]) continue;
                pending.Add(EditorUtility.IsPersistent(mesh) ? Object.Instantiate(mesh) : mesh);
                destinations.Add(paths[i]);
                indices.Add(i);
            }
            var saved = SaveEach(pending, destinations);
            for (int i = 0; i < saved.Length; i++) meshes[indices[i]] = saved[i];
            foreach (var guid in AssetDatabase.FindAssets("", new[] { folder }))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (p.EndsWith(".asset") && Path.GetDirectoryName(p).Replace('\\', '/') == folder && !keep.Contains(p))
                    AssetDatabase.DeleteAsset(p);
            }
        }

        /// <summary>Saves objs[i] as the asset at paths[i] (see the class). Returns the saved assets, same order.</summary>
        public static T[] SaveEach<T>(IList<T> objs, IList<string> paths) where T : Object
        {
            var result = new T[objs.Count];
            if (objs.Count == 0) return result;
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            AssetDatabase.DeleteAsset(TempFolder);
            AssetDatabase.CreateFolder("Assets", TempFolder.Substring("Assets/".Length));
            var temps = new string[objs.Count];
            try
            {
                // 1. each object into its own temp file (one object per file: main-object fileID). CreateAsset renames
                //    the object after its file, so the temp file has the real file's name (a subfolder per repeat)
                var tempNames = new HashSet<string>();
                for (int i = 0; i < objs.Count; i++)
                {
                    if (EditorUtility.IsPersistent(objs[i]))
                        throw new System.ArgumentException($"{objs[i].name} is already an asset ({AssetDatabase.GetAssetPath(objs[i])})");
                    string file = Path.GetFileName(paths[i]);
                    string dir = TempFolder;
                    for (int n = 1; !tempNames.Add((dir + "/" + file).ToLowerInvariant()); n++)
                    {
                        dir = TempFolder + "/" + n;
                        if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder(TempFolder, n.ToString());
                    }
                    temps[i] = dir + "/" + file;
                    AssetDatabase.CreateAsset(objs[i], temps[i]);
                }
                AssetDatabase.SaveAssets();

                // 2. the files to their real paths, each with a .meta holding the GUID from its path
                var changed = new List<string>();
                for (int i = 0; i < objs.Count; i++)
                {
                    string dst = Path.Combine(projectRoot, paths[i]);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    string src = Path.Combine(projectRoot, temps[i]);
                    string guid = GuidFor(paths[i]);
                    if (AssetDatabase.AssetPathToGUID(paths[i]) == guid && SameBytes(src, dst)) continue;
                    CopyOver(src, dst, paths[i]);
                    WriteMeta(dst + ".meta", guid);
                    changed.Add(paths[i]);
                }
                if (changed.Count > 0)
                {
                    AssetDatabase.StartAssetEditing();
                    try { foreach (var p in changed) AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate); }
                    finally { AssetDatabase.StopAssetEditing(); }
                }

                // 3. the imported assets in place of the in-memory objects
                var map = new Dictionary<int, Object>();
                for (int i = 0; i < objs.Count; i++)
                {
                    string got = AssetDatabase.AssetPathToGUID(paths[i]);
                    if (got != GuidFor(paths[i]))
                        Debug.LogError($"[GeneratedAssets] {paths[i]}: GUID {got}, expected {GuidFor(paths[i])}");
                    result[i] = AssetDatabase.LoadAssetAtPath<T>(paths[i]);
                    if (result[i] == null) throw new IOException($"[GeneratedAssets] {paths[i]} did not import");
                    map[objs[i].GetInstanceID()] = result[i];
                }
                RemapSceneReferences(map);
            }
            finally
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }
            return result;
        }

        static bool SameBytes(string a, string b)
        {
            if (!File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using var left = File.OpenRead(a);
            using var right = File.OpenRead(b);
            var leftBytes = new byte[65536];
            var rightBytes = new byte[leftBytes.Length];
            int count;
            while ((count = left.Read(leftBytes, 0, leftBytes.Length)) > 0)
            {
                int total = 0;
                while (total < count)
                {
                    int read = right.Read(rightBytes, total, count - total);
                    if (read == 0) return false;
                    total += read;
                }
                if (!System.MemoryExtensions.SequenceEqual<byte>(
                    new System.ReadOnlySpan<byte>(leftBytes, 0, count), new System.ReadOnlySpan<byte>(rightBytes, 0, count))) return false;
            }
            return true;
        }

        /// <summary>
        /// File.Copy over an asset Unity may still hold memory-mapped from the scene just closed (Windows refuses:
        /// "a file with a user-mapped section open"): unused assets are let go and the copy tried again, and if Unity
        /// still holds it, the old asset is deleted first (its .meta is written again just after).
        /// </summary>
        static void CopyOver(string src, string dst, string assetPath)
        {
            try { File.Copy(src, dst, true); return; }
            catch (IOException) { }
            EditorUtility.UnloadUnusedAssetsImmediate();
            try { File.Copy(src, dst, true); return; }
            catch (IOException) { }
            Debug.Log($"[GeneratedAssets] {assetPath} was held by Unity: deleted and written again");
            AssetDatabase.DeleteAsset(assetPath);
            File.Copy(src, dst, true);
        }

        static void WriteMeta(string metaPath, string guid)
        {
            // Unity fills in the importer settings on import and keeps the GUID
            if (File.Exists(metaPath) && File.ReadAllText(metaPath).Contains("guid: " + guid)) return;
            File.WriteAllText(metaPath,
                "fileFormatVersion: 2\nguid: " + guid + "\nNativeFormatImporter:\n  externalObjects: {}\n" +
                "  mainObjectFileID: 0\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
        }

        /// <summary>Every reference to a mapped object (by instance id) in the open scenes, to its replacement.</summary>
        static void RemapSceneReferences(Dictionary<int, Object> map)
        {
            var comps = new List<Component>();
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                bool changed = false;
                foreach (var root in scene.GetRootGameObjects())
                {
                    root.GetComponentsInChildren(true, comps);
                    foreach (var c in comps)
                        if (c != null && Remap(new SerializedObject(c), map)) changed = true;
                }
                if (changed) EditorSceneManager.MarkSceneDirty(scene);
            }
        }

        static bool Remap(SerializedObject so, Dictionary<int, Object> map)
        {
            bool changed = false;
            var it = so.GetIterator();
            bool enter = true;
            while (it.Next(enter))
            {
                // don't walk vertex lists and the like: only PPtrs and structs/arrays that can hold them
                enter = CanContainReferences(it);
                if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                int id = it.objectReferenceInstanceIDValue;
                if (id != 0 && map.TryGetValue(id, out var to))
                {
                    it.objectReferenceValue = to;
                    changed = true;
                }
            }
            if (changed) so.ApplyModifiedPropertiesWithoutUndo();
            return changed;
        }

        internal static bool CanContainReferences(SerializedProperty property) =>
            property.propertyType == SerializedPropertyType.Generic &&
            !(property.isArray && IsPlainElement(property.arrayElementType));

        static bool IsPlainElement(string type) => type switch
        {
            "float" or "int" or "bool" or "char" or "double" or "UInt8" or "UInt16" or "UInt32" or "SInt8" or "SInt16"
                or "SInt32" or "SInt64" or "UInt64" or "Vector2f" or "Vector3f" or "Vector4f" or "Quaternionf"
                or "ColorRGBA" or "Matrix4x4f" or "string" => true,
            _ => false,
        };

        static string SafeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) name = "Mesh";
            var sb = new StringBuilder(name.Length);
            foreach (char ch in name)
                sb.Append(System.Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch == '.' ? '_' : ch);
            return sb.ToString();
        }

        public static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
