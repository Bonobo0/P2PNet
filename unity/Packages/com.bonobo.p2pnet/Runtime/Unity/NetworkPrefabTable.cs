using System;
using System.Collections.Generic;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// 네트워크 프리팹 목록. 에디터가 프로젝트의 NetworkObject 프리팹을 모아 GUID 기반 ID를 굽습니다
    /// (메뉴 P2PNet/Rebake Prefab Tables, 프리팹을 추가/삭제하면 자동 갱신).
    /// 모든 피어가 같은 빌드의 테이블을 쓰므로 ID가 일치합니다.
    /// </summary>
    [CreateAssetMenu(menuName = "P2PNet/Network Prefab Table", fileName = "NetworkPrefabTable", order = 1)]
    public sealed class NetworkPrefabTable : ScriptableObject
    {
        [Serializable]
        public struct Entry
        {
            public NetworkObject Prefab;
            public uint Id;
            public string Guid;
        }

        [Tooltip("에디터가 NetworkObject 프리팹을 자동으로 모읍니다. 끄면 목록을 직접 관리합니다(ID는 계속 GUID로 계산).")]
        public bool AutoCollect = true;

        [SerializeField] private List<Entry> _entries = new List<Entry>();

        public IReadOnlyList<Entry> Entries => _entries;

        /// <summary>에디터 베이커가 목록을 바꿉니다.</summary>
        internal void SetEntries(List<Entry> entries) => _entries = entries ?? new List<Entry>();
    }

    /// <summary>
    /// 프리팹 ID 규칙 (충돌 방지):
    /// - 구운 ID: 최상위 비트(31) = 1.
    /// - 씬 오브젝트: 비트 31 = 0, 비트 30 = 1, 그 아래 14비트 loadId + 16비트 씬 안 순서.
    /// - 런타임 등록 ID: 1..0x3FFFFFFF.
    /// </summary>
    public static class NetworkPrefabId
    {
        public const uint BakedBit = 0x80000000;
        public const uint SceneBit = 0x40000000;
        public const uint MaxRuntimeId = SceneBit - 1;
        public const int MaxSceneObjects = 0x10000;

        /// <summary>씬 로드 loadId에서 계층 순서 index번째 씬 NetworkObject의 ID.</summary>
        public static uint SceneObject(uint loadId, int index)
        {
            if ((uint)index >= MaxSceneObjects) throw new System.ArgumentOutOfRangeException(nameof(index));
            return SceneBit | ((loadId & 0x3FFF) << 16) | (uint)index;
        }

        public static bool IsSceneObject(uint id) => (id & BakedBit) == 0 && (id & SceneBit) != 0;

        public static void DecodeSceneObject(uint id, out uint loadId14, out int index)
        {
            loadId14 = (id >> 16) & 0x3FFF;
            index = (int)(id & 0xFFFF);
        }

        /// <summary>프리팹 에셋 GUID(32자 hex)의 FNV-1a 32비트 해시 | BakedBit.</summary>
        public static uint FromGuid(string guid)
        {
            if (string.IsNullOrEmpty(guid)) throw new ArgumentException("guid is required", nameof(guid));
            uint hash = 2166136261;
            for (int i = 0; i < guid.Length; i++)
            {
                hash ^= char.ToLowerInvariant(guid[i]);
                hash *= 16777619;
            }
            return hash | BakedBit;
        }

        public static bool IsBaked(uint id) => (id & BakedBit) != 0;
    }

    /// <summary>런타임 프리팹 조회 (ID ↔ 프리팹). 테이블 항목과 코드로 등록한 템플릿을 합칩니다.</summary>
    public sealed class NetworkPrefabRegistry
    {
        private readonly Dictionary<uint, NetworkObject> _byId = new Dictionary<uint, NetworkObject>();
        private readonly Dictionary<NetworkObject, uint> _byPrefab = new Dictionary<NetworkObject, uint>();

        public int Count => _byId.Count;

        public void AddTable(NetworkPrefabTable table)
        {
            if (table == null) return;
            foreach (var entry in table.Entries)
            {
                if (entry.Prefab == null || entry.Id == 0) continue;
                if (!TryAdd(entry.Prefab, entry.Id, out string error)) Debug.LogError($"[P2PNet] prefab table {table.name}: {error}", table);
            }
        }

        /// <summary>
        /// 코드로 프리팹(또는 비활성 템플릿 GameObject)을 등록합니다. id는 1..<see cref="NetworkPrefabId.MaxRuntimeId"/>이고
        /// 모든 피어가 같은 id로 등록해야 합니다.
        /// </summary>
        public void Register(NetworkObject prefab, uint id)
        {
            if (prefab == null) throw new ArgumentNullException(nameof(prefab));
            if (id == 0 || id > NetworkPrefabId.MaxRuntimeId)
                throw new ArgumentOutOfRangeException(nameof(id), $"runtime prefab ids must be 1..{NetworkPrefabId.MaxRuntimeId}");
            if (!TryAdd(prefab, id, out string error)) throw new ArgumentException(error, nameof(id));
        }

        public bool Unregister(uint id)
        {
            if (!_byId.TryGetValue(id, out var prefab)) return false;
            _byId.Remove(id);
            if (prefab != null) _byPrefab.Remove(prefab);
            return true;
        }

        public void Clear()
        {
            _byId.Clear();
            _byPrefab.Clear();
        }

        public bool TryGetPrefab(uint id, out NetworkObject prefab) => _byId.TryGetValue(id, out prefab) && prefab != null;

        public bool TryGetId(NetworkObject prefab, out uint id)
        {
            id = 0;
            return prefab != null && _byPrefab.TryGetValue(prefab, out id);
        }

        private bool TryAdd(NetworkObject prefab, uint id, out string error)
        {
            error = null;
            if (_byId.TryGetValue(id, out var existing))
            {
                if (existing == prefab) return true;
                error = $"prefab id {id:X8} is used by both {Name(existing)} and {prefab.name}";
                return false;
            }
            if (_byPrefab.TryGetValue(prefab, out uint existingId))
            {
                error = $"{prefab.name} is already registered as {existingId:X8}";
                return false;
            }
            _byId[id] = prefab;
            _byPrefab[prefab] = id;
            return true;
        }

        private static string Name(NetworkObject prefab) => prefab == null ? "(destroyed)" : prefab.name;
    }
}
