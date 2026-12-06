using System.Collections.Generic;
using RimWorld;
using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 原版 PlaceWorker_ShowTurretRadius 的 verb 谓词只认 Verb_Shoot / Verb_Spray 系，
    /// 光束 verb（Verb_ShootBeam 直接继承 Verb）Find 不到会返回 null 并在 .range 处 NRE，
    /// 导致悬停放置预览时红字刷屏、菜单异常。
    /// 这里按 range>0 找第一支 verb 画射程/最小射程环，行为与原版一致且对光束友好。
    ///
    /// 2026-11-15 追加：两种塔蓝图互斥——距任何已建/在建（蓝图/框架）塔的占位边缘 7 格内
    /// 不允许再拍塔蓝图（单向：只查塔，不影响其它建筑蓝图）。
    /// 悬停放置时每帧调用，这里全部是 16x16 格小矩形距离判定，开销可忽略。
    /// </summary>
    public class PlaceWorker_SentryTowerRadius : PlaceWorker
    {
        /// <summary>两塔占位边缘的最小间隔：边缘格距 ≤7 拒绝（即至少留 7 格空当）。</summary>
        private const float MinEdgeDistance = 7f;

        public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore, Thing thing)
        {
            ThingDef thingDef = checkingDef as ThingDef;
            VerbProperties verb = thingDef?.building?.turretGunDef?.Verbs?.Find(v => v != null && v.range > 0f);
            if (verb != null)
            {
                if (verb.range > 0f)
                {
                    GenDraw.DrawRadiusRing(loc, verb.range);
                }
                if (verb.minRange > 0.1f)
                {
                    GenDraw.DrawRadiusRing(loc, verb.minRange);
                }
            }

            // 塔是俯射高塔：占地内任何一格头顶有屋顶（含厚岩顶）都不允许建造
            if (thingDef != null && !thingDef.size.x.Equals(0))
            {
                CellRect rect = GenAdj.OccupiedRect(loc, rot, thingDef.size);
                foreach (IntVec3 c in rect)
                {
                    if (c.InBounds(map) && map.roofGrid.Roofed(c))
                    {
                        return "SW_PlaceOpenAir".Translate();
                    }
                }
            }

            // 塔与塔互斥：距已建/在建塔占位边缘 7 格内拒绝（thingToIgnore=当前拖动的幽灵本体，跳过）
            if (thingDef != null && IsTowerThingDef(thingDef))
            {
                CellRect placingRect = GenAdj.OccupiedRect(loc, rot, thingDef.size);
                foreach (CellRect r in ExistingTowerRects(map, thingToIgnore))
                {
                    if (EdgeDistance(placingRect, r) <= MinEdgeDistance)
                    {
                        return "SW_TowerTooClose".Translate();
                    }
                }
            }
            return true;
        }

        /// <summary>本 mod 的两种塔（哨戒塔/炮塔共用 Building_TurretGun_Sentry 类族）。</summary>
        private static bool IsTowerThingDef(ThingDef def)
        {
            return def.thingClass != null && typeof(Building_TurretGun_Sentry).IsAssignableFrom(def.thingClass);
        }

        /// <summary>地图上所有已建塔 + 在建塔蓝图/框架的占位矩形。</summary>
        private static IEnumerable<CellRect> ExistingTowerRects(Map map, Thing thingToIgnore)
        {
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                if (t == thingToIgnore || t.Destroyed)
                {
                    continue;
                }
                if (t is Building_TurretGun_Sentry)
                {
                    yield return t.OccupiedRect();
                }
            }
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint))
            {
                if (t == thingToIgnore || t.Destroyed)
                {
                    continue;
                }
                if (t is Blueprint b && b.EntityToBuild() is ThingDef td && IsTowerThingDef(td))
                {
                    yield return GenAdj.OccupiedRect(t.Position, t.Rotation, td.size);
                }
            }
        }

        /// <summary>两矩形最近格距（欧氏，格为单位）；空矩形返回无穷大。</summary>
        private static float EdgeDistance(CellRect a, CellRect b)
        {
            float best = float.PositiveInfinity;
            foreach (IntVec3 ca in a)
            {
                foreach (IntVec3 cb in b)
                {
                    float dx = ca.x - cb.x;
                    float dz = ca.z - cb.z;
                    float d = dx * dx + dz * dz;
                    if (d < best)
                    {
                        best = d;
                        if (best <= MinEdgeDistance * MinEdgeDistance)
                        {
                            return (float)System.Math.Sqrt(best);
                        }
                    }
                }
            }
            return best == float.PositiveInfinity ? best : (float)System.Math.Sqrt(best);
        }
    }
}
