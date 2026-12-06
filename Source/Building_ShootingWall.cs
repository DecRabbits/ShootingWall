using System.Collections.Generic;
using RimWorld;
using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 射击墙实体：伪装成 Building_Door 以获得房间隔离能力（纯原生继承，零补丁）。
    ///
    /// 原理（1.7 反汇编 RegionTypeUtility.GetExpectedRegionType / RegionAndRoomUpdater.ShouldBeInTheSameRoom）：
    /// - 格子里有 Fillage==Full（fillPercent>=0.99）的东西 → 该格不生成区域，成为房间边界；
    ///   Partial 级 fillPercent 的墙格会生成 UnspecifiedRoom 区域，把墙内外桥接成一个大房间（这就是
    ///   "封闭后不识别房间"的根因）。
    /// - 门格的区域类型恒为 Door(4)，而房间合并只在 Passage/UnspecifiedRoom(1/2) 与 Fence(8) 之间
    ///   进行 → 门格永不合并 → 封闭后正确判房。
    /// - 弹道拦截（Projectile.CheckForFreeIntercept）只认 Fillage==Full → fillPercent=0.7 的射击缝
    ///   照常让子弹穿过。
    ///
    /// 门的一切"打开"途径全部焊死：无人可开、无自由通行、对所有 pawn 视为阻挡、
    /// 温度直通率归零（隔热由 CompShootingWallHeat 自管）、持开开关从 gizmo 列表过滤
    /// （StartManualOpenBy 非 virtual 无法重写，只能不提供入口）。
    /// </summary>
    public class Building_ShootingWall : Building_Door
    {
        // 无人可开门：殖民者/敌对/动物一律 false → 门永远关闭，等价于墙
        public override bool PawnCanOpen(Pawn p)
        {
            return false;
        }

        // 永不漫游自动开
        protected override bool AlwaysOpen
        {
            get { return false; }
        }

        // 永不自由通行
        public override bool FreePassage
        {
            get { return false; }
        }

        // 对所有 pawn 视为阻挡（寻路/可达性按墙处理）
        public override bool BlocksPawn(Pawn p)
        {
            return true;
        }

        // 门扇温度直通率归零：隔热由 CompShootingWallHeat 按 heatRate 自管
        protected override float TempEqualizeRate
        {
            get { return 0f; }
        }

        // 过滤 Building_Door 的"保持打开"开关（Command_Toggle），保留原版其他 gizmo（如拆除）
        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos())
            {
                if (g is Command_Toggle)
                {
                    continue;
                }
                yield return g;
            }
        }
    }
}
