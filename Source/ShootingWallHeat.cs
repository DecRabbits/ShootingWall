using RimWorld;
using Verse;

namespace ShootingWall
{
    public class CompProperties_ShootingWallHeat : CompProperties
    {
        /// <summary>
        /// 每次 RareTick(250t) 相邻室内房间向邻室均值靠拢的比例（按房间 CellCount 摊薄）。
        /// 走原版 GenTemperature.EqualizeTemperaturesThroughBuilding（vent 同款路径）。
        /// </summary>
        public float heatRate = 0.05f;

        public CompProperties_ShootingWallHeat()
        {
            compClass = typeof(CompShootingWallHeat);
        }
    }

    /// <summary>
    /// 让射击墙比普通墙更"漏温"的最小组件。
    /// 开销：仅本类建筑每 250 tick 调用一次；单次成本 = OccupiedRect 遍历 + 4 次邻房间查询 + 少量浮点运算。
    /// 无 Harmony、不碰 LOS 高频路径；地图上没有射击墙时零开销。
    /// </summary>
    public class CompShootingWallHeat : ThingComp
    {
        private CompProperties_ShootingWallHeat Props => (CompProperties_ShootingWallHeat)props;

        public override void CompTickRare()
        {
            base.CompTickRare();
            if (parent is not Building b || b.Map == null)
            {
                return;
            }
            // twoWay=false：收集全部 4 个方向邻室（覆盖横竖两种墙向），只推室内房间，室外温度不被修改。
            GenTemperature.EqualizeTemperaturesThroughBuilding(b, Props.heatRate, twoWay: false);
        }
    }
}
