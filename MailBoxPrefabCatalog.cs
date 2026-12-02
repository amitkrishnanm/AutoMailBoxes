using System;
using System.Collections.Generic;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoMailBoxes
{
    /// <summary>
    /// Discovers standalone MailBox prefabs and computes placement geometry parameters.
    /// </summary>
    public static class MailBoxPrefabCatalog
    {
        public struct DiscoveredPrefab
        {
            public Entity Entity;
            public string Name;
            public string Title;
            public string Icon;
            public float Range;
            public float Capacity;
            public int MailCapacity;
            public float SnapRadius;
            public bool IsNorthAmerican;
            public bool IsEuropean;
        }

        public static List<DiscoveredPrefab> DiscoverStandalonePrefabs(
            EntityManager em,
            PrefabSystem prefabSystem,
            out Entity defaultPrefab)
        {
            defaultPrefab = Entity.Null;
            var results = new List<DiscoveredPrefab>();

            var query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<MailBoxData>(),
                    ComponentType.ReadOnly<ObjectData>(),
                    ComponentType.ReadOnly<ObjectGeometryData>(),
                    ComponentType.ReadOnly<PlaceableObjectData>(),
                    ComponentType.ReadOnly<SubMesh>(),
                    ComponentType.ReadOnly<PrefabData>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<BuildingData>(),
                    ComponentType.ReadOnly<OutsideConnectionData>(),
                    ComponentType.ReadOnly<PlaceholderObjectData>()
                }
            });

            if (query.IsEmptyIgnoreFilter)
            {
                UpdateSettingsCatalog(results);
                return results;
            }

            var markerTypeIndex = TypeManager.GetTypeIndex<Game.Objects.Marker>();
            var placeholderTypeIndex = TypeManager.GetTypeIndex<Game.Objects.Placeholder>();

            var entities = query.ToEntityArray(Allocator.Temp);
            var mailBoxDataArr = query.ToComponentDataArray<MailBoxData>(Allocator.Temp);

            for (int i = 0; i < entities.Length; i++)
            {
                Entity prefab = entities[i];
                var objectData = em.GetComponentData<ObjectData>(prefab);
                if (!objectData.m_Archetype.Valid)
                    continue;

                if (ArchetypeContainsType(objectData.m_Archetype, markerTypeIndex) ||
                    ArchetypeContainsType(objectData.m_Archetype, placeholderTypeIndex))
                {
                    continue;
                }

                if (!em.HasBuffer<SubMesh>(prefab) || em.GetBuffer<SubMesh>(prefab, true).Length == 0)
                    continue;

                var flags = em.GetComponentData<PlaceableObjectData>(prefab).m_Flags;
                bool isRoadside = (flags & (Game.Objects.PlacementFlags.RoadSide | Game.Objects.PlacementFlags.RoadEdge)) != 0;
                if (!isRoadside)
                    continue;

                string pName = GetPrefabName(prefabSystem, prefab);
                if (string.IsNullOrEmpty(pName) || IsExcludedPrefabName(pName))
                    continue;

                float range = 400f;
                float capacity = 1000f;
                if (em.HasComponent<CoverageData>(prefab))
                {
                    var cov = em.GetComponentData<CoverageData>(prefab);
                    if (cov.m_Range > 1f) range = cov.m_Range;
                    if (cov.m_Capacity > 1f) capacity = cov.m_Capacity;
                }

                float snapRadius = ComputeSnapRadius(em, prefab);
                string icon = GetPrefabIcon(prefabSystem, prefab);
                string title = FormatDisplayTitle(pName);

                results.Add(new DiscoveredPrefab
                {
                    Entity = prefab,
                    Name = pName,
                    Title = title,
                    Icon = icon,
                    Range = range,
                    Capacity = capacity,
                    MailCapacity = mailBoxDataArr[i].m_MailCapacity,
                    SnapRadius = snapRadius,
                    IsNorthAmerican = pName.IndexOf("NA", StringComparison.OrdinalIgnoreCase) >= 0,
                    IsEuropean = pName.IndexOf("EU", StringComparison.OrdinalIgnoreCase) >= 0
                });
            }

            entities.Dispose();
            mailBoxDataArr.Dispose();

            results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            if (results.Count > 0)
                defaultPrefab = results[0].Entity;

            UpdateSettingsCatalog(results);
            return results;
        }

        public static Entity ResolvePrefabForRoad(
            EntityManager em,
            PrefabSystem prefabSystem,
            List<DiscoveredPrefab> catalog,
            string selectedName,
            Entity roadEntity)
        {
            if (catalog == null || catalog.Count == 0)
                return Entity.Null;

            if (!string.IsNullOrEmpty(selectedName))
            {
                for (int i = 0; i < catalog.Count; i++)
                {
                    if (string.Equals(catalog[i].Name, selectedName, StringComparison.OrdinalIgnoreCase))
                        return catalog[i].Entity;
                }
            }

            // Match road theme/name prefix when in Auto mode
            if (roadEntity != Entity.Null && em.HasComponent<PrefabRef>(roadEntity))
            {
                Entity roadPrefab = em.GetComponentData<PrefabRef>(roadEntity).m_Prefab;
                string roadName = GetPrefabName(prefabSystem, roadPrefab);
                bool preferNA = roadName.StartsWith("NA", StringComparison.OrdinalIgnoreCase);
                bool preferEU = roadName.StartsWith("EU", StringComparison.OrdinalIgnoreCase);

                if (preferNA || preferEU)
                {
                    for (int i = 0; i < catalog.Count; i++)
                    {
                        if ((preferNA && catalog[i].IsNorthAmerican) || (preferEU && catalog[i].IsEuropean))
                            return catalog[i].Entity;
                    }
                }
            }

            return catalog[0].Entity;
        }

        public static float ComputeSnapRadius(EntityManager em, Entity prefab)
        {
            if (prefab == Entity.Null || !em.HasComponent<ObjectGeometryData>(prefab))
                return 0.45f;

            var geom = em.GetComponentData<ObjectGeometryData>(prefab);
            float radius;
            if ((geom.m_Flags & Game.Objects.GeometryFlags.Standing) != 0)
            {
                radius = geom.m_LegSize.z * 0.5f + geom.m_LegOffset.y;
                radius = math.max(radius, geom.m_Size.z * 0.35f);
            }
            else
            {
                radius = geom.m_Size.z * 0.5f;
            }

            return math.clamp(radius, 0.25f, 1.5f);
        }

        public static string GetPrefabName(PrefabSystem prefabSystem, Entity prefab)
        {
            if (prefabSystem == null || prefab == Entity.Null)
                return string.Empty;

            if (prefabSystem.TryGetPrefab<PrefabBase>(prefab, out var pBase) && pBase != null)
                return pBase.name ?? string.Empty;

            return prefabSystem.GetPrefabName(prefab) ?? string.Empty;
        }

        private static string GetPrefabIcon(PrefabSystem prefabSystem, Entity prefab)
        {
            if (prefabSystem != null && prefab != Entity.Null &&
                prefabSystem.TryGetPrefab<PrefabBase>(prefab, out var pBase) && pBase != null &&
                pBase.TryGet<UIObject>(out var uiObj) && uiObj != null &&
                !string.IsNullOrEmpty(uiObj.m_Icon))
            {
                return uiObj.m_Icon;
            }

            return "Media/Game/Icons/PostService.svg";
        }

        private static bool IsExcludedPrefabName(string name)
        {
            return name.IndexOf("Placeholder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Outside", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Integrated", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Terminal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("PostOffice", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string FormatDisplayTitle(string name)
        {
            return name.Replace("_", " ").Trim();
        }

        private static void UpdateSettingsCatalog(List<DiscoveredPrefab> items)
        {
            bool changed = items.Count != Setting.DiscoveredPrefabs.Count;
            if (!changed)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (!string.Equals(items[i].Name, Setting.DiscoveredPrefabs[i].Name, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(items[i].Icon, Setting.DiscoveredPrefabs[i].Icon, StringComparison.Ordinal))
                    {
                        changed = true;
                        break;
                    }
                }
            }

            if (!changed)
                return;

            Setting.DiscoveredPrefabs.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                Setting.DiscoveredPrefabs.Add(new Setting.MailboxPrefabOption
                {
                    Name = items[i].Name,
                    Title = items[i].Title,
                    Icon = items[i].Icon,
                    Range = items[i].Range,
                    Capacity = items[i].Capacity,
                    MailCapacity = items[i].MailCapacity
                });
            }
            Setting.DiscoveredPrefabVersion++;

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                Mod.log.Info($"[MailBoxPrefabCatalog] Discovered '{item.Name}' (range={item.Range:F0}m, cap={item.Capacity:F0}, mailCap={item.MailCapacity}).");
            }
        }

        private static bool ArchetypeContainsType(EntityArchetype archetype, TypeIndex targetType)
        {
            using var types = archetype.GetComponentTypes(Allocator.Temp);
            for (int i = 0; i < types.Length; i++)
            {
                if (types[i].TypeIndex == targetType)
                    return true;
            }
            return false;
        }
    }
}
