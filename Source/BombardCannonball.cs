using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 炮塔实心炮弹 verb：从塔顶炮位发射慢速铁球（帝国时代 2 炮塔的转译）。
    /// 与光束塔不同：炮弹不能穿墙（requireLineOfSight 保持 true，由原版挡墙），
    /// "不打室内"规则照常（目标格有屋顶即拒绝）。
    /// 开火表现：低沉炮声 + 炮口大团白烟 + 慢速肉眼可见的弹道。
    /// </summary>
    public class Verb_ShootCannonball : Verb_Shoot
    {
        // 炮口世界偏移：炮管在塔身上部（按贴图比例标定，drawSize 7.36 / drawOffset z 1.68）
        private static readonly Vector3 MuzzleOffset = new Vector3(-0.8f, 0f, 3.3f);

        // 双塔科技：双塔联动 ×1.05（距离≥7 且双向在彼此射程内，判定见 ShootingWallTech）
        public override float EffectiveRange => base.EffectiveRange * ShootingWallTech.LinkMult(this);

        public override bool ValidateTarget(LocalTargetInfo target, bool ignoreInterceptMPTogether = false)
        {
            if (!base.ValidateTarget(target, ignoreInterceptMPTogether))
            {
                return false;
            }
            // "不打室内"：目标格头顶有屋顶（含厚岩顶）则拒绝
            return !IsRoofedTarget(target);
        }

        public override bool CanHitTarget(LocalTargetInfo targ)
        {
            if (!base.CanHitTarget(targ))
            {
                return false;
            }
            return !IsRoofedTarget(targ);
        }

        protected override bool TryCastShot()
        {
            if (caster == null || caster.Map == null)
            {
                return false;
            }
            ThingDef projectileDef = verbProps.defaultProjectile;
            if (projectileDef == null)
            {
                Log.ErrorOnce("[ShootingWall] Verb_ShootCannonball 缺少 defaultProjectile", 71501);
                return false;
            }
            Map map = caster.Map;
            Projectile projectile = (Projectile)ThingMaker.MakeThing(projectileDef);
            GenSpawn.Spawn(projectile, caster.Position, map, WipeMode.Vanish);

            // 炮口锚点 = 塔顶炮位（与光束塔同思路：延长线对准炮口，可见起点从炮口出）
            Vector3 muzzle = caster.DrawPos + MuzzleOffset;
            projectile.Launch(caster, muzzle, currentTarget, currentTarget,
                ProjectileHitFlags.IntendedTarget, false, null, null);

            // 开火音 + 炮口白烟
            SoundDef snd = verbProps.soundCast;
            if (snd == null)
            {
                snd = SoundDef.Named("Shot_BombardTower");
            }
            Verse.Sound.SoundStarter.PlayOneShot(snd, new TargetInfo(caster.Position, map));
            FleckMaker.Static(muzzle + new Vector3(0f, 0.3f, 0f), map, FleckDefOf.DustPuffThick, 1.4f);
            FleckMaker.Static(muzzle + new Vector3(0f, 0.15f, 0f), map, FleckDefOf.ExplosionFlash, 1.1f);
            return true;
        }

        private bool IsRoofedTarget(LocalTargetInfo targ)
        {
            Map map = targ.Thing?.Map;
            if (map == null)
            {
                map = caster?.Map;
            }
            if (map == null)
            {
                return false;
            }
            IntVec3 cell = targ.HasThing ? targ.Thing.Position : targ.Cell;
            return map.roofGrid.Roofed(cell);
        }

        /// <summary>
        /// 开发者强制射击（与光束塔同语义）：跳过最小射程/视线校验，目标钳制到射程内；
        /// "不打室内"屋顶规则对强制射击同样生效（保证可验收）。
        /// </summary>
        public void DebugForceShootAt(LocalTargetInfo target)
        {
            if (caster == null || !caster.Spawned || caster.Map == null)
            {
                Log.Warning("[ShootingWall] DEV强制射击失败: caster 不可用 (null/未生成/无地图)");
                return;
            }
            if (state != VerbState.Idle)
            {
                Log.Warning("[ShootingWall] DEV强制射击失败: verb 状态=" + state + " 非 Idle");
                return;
            }
            bool oldLos = verbProps.requireLineOfSight;
            float oldMin = verbProps.minRange;
            verbProps.requireLineOfSight = false;
            verbProps.minRange = 0f;
            try
            {
                // 把目标钳制到射程内（留 1.5 格余量，避免取整后超出射程导致 ShootLine 失败）
                IntVec3 root = caster.Position;
                IntVec3 cell = target.Cell;
                float range = verbProps.range > 1.5f ? verbProps.range : 1.5f;
                if ((cell - root).LengthHorizontalSquared > range * range)
                {
                    Vector2 dir = new Vector2(cell.x - root.x, cell.z - root.z);
                    if (dir.sqrMagnitude < 0.001f)
                    {
                        dir = new Vector2(1f, 0f);
                    }
                    dir = dir.normalized * (range - 1.5f);
                    cell = new IntVec3(root.x + Mathf.RoundToInt(dir.x), root.y, root.z + Mathf.RoundToInt(dir.y));
                    target = new LocalTargetInfo(cell);
                }
                // 1.7 签名：(castTarg, surpriseAttack, canHitNonTargetPawns, preventFriendlyFire, nonInterruptingSelfCast)
                // 建筑 caster 会同步走 WarmupComplete -> TryCastNextBurstShot -> TryCastShot
                TryStartCastOn(target, false, true, false, false);
            }
            finally
            {
                verbProps.requireLineOfSight = oldLos;
                verbProps.minRange = oldMin;
            }
        }
    }

    /// <summary>
    /// 实心炮弹：飞行阶段与原版弹道一致（命中目标全额伤害），
    /// 落地/命中后转"惯性滚动"——沿原方向继续滚最多 10 格；
    /// 撞小人/砸烂建筑时减速并损失动能，撞不烂的建筑直接停住。
    /// 帝国时代 2 炮弹"看得见、躲得掉、躲不掉就蒸发"的转译。
    /// 弹体全程恒定小号（0.5 格，用户要求不缩放）。
    /// </summary>
    public class Projectile_BombardCannonball : Projectile
    {
        // 弹体恒定大小（格），飞行与滚动一致
        internal const float BallDrawSize = 0.5f;

        // 慢速弹全程逐 tick 更新：1.7 原版会让离开相机视野（矩形仅外扩 1 格）的弹体
        // 每 15 tick 才更新一次——慢速铁球会变成一次跳 6 格的卡顿移动（"后半程很卡"）。
        // 单发弹体全程逐 tick 的开销可忽略。
        public override int UpdateRateTicks => 1;

        // 建筑加成：基础 ×1.5，破城弹科技后 ×2.0（弹药按同一套工艺铸造，全局供应链科技）
        internal static float BuildingDamageBonus => ShootingWallTech.SiegeBuildingBonus;

        // 灼热弹科技：对机械族 ×1.3
        internal static float MechDamageBonus => ShootingWallTech.MechDamageMult;

        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            // 对建筑造成弹体伤害 ×建筑加成；砸烂则炮弹继续滚动，砸不烂则停（与滚动段规则一致）
            if (hitThing is Building b && !b.Destroyed)
            {
                float dmg = DamageAmount * BuildingDamageBonus;
                b.TakeDamage(new DamageInfo(DamageDefOf.Crush, dmg, 0.35f, -1f, launcher));
                FleckMaker.Static(b.DrawPos + new Vector3(0f, 0.2f, 0f), Map, FleckDefOf.DustPuffThick, 1.2f);
                bool smashed = b.Destroyed;
                hitThing = null;
                if (!smashed)
                {
                    // 砸不烂：动能耗尽停在墙前，不滚动
                    base.Impact(null, blockedByShield);
                    return;
                }
            }
            // 灼热弹：命中机械族小人改走自结算（伤害 ×1.3），炮弹照常落地滚动
            if (hitThing is Pawn mech && mech.RaceProps.IsMechanoid && !mech.Dead)
            {
                float mdmg = DamageAmount * MechDamageBonus;
                mech.TakeDamage(new DamageInfo(DamageDefOf.Crush, mdmg, 0.35f, -1f, launcher));
                hitThing = null;
            }

            // base.Impact 末尾会销毁弹体——地图/位置/方向必须先捕获
            Map map = Map;
            IntVec3 impactCell = Position;
            Vector3 dir = destination - origin;
            dir.y = 0f;
            bool canRoll = map != null && dir.sqrMagnitude > 0.01f;
            // 与飞行弹道无缝衔接：从弹道精确落点滚起（而非落点格中心，避免落地瞬间视觉跳变）
            Vector3 impactPos = canRoll ? new Vector3(destination.x, 0f, destination.z) : Vector3.zero;

            base.Impact(hitThing, blockedByShield);

            if (!canRoll)
            {
                return;
            }
            // 落地/命中后转惯性滚动：沿弹道方向继续碾进
            dir.Normalize();
            ThingDef ballDef = ThingDef.Named("ShootingWall_RollingCannonball");
            if (ballDef == null)
            {
                Log.ErrorOnce("[ShootingWall] 缺少 ShootingWall_RollingCannonball 定义", 71601);
                return;
            }
            // 落点格被建筑占着：沿弹道方向找第一个空格（最多找 4 格），炮弹"压过"建筑继续滚
            IntVec3 spawnCell = impactCell;
            if (impactCell.Filled(map))
            {
                bool found = false;
                for (int i = 1; i <= 4; i++)
                {
                    IntVec3 c = new IntVec3(
                        impactCell.x + Mathf.RoundToInt(dir.x * i),
                        impactCell.y,
                        impactCell.z + Mathf.RoundToInt(dir.z * i));
                    if (!c.InBounds(map))
                    {
                        break;
                    }
                    if (!c.Filled(map) && !map.roofGrid.Roofed(c))
                    {
                        spawnCell = c;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    return;   // 落点前后全是实心格：炮弹落地即止，不滚动
                }
            }

            Thing_RollingCannonball ball = (Thing_RollingCannonball)ThingMaker.MakeThing(ballDef);
            GenSpawn.Spawn(ball, spawnCell, map, WipeMode.Vanish);
            ball.Setup(launcher, dir, hitThing, impactPos);   // 视觉从落点起步，滚过建筑
            FleckMaker.Static(impactPos + new Vector3(0f, 0.2f, 0f), map, FleckDefOf.DustPuffThick, 1.0f);
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip)
        {
            // 恒定小号（1.7 画法：GridPlane 尺寸即缩放）
            Graphics.DrawMesh(MeshPool.GridPlane(new Vector2(BallDrawSize, BallDrawSize)), drawLoc, ExactRotation, DrawMat, 0);
            Comps_PostDraw();
        }
    }

    /// <summary>
    /// 滚动中的实心炮弹：沿弹道方向惯性前滚（最多 10 格），越滚越慢。
    /// 位置为连续浮点插值（每 tick 前进 1/ticksPerCell 格，跨整数格才做撞击判定），视觉平滑无跳格。
    /// 撞小人：钝击（伤害递减）+ 减速，继续滚；
    /// 撞建筑：撞击伤害 + 减速——砸烂则带着损失继续滚，砸不烂就停。
    /// </summary>
    public class Thing_RollingCannonball : ThingWithComps
    {
        private Vector3 startAbs;          // 滚动起点（连续坐标，与飞行弹道无缝衔接）
        private Vector3 dir;
        private float rollProgress;        // 已滚动距离（格，浮点连续）
        private int cellsCrossed;          // 已完成的整数格（每跨一格做一次撞击判定）
        // 每格 2.4 tick 起步 ≈ 飞行末速 0.42 格/tick（弹速 42），落地动能无缝续接——
        // 之前起步 4 tick/格（0.25 格/tick）比飞行慢 40%，触地一瞬猛减速 = "快落地卡一下"。
        // 惯性衰减：每格 +1，撞击 +3，上限 14。
        private float ticksPerCell = 2.4f;
        private float damageLeft = 40f;    // 滚动段首撞伤害，每撞一次 ×0.55 衰减
        private Pawn lastHit;
        private Thing instigator;

        private const int MaxRollCells = 10;
        private const int MaxTicksPerCell = 14;

        public void Setup(Thing instigator, Vector3 dir, Thing skipThing, Vector3? visualStart = null)
        {
            this.instigator = instigator;
            this.dir = dir;
            lastHit = skipThing as Pawn;
            // 视觉起点可独立于逻辑格（落点在建筑上时：逻辑格在建筑后的空格，视觉从落点滚起）
            startAbs = visualStart ?? Position.ToVector3Shifted();
        }

        /// <summary>瞬态实体也序列化：战斗中存档 → 读档后滚动状态无缝续接（否则方向丢失，原地抖到自毁）。</summary>
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref startAbs, "startAbs");
            Scribe_Values.Look(ref dir, "dir");
            Scribe_Values.Look(ref rollProgress, "rollProgress", 0f);
            Scribe_Values.Look(ref cellsCrossed, "cellsCrossed", 0);
            Scribe_Values.Look(ref ticksPerCell, "ticksPerCell", 2.4f);
            Scribe_Values.Look(ref damageLeft, "damageLeft", 40f);
            Scribe_References.Look(ref lastHit, "lastHit");
            Scribe_References.Look(ref instigator, "instigator");
            // 极旧存档（本节未引入前）没有方向字段：dir 归零后 Tick 会推进 cellsCrossed 至上限自毁，不卡死
        }

        protected override void Tick()
        {
            base.Tick();
            if (cellsCrossed >= MaxRollCells)
            {
                Destroy(DestroyMode.Vanish);
                return;
            }
            rollProgress += 1f / ticksPerCell;   // 连续前进：每 tick 前进 1/ticksPerCell 格
            while (rollProgress >= cellsCrossed + 1 && Spawned && !Destroyed)
            {
                AdvanceOneCell();
            }
        }

        private void AdvanceOneCell()
        {
            Map map = Map;
            if (map == null || !Spawned || Destroyed)
            {
                return;
            }
            Vector3 arrivePos = startAbs + dir * (cellsCrossed + 1);
            IntVec3 arrivedCell = arrivePos.ToIntVec3();
            if (!arrivedCell.InBounds(map))
            {
                FleckMaker.Static(arrivePos + new Vector3(0f, 0.1f, 0f), map, FleckDefOf.DustPuffThick, 0.8f);
                Destroy(DestroyMode.Vanish);
                return;
            }

            // 撞建筑：撞击伤害 ×1.5（建筑加成）+ 减速；砸烂则带着损失继续滚，砸不烂就停
            List<Thing> things = map.thingGrid.ThingsListAt(arrivedCell);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is Building b && !b.Destroyed)
                {
                    float dmg = Mathf.Max(8f, damageLeft * Projectile_BombardCannonball.BuildingDamageBonus);
                    b.TakeDamage(new DamageInfo(DamageDefOf.Crush, dmg, 0.35f, -1f, instigator));
                    FleckMaker.Static(b.DrawPos + new Vector3(0f, 0.2f, 0f), map, FleckDefOf.DustPuffThick, 1.2f);
                    ticksPerCell = Mathf.Min(MaxTicksPerCell, ticksPerCell + 3);
                    if (!b.Destroyed)
                    {
                        // 撞不烂：炮弹动能耗尽停住
                        FleckMaker.Static(arrivePos + new Vector3(0f, 0.1f, 0f), map, FleckDefOf.DustPuffThick, 1.0f);
                        Destroy(DestroyMode.Vanish);
                        return;
                    }
                    damageLeft *= 0.55f;   // 砸穿建筑：动能损失
                    break;
                }
            }

            // 停滚条件：格内仍被堵（不可摧毁的填充物）/ 进屋顶
            if (arrivedCell.Filled(map) || map.roofGrid.Roofed(arrivedCell))
            {
                FleckMaker.Static(arrivePos + new Vector3(0f, 0.1f, 0f), map, FleckDefOf.DustPuffThick, 0.8f);
                Destroy(DestroyMode.Vanish);
                return;
            }
            if (Position != arrivedCell)
            {
                Position = arrivedCell;
            }
            cellsCrossed++;
            ticksPerCell = Mathf.Min(MaxTicksPerCell, ticksPerCell + 1);   // 惯性衰减：越滚越慢
            FleckMaker.Static(arrivePos + new Vector3(0f, 0.1f, 0f), map, FleckDefOf.DustPuff, 0.5f);

            // 湿地减速：滚进沼泽/水立刻吃掉大量动能（泥水拖拽铁球）。
            // 判定走地形 tag 数组查询（Terrain_Water.xml：WaterBase→tag Water，Marsh→tag WaterMarshy），
            // 每跨一格一次 TerrainAt 数组访问，零分配。
            TerrainDef td = arrivedCell.GetTerrain(map);
            if (td != null && td.tags != null)
            {
                if (td.tags.Contains("WaterMarshy"))
                {
                    // 沼泽：立刻明显减速
                    ticksPerCell = Mathf.Min(MaxTicksPerCell, ticksPerCell + 5);
                    FleckMaker.Static(arrivePos + new Vector3(0f, 0.1f, 0f), map, FleckDefOf.DustPuffThick, 0.9f);
                }
                else if (td.tags.Contains("Water"))
                {
                    // 水面：拖拽更狠
                    ticksPerCell = Mathf.Min(MaxTicksPerCell, ticksPerCell + 7);
                    FleckMaker.Static(arrivePos + new Vector3(0f, 0.1f, 0f), map, FleckDefOf.DustPuffThick, 1.0f);
                }
            }

            // 碾压植被（树也有血条）：只砸炮弹实际滚过的格（与 0.5 格实心弹体视觉判定一致）。
            // 植被不挡炮弹、不砸烂不停，只吃动能；TreesListAt 是同一份数组的数组读，零分配。
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is Plant pl && !pl.Destroyed)
                {
                    pl.TakeDamage(new DamageInfo(DamageDefOf.Crush, Mathf.Max(8f, damageLeft * 0.8f), 0.35f, -1f, instigator));
                    damageLeft *= 0.85f;   // 植被吃动能（比建筑轻）
                    ticksPerCell = Mathf.Min(MaxTicksPerCell, ticksPerCell + 1);
                    break;
                }
            }

            // 撞人：钝击（伤害递减）+ 减速，每个小人只撞一次；灼热弹对机械族 ×1.3
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is Pawn p && p != lastHit && !p.Dead)
                {
                    float mechMult = p.RaceProps.IsMechanoid ? Projectile_BombardCannonball.MechDamageBonus : 1f;
                    float dmg = Mathf.Max(8f, damageLeft) * mechMult;
                    DamageInfo di = new DamageInfo(DamageDefOf.Crush, dmg, 0.35f, -1f, instigator);
                    p.TakeDamage(di);
                    // 撞击踉跄 + 尘土 + 减速
                    p.stances?.stagger?.StaggerFor(35);
                    FleckMaker.Static(p.DrawPos + new Vector3(0f, 0.2f, 0f), map, FleckDefOf.DustPuffThick, 1.0f);
                    damageLeft *= 0.55f;
                    ticksPerCell = Mathf.Min(MaxTicksPerCell, ticksPerCell + 3);
                    lastHit = p;
                    break;
                }
            }
        }

        public override Vector3 DrawPos
        {
            get
            {
                // 连续滚动插值：每 tick 前进 dir/ticksPerCell，无跳格（y 取基类高度保持图层正确）
                Vector3 p = startAbs + dir * rollProgress;
                Vector3 v = base.DrawPos;
                v.x = p.x;
                v.z = p.z;
                return v;
            }
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip)
        {
            // 恒定小号（1.7 画法：GridPlane 尺寸即缩放），平滑插值位置
            float s = Projectile_BombardCannonball.BallDrawSize;
            Graphics.DrawMesh(MeshPool.GridPlane(new Vector2(s, s)), DrawPos, Quaternion.identity, Graphic.MatSingle, 0);
            Comps_PostDraw();
        }
    }
}
