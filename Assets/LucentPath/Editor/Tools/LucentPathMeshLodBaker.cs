using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace LucentPath.Editor
{
    internal static class LucentPathMeshLodBaker
    {
        private const string _menu = "Lucent Path/Mesh LOD/Generate Missing Levels for Selection";

        [MenuItem(_menu, true)]
        private static bool ValidateSelection() => !EditorApplication.isPlayingOrWillChangePlaymode && Selection.assetGUIDs.Length > 0;

        [MenuItem(_menu)]
        private static void GenerateSelection()
        {
            var paths = new HashSet<string>();
            foreach (var guid in Selection.assetGUIDs)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetDatabase.IsValidFolder(path))
                {
                    foreach (var asset in AssetDatabase.FindAssets("t:Mesh t:Model", new[] { path }))
                        paths.Add(AssetDatabase.GUIDToAssetPath(asset));
                }
                else
                    paths.Add(path);
            }

            var generated = 0;
            var index = 0;
            try
            {
                foreach (var path in paths)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Mesh LOD", path, (float)index++ / paths.Count))
                        break;
                    if (Generate(path))
                        generated++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            Debug.Log($"LucentPath generated Mesh LODs for {generated} assets.");
        }

        internal static bool Generate(string path)
        {
            if (!path.StartsWith("Assets/", System.StringComparison.Ordinal) || !AssetDatabase.IsOpenForEdit(path))
                return false;

            if (AssetImporter.GetAtPath(path) is ModelImporter importer)
            {
                if (importer.generateMeshLods)
                    return false;
                importer.generateMeshLods = true;
                importer.SaveAndReimport();
                return true;
            }

            if (Path.GetExtension(path) != ".asset" || AssetDatabase.LoadMainAssetAtPath(path) is not Mesh mesh ||
                mesh.lodCount > 1 || !mesh.isReadable || mesh.subMeshCount == 0 || mesh.blendShapeCount != 0)
                return false;

            for (var i = 0; i < mesh.subMeshCount; ++i)
            {
                if (mesh.GetTopology(i) != MeshTopology.Triangles)
                    return false;
            }

            var copy = Object.Instantiate(mesh);
            try
            {
                copy.name = mesh.name;
                MeshLodUtility.GenerateMeshLods(copy, -1);
                if (copy.lodCount <= 1 || !copy.lodSelectionCurve.IsValid() || copy.subMeshCount != mesh.subMeshCount)
                    return false;

                for (var i = 0; i < mesh.subMeshCount; ++i)
                {
                    if (copy.GetLod(i, 0).indexCount != mesh.GetIndexCount(i))
                        throw new InvalidDataException($"Mesh LOD generation changed the base index count of {path}.");
                }

                EditorUtility.CopySerialized(copy, mesh);
                EditorUtility.SetDirty(mesh);
                AssetDatabase.SaveAssetIfDirty(mesh);
                return true;
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }
    }
}
