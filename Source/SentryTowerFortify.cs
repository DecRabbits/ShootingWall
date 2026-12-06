using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ShootingWall
{
    /// <summary>
    /// 逐塔科技状态组件：挂在两塔的 def comps 上。
    /// 1.7 Thing.TakeDamage 非 virtual 拦不了伤害，加固的耐久 ×1.3 从 stat 侧注入——
    /// GetStatFactor 对 MaxHitPoints 返回 ×1.3（塔已购入加固工事时）。
    /// 购买状态本体存在 Building_TurretGun_Sentry 上（位掩码随存档持久化），组件只做只读转发。
    /// </summary>
    public class CompProperties_Fortify : CompProperties
    {
        public CompProperties_Fortify()
        {
            compClass = typeof(Comp_Fortify);
        }
    }

    public class Comp_Fortify : ThingComp
    {
        public override float GetStatFactor(StatDef stat)
        {
            if (stat == StatDefOf.MaxHitPoints
                && parent is Building_TurretGun_Sentry tw && tw.HasUpgrade(TowerUpgradeIdx.Fortify))
            {
                return 1.3f;
            }
            return base.GetStatFactor(stat);
        }
    }

    /// <summary>
    /// 逐塔科技施工的找活器：扫描有施工中科技的本 mod 塔（研究解锁 && 购买已下单 && 材料库存够缺口），
    /// 指派建筑工种殖民者前去。流程与原版建造蓝图一致：施工者自己取料-送料-施工，进度存塔实例，中断后下一个人接着干。
    /// 性能：照抄原版 WorkGiver_CleanFilth 四件套——宽 request（保留强制优先路径）+ 窄候选列表
    /// （PotentialWorkThingsGlobal）+ 活动列表空则 ShouldSkip 短路 + region BFS 从 30 压到 4。
    /// 原先只给 BuildingArtificial 宽 group，找不到活时引擎会退回全图建筑列表逐个 CanReach + HasJobOnThing。
    /// </summary>
    public class WorkGiver_TowerUpgrade : WorkGiver_Scanner
    {
        // 保留宽 request：1.7 GiverTryGiveJobPrioritized 用 request.Accepts 过滤强制指派目标，
        // 改成 Undefined/Nothing 会让玩家右键强制指派施工失效（原版 CleanFilth 也保留宽 request）。
        public override ThingRequest PotentialWorkThingRequest =>
            ThingRequest.ForGroup(ThingRequestGroup.BuildingArtificial);

        public override int MaxRegionsToScanBeforeGlobalSearch => 4;

        // 静态复用列表，零分配。1.7 主线程单线程，引擎同步枚举完才返回，不存在跨 pawn 交错重入。
        private static readonly List<Thing> pendingTowers = new List<Thing>(8);
        private static ThingDef sentryDef;
        private static ThingDef bombardDef;

        private static ThingDef SentryDef => sentryDef ??= DefDatabase<ThingDef>.GetNamedSilentFail("Turret_SentryTower");
        private static ThingDef BombardDef => bombardDef ??= DefDatabase<ThingDef>.GetNamedSilentFail("Turret_BombardTower");

        // def 未加载时退化成 Nothing（ThingsMatching 返回空表），不把 null 交给 ForDef。
        private static ThingRequest ReqFor(ThingDef def) =>
            def == null ? ThingRequest.ForGroup(ThingRequestGroup.Nothing) : ThingRequest.ForDef(def);

        private static bool IsPending(Thing t) =>
            t is Building_TurretGun_Sentry tw && !t.Destroyed && tw.WantsUpgradeWork;

        private static bool AnyPending(Map map)
        {
            foreach (Thing t in map.listerThings.ThingsMatching(ReqFor(SentryDef)))
            {
                if (IsPending(t)) return true;
            }
            foreach (Thing t in map.listerThings.ThingsMatching(ReqFor(BombardDef)))
            {
                if (IsPending(t)) return true;
            }
            return false;
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            Map map = pawn.Map;
            pendingTowers.Clear();
            foreach (Thing t in map.listerThings.ThingsMatching(ReqFor(SentryDef)))
            {
                if (IsPending(t)) pendingTowers.Add(t);
            }
            foreach (Thing t in map.listerThings.ThingsMatching(ReqFor(BombardDef)))
            {
                if (IsPending(t)) pendingTowers.Add(t);
            }
            return pendingTowers;
        }

        public override PathEndMode PathEndMode => PathEndMode.Touch;

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            return !TowerUpgrades.AnyUnlocked() || !AnyPending(pawn.Map);
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (t is not Building_TurretGun_Sentry tw || !tw.WantsUpgradeWork)
            {
                return false;
            }
            if (tw.Map != pawn.Map)
            {
                return false;
            }
            if (!pawn.CanReserve(t, 1, -1, null, forced))
            {
                return false;
            }
            // 材料已全部到位 → 直接接施工活；待料中但全图库存够缺口 → 接活并先走取料-送料循环
            // （两者都不满足才不派工：库存不够时不空跑，等补给到货后 MatStockAvailable 变 true 自然恢复）
            return tw.MatsDelivered || tw.MatStockAvailable;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            return JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("ShootingWall_TowerUpgrade"), t);
        }
    }

    /// <summary>
    /// 逐塔科技施工任务（原版蓝图同款）：下单后施工者自动取料-送料（可多趟），料齐后逐 tick 施工至完成。
    /// 待料阶段该塔不会被派工（库存足够时才接活）；中断可续：已送料数与施工进度都存塔实例。
    /// </summary>
    public class JobDriver_TowerUpgrade : JobDriver
    {
        private Building_TurretGun_Sentry Tower => TargetA.Thing as Building_TurretGun_Sentry;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(TargetA, job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(TargetIndex.A);
            this.FailOn(delegate
            {
                Building_TurretGun_Sentry tw = Tower;
                return tw == null || !tw.WantsUpgradeWork;
            });

            Toil work = CreateWorkToil();
            Toil gotoStack = null;

            // 取料-送货循环入口：料齐则跳去施工；否则找最近缺口材料堆
            Toil decide = new Toil();
            decide.initAction = delegate
            {
                Building_TurretGun_Sentry tw = Tower;
                if (tw == null)
                {
                    return;
                }
                if (tw.MatsDelivered)
                {
                    pawn.jobs.curDriver.JumpToToil(work);
                    return;
                }
                int idx = tw.ActiveUpgrade;
                Thing stack = null;
                for (int slot = 0; slot < 2 && stack == null; slot++)
                {
                    int rem = tw.MatRemaining(idx, slot);
                    if (rem <= 0)
                    {
                        continue;
                    }
                    ThingDef d = TowerUpgrades.MatDef(idx, slot);
                    if (d == null)
                    {
                        continue;
                    }
                    stack = GenClosest.ClosestThingReachable(pawn.Position, pawn.Map,
                        ThingRequest.ForDef(d), PathEndMode.OnCell, TraverseParms.For(pawn),
                        9999f, s => !s.IsForbidden(pawn) && pawn.CanReserve(s));
                }
                if (stack == null)
                {
                    // 全图找不到可达材料堆（库存不够/够但不可达）：退出任务，进度与已送料保留，之后找活器重新评估
                    pawn.jobs.EndCurrentJob(JobCondition.Incompletable, true);
                    return;
                }
                job.SetTarget(TargetIndex.B, stack);
                pawn.Reserve(stack, job, 1, -1);
                pawn.jobs.curDriver.JumpToToil(gotoStack);
            };
            yield return decide;

            gotoStack = Toils_Goto.GotoThing(TargetIndex.B, PathEndMode.ClosestTouch)
                .FailOnDestroyedOrNull(TargetIndex.B);
            yield return gotoStack;

            // 按缺口量取料（原版 TryStartCarry：从堆里拆出需要的数量）
            Toil carry = new Toil();
            carry.initAction = delegate
            {
                Building_TurretGun_Sentry tw = Tower;
                Thing stack = TargetB.Thing;
                if (tw == null || stack == null || stack.Destroyed)
                {
                    return;
                }
                int idx = tw.ActiveUpgrade;
                int slot = TowerUpgrades.MatDef(idx, 0) == stack.def ? 0 : 1;
                int take = Mathf.Min(tw.MatRemaining(idx, slot), stack.stackCount);
                if (take > 0)
                {
                    pawn.carryTracker.TryStartCarry(stack, take);
                }
                // 取料失败（料被别人搬走/堆没了）：回到循环入口重新评估
                if (take <= 0 || pawn.carryTracker.CarriedThing == null)
                {
                    pawn.jobs.curDriver.JumpToToil(decide);
                }
            };
            yield return carry;

            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch)
                .FailOnDestroyedOrNull(TargetIndex.A);

            // 送料入库：按携带物 def 对号入座，入库即销毁，超过需求按需求截断
            Toil deposit = new Toil();
            deposit.initAction = delegate
            {
                Building_TurretGun_Sentry tw = Tower;
                Thing carried = pawn.carryTracker.CarriedThing;
                if (tw == null || carried == null)
                {
                    return;
                }
                int slot = TowerUpgrades.MatDef(tw.ActiveUpgrade, 0) == carried.def ? 0 : 1;
                tw.ReceiveMat(slot, carried.stackCount);
                pawn.carryTracker.DestroyCarriedThing();
                FleckMaker.Static(tw.DrawPos + new Vector3(0f, 0.4f, 0f), tw.Map, FleckDefOf.DustPuff, 0.6f);
            };
            yield return deposit;

            yield return Toils_Jump.Jump(decide);

            yield return work;
        }

        private Toil CreateWorkToil()
        {
            Toil work = new Toil();
            work.tickAction = delegate
            {
                Building_TurretGun_Sentry tw = Tower;
                if (tw == null)
                {
                    ReadyForNextToil();
                    return;
                }
                tw.DoUpgradeWork(pawn);
                pawn.skills?.Learn(SkillDefOf.Construction, 0.03f);
                if (!tw.WantsUpgradeWork)
                {
                    ReadyForNextToil();
                }
            };
            work.FailOnDestroyedOrNull(TargetIndex.A);
            work.defaultCompleteMode = ToilCompleteMode.Never;
            return work;
        }
    }
}
