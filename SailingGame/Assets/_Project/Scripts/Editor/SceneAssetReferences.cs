using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailingGame.EditorTools
{
    /// <summary>Checks that building one scene object did not invalidate assets already used by another.</summary>
    internal sealed class SceneAssetReferences
    {
        readonly List<Component> components = new List<Component>();
        readonly List<(Component Component, string Context, List<Reference> Fields)> captured =
            new List<(Component, string, List<Reference>)>();
        readonly Dictionary<int, Asset> assets = new Dictionary<int, Asset>();

        readonly struct Asset
        {
            public readonly Object Object;
            public readonly string Guid, Path;
            public readonly long FileId;

            public Asset(Object asset, string guid, long fileId)
            {
                Object = asset;
                Guid = guid;
                FileId = fileId;
                Path = AssetDatabase.GetAssetPath(asset);
            }
        }

        readonly struct Reference
        {
            public readonly string PropertyPath;
            public readonly Asset Asset;

            public Reference(string propertyPath, Asset asset)
            {
                PropertyPath = propertyPath;
                Asset = asset;
            }
        }

        public void Capture(GameObject root)
        {
            components.Clear();
            root.GetComponentsInChildren(true, components);
            var hull = root.GetComponent<Ship.ShipHull>();
            string context = hull != null ? $"{hull.shipClass}/{root.name}" : root.name;
            foreach (var component in components)
            {
                if (component == null) continue;
                using var serialized = new SerializedObject(component);
                using var property = serialized.GetIterator();
                List<Reference> fields = null;
                bool enter = true;
                while (property.Next(enter))
                {
                    enter = GeneratedAssets.CanContainReferences(property);
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var target = property.objectReferenceValue;
                    if (target == null || !EditorUtility.IsPersistent(target)) continue;
                    int id = target.GetInstanceID();
                    if (!assets.TryGetValue(id, out var asset))
                    {
                        if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target, out string guid, out long fileId)) continue;
                        assets.Add(id, asset = new Asset(target, guid, fileId));
                    }
                    fields ??= new List<Reference>();
                    fields.Add(new Reference(property.propertyPath, asset));
                }
                if (fields != null) captured.Add((component, context, fields));
            }
        }

        public void Validate()
        {
            foreach (var (component, context, fields) in captured)
            {
                if (component == null)
                    throw new InvalidOperationException($"[CreateBatch] An object in {context} disappeared while rebuilding other ships.");
                using var serialized = new SerializedObject(component);
                foreach (var field in fields)
                {
                    using var property = serialized.FindProperty(field.PropertyPath);
                    var current = property?.propertyType == SerializedPropertyType.ObjectReference ? property.objectReferenceValue : null;
                    var expected = field.Asset;
                    if (current != null && EditorUtility.IsPersistent(current) && (current == expected.Object ||
                        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(current, out string guid, out long fileId) &&
                        guid == expected.Guid && fileId == expected.FileId))
                        continue;
                    throw new InvalidOperationException($"[CreateBatch] Asset reference lost or replaced at " +
                        $"{context}/{component.name}.{component.GetType().Name}.{field.PropertyPath} ({expected.Path}).");
                }
            }
        }
    }
}
