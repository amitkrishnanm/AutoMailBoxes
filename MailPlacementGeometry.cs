using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Areas;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Rendering;
using Game.Routes;
using Game.Tools;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace AutoMailBoxes
{
    /// <summary>
    /// Handles road eligibility checks, sidewalk/curb geometric snapping, collision avoidance,
    /// and MailBox ECS entity instantiation matching CS2's AttachPositionSystem rules.
    /// </summary>
    public static class MailPlacementGeometry
    {
        private static readonly float[] CandidateOffsetsT = { 0.5f, 0.35f, 0.65f, 0.22f, 0.78f };

        public static bool IsEligibleGroundRoadEdge(EntityManager em, Entity roadEntity)
        {
            if (roadEntity == Entity.Null || !em.Exists(roadEntity))
                return false;

            if (!em.HasComponent<Edge>(roadEntity) ||
                !em.HasComponent<Road>(roadEntity) ||
                !em.HasComponent<Curve>(roadEntity) ||
                !em.HasComponent<EdgeGeometry>(roadEntity) ||
                !em.HasComponent<Composition>(roadEntity))
            {
                return false;
            }

            // Skip elevated bridges, overpasses, and tunnels
            if (em.HasComponent<Game.Net.Elevation>(roadEntity))
            {
                var elev = em.GetComponentData<Game.Net.Elevation>(roadEntity);
                if (math.any(math.abs(elev.m_Elevation) > 0.25f))
                    return false;
            }

            var comp = em.GetComponentData<Composition>(roadEntity);
            if (comp.m_Edge == Entity.Null ||
                !em.HasComponent<NetCompositionData>(comp.m_Edge) ||
                !em.HasBuffer<NetCompositionArea>(comp.m_Edge) ||
                !em.HasBuffer<NetCompositionLane>(comp.m_Edge))
            {
                return false;
            }

            var compData = em.GetComponentData<NetCompositionData>(comp.m_Edge);
            if (compData.m_Width <= 0.1f)
                return false;

            if ((compData.m_Flags.m_General & (CompositionFlags.General.Elevated | CompositionFlags.General.Tunnel | CompositionFlags.General.Roundabout)) != 0)
                return false;

            // Require both a pedestrian lane (sidewalk access for citizens) and a car road lane (for PostVan collection)
            var lanes = em.GetBuffer<NetCompositionLane>(comp.m_Edge, true);
            bool hasCar = false;
            bool hasPedestrian = false;
            for (int i = 0; i < lanes.Length; i++)
            {
                var lFlags = lanes[i].m_Flags;
                if ((lFlags & LaneFlags.Road) != 0) hasCar = true;
                if ((lFlags & LaneFlags.Pedestrian) != 0) hasPedestrian = true;
                if (hasCar && hasPedestrian) break;
            }

            if (!hasCar || !hasPedestrian)
                return false;

            // Require at least one buildable non-median sidewalk area
            var areas = em.GetBuffer<NetCompositionArea>(comp.m_Edge, true);
            for (int i = 0; i < areas.Length; i++)
            {
                var a = areas[i];
                if ((a.m_Flags & NetAreaFlags.Buildable) != 0 && (a.m_Flags & NetAreaFlags.Median) == 0 && a.m_Width > 0.6f)
                    return true;
            }

            return false;
        }

        public static bool TryFindCurbSpotOnRoad(
            EntityManager em,
            World world,
            Entity roadEntity,
            Entity prefabEntity,
            float snapRadius,
            List<float3> blockedPositions,
            float minSpacingToAnyStop,
            out float3 snappedPos,
            out quaternion snappedRot,
            out float snappedRoadT)
        {
            snappedPos = default;
            snappedRot = quaternion.identity;
            snappedRoadT = 0.5f;

            if (roadEntity == Entity.Null || prefabEntity == Entity.Null || !em.HasComponent<Curve>(roadEntity))
                return false;

            var curve = em.GetComponentData<Curve>(roadEntity);
            if (curve.m_Length < 10f)
                return false;

            var comp = em.GetComponentData<Composition>(roadEntity);
            var netComp = em.GetComponentData<NetCompositionData>(comp.m_Edge);
            var areas = em.GetBuffer<NetCompositionArea>(comp.m_Edge, true);
            var edgeGeom = em.GetComponentData<EdgeGeometry>(roadEntity);
            var edge = em.GetComponentData<Edge>(roadEntity);

            float3 startNodePos = em.HasComponent<Game.Net.Node>(edge.m_Start)
                ? em.GetComponentData<Game.Net.Node>(edge.m_Start).m_Position
                : MathUtils.Position(curve.m_Bezier, 0f);
            float3 endNodePos = em.HasComponent<Game.Net.Node>(edge.m_End)
                ? em.GetComponentData<Game.Net.Node>(edge.m_End).m_Position
                : MathUtils.Position(curve.m_Bezier, 1f);

            Game.Areas.SearchSystem areaSearchSystem = world.GetExistingSystemManaged<Game.Areas.SearchSystem>();
            NativeQuadTree<AreaSearchItem, QuadTreeBoundsXZ> areaSearchTree = default;
            bool acquiredTree = false;
            if (areaSearchSystem != null)
            {
                areaSearchTree = areaSearchSystem.GetSearchTree(true, out JobHandle areaDeps);
                areaDeps.Complete();
                acquiredTree = true;
            }

            try
            {
                for (int tIdx = 0; tIdx < CandidateOffsetsT.Length; tIdx++)
                {
                    float t = CandidateOffsetsT[tIdx];
                    float3 centerPos = MathUtils.Position(curve.m_Bezier, t);
                    if (math.distance(centerPos.xz, startNodePos.xz) < 8f || math.distance(centerPos.xz, endNodePos.xz) < 8f)
                        continue;

                    var seg = t < 0.5f ? edgeGeom.m_Start : edgeGeom.m_End;

                    for (int aIdx = 0; aIdx < areas.Length; aIdx++)
                    {
                        var area = areas[aIdx];
                        if ((area.m_Flags & NetAreaFlags.Buildable) == 0 || (area.m_Flags & NetAreaFlags.Median) != 0)
                            continue;

                        if (snapRadius >= area.m_Width * 0.51f)
                            continue;

                        Bezier4x3 areaCurve = MathUtils.Lerp(seg.m_Left, seg.m_Right, area.m_Position.x / netComp.m_Width + 0.5f);
                        MathUtils.Distance(areaCurve.xz, centerPos.xz, out float segT);
                        float3 candidatePos = MathUtils.Position(areaCurve, segT);

                        float2 tanXZ = math.normalizesafe(MathUtils.Tangent(areaCurve, segT).xz);
                        if (math.lengthsq(tanXZ) < 0.0001f)
                            continue;

                        float3 snapLinePos = MathUtils.Position(
                            MathUtils.Lerp(seg.m_Left, seg.m_Right, area.m_SnapPosition.x / netComp.m_Width + 0.5f),
                            segT);
                        float maxLen = math.max(0f, math.min(
                            area.m_Width * 0.5f,
                            math.abs(area.m_SnapPosition.x - area.m_Position.x) + area.m_SnapWidth * 0.5f) - snapRadius);

                        candidatePos.xz += MathUtils.ClampLength(snapLinePos.xz - candidatePos.xz, maxLen);
                        candidatePos.y += area.m_Position.y;

                        // Keep clear of road endpoints / intersections
                        if (math.distance(candidatePos.xz, startNodePos.xz) < 8.5f ||
                            math.distance(candidatePos.xz, endNodePos.xz) < 8.5f)
                        {
                            continue;
                        }

                        // Keep clear of existing sub-objects on this road edge (bus stops, trees, mailboxes, etc.)
                        if (HasSubObjectCollision(em, roadEntity, candidatePos, 7.5f))
                            continue;

                        // Keep clear of nearby parking driveways / area road connections
                        if (acquiredTree && HasAreaRoadConnectionHazard(em, candidatePos, areaSearchTree))
                            continue;

                        // Keep clear of any already-existing or planned mailboxes within minimum spacing
                        if (blockedPositions != null && IsTooCloseToBlocked(candidatePos, blockedPositions, minSpacingToAnyStop))
                            continue;

                        // Face toward the road centerline (CS2 convention from NetAreaFlags.Invert + AttachPositionSystem)
                        float2 dirXZ = ((area.m_Flags & NetAreaFlags.Invert) != 0)
                            ? MathUtils.Right(tanXZ)
                            : MathUtils.Left(tanXZ);

                        snappedPos = candidatePos;
                        snappedRot = ToolUtils.CalculateRotation(dirXZ);
                        MathUtils.Distance(curve.m_Bezier.xz, candidatePos.xz, out snappedRoadT);
                        return true;
                    }
                }
            }
            finally
            {
                if (acquiredTree)
                    areaSearchSystem.AddSearchTreeReader(default);
            }

            return false;
        }

        public static Entity TryCreateMailBoxEntity(
            EntityManager em,
            Entity roadEntity,
            float roadT,
            float3 pos,
            quaternion rot,
            Entity prefabEntity)
        {
            if (roadEntity == Entity.Null || prefabEntity == Entity.Null || !em.HasComponent<ObjectData>(prefabEntity))
                return Entity.Null;

            var objectData = em.GetComponentData<ObjectData>(prefabEntity);
            if (!objectData.m_Archetype.Valid)
                return Entity.Null;

            Entity mailBoxEntity = em.CreateEntity(objectData.m_Archetype);
            em.SetComponentData(mailBoxEntity, new PrefabRef(prefabEntity));
            em.SetComponentData(mailBoxEntity, new Game.Objects.Transform(pos, rot));

            if (em.HasComponent<PseudoRandomSeed>(mailBoxEntity))
            {
                ushort seedVal = (ushort)(((uint)mailBoxEntity.Index * 73856093u ^ (uint)prefabEntity.Index * 19349663u) | 1u);
                em.SetComponentData(mailBoxEntity, new PseudoRandomSeed(seedVal));
            }

            if (em.HasComponent<ObjectGeometryData>(prefabEntity))
            {
                var geom = em.GetComponentData<ObjectGeometryData>(prefabEntity);
                if ((geom.m_Flags & Game.Objects.GeometryFlags.Physical) != 0 &&
                    !em.HasComponent<Game.Objects.Surface>(mailBoxEntity))
                {
                    em.AddComponentData(mailBoxEntity, default(Game.Objects.Surface));
                }
            }

            if (em.HasComponent<CustomMeshColor>(mailBoxEntity))
                em.SetComponentEnabled<CustomMeshColor>(mailBoxEntity, false);

            if (em.HasComponent<TransportStopData>(prefabEntity))
            {
                var stopData = em.GetComponentData<TransportStopData>(prefabEntity);
                em.SetComponentData(mailBoxEntity, new Game.Routes.TransportStop
                {
                    m_ComfortFactor = stopData.m_ComfortFactor,
                    m_LoadingFactor = stopData.m_LoadingFactor
                });
            }

            if (!em.HasComponent<Game.Routes.MailBox>(mailBoxEntity))
                em.AddComponentData(mailBoxEntity, default(Game.Routes.MailBox));
            else
                em.SetComponentData(mailBoxEntity, default(Game.Routes.MailBox));

            float attachedCurvePos = roadT;
            if (em.HasComponent<Curve>(roadEntity))
            {
                var roadCurve = em.GetComponentData<Curve>(roadEntity);
                MathUtils.Distance(roadCurve.m_Bezier.xz, pos.xz, out attachedCurvePos);
            }

            if (!em.HasComponent<Attached>(mailBoxEntity))
                em.AddComponentData(mailBoxEntity, new Attached(roadEntity, Entity.Null, attachedCurvePos));
            else
                em.SetComponentData(mailBoxEntity, new Attached(roadEntity, Entity.Null, attachedCurvePos));

            if (em.HasComponent<Owner>(mailBoxEntity))
                em.RemoveComponent<Owner>(mailBoxEntity);

            // Attach as SubObject on the road edge so CS2 updates and cleans up cleanly
            DynamicBuffer<Game.Objects.SubObject> subObjects = em.HasBuffer<Game.Objects.SubObject>(roadEntity)
                ? em.GetBuffer<Game.Objects.SubObject>(roadEntity)
                : em.AddBuffer<Game.Objects.SubObject>(roadEntity);

            bool exists = false;
            for (int i = 0; i < subObjects.Length; i++)
            {
                if (subObjects[i].m_SubObject == mailBoxEntity)
                {
                    exists = true;
                    break;
                }
            }
            if (!exists)
                subObjects.Add(new Game.Objects.SubObject(mailBoxEntity));

            if (!em.HasComponent<Game.Objects.Object>(mailBoxEntity))
                em.AddComponentData(mailBoxEntity, default(Game.Objects.Object));
            if (!em.HasComponent<Created>(mailBoxEntity))
                em.AddComponentData(mailBoxEntity, default(Created));
            if (!em.HasComponent<Updated>(mailBoxEntity))
                em.AddComponentData(mailBoxEntity, default(Updated));
            if (!em.HasComponent<BatchesUpdated>(mailBoxEntity))
                em.AddComponentData(mailBoxEntity, default(BatchesUpdated));

            MarkRoadAndNodesUpdated(em, roadEntity);
            return mailBoxEntity;
        }

        public static void MarkRoadAndNodesUpdated(EntityManager em, Entity roadEntity)
        {
            if (roadEntity == Entity.Null || !em.Exists(roadEntity))
                return;

            if (!em.HasComponent<Updated>(roadEntity))
                em.AddComponentData(roadEntity, default(Updated));

            if (em.HasComponent<Edge>(roadEntity))
            {
                var edge = em.GetComponentData<Edge>(roadEntity);
                if (edge.m_Start != Entity.Null && em.Exists(edge.m_Start) && !em.HasComponent<Updated>(edge.m_Start))
                    em.AddComponentData(edge.m_Start, default(Updated));
                if (edge.m_End != Entity.Null && em.Exists(edge.m_End) && !em.HasComponent<Updated>(edge.m_End))
                    em.AddComponentData(edge.m_End, default(Updated));
            }
        }

        private static bool HasSubObjectCollision(EntityManager em, Entity roadEntity, float3 candidatePos, float minClearance)
        {
            if (!em.HasBuffer<Game.Objects.SubObject>(roadEntity))
                return false;

            var subs = em.GetBuffer<Game.Objects.SubObject>(roadEntity, true);
            float minSq = minClearance * minClearance;
            for (int i = 0; i < subs.Length; i++)
            {
                Entity sub = subs[i].m_SubObject;
                if (sub == Entity.Null || !em.Exists(sub) || em.HasComponent<Deleted>(sub))
                    continue;

                if (em.HasComponent<Game.Objects.Transform>(sub))
                {
                    float3 subPos = em.GetComponentData<Game.Objects.Transform>(sub).m_Position;
                    if (math.distancesq(subPos.xz, candidatePos.xz) < minSq)
                        return true;
                }
            }

            return false;
        }

        private static bool IsTooCloseToBlocked(float3 pos, List<float3> blocked, float minSpacing)
        {
            float minSq = minSpacing * minSpacing;
            for (int i = 0; i < blocked.Count; i++)
            {
                if (math.distancesq(pos.xz, blocked[i].xz) < minSq)
                    return true;
            }
            return false;
        }

        private static bool HasAreaRoadConnectionHazard(
            EntityManager em,
            float3 candidatePos,
            NativeQuadTree<AreaSearchItem, QuadTreeBoundsXZ> areaSearchTree)
        {
            var iter = new AreaRoadConnectionHazardIterator
            {
                EntityManager = em,
                SearchBounds = new Bounds2(candidatePos.xz - 6f, candidatePos.xz + 6f),
                PosXZ = candidatePos.xz,
                PosY = candidatePos.y,
                MaxHazardDist = 4.5f,
                FoundHazard = false
            };
            areaSearchTree.Iterate(ref iter);
            return iter.FoundHazard;
        }

        private struct AreaRoadConnectionHazardIterator :
            INativeQuadTreeIterator<AreaSearchItem, QuadTreeBoundsXZ>,
            IUnsafeQuadTreeIterator<AreaSearchItem, QuadTreeBoundsXZ>
        {
            public EntityManager EntityManager;
            public Bounds2 SearchBounds;
            public float2 PosXZ;
            public float PosY;
            public float MaxHazardDist;
            public bool FoundHazard;

            public bool Intersect(QuadTreeBoundsXZ bounds)
            {
                return !FoundHazard && MathUtils.Intersect(bounds.m_Bounds.xz, SearchBounds);
            }

            public void Iterate(QuadTreeBoundsXZ bounds, AreaSearchItem areaItem)
            {
                if (FoundHazard || !MathUtils.Intersect(bounds.m_Bounds.xz, SearchBounds))
                    return;

                Entity areaEntity = areaItem.m_Area;
                if (!EntityManager.HasBuffer<Game.Areas.Node>(areaEntity) ||
                    !EntityManager.HasBuffer<Game.Areas.Triangle>(areaEntity) ||
                    !EntityManager.HasBuffer<Game.Net.SubLane>(areaEntity))
                {
                    return;
                }

                var triangles = EntityManager.GetBuffer<Game.Areas.Triangle>(areaEntity, true);
                if (areaItem.m_Triangle < 0 || areaItem.m_Triangle >= triangles.Length)
                    return;

                var nodes = EntityManager.GetBuffer<Game.Areas.Node>(areaEntity, true);
                Triangle3 tri = AreaUtils.GetTriangle3(nodes, triangles[areaItem.m_Triangle]);
                float dist = MathUtils.Distance(tri.xz, PosXZ, out float2 triT);
                if (dist > MaxHazardDist)
                    return;

                float3 triPos = MathUtils.Position(tri, triT);
                if (math.abs(triPos.y - PosY) > 4f)
                    return;

                var subLanes = EntityManager.GetBuffer<Game.Net.SubLane>(areaEntity, true);
                for (int i = 0; i < subLanes.Length; i++)
                {
                    Entity lane = subLanes[i].m_SubLane;
                    if (EntityManager.HasComponent<Game.Net.ConnectionLane>(lane))
                    {
                        var conn = EntityManager.GetComponentData<Game.Net.ConnectionLane>(lane);
                        if ((conn.m_Flags & ConnectionLaneFlags.Road) != 0)
                        {
                            FoundHazard = true;
                            return;
                        }
                    }
                }
            }
        }
    }
}
