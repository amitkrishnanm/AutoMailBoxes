using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Routes;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoMailBoxes
{
    /// <summary>
    /// Scans road Post Service coverage, plans minimal Set-Cover mailbox locations on uncovered streets,
    /// places vanilla roadside MailBox entities, and optionally monitors newly built areas automatically.
    /// </summary>
    public partial class AutoMailBoxSystem : GameSystemBase
    {
        public struct PlannedSpot
        {
            public Entity RoadEntity;
            public Entity PrefabEntity;
            public float RoadT;
            public float3 Position;
            public quaternion Rotation;
            public float EstimatedRadius;
            public int CoveredUncoveredCount;
            public int DemandScore;
        }

        public struct ScanReport
        {
            public int EligibleRoadCount;
            public int CoveredRoadCount;
            public int UncoveredRoadCount;
            public int BuildingDemandRoadsCount;
            public int ExistingMailboxCount;
            public int CoveragePercent;
            public int DistrictId;
            public string DistrictName;
            public string StatusText;
            public List<PlannedSpot> PlannedSpots;
        }

        private struct PendingPlacement
        {
            public Entity Entity;
            public Entity RoadEntity;
            public float3 Position;
            public uint PlacedFrame;
        }

        private struct RoadEdgeNode
        {
            public Entity Edge;
            public Entity StartNode;
            public Entity EndNode;
            public float Length;
            public float3 MidPos;
            public int BuildingCount;
            public float LiveCoverageAvg;
            public float LiveCoverageMin;
            public bool InScopeDistrict;
            public bool EligibleForPlacement;
            public bool NeedsCoverage;
            public bool CoveredByLiveOrRecent;
            public bool MarkedCoveredInPlan;
        }

        private const uint COVERAGE_REFRESH_WAIT_FRAMES = 300u;

        private static volatile bool s_ImmediatePlaceRequested;

        private SimulationSystem m_SimulationSystem;
        private PrefabSystem m_PrefabSystem;

        private EntityQuery m_RoadEdgeQuery;
        private EntityQuery m_MailProducerQuery;
        private EntityQuery m_MailBoxQuery;
        private EntityQuery m_DistrictQuery;

        private readonly List<PendingPlacement> m_PendingPlacements = new List<PendingPlacement>();
        private List<MailBoxPrefabCatalog.DiscoveredPrefab> m_Catalog = new List<MailBoxPrefabCatalog.DiscoveredPrefab>();
        private Entity m_DefaultPrefab = Entity.Null;

        private double m_ElapsedPlaySeconds;
        private DateTime m_LastWallUtc = DateTime.UtcNow;
        private int m_ActiveDistrictId;
        private ScanReport m_LastReport;

        private bool m_PlaceRequested;
        private int m_RequestedPlaceDistrictId;
        private bool m_PruneRequested;
        private int m_RequestedPruneDistrictId;
        private bool m_ClearRequested;
        private int m_RequestedClearDistrictId;

        public ScanReport LastReport => m_LastReport;
        public int ActiveDistrictId
        {
            get => m_ActiveDistrictId;
            set => m_ActiveDistrictId = value;
        }

        public bool IsSimulationPaused => m_SimulationSystem == null || m_SimulationSystem.selectedSpeed <= 0f;

        public int RemainingCheckSeconds
        {
            get
            {
                var s = Mod.setting;
                if (s == null || !s.AutoPlaceEnabled)
                    return 0;
                int totalSec = math.clamp(s.AutoCheckIntervalMinutes, 5, 120) * 60;
                return math.max(0, totalSec - (int)Math.Floor(m_ElapsedPlaySeconds));
            }
        }

        public static void RequestImmediatePlaceFromOptions()
        {
            s_ImmediatePlaceRequested = true;
        }

        public void RequestPlaceMailBoxes(int districtId)
        {
            m_RequestedPlaceDistrictId = districtId;
            m_PlaceRequested = true;
        }

        public void RequestPruneRedundantMailBoxes(int districtId)
        {
            m_RequestedPruneDistrictId = districtId;
            m_PruneRequested = true;
        }

        public void RequestClearRoadsideMailBoxes(int districtId)
        {
            m_RequestedClearDistrictId = districtId;
            m_ClearRequested = true;
        }

        public event Action OnReportUpdated;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();

            m_RoadEdgeQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Edge>(),
                    ComponentType.ReadOnly<Road>(),
                    ComponentType.ReadOnly<Curve>(),
                    ComponentType.ReadOnly<Composition>(),
                    ComponentType.ReadOnly<EdgeGeometry>(),
                    ComponentType.ReadOnly<Game.Net.ServiceCoverage>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            m_MailProducerQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Building>(),
                    ComponentType.ReadOnly<MailProducer>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Destroyed>()
                }
            });

            m_MailBoxQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Routes.MailBox>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Destroyed>()
                }
            });

            m_DistrictQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<District>(),
                    ComponentType.ReadOnly<Area>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            m_LastReport = CreateEmptyReport();
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            m_PendingPlacements.Clear();
            m_ActiveDistrictId = 0;
            m_ElapsedPlaySeconds = 0d;
            m_LastWallUtc = DateTime.UtcNow;
            s_ImmediatePlaceRequested = false;
            m_PlaceRequested = false;
            m_PruneRequested = false;
            m_ClearRequested = false;
            RefreshPrefabCatalog();
            ScanPreview(m_ActiveDistrictId);
        }

        protected override void OnUpdate()
        {
            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
            {
                s_ImmediatePlaceRequested = false;
                m_PlaceRequested = false;
                m_PruneRequested = false;
                m_ClearRequested = false;
                return;
            }

            if (m_ClearRequested)
            {
                m_ClearRequested = false;
                ClearRoadsideMailBoxes(m_RequestedClearDistrictId);
            }

            if (m_PruneRequested)
            {
                m_PruneRequested = false;
                PruneRedundantMailBoxes(m_RequestedPruneDistrictId);
            }

            if (m_PlaceRequested)
            {
                m_PlaceRequested = false;
                PlaceMissingMailBoxes(m_RequestedPlaceDistrictId, isAutomatic: false);
            }

            TickRealTimeScheduler();
        }

        /// <summary>
        /// Advances the real-time interval timer once per Modification1 frame when actively playing (unpaused),
        /// running automatic mailbox placement every <see cref="Setting.AutoCheckIntervalMinutes"/> (default 30 mins),
        /// or immediately if requested from Options UI.
        /// </summary>
        private void TickRealTimeScheduler()
        {
            DateTime now = DateTime.UtcNow;
            double delta = (now - m_LastWallUtc).TotalSeconds;
            m_LastWallUtc = now;

            if (delta < 0d || delta > 5d)
                delta = 0d;

            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
            {
                s_ImmediatePlaceRequested = false;
                return;
            }

            if (s_ImmediatePlaceRequested)
            {
                s_ImmediatePlaceRequested = false;
                PlaceMissingMailBoxes(m_ActiveDistrictId, isAutomatic: false);
                return;
            }

            var s = Mod.setting;
            if (s == null || !s.AutoPlaceEnabled)
                return;

            if (m_SimulationSystem == null)
                m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();

            if (IsSimulationPaused || m_RoadEdgeQuery.IsEmptyIgnoreFilter)
                return;

            m_ElapsedPlaySeconds += delta;
            double targetSeconds = math.clamp(s.AutoCheckIntervalMinutes, 5, 120) * 60d;
            if (m_ElapsedPlaySeconds >= targetSeconds)
            {
                m_ElapsedPlaySeconds = 0d;
                PlaceMissingMailBoxes(districtId: 0, isAutomatic: true);
            }
        }

        public void RefreshPrefabCatalog()
        {
            if (m_PrefabSystem == null)
                m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();

            m_Catalog = MailBoxPrefabCatalog.DiscoverStandalonePrefabs(EntityManager, m_PrefabSystem, out m_DefaultPrefab);
        }

        public Entity FindDistrictEntity(int districtId)
        {
            if (districtId <= 0 || m_DistrictQuery.IsEmptyIgnoreFilter)
                return Entity.Null;

            using var entities = m_DistrictQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                if (entities[i].Index == districtId)
                    return entities[i];
            }
            return Entity.Null;
        }

        public string GetDistrictDisplayName(Entity districtEntity)
        {
            if (districtEntity == Entity.Null)
                return ModLocalization.Translate("AutoMailBoxes.District.AllCity", "All City");

            var nameSystem = World.GetOrCreateSystemManaged<Game.UI.NameSystem>();
            string name = nameSystem?.GetRenderedLabelName(districtEntity);
            return string.IsNullOrWhiteSpace(name) ? $"District {districtEntity.Index}" : name;
        }

        public ScanReport ScanPreview(int districtId)
        {
            m_ActiveDistrictId = districtId;
            if (m_Catalog.Count == 0)
                RefreshPrefabCatalog();

            var report = BuildScanAndPlan(districtId, out _, out _);
            report.StatusText = report.PlannedSpots.Count > 0
                ? ModLocalization.Status("Ready", "Ready ({0} uncovered segments found)", report.UncoveredRoadCount)
                : ModLocalization.Status("NoneNeeded", "No uncovered roads need mailboxes in {0}", report.DistrictName);

            m_LastReport = report;
            OnReportUpdated?.Invoke();
            return report;
        }

        public int PlaceMissingMailBoxes(int districtId, bool isAutomatic = false)
        {
            if (m_Catalog.Count == 0)
                RefreshPrefabCatalog();

            if (m_Catalog.Count == 0)
            {
                if (!isAutomatic)
                {
                    m_LastReport.StatusText = ModLocalization.Status("NoPrefabs", "No mailbox prefabs available in current game");
                    OnReportUpdated?.Invoke();
                }
                return 0;
            }

            if (districtId > 0 && FindDistrictEntity(districtId) == Entity.Null)
            {
                m_LastReport.StatusText = ModLocalization.Status("DistrictMissing", "Selected district no longer exists");
                OnReportUpdated?.Invoke();
                return 0;
            }

            var report = BuildScanAndPlan(districtId, out _, out _);
            if (report.PlannedSpots.Count == 0)
            {
                m_ElapsedPlaySeconds = 0d;
                if (!isAutomatic)
                {
                    report.StatusText = ModLocalization.Status("NoneNeeded", "No uncovered roads need mailboxes in {0}", report.DistrictName);
                    m_LastReport = report;
                    OnReportUpdated?.Invoke();
                }
                else
                {
                    m_LastReport = report;
                    OnReportUpdated?.Invoke();
                }
                return 0;
            }

            uint frame = m_SimulationSystem != null ? m_SimulationSystem.frameIndex : 0u;
            int placedCount = 0;

            for (int i = 0; i < report.PlannedSpots.Count; i++)
            {
                var spot = report.PlannedSpots[i];
                Entity created = MailPlacementGeometry.TryCreateMailBoxEntity(
                    EntityManager,
                    spot.RoadEntity,
                    spot.RoadT,
                    spot.Position,
                    spot.Rotation,
                    spot.PrefabEntity);

                if (created != Entity.Null)
                {
                    placedCount++;
                    m_PendingPlacements.Add(new PendingPlacement
                    {
                        Entity = created,
                        RoadEntity = spot.RoadEntity,
                        Position = spot.Position,
                        PlacedFrame = frame
                    });
                }
            }

            m_ElapsedPlaySeconds = 0d;
            if (placedCount > 0)
            {
                string samplePrefab = MailBoxPrefabCatalog.GetPrefabName(m_PrefabSystem, report.PlannedSpots[0].PrefabEntity);
                Mod.log.Info($"[PlaceMissingMailBoxes] Placed {placedCount} mailbox(es) in {report.DistrictName} (auto={isAutomatic}, samplePrefab='{samplePrefab}').");
            }

            // Rescan immediately with PendingPlacements registered so UI reflects remaining uncovered gaps (if any) cleanly
            var postReport = BuildScanAndPlan(districtId, out _, out _);
            postReport.StatusText = placedCount > 0
                ? ModLocalization.Status("Placed", "Placed {0} mailbox(es) in {1}", placedCount, report.DistrictName)
                : ModLocalization.Status("NoneNeeded", "No uncovered roads need mailboxes in {0}", report.DistrictName);

            m_LastReport = postReport;
            OnReportUpdated?.Invoke();
            return placedCount;
        }

        public int PruneRedundantMailBoxes(int districtId)
        {
            Entity districtEntity = FindDistrictEntity(districtId);
            string districtName = GetDistrictDisplayName(districtEntity);

            if (districtId > 0 && districtEntity == Entity.Null)
            {
                m_LastReport.StatusText = ModLocalization.Status("DistrictMissing", "Selected district no longer exists");
                OnReportUpdated?.Invoke();
                return 0;
            }

            var s = Mod.setting;
            float pruneRadius = math.max(50f, (s?.MinMailboxSpacing ?? 300) * 0.65f);
            float pruneRadiusSq = pruneRadius * pruneRadius;
            bool onlyOccupied = s?.OnlyRoadsWithBuildings ?? false;

            var demandMap = BuildRoadDemandMap();
            var standalone = new List<(Entity entity, Entity road, float3 pos, int roadDemand)>();
            var anchorPositions = new List<float3>(); // Building-owned mailboxes always act as protected anchors

            using (var entities = m_MailBoxQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity e = entities[i];
                    float3 pos = EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position;

                    if (EntityManager.HasComponent<Owner>(e))
                    {
                        anchorPositions.Add(pos);
                        continue;
                    }

                    Entity road = EntityManager.HasComponent<Attached>(e)
                        ? EntityManager.GetComponentData<Attached>(e).m_Parent
                        : Entity.Null;

                    if (districtEntity != Entity.Null && !IsEntityInDistrict(e, road, pos, districtEntity))
                        continue;

                    int demand = road != Entity.Null && demandMap.TryGetValue(road, out int d) ? d : 0;
                    standalone.Add((e, road, pos, demand));
                }
            }

            // Sort descending by road demand so empty/weak ones get pruned before high-demand anchors
            standalone.Sort((a, b) => b.roadDemand.CompareTo(a.roadDemand));

            var keptPositions = new List<float3>(anchorPositions);
            var toDelete = new List<(Entity entity, Entity road)>();

            for (int i = 0; i < standalone.Count; i++)
            {
                var item = standalone[i];
                bool removeEmpty = onlyOccupied && item.roadDemand == 0 && item.road != Entity.Null;
                bool tooClose = false;
                for (int k = 0; k < keptPositions.Count; k++)
                {
                    if (math.distancesq(item.pos.xz, keptPositions[k].xz) < pruneRadiusSq)
                    {
                        tooClose = true;
                        break;
                    }
                }

                if (removeEmpty || tooClose)
                    toDelete.Add((item.entity, item.road));
                else
                    keptPositions.Add(item.pos);
            }

            int removed = DeleteMailBoxEntities(toDelete);
            var postReport = BuildScanAndPlan(districtId, out _, out _);
            postReport.StatusText = ModLocalization.Status("RemovedRedundant", "Removed {0} redundant mailbox(es) in {1}", removed, districtName);
            m_LastReport = postReport;
            OnReportUpdated?.Invoke();
            return removed;
        }

        public int ClearRoadsideMailBoxes(int districtId)
        {
            Entity districtEntity = FindDistrictEntity(districtId);
            string districtName = GetDistrictDisplayName(districtEntity);

            if (districtId > 0 && districtEntity == Entity.Null)
            {
                m_LastReport.StatusText = ModLocalization.Status("DistrictMissing", "Selected district no longer exists");
                OnReportUpdated?.Invoke();
                return 0;
            }

            var toDelete = new List<(Entity entity, Entity road)>();
            using (var entities = m_MailBoxQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity e = entities[i];
                    if (EntityManager.HasComponent<Owner>(e))
                        continue;

                    float3 pos = EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position;
                    Entity road = EntityManager.HasComponent<Attached>(e)
                        ? EntityManager.GetComponentData<Attached>(e).m_Parent
                        : Entity.Null;

                    if (districtEntity != Entity.Null && !IsEntityInDistrict(e, road, pos, districtEntity))
                        continue;

                    toDelete.Add((e, road));
                }
            }

            int deleted = DeleteMailBoxEntities(toDelete);
            m_ElapsedPlaySeconds = 0d;

            var postReport = BuildScanAndPlan(districtId, out _, out _);
            postReport.StatusText = ModLocalization.Status("Cleared", "Cleared {0} roadside mailbox(es) in {1}", deleted, districtName);
            m_LastReport = postReport;
            OnReportUpdated?.Invoke();
            return deleted;
        }

        private ScanReport BuildScanAndPlan(
            int districtId,
            out List<RoadEdgeNode> nodesOut,
            out Dictionary<Entity, List<int>> adjacencyOut)
        {
            var s = Mod.setting;
            bool onlyOccupied = s?.OnlyRoadsWithBuildings ?? false;
            float threshold = math.clamp((s?.CoverageThresholdPercent ?? 50) / 100f, 0f, 1.0f);
            if (threshold <= 0.001f) threshold = 0.001f;
            float effectiveRadius = math.clamp((float)(s?.EffectiveCoverageRadius ?? 500), 100f, 1000f);
            float minSpacing = math.clamp((float)(s?.MinMailboxSpacing ?? 300), 60f, 600f);
            string selectedModel = s?.SelectedMailboxPrefab ?? string.Empty;

            Entity districtEntity = FindDistrictEntity(districtId);
            string districtName = GetDistrictDisplayName(districtEntity);

            PruneExpiredPendingPlacements();

            var buildingDemand = BuildRoadDemandMap();
            var existingMailboxPositions = CollectExistingMailboxPositions();
            var edgeIndexMap = new Dictionary<Entity, int>(1024);
            var nodes = new List<RoadEdgeNode>(1024);
            var adjacency = new Dictionary<Entity, List<int>>(1024);
            nodesOut = nodes;
            adjacencyOut = adjacency;

            if (!m_RoadEdgeQuery.IsEmptyIgnoreFilter)
            {
                using var edges = m_RoadEdgeQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < edges.Length; i++)
                {
                    Entity edgeEntity = edges[i];
                    var edgeComp = EntityManager.GetComponentData<Edge>(edgeEntity);
                    var curve = EntityManager.GetComponentData<Curve>(edgeEntity);
                    var covBuf = EntityManager.GetBuffer<Game.Net.ServiceCoverage>(edgeEntity, true);

                    float avgCov = 0f;
                    float minCov = 0f;
                    int covIdx = (int)CoverageService.PostService;
                    if (covBuf.Length > covIdx)
                    {
                        float2 c = covBuf[covIdx].m_Coverage;
                        avgCov = 0.5f * (c.x + c.y);
                        minCov = math.min(c.x, c.y);
                    }

                    bool eligible = MailPlacementGeometry.IsEligibleGroundRoadEdge(EntityManager, edgeEntity);
                    bool inDistrict = districtEntity == Entity.Null || IsRoadInDistrict(edgeEntity, districtEntity);
                    int demand = buildingDemand.TryGetValue(edgeEntity, out int d) ? d : 0;

                    bool needsCov = eligible && inDistrict && (!onlyOccupied || demand > 0);
                    bool coveredLive = avgCov > threshold && minCov > threshold * 0.4f;

                    int idx = nodes.Count;
                    edgeIndexMap[edgeEntity] = idx;
                    nodes.Add(new RoadEdgeNode
                    {
                        Edge = edgeEntity,
                        StartNode = edgeComp.m_Start,
                        EndNode = edgeComp.m_End,
                        Length = math.max(1f, curve.m_Length),
                        MidPos = MathUtils.Position(curve.m_Bezier, 0.5f),
                        BuildingCount = demand,
                        LiveCoverageAvg = avgCov,
                        LiveCoverageMin = minCov,
                        InScopeDistrict = inDistrict,
                        EligibleForPlacement = eligible,
                        NeedsCoverage = needsCov,
                        CoveredByLiveOrRecent = coveredLive,
                        MarkedCoveredInPlan = coveredLive
                    });

                    AddAdjacency(adjacency, edgeComp.m_Start, idx);
                    AddAdjacency(adjacency, edgeComp.m_End, idx);
                }
            }

            // Apply tentative coverage from PendingPlacements (waiting for CS2's 256-frame ServiceCoverageSystem cycle)
            if (m_PendingPlacements.Count > 0 && nodes.Count > 0)
            {
                var recentSeeds = new List<int>(m_PendingPlacements.Count);
                for (int i = 0; i < m_PendingPlacements.Count; i++)
                {
                    if (edgeIndexMap.TryGetValue(m_PendingPlacements[i].RoadEntity, out int edgeIdx))
                        recentSeeds.Add(edgeIdx);
                }
                PropagateCoverageGraph(nodes, adjacency, recentSeeds, effectiveRadius, markAsLiveOrRecent: true);
            }

            // Compute metrics before greedy placement plan
            int eligibleCount = 0;
            int coveredCount = 0;
            int buildingRoadCount = 0;
            var candidateIndices = new List<int>();

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (!node.NeedsCoverage)
                    continue;

                eligibleCount++;
                if (node.BuildingCount > 0)
                    buildingRoadCount++;

                if (node.CoveredByLiveOrRecent)
                    coveredCount++;
                else
                    candidateIndices.Add(i);
            }

            // Sort candidates by building demand desc, lowest live coverage asc, longer roads first, deterministic index tiebreak
            candidateIndices.Sort((a, b) =>
            {
                var na = nodes[a];
                var nb = nodes[b];
                int c = nb.BuildingCount.CompareTo(na.BuildingCount);
                if (c != 0) return c;
                c = na.LiveCoverageAvg.CompareTo(nb.LiveCoverageAvg);
                if (c != 0) return c;
                c = nb.Length.CompareTo(na.Length);
                if (c != 0) return c;
                return na.Edge.Index.CompareTo(nb.Edge.Index);
            });

            var blockedPositions = new List<float3>(existingMailboxPositions);
            var plannedSpots = new List<PlannedSpot>();
            var singleSeed = new List<int>(1) { 0 };
            var attemptedAnchors = new HashSet<int>();

            for (int i = 0; i < candidateIndices.Count; i++)
            {
                int anchorIdx = candidateIndices[i];
                if (nodes[anchorIdx].MarkedCoveredInPlan || attemptedAnchors.Contains(anchorIdx))
                    continue;

                Entity chosenRoad = Entity.Null;
                Entity chosenPrefab = Entity.Null;
                float3 chosenPos = default;
                quaternion chosenRot = quaternion.identity;
                float chosenT = 0.5f;
                int chosenIdx = -1;

                // Try placing on anchor edge first, then immediate connected neighbor edge if anchor is blocked or short
                if (TryResolvePlacementOnEdgeOrNeighbor(
                        nodes, adjacency, anchorIdx, selectedModel, blockedPositions, minSpacing,
                        out chosenIdx, out chosenRoad, out chosenPrefab, out chosenPos, out chosenRot, out chosenT))
                {
                    float spotRadius = ResolvePrefabCoverageRadius(chosenPrefab, effectiveRadius);
                    singleSeed[0] = chosenIdx;
                    int newlyCovered = PropagateCoverageGraph(nodes, adjacency, singleSeed, spotRadius, markAsLiveOrRecent: false);

                    blockedPositions.Add(chosenPos);
                    plannedSpots.Add(new PlannedSpot
                    {
                        RoadEntity = chosenRoad,
                        PrefabEntity = chosenPrefab,
                        RoadT = chosenT,
                        Position = chosenPos,
                        Rotation = chosenRot,
                        EstimatedRadius = spotRadius,
                        CoveredUncoveredCount = math.max(1, newlyCovered),
                        DemandScore = nodes[anchorIdx].BuildingCount
                    });
                }

                attemptedAnchors.Add(anchorIdx);
            }

            int uncoveredCount = math.max(0, eligibleCount - coveredCount);
            int coveragePct = eligibleCount > 0 ? (int)math.round(100f * coveredCount / eligibleCount) : 100;

            return new ScanReport
            {
                EligibleRoadCount = eligibleCount,
                CoveredRoadCount = coveredCount,
                UncoveredRoadCount = uncoveredCount,
                BuildingDemandRoadsCount = buildingRoadCount,
                ExistingMailboxCount = existingMailboxPositions.Count,
                CoveragePercent = coveragePct,
                DistrictId = districtId,
                DistrictName = districtName,
                StatusText = string.Empty,
                PlannedSpots = plannedSpots
            };
        }

        private bool TryResolvePlacementOnEdgeOrNeighbor(
            List<RoadEdgeNode> nodes,
            Dictionary<Entity, List<int>> adjacency,
            int anchorIdx,
            string selectedModel,
            List<float3> blockedPositions,
            float minSpacing,
            out int placedEdgeIdx,
            out Entity placedRoad,
            out Entity placedPrefab,
            out float3 snappedPos,
            out quaternion snappedRot,
            out float snappedRoadT)
        {
            placedEdgeIdx = -1;
            placedRoad = Entity.Null;
            placedPrefab = Entity.Null;
            snappedPos = default;
            snappedRot = quaternion.identity;
            snappedRoadT = 0.5f;

            if (TryPlaceOnSingleEdge(nodes[anchorIdx], selectedModel, blockedPositions, minSpacing,
                    out placedPrefab, out snappedPos, out snappedRot, out snappedRoadT))
            {
                placedEdgeIdx = anchorIdx;
                placedRoad = nodes[anchorIdx].Edge;
                return true;
            }

            // Fallback to immediate connected neighbor edges so short stubs/blocked edges still get coverage nearby
            var anchor = nodes[anchorIdx];
            var neighborCandidates = new List<int>();
            CollectNeighbors(adjacency, anchor.StartNode, anchorIdx, neighborCandidates);
            CollectNeighbors(adjacency, anchor.EndNode, anchorIdx, neighborCandidates);

            for (int i = 0; i < neighborCandidates.Count; i++)
            {
                int nIdx = neighborCandidates[i];
                var nNode = nodes[nIdx];
                if (!nNode.EligibleForPlacement || !nNode.InScopeDistrict)
                    continue;

                if (TryPlaceOnSingleEdge(nNode, selectedModel, blockedPositions, minSpacing,
                        out placedPrefab, out snappedPos, out snappedRot, out snappedRoadT))
                {
                    placedEdgeIdx = nIdx;
                    placedRoad = nNode.Edge;
                    return true;
                }
            }

            return false;
        }

        private bool TryPlaceOnSingleEdge(
            RoadEdgeNode node,
            string selectedModel,
            List<float3> blockedPositions,
            float minSpacing,
            out Entity prefabEntity,
            out float3 snappedPos,
            out quaternion snappedRot,
            out float snappedRoadT)
        {
            prefabEntity = MailBoxPrefabCatalog.ResolvePrefabForRoad(
                EntityManager, m_PrefabSystem, m_Catalog, selectedModel, node.Edge);
            if (prefabEntity == Entity.Null)
            {
                snappedPos = default;
                snappedRot = quaternion.identity;
                snappedRoadT = 0.5f;
                return false;
            }

            float snapRadius = MailBoxPrefabCatalog.ComputeSnapRadius(EntityManager, prefabEntity);
            return MailPlacementGeometry.TryFindCurbSpotOnRoad(
                EntityManager,
                World,
                node.Edge,
                prefabEntity,
                snapRadius,
                blockedPositions,
                minSpacing,
                out snappedPos,
                out snappedRot,
                out snappedRoadT);
        }

        private float ResolvePrefabCoverageRadius(Entity prefabEntity, float settingRadius)
        {
            for (int i = 0; i < m_Catalog.Count; i++)
            {
                if (m_Catalog[i].Entity == prefabEntity && m_Catalog[i].Range > 1f)
                    return math.min(settingRadius, m_Catalog[i].Range);
            }
            return settingRadius;
        }

        /// <summary>
        /// Propagates coverage from seed road edges across connected edges up to <paramref name="maxDistance"/>
        /// using bounded shortest-path traversal. Returns count of newly covered uncovered target edges.
        /// </summary>
        private static int PropagateCoverageGraph(
            List<RoadEdgeNode> nodes,
            Dictionary<Entity, List<int>> adjacency,
            List<int> seedEdgeIndices,
            float maxDistance,
            bool markAsLiveOrRecent)
        {
            if (seedEdgeIndices == null || seedEdgeIndices.Count == 0)
                return 0;

            var bestDist = new Dictionary<int, float>(64);
            var queue = new List<(int edgeIdx, float dist)>(64);
            int newlyCovered = 0;

            for (int i = 0; i < seedEdgeIndices.Count; i++)
            {
                int seedIdx = seedEdgeIndices[i];
                if (seedIdx < 0 || seedIdx >= nodes.Count)
                    continue;

                float halfLen = nodes[seedIdx].Length * 0.5f;
                if (!bestDist.TryGetValue(seedIdx, out float existing) || halfLen < existing)
                {
                    bestDist[seedIdx] = halfLen;
                    queue.Add((seedIdx, halfLen));
                }
            }

            // Simple Dijkstra over bounded small neighborhood (< ~100 edges per radius)
            while (queue.Count > 0)
            {
                int bestQueuePos = 0;
                float minD = queue[0].dist;
                for (int q = 1; q < queue.Count; q++)
                {
                    if (queue[q].dist < minD)
                    {
                        minD = queue[q].dist;
                        bestQueuePos = q;
                    }
                }

                var current = queue[bestQueuePos];
                queue.RemoveAt(bestQueuePos);

                if (current.dist > bestDist[current.edgeIdx] + 0.01f)
                    continue;

                var node = nodes[current.edgeIdx];
                if (markAsLiveOrRecent)
                {
                    if (!node.CoveredByLiveOrRecent)
                    {
                        node.CoveredByLiveOrRecent = true;
                        node.MarkedCoveredInPlan = true;
                        nodes[current.edgeIdx] = node;
                        if (node.NeedsCoverage) newlyCovered++;
                    }
                }
                else
                {
                    if (!node.MarkedCoveredInPlan)
                    {
                        node.MarkedCoveredInPlan = true;
                        nodes[current.edgeIdx] = node;
                        if (node.NeedsCoverage) newlyCovered++;
                    }
                }

                if (current.dist >= maxDistance)
                    continue;

                ExpandNeighbors(nodes, adjacency, node.StartNode, current.dist, maxDistance, bestDist, queue);
                ExpandNeighbors(nodes, adjacency, node.EndNode, current.dist, maxDistance, bestDist, queue);
            }

            return newlyCovered;
        }

        private static void ExpandNeighbors(
            List<RoadEdgeNode> nodes,
            Dictionary<Entity, List<int>> adjacency,
            Entity junctionNode,
            float currentDist,
            float maxDistance,
            Dictionary<int, float> bestDist,
            List<(int edgeIdx, float dist)> queue)
        {
            if (junctionNode == Entity.Null || !adjacency.TryGetValue(junctionNode, out var list))
                return;

            for (int i = 0; i < list.Count; i++)
            {
                int nextIdx = list[i];
                float nextDist = currentDist + nodes[nextIdx].Length;
                if (nextDist > maxDistance)
                    continue;

                if (!bestDist.TryGetValue(nextIdx, out float prevDist) || nextDist < prevDist)
                {
                    bestDist[nextIdx] = nextDist;
                    queue.Add((nextIdx, nextDist));
                }
            }
        }

        private Dictionary<Entity, int> BuildRoadDemandMap()
        {
            var demand = new Dictionary<Entity, int>(512);
            if (m_MailProducerQuery.IsEmptyIgnoreFilter)
                return demand;

            using var buildings = m_MailProducerQuery.ToComponentDataArray<Building>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                Entity road = buildings[i].m_RoadEdge;
                if (road == Entity.Null)
                    continue;

                demand.TryGetValue(road, out int count);
                demand[road] = count + 1;
            }
            return demand;
        }

        private List<float3> CollectExistingMailboxPositions()
        {
            var list = new List<float3>(64);
            if (m_MailBoxQuery.IsEmptyIgnoreFilter)
                return list;

            using var transforms = m_MailBoxQuery.ToComponentDataArray<Game.Objects.Transform>(Allocator.Temp);
            for (int i = 0; i < transforms.Length; i++)
                list.Add(transforms[i].m_Position);

            return list;
        }

        private int DeleteMailBoxEntities(List<(Entity entity, Entity road)> items)
        {
            if (items == null || items.Count == 0)
                return 0;

            var updatedRoads = new HashSet<Entity>();
            int deleted = 0;

            for (int i = 0; i < items.Count; i++)
            {
                Entity box = items[i].entity;
                Entity road = items[i].road;

                if (box == Entity.Null || !EntityManager.Exists(box) || EntityManager.HasComponent<Deleted>(box))
                    continue;

                if (road != Entity.Null && EntityManager.Exists(road) && EntityManager.HasBuffer<Game.Objects.SubObject>(road))
                {
                    var subs = EntityManager.GetBuffer<Game.Objects.SubObject>(road);
                    for (int s = subs.Length - 1; s >= 0; s--)
                    {
                        if (subs[s].m_SubObject == box)
                            subs.RemoveAt(s);
                    }
                    updatedRoads.Add(road);
                }

                EntityManager.AddComponentData(box, default(Deleted));
                if (!EntityManager.HasComponent<Updated>(box))
                    EntityManager.AddComponentData(box, default(Updated));
                deleted++;
            }

            foreach (var r in updatedRoads)
                MailPlacementGeometry.MarkRoadAndNodesUpdated(EntityManager, r);

            PruneExpiredPendingPlacements();
            return deleted;
        }

        private void PruneExpiredPendingPlacements()
        {
            uint frame = m_SimulationSystem != null ? m_SimulationSystem.frameIndex : 0u;
            for (int i = m_PendingPlacements.Count - 1; i >= 0; i--)
            {
                var p = m_PendingPlacements[i];
                bool expired = frame >= p.PlacedFrame && (frame - p.PlacedFrame) > COVERAGE_REFRESH_WAIT_FRAMES;
                bool missing = p.Entity == Entity.Null || !EntityManager.Exists(p.Entity) || EntityManager.HasComponent<Deleted>(p.Entity);
                if (expired || missing)
                    m_PendingPlacements.RemoveAt(i);
            }
        }

        private bool IsEntityInDistrict(Entity objEntity, Entity attachedRoad, float3 pos, Entity districtEntity)
        {
            if (districtEntity == Entity.Null)
                return true;

            if (EntityManager.HasComponent<CurrentDistrict>(objEntity) &&
                EntityManager.GetComponentData<CurrentDistrict>(objEntity).m_District == districtEntity)
            {
                return true;
            }

            if (attachedRoad != Entity.Null && IsRoadInDistrict(attachedRoad, districtEntity))
                return true;

            return IsPointInDistrict(districtEntity, pos);
        }

        private bool IsRoadInDistrict(Entity roadEntity, Entity districtEntity)
        {
            if (districtEntity == Entity.Null)
                return true;

            if (roadEntity == Entity.Null || !EntityManager.Exists(roadEntity))
                return false;

            if (EntityManager.HasComponent<BorderDistrict>(roadEntity))
            {
                var bd = EntityManager.GetComponentData<BorderDistrict>(roadEntity);
                if (bd.m_Left == districtEntity || bd.m_Right == districtEntity)
                    return true;
            }

            if (EntityManager.HasComponent<CurrentDistrict>(roadEntity) &&
                EntityManager.GetComponentData<CurrentDistrict>(roadEntity).m_District == districtEntity)
            {
                return true;
            }

            if (EntityManager.HasComponent<Curve>(roadEntity))
            {
                var curve = EntityManager.GetComponentData<Curve>(roadEntity);
                if (IsPointInDistrict(districtEntity, MathUtils.Position(curve.m_Bezier, 0.5f)))
                    return true;
            }

            return false;
        }

        private bool IsPointInDistrict(Entity districtEntity, float3 worldPos)
        {
            if (districtEntity == Entity.Null || !EntityManager.Exists(districtEntity))
                return false;

            if (!EntityManager.HasBuffer<Game.Areas.Node>(districtEntity) ||
                !EntityManager.HasBuffer<Triangle>(districtEntity))
            {
                return false;
            }

            var nodes = EntityManager.GetBuffer<Game.Areas.Node>(districtEntity, true);
            var triangles = EntityManager.GetBuffer<Triangle>(districtEntity, true);
            float2 p = worldPos.xz;

            for (int i = 0; i < triangles.Length; i++)
            {
                Triangle3 tri = AreaUtils.GetTriangle3(nodes, triangles[i]);
                if (MathUtils.Intersect(tri.xz, p))
                    return true;
            }

            return false;
        }

        private static void AddAdjacency(Dictionary<Entity, List<int>> adjacency, Entity nodeEntity, int edgeIdx)
        {
            if (nodeEntity == Entity.Null)
                return;

            if (!adjacency.TryGetValue(nodeEntity, out var list))
            {
                list = new List<int>(4);
                adjacency[nodeEntity] = list;
            }
            list.Add(edgeIdx);
        }

        private static void CollectNeighbors(Dictionary<Entity, List<int>> adjacency, Entity nodeEntity, int excludeIdx, List<int> dest)
        {
            if (nodeEntity == Entity.Null || !adjacency.TryGetValue(nodeEntity, out var list))
                return;

            for (int i = 0; i < list.Count; i++)
            {
                int idx = list[i];
                if (idx != excludeIdx && !dest.Contains(idx))
                    dest.Add(idx);
            }
        }

        private static ScanReport CreateEmptyReport()
        {
            return new ScanReport
            {
                DistrictName = "All City",
                StatusText = string.Empty,
                CoveragePercent = 100,
                PlannedSpots = new List<PlannedSpot>()
            };
        }
    }
}
