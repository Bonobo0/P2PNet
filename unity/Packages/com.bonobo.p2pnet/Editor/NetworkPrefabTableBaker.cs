using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace P2PNet.Editor
{
    /// <summary>
    /// NetworkPrefabTable에 프로젝트의 NetworkObject 프리팹과 GUID 기반 ID를 굽습니다.
    /// 프리팹이 추가/삭제/이동되면 AutoCollect 테이블을 자동으로 다시 굽습니다.
    /// </summary>
    internal sealed class NetworkPrefabTableBaker : AssetPostprocessor
    {
        private const string DefaultFolder = "Assets/P2PNet";
        private static bool _scheduled;

        internal readonly struct PrefabInfo
        {
            public readonly NetworkObject Prefab;
            public readonly string Guid;
            public readonly string Path;

            public PrefabInfo(NetworkObject prefab, string guid, string path)
            {
                Prefab = prefab;
                Guid = guid;
                Path = path;
            }
        }

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (!TouchesPrefab(imported) && !TouchesPrefab(deleted) && !TouchesPrefab(moved)) return;
            if (_scheduled) return;
            _scheduled = true;
            // 임포트 도중에는 에셋을 저장하지 않고, 임포트가 끝난 뒤 한 번만 굽습니다.
            EditorApplication.delayCall += () =>
            {
                _scheduled = false;
                BakeAll(log: false);
            };
        }

        private static bool TouchesPrefab(string[] paths)
        {
            foreach (var path in paths)
                if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        [MenuItem("P2PNet/Rebake Prefab Tables", priority = 100)]
        private static void BakeAllMenu() => BakeAll(log: true);

        [MenuItem("P2PNet/Create Config Assets", priority = 0)]
        private static void CreateConfigAssets()
        {
            string resources = DefaultFolder + "/Resources";
            if (!AssetDatabase.IsValidFolder(DefaultFolder)) AssetDatabase.CreateFolder("Assets", "P2PNet");
            if (!AssetDatabase.IsValidFolder(resources)) AssetDatabase.CreateFolder(DefaultFolder, "Resources");

            string tablePath = DefaultFolder + "/NetworkPrefabTable.asset";
            var table = AssetDatabase.LoadAssetAtPath<NetworkPrefabTable>(tablePath);
            if (table == null)
            {
                table = ScriptableObject.CreateInstance<NetworkPrefabTable>();
                AssetDatabase.CreateAsset(table, tablePath);
            }

            string configPath = resources + "/" + NetworkConfig.ResourcesPath + ".asset";
            var config = AssetDatabase.LoadAssetAtPath<NetworkConfig>(configPath);
            if (config == null)
            {
                config = ScriptableObject.CreateInstance<NetworkConfig>();
                AssetDatabase.CreateAsset(config, configPath);
            }
            if (config.PrefabTable == null)
            {
                config.PrefabTable = table;
                EditorUtility.SetDirty(config);
            }
            AssetDatabase.SaveAssets();
            Bake(table, CollectPrefabs());
            Selection.activeObject = config;
            Debug.Log($"[P2PNet] config: {configPath} (loaded automatically from Resources), prefab table: {tablePath}");
        }

        /// <summary>모든 NetworkPrefabTable을 굽고 바뀐 테이블 수를 돌려줍니다.</summary>
        public static int BakeAll(bool log)
        {
            var tables = new List<NetworkPrefabTable>();
            foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(NetworkPrefabTable)))
            {
                var table = AssetDatabase.LoadAssetAtPath<NetworkPrefabTable>(AssetDatabase.GUIDToAssetPath(guid));
                if (table != null) tables.Add(table);
            }
            if (tables.Count == 0)
            {
                if (log) Debug.LogWarning("[P2PNet] no NetworkPrefabTable asset found. Use P2PNet/Create Config Assets.");
                return 0;
            }

            var prefabs = CollectPrefabs();
            int changed = 0;
            foreach (var table in tables)
                if (Bake(table, prefabs)) changed++;
            if (log) Debug.Log($"[P2PNet] baked {tables.Count} prefab table(s), {prefabs.Count} network prefab(s), {changed} changed");
            return changed;
        }

        /// <summary>테이블 하나를 굽습니다. AutoCollect가 꺼져 있으면 기존 목록의 ID/GUID만 갱신합니다.</summary>
        public static bool Bake(NetworkPrefabTable table, List<PrefabInfo> prefabs)
        {
            List<PrefabInfo> source;
            if (table.AutoCollect)
            {
                source = prefabs;
            }
            else
            {
                source = new List<PrefabInfo>();
                foreach (var entry in table.Entries)
                {
                    if (entry.Prefab == null) continue;
                    string path = AssetDatabase.GetAssetPath(entry.Prefab);
                    string guid = AssetDatabase.AssetPathToGUID(path);
                    if (!string.IsNullOrEmpty(guid)) source.Add(new PrefabInfo(entry.Prefab, guid, path));
                }
            }

            var entries = BuildEntries(source, out var errors);
            foreach (var error in errors) Debug.LogError("[P2PNet] " + error, table);
            if (SameEntries(table.Entries, entries)) return false;
            table.SetEntries(entries);
            EditorUtility.SetDirty(table);
            AssetDatabase.SaveAssetIfDirty(table);
            return true;
        }

        /// <summary>GUID로 ID를 계산합니다. ID가 겹치면 뒤의 프리팹을 빼고 오류를 알립니다.</summary>
        internal static List<NetworkPrefabTable.Entry> BuildEntries(List<PrefabInfo> prefabs, out List<string> errors)
        {
            errors = new List<string>();
            var entries = new List<NetworkPrefabTable.Entry>(prefabs.Count);
            var used = new Dictionary<uint, PrefabInfo>();
            foreach (var info in prefabs)
            {
                uint id = NetworkPrefabId.FromGuid(info.Guid);
                if (used.TryGetValue(id, out var other))
                {
                    if (other.Guid == info.Guid) continue;
                    errors.Add($"prefab id collision 0x{id:X8}: {other.Path} and {info.Path}. Duplicate one of them to get a new GUID.");
                    continue;
                }
                used[id] = info;
                entries.Add(new NetworkPrefabTable.Entry { Prefab = info.Prefab, Id = id, Guid = info.Guid });
            }
            return entries;
        }

        internal static List<PrefabInfo> CollectPrefabs()
        {
            var result = new List<PrefabInfo>();
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;
                var obj = go.GetComponent<NetworkObject>();
                if (obj != null) result.Add(new PrefabInfo(obj, guid, path));
            }
            result.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            return result;
        }

        private static bool SameEntries(IReadOnlyList<NetworkPrefabTable.Entry> current, List<NetworkPrefabTable.Entry> next)
        {
            if (current.Count != next.Count) return false;
            for (int i = 0; i < next.Count; i++)
                if (current[i].Prefab != next[i].Prefab || current[i].Id != next[i].Id || current[i].Guid != next[i].Guid) return false;
            return true;
        }
    }
}
