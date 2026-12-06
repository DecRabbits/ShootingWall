using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ShootingWall
{
    /// <summary>
    /// 枪塔建筑：在原版 Building_TurretGun 基础上增加：
    /// 1) 每塔独立外观皮肤（ExposeData 持久化）
    /// 2) 开发者强制射击指令（mod 设置默认关 + DevMode 双门控）
    /// 3) 舱室载人系统：殖民者收进塔内（隐形、受保护），塔在自带光束自动火力之外，
    ///    代理操作者手中枪支开火（射程/伤害/冷却/弹种/音效全部取自小人装备，经验归小人）。
    /// </summary>
    public class Building_TurretGun_Sentry : Building_TurretGun, IThingHolder
    {
        // ---------- 每塔皮肤 ----------
        private int skinIdx;

        public int SkinIdx => skinIdx;

        public string SkinPath
        {
            get
            {
                string[] paths = SentryTowerSkins.PathsFor(def.defName);
                return paths[skinIdx >= 0 && skinIdx < paths.Length ? skinIdx : 0];
            }
        }

        /// <summary>是否开放舱室载人（炮塔关闭：无进入/离开按钮，也不跑代理火力）。</summary>
        public virtual bool SupportsManning => true;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref skinIdx, "skinIdx", 0);
            Scribe_Values.Look(ref upgradeMask, "upgradeMask", 0);
            Scribe_Values.Look(ref activeUpgrade, "activeUpgrade", -1);
            Scribe_Values.Look(ref upgradeWorkLeft, "upgradeWorkLeft", 0f);
            Scribe_Values.Look(ref deliveredMat1, "deliveredMat1", 0);
            Scribe_Values.Look(ref deliveredMat2, "deliveredMat2", 0);
            // 旧存档迁移：加固状态/进度原先存独立字段（fortified / fortifyWorkLeft）
            bool oldFortified = false;
            float oldFortifyWork = 0f;
            Scribe_Values.Look(ref oldFortified, "fortified", false);
            Scribe_Values.Look(ref oldFortifyWork, "fortifyWorkLeft", 0f);
            // 旧存档迁移：上一版"开工即扣料"（upgradeMatsTaken）→ 视为材料已全部到位
            bool oldMatsTaken = false;
            Scribe_Values.Look(ref oldMatsTaken, "upgradeMatsTaken", false);
            Scribe_Values.Look(ref linkBoost, "linkBoost", false);
            Scribe_Deep.Look(ref innerContainer, "innerContainer", this);
            // 旧存档没有 innerContainer 节点时 Scribe_Deep 会把它置 null，这里重建，避免每 tick NRE
            if (Scribe.mode == LoadSaveMode.PostLoadInit && innerContainer == null)
            {
                innerContainer = new ThingOwner<Pawn>(this);
            }
            // 旧存档迁移：已加固 → 位掩码置位；旧加固施工中断 → 迁移为施工中的加固任务
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (oldFortified)
                {
                    upgradeMask |= 1 << TowerUpgradeIdx.Fortify;
                }
                if (oldFortifyWork > 0f && activeUpgrade < 0 && !HasUpgrade(TowerUpgradeIdx.Fortify))
                {
                    activeUpgrade = TowerUpgradeIdx.Fortify;
                    upgradeWorkLeft = oldFortifyWork;
                }
                if (oldMatsTaken && activeUpgrade >= 0)
                {
                    deliveredMat1 = TowerUpgrades.MatCount(activeUpgrade, 0);
                    deliveredMat2 = TowerUpgrades.MatCount(activeUpgrade, 1);
                }
                // 读档：容器已从存档恢复，重建全灭判定豁免登记
                UpdatePawnHolderRegistration();
            }
        }

        /// <summary>本塔当前皮肤贴图（每实例独立，不影响 def 与其他塔）。</summary>
        public override Graphic Graphic => SentryTowerSkins.GetGraphic(def.defName, skinIdx);

        /// <summary>切换本塔外观并重绘本塔占用格的地图网格（原版 DirtyMapMesh = Things flag 遍历占用格）。</summary>
        public void SetSkin(int idx)
        {
            int count = SentryTowerSkins.PathsFor(def.defName).Length;
            if (idx < 0 || idx >= count || idx == skinIdx)
            {
                return;
            }
            skinIdx = idx;
            if (Spawned)
            {
                DirtyMapMesh(Map);
            }
        }

        // ---------- 舱室载人 ----------
        private ThingOwner<Pawn> innerContainer;

        // ---------- 逐塔可购科技（研究解锁资格 → gizmo 购买下单 → 石匠施工实装） ----------
        // 加固/瞭望镜/炮组操练三选自 TowerUpgrades 表；状态位掩码持久化，进度中断可续。
        private int upgradeMask;                 // bit i = 科技 i 已实装
        private int activeUpgrade = -1;          // 施工中科技的索引（-1 = 无）
        private float upgradeWorkLeft;
        private int deliveredMat1;               // 材料 1 已搬运到位数（原版蓝图式：搬运工送齐后建造工才开工）
        private int deliveredMat2;

        public bool HasUpgrade(int idx) => (upgradeMask & (1 << idx)) != 0;

        public int ActiveUpgrade => activeUpgrade;

        /// <summary>有科技在施工中：找活器据此派石匠。</summary>
        public bool WantsUpgradeWork => activeUpgrade >= 0 && TowerUpgrades.Unlocked(activeUpgrade);

        public float UpgradeProgress
        {
            get
            {
                if (activeUpgrade < 0)
                {
                    return 0f;
                }
                float total = TowerUpgrades.All[activeUpgrade].WorkTotal;
                return Mathf.Clamp01(1f - upgradeWorkLeft / Mathf.Max(1f, total));
            }
        }

        /// <summary>本科技还缺的材料数（>0 = 搬运工需要送料）。</summary>
        public int MatRemaining(int idx, int slot)
        {
            return Mathf.Max(0, TowerUpgrades.MatCount(idx, slot) - (slot == 0 ? deliveredMat1 : deliveredMat2));
        }

        /// <summary>搬运工送料入库（入库即销毁，按需求数截断）。</summary>
        public void ReceiveMat(int slot, int count)
        {
            int need = activeUpgrade >= 0 ? TowerUpgrades.MatCount(activeUpgrade, slot) : 0;
            if (slot == 0)
            {
                deliveredMat1 = Mathf.Min(need, deliveredMat1 + count);
            }
            else
            {
                deliveredMat2 = Mathf.Min(need, deliveredMat2 + count);
            }
        }

        /// <summary>材料是否全部到位（到位后建造工才接施工活）。</summary>
        public bool MatsDelivered
        {
            get
            {
                if (activeUpgrade < 0)
                {
                    return true;
                }
                return MatRemaining(activeUpgrade, 0) <= 0 && MatRemaining(activeUpgrade, 1) <= 0;
            }
        }

        /// <summary>待料阶段进度（已送/总需，无第二种材料时只看第一种）。</summary>
        public float MatProgress
        {
            get
            {
                if (activeUpgrade < 0)
                {
                    return 1f;
                }
                int need1 = TowerUpgrades.MatCount(activeUpgrade, 0);
                int need2 = TowerUpgrades.MatCount(activeUpgrade, 1);
                if (need2 <= 0)
                {
                    return need1 <= 0 ? 1f : Mathf.Clamp01((float)deliveredMat1 / need1);
                }
                return Mathf.Clamp01(((float)deliveredMat1 / need1 + (float)deliveredMat2 / need2) * 0.5f);
            }
        }

        /// <summary>全图材料库存是否够本单需求（gizmo 标签提示用，下单不再设卡）。</summary>
        public bool HasUpgradeMaterials(int idx)
        {
            Map map = Map;
            if (map == null || map.resourceCounter == null)
            {
                return false;
            }
            for (int slot = 0; slot < 2; slot++)
            {
                ThingDef d = TowerUpgrades.MatDef(idx, slot);
                if (d != null && map.resourceCounter.GetCount(d) < TowerUpgrades.MatCount(idx, slot))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>购买下单：设置施工中科技。原版蓝图式——下单不看库存，搬运工送齐材料后建造工才开工。</summary>
        public void RequestUpgrade(int idx)
        {
            if (idx < 0 || idx >= TowerUpgradeIdx.Count || HasUpgrade(idx) || activeUpgrade >= 0)
            {
                return;
            }
            if (!TowerUpgrades.Unlocked(idx))
            {
                Messages.Message("SW_NotResearched".Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }
            activeUpgrade = idx;
            upgradeWorkLeft = TowerUpgrades.All[idx].WorkTotal;
            deliveredMat1 = 0;
            deliveredMat2 = 0;
            string tip = HasUpgradeMaterials(idx) ? "" : "SW_MatsShortTip".Translate();
            Messages.Message("SW_UpgradeOrdered".Translate(LabelShortCap, TowerUpgrades.All[idx].Label, tip),
                MessageTypeDefOf.PositiveEvent, false);
        }

        public void DoUpgradeWork(Pawn worker)
        {
            if (activeUpgrade < 0 || Map == null)
            {
                return;
            }
            upgradeWorkLeft -= worker?.GetStatValue(StatDefOf.ConstructionSpeed) ?? 1f;
            if (upgradeWorkLeft <= 0f)
            {
                CompleteUpgrade();
            }
        }

        /// <summary>施工完成：实装科技。加固的耐久 ×1.3 由 Comp_Fortify 的 GetStatFactor 注入
        /// （1.7 Thing.TakeDamage 非 virtual），完成时把当前血量同步补足新增额。</summary>
        public void CompleteUpgrade()
        {
            if (activeUpgrade < 0)
            {
                return;
            }
            int idx = activeUpgrade;
            float before = MaxHitPoints;               // 实装前耐久（无因子）
            upgradeMask |= 1 << idx;
            activeUpgrade = -1;
            upgradeWorkLeft = 0f;
            deliveredMat1 = 0;
            deliveredMat2 = 0;
            if (idx == TowerUpgradeIdx.Fortify)
            {
                float after = MaxHitPoints;            // 位掩码已置位，Comp 见加固完成返回 ×1.3
                HitPoints = Mathf.RoundToInt(Mathf.Min(after, HitPoints + Mathf.Max(1, after - before)));
            }
            FleckMaker.Static(DrawPos + new Vector3(0f, 0.5f, 0f), Map, FleckDefOf.DustPuffThick, 1.6f);
            Messages.Message("SW_UpgradeDone".Translate(LabelShortCap, TowerUpgrades.All[idx].DoneMsg),
                new TargetInfo(Position, Map), MessageTypeDefOf.PositiveEvent, false);
        }

        /// <summary>全图材料库存是否足够本单所有缺口（找活器廉价预检，防止无料空跑）。</summary>
        public bool MatStockAvailable
        {
            get
            {
                if (activeUpgrade < 0)
                {
                    return false;
                }
                Map map = Map;
                if (map == null || map.resourceCounter == null)
                {
                    return false;
                }
                for (int slot = 0; slot < 2; slot++)
                {
                    int rem = MatRemaining(activeUpgrade, slot);
                    if (rem <= 0)
                    {
                        continue;
                    }
                    ThingDef d = TowerUpgrades.MatDef(activeUpgrade, slot);
                    if (d == null || map.resourceCounter.GetCount(d) < rem)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        // ---------- 双塔联动（+5% 射程） ----------
        // 距离 ≥7（盲区外）且双向 ≤ 自身射程；每塔每 120 tick 重算，平时读缓存布尔。
        private int linkCheckTimer;
        private bool linkBoost;

        public bool LinkBoost => linkBoost;

        // ---------- 双塔科技：全局供应链乘数 ----------

        /// <summary>开火冷却：炮组操练逐塔 ×0.85（原版 BurstCooldownTime 是虚方法，直接乘）。</summary>
        protected override float BurstCooldownTime()
        {
            return base.BurstCooldownTime() * (HasUpgrade(TowerUpgradeIdx.Drill) ? ShootingWallTech.DrillCooldownMult : 1f);
        }

        // ---------- 舱室载人 ----------

        // 代理开火状态机
        private int proxyCooldownTicksLeft;
        private int proxyBurstShotsLeft;
        private int proxyBurstTickGap;
        private int proxyScanTimer;               // 索敌节流：无目标时每 30 tick 扫一次
        private LocalTargetInfo proxyTarget = LocalTargetInfo.Invalid;
        private Pawn proxyOperator;               // 当前操作者（换人检测：连发状态与目标随武器归属，须重置）

        public Building_TurretGun_Sentry()
        {
            innerContainer = new ThingOwner<Pawn>(this);
        }

        public bool Occupied => GetContainer().Count > 0;

        public Pawn InnerPawn
        {
            get
            {
                ThingOwner<Pawn> c = GetContainer();
                return c.Count > 0 ? (Pawn)c[0] : null;
            }
        }

        /// <summary>容器惰性兜底：任何情况下不为 null（存档兼容 / 反序列化顺序问题的保险）。</summary>
        private ThingOwner<Pawn> GetContainer()
        {
            if (innerContainer == null)
            {
                innerContainer = new ThingOwner<Pawn>(this);
            }
            return innerContainer;
        }

        public ThingOwner GetDirectlyHeldThings()
        {
            return GetContainer();
        }

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, innerContainer);
        }

        // ---------- 全灭判定豁免（GameEnder 修复） ----------

        /// <summary>
        /// 塔内容器不是原版"可弹出舱体"，GameEnder.CheckOrUpdateGameOver 数不到塔里的殖民者，
        /// 全员进塔会被误判"殖民者全灭"开 400 tick 倒计时弹失败结局。
        /// 这里维护一个"可能有人的塔"静态登记表，Harmony 后缀在判定翻 true 时来查。
        /// 开销：进/出塔各一次登记（列表长度=塔数）；查询只在 gameEnding=true 的罕见瞬间发生。
        /// </summary>
        private static readonly List<Building_TurretGun_Sentry> pawnHoldingTowers = new List<Building_TurretGun_Sentry>();

        public static bool AnyFreeColonistInsideTower
        {
            get
            {
                for (int i = 0; i < pawnHoldingTowers.Count; i++)
                {
                    Building_TurretGun_Sentry t = pawnHoldingTowers[i];
                    // 查询时重新验证：塔存活着、容器真有人、且是活的自由殖民者（登记表只保证"可能有"）
                    if (t != null && !t.Destroyed && t.Occupied && t.InnerPawn is Pawn p && !p.Dead && p.IsFreeColonist)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>容器内容变化后同步登记状态（进塔/弹出/销毁/读档四个入口都调）。</summary>
        private void UpdatePawnHolderRegistration()
        {
            if (GetContainer().Count > 0)
            {
                if (!pawnHoldingTowers.Contains(this))
                {
                    pawnHoldingTowers.Add(this);
                }
            }
            else
            {
                pawnHoldingTowers.Remove(this);
            }
        }

        /// <summary>塔身贴图已自带炮座，不再绘制原版顶部旋转小炮管。</summary>
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            Graphic.Draw(drawLoc, flip ? Rotation.Opposite : Rotation, this);
        }

        /// <summary>
        /// 树同款动态影子：Graphic_Single 不会走 Graphic_Indexed 的 ShadowGraphic 绘制路径，
        /// shadowData 挂在 def 上默认没人渲染。这里仿 Plant.Print 把 shadowData 烘焙进地图网格，
        /// SunShadow 着色器按太阳方向剪切裙边（alpha = volume.y），影子随太阳移动。
        /// offset 不随塔朝向旋转、网格传 Rot4.North，与 Plant.Print 语义一致。
        /// </summary>
        public override void Print(SectionLayer layer)
        {
            base.Print(layer);
            ShadowData sd = def.graphicData?.shadowData;
            if (sd != null)
            {
                Vector3 center = DrawPos + sd.offset;
                center.y = AltitudeLayer.Shadows.AltitudeFor();
                Printer_Shadow.PrintShadow(layer, center, sd, Rot4.North);
            }
        }

        // ---------- 载入 / 撤出 ----------

        /// <summary>
        /// 右键浮窗入口：征召中的本方殖民者右键本塔可直接下单入塔（原版 Thing.GetFloatMenuOptions 虚方法）。
        /// 未征召仍走塔上的"进入炮塔"指派 gizmo，两个入口互不干扰。
        /// </summary>
        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn pawn)
        {
            foreach (FloatMenuOption o in base.GetFloatMenuOptions(pawn))
            {
                yield return o;
            }
            if (!SupportsManning || pawn == null || !pawn.Spawned || pawn.Dead)
            {
                yield break;
            }
            // 只对征召中的本方人类殖民者出选项（按用户要求：征召小人右键选菜单进塔）
            if (!pawn.Drafted || pawn.Faction != Faction.OfPlayer || !pawn.RaceProps.Humanlike)
            {
                yield break;
            }
            string label = "SW_EnterTower".Translate(LabelShortCap);
            if (Occupied)
            {
                yield return new FloatMenuOption("SW_EnterOccupied".Translate(label), null);
                yield break;
            }
            if (pawn.Downed)
            {
                yield break;
            }
            if (!pawn.CanReach(this, PathEndMode.Touch, Danger.Deadly, canBashDoors: false, canBashFences: false))
            {
                yield return new FloatMenuOption("SW_EnterUnreachable".Translate(label), null);
                yield break;
            }
            yield return new FloatMenuOption(label, delegate
            {
                Job job = JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("ShootingWall_EnterSentryTower"), this);
                pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            });
        }

        public bool TryAcceptPawn(Pawn p)
        {
            if (Occupied || p == null || p.Dead || !p.Spawned || p.Downed)
            {
                return false;
            }
            p.jobs?.ClearQueuedJobs();
            p.DeSpawn();
            bool accepted = GetContainer().TryAdd(p);
            if (accepted)
            {
                UpdatePawnHolderRegistration();
            }
            return accepted;
        }

        public void EjectPawn()
        {
            if (!Occupied || Map == null)
            {
                return;
            }
            Pawn p = InnerPawn;
            innerContainer.TryDropAll(Position, Map, ThingPlaceMode.Near);
            UpdatePawnHolderRegistration();
            if (p != null && !p.Dead)
            {
                Messages.Message("SW_LeftTower".Translate(p.LabelShortCap), p, MessageTypeDefOf.PositiveEvent, false);
            }
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            // 塔被拆/被打爆：弹出操作者保命
            if (GetContainer().Count > 0 && Map != null)
            {
                innerContainer.TryDropAll(Position, Map, ThingPlaceMode.Near);
            }
            pawnHoldingTowers.Remove(this);
            base.Destroy(mode);
        }

        // ---------- 代理火力：小人枪 ----------

        protected override void Tick()
        {
            base.Tick();
            // 联动状态低频重算（120 tick/次），平时只读缓存布尔
            if (--linkCheckTimer <= 0)
            {
                linkCheckTimer = 120;
                linkBoost = ShootingWallTech.ComputeLink(this);
            }
            if (!SupportsManning)
            {
                return;
            }
            Pawn p = InnerPawn;
            if (p == null || p.Dead || !p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
            {
                return;
            }
            // 操作者更换（离塔后再进人）：清空连发/冷却/目标——这些状态属于上一人手中的武器
            if (p != proxyOperator)
            {
                proxyOperator = p;
                proxyBurstShotsLeft = 0;
                proxyCooldownTicksLeft = 0;
                proxyTarget = LocalTargetInfo.Invalid;
            }
            Verb pv = p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            if (pv == null || pv.verbProps?.defaultProjectile == null)
            {
                return;   // 无枪 / 近战武器：只有塔光束
            }
            // 连发中
            if (proxyBurstShotsLeft > 0)
            {
                if (--proxyBurstTickGap <= 0)
                {
                    FireProxyShot(p, pv);
                    proxyBurstShotsLeft--;
                    proxyBurstTickGap = Mathf.Max(1, pv.verbProps.ticksBetweenBurstShots);
                }
                return;
            }
            // 冷却中
            if (proxyCooldownTicksLeft > 0)
            {
                proxyCooldownTicksLeft--;
                return;
            }
            // 找目标（小人枪射程内、露天、视线清晰）——每 30 tick 扫一次，
            // 避免"冷却结束但目标不可打（如墙后）"时每 tick 对全部敌人做逐格视线检测导致周期性卡顿
            if (--proxyScanTimer <= 0)
            {
                proxyScanTimer = 30;
                proxyTarget = FindProxyTarget(pv);
                if (proxyTarget.IsValid)
                {
                    proxyBurstShotsLeft = Mathf.Max(1, pv.verbProps.burstShotCount);
                    proxyBurstTickGap = 0;
                    // 连发结束后进入冷却：小枪冷却（1.7 为秒制 defaultCooldownTime）+ 瞄准时间
                    proxyCooldownTicksLeft = Mathf.Max(1, Mathf.RoundToInt(pv.verbProps.defaultCooldownTime * 60f))
                        + Mathf.RoundToInt(pv.verbProps.warmupTime * 60f);
                }
            }
        }

        private LocalTargetInfo FindProxyTarget(Verb pv)
        {
            Map map = Map;
            if (map == null)
            {
                return LocalTargetInfo.Invalid;
            }
            float rSq = pv.verbProps.range * pv.verbProps.range;
            Thing best = null;
            float bestDist = float.MaxValue;
            foreach (Thing t in map.attackTargetsCache.TargetsHostileToColony)
            {
                if (t == null || !t.Spawned)
                {
                    continue;
                }
                float dSq = (t.Position - Position).LengthHorizontalSquared;
                if (dSq > rSq || dSq >= bestDist)
                {
                    continue;
                }
                // 与塔光束同款规则：不打室内；小人枪是实弹会被墙挡，所以目标必须视线可达
                if (map.roofGrid.Roofed(t.Position))
                {
                    continue;
                }
                if (!GenSight.LineOfSight(Position, t.Position, map))
                {
                    continue;
                }
                best = t;
                bestDist = dSq;
            }
            return best != null ? new LocalTargetInfo(best) : LocalTargetInfo.Invalid;
        }

        private void FireProxyShot(Pawn p, Verb pv)
        {
            Map map = Map;
            if (map == null || !proxyTarget.IsValid)
            {
                return;
            }
            Projectile proj = (Projectile)ThingMaker.MakeThing(pv.verbProps.defaultProjectile);
            GenSpawn.Spawn(proj, Position, map);
            // 视觉起点 = 塔顶射击孔（与光束同锚点）
            Vector3 origin = DrawPos + Verb_ShootBeamDong.TurretTopOffset;
            proj.Launch(this, origin, proxyTarget, proxyTarget, ProjectileHitFlags.All, true, p.equipment.Primary);
            // 音效 / 枪口烟（继承小人枪）
            SoundDef snd = pv.verbProps.soundCast;
            if (snd != null)
            {
                Verse.Sound.SoundStarter.PlayOneShot(snd, new TargetInfo(Position, map));
            }
            FleckMaker.Static(origin + new Vector3(0f, 0.2f, 0f), map, FleckDefOf.DustPuffThick, 0.5f);
            // 射击经验归操作者
            p.skills?.Learn(SkillDefOf.Shooting, 22f);
        }

        // ---------- Gizmo / 信息 ----------

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo gizmo in base.GetGizmos())
            {
                yield return gizmo;
            }
            if (SupportsManning && !Occupied)
            {
                yield return new Command_Target
                {
                    defaultLabel = "SW_EnterTower".Translate(LabelShortCap),
                    defaultDesc = "SW_EnterTowerDesc".Translate(),
                    icon = TexCommand.Draft,
                    targetingParams = new TargetingParameters
                    {
                        canTargetPawns = true
                    },
                    action = delegate (LocalTargetInfo target)
                    {
                        Pawn p = target.Pawn;
                        if (p == null || !p.Spawned || p.Dead)
                        {
                            return;
                        }
                        if (p.Faction != Faction.OfPlayer || !p.RaceProps.Humanlike)
                        {
                            Messages.Message("SW_OnlyColonists".Translate(), MessageTypeDefOf.RejectInput, false);
                            return;
                        }
                        if (p.Downed)
                        {
                            Messages.Message("SW_PawnDowned".Translate(), MessageTypeDefOf.RejectInput, false);
                            return;
                        }
                        Job job = JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("ShootingWall_EnterSentryTower"), this);
                        p.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                    }
                };
            }
            else if (SupportsManning)
            {
                yield return new Command_Action
                {
                    defaultLabel = "SW_LeaveTower".Translate(),
                    defaultDesc = "SW_LeaveTowerDesc".Translate(),
                    icon = TexCommand.ReleaseAnimals,
                    action = delegate
                    {
                        EjectPawn();
                    }
                };
            }
            // 更换外观：哨戒塔 10 款 / 炮塔 正面+镜像，每座塔独立（Command_SelectTowerSkin 浮窗选择）
            yield return new Command_SelectTowerSkin
            {
                tower = this,
                defaultLabel = "SW_ChangeSkin".Translate(),
                defaultDesc = "SW_ChangeSkinDesc".Translate(),
                icon = ContentFinder<Texture2D>.Get(def.uiIconPath, true)
            };
            // 逐塔可购科技：研究解锁 → 每塔购买下单 → 石匠施工实装（加固/瞭望镜/炮组操练）
            for (int i = 0; i < TowerUpgradeIdx.Count; i++)
            {
                if (!TowerUpgrades.Unlocked(i))
                {
                    continue;
                }
                int idx = i;
                TowerUpgrades.Info info = TowerUpgrades.All[idx];
                if (HasUpgrade(idx))
                {
                    // 已完工：禁用态常驻 gizmo，悬停可见本项实际效果
                    yield return new Command_Action
                    {
                        defaultLabel = "SW_DoneSuffix".Translate(info.Label),
                        defaultDesc = "SW_EffectLine".Translate(info.Desc, info.Effect),
                        icon = TowerUpgrades.Icon(idx),
                        Disabled = true,
                        action = delegate
                        {
                        }
                    };
                    continue;
                }
                if (activeUpgrade == idx)
                {
                    // 施工中：只读指令。待料阶段显示材料到位进度，材料齐后显示施工进度
                    string prog = MatsDelivered
                        ? "SW_ConstructingPct".Translate(Mathf.RoundToInt(UpgradeProgress * 100f))
                        : "SW_AwaitingPct".Translate(Mathf.RoundToInt(MatProgress * 100f));
                    yield return new Command_Action
                    {
                        defaultLabel = info.Label + " " + prog,
                        defaultDesc = "SW_FlowLine".Translate(info.Desc),
                        icon = TowerUpgrades.Icon(idx),
                        Disabled = true,
                        action = delegate
                        {
                        }
                    };
                    continue;
                }
                // 已有另一项工程在进行时禁用下单（一座塔同一时间只能施工一项，避免静默无效点击）
                bool busy = activeUpgrade >= 0 && activeUpgrade != idx;
                yield return new Command_Action
                {
                    defaultLabel = busy ? "SW_UpgradeBusy".Translate(info.Label) : "SW_StartUpgrade".Translate(info.Label),
                    defaultDesc = busy
                        ? "SW_BusyLine".Translate(info.Desc)
                        : info.Desc,
                    icon = TowerUpgrades.Icon(idx),
                    Disabled = busy,
                    action = delegate
                    {
                        RequestUpgrade(idx);
                    }
                };
            }
            // DEV 强制射击：mod 设置（默认关）+ 开发者模式双门控
            if (!Prefs.DevMode || !ShootingWallMod.Settings.devForceFire)
            {
                yield break;
            }
            yield return new Command_Target
            {
                defaultLabel = "SW_DEVForceFire".Translate(),
                defaultDesc = "SW_DEVForceFireDesc".Translate(),
                icon = TexCommand.Attack,
                targetingParams = new TargetingParameters
                {
                    canTargetLocations = true,
                    canTargetPawns = true,
                    canTargetBuildings = true
                },
                action = delegate (LocalTargetInfo target)
                {
                    if (gun == null)
                    {
                        Log.Warning("[ShootingWall] DEV强制射击: gun 为 null");
                        return;
                    }
                    // 1.7 的 gun 字段类型是 Verse.Thing，取 CompEquippable 拿 verb
                    List<Verb> allVerbs = gun.TryGetComp<CompEquippable>()?.AllVerbs;
                    if (allVerbs == null)
                    {
                        Log.Warning("[ShootingWall] DEV强制射击: CompEquippable/AllVerbs 为 null");
                        return;
                    }
                    for (int i = 0; i < allVerbs.Count; i++)
                    {
                        if (allVerbs[i] is Verb_ShootBeamDong beam)
                        {
                            beam.DebugForceShootAt(target);
                            return;
                        }
                        if (allVerbs[i] is Verb_ShootCannonball ball)
                        {
                            ball.DebugForceShootAt(target);
                            return;
                        }
                    }
                    Log.Warning("[ShootingWall] DEV强制射击: AllVerbs 里没有支持强制射击的 verb (count=" + allVerbs.Count + ")");
                }
            };
        }

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            Pawn p = InnerPawn;
            if (p != null)
            {
                // 基类字符串可能为空：为空时直接用，否则换行拼接（1.7 禁止 inspect 字符串含空行）
                string op = "SW_Operator".Translate(p.LabelShortCap);
                s = string.IsNullOrEmpty(s) ? op : s.TrimEnd('\n') + "\n" + op;
            }
            if (activeUpgrade >= 0)
            {
                string st;
                if (MatsDelivered)
                {
                    st = "SW_StatusConstructing".Translate(TowerUpgrades.All[activeUpgrade].Label,
                        ProgressBarStr(UpgradeProgress), Mathf.RoundToInt(UpgradeProgress * 100f));
                }
                else
                {
                    // 待料阶段：显示材料到位情况（搬运工正把材料送来）
                    int idx = activeUpgrade;
                    int n1 = MatRemaining(idx, 0);
                    int n2 = MatRemaining(idx, 1);
                    st = "SW_StatusAwaiting".Translate(TowerUpgrades.All[idx].Label,
                        ProgressBarStr(MatProgress), Mathf.RoundToInt(MatProgress * 100f));
                    string m1 = TowerUpgrades.MatDef(idx, 0)?.LabelCap.RawText;
                    string m2 = TowerUpgrades.MatDef(idx, 1)?.LabelCap.RawText;
                    if (n1 > 0 && m1 != null)
                    {
                        st += "\n" + "SW_StillNeed".Translate(m1, n1);
                    }
                    if (n2 > 0 && m2 != null)
                    {
                        st += "\n" + "SW_StillNeed".Translate(m2, n2);
                    }
                }
                s = string.IsNullOrEmpty(s) ? st : s.TrimEnd('\n') + "\n" + st;
            }
            else
            {
                if (HasUpgrade(TowerUpgradeIdx.Fortify))
                {
                    string st = "SW_StatusFortifyDone".Translate(TowerUpgrades.All[TowerUpgradeIdx.Fortify].Effect);
                    s = string.IsNullOrEmpty(s) ? st : s.TrimEnd('\n') + "\n" + st;
                }
                if (HasUpgrade(TowerUpgradeIdx.Lens))
                {
                    string st = "SW_StatusLensDone".Translate(TowerUpgrades.All[TowerUpgradeIdx.Lens].Effect);
                    s = string.IsNullOrEmpty(s) ? st : s.TrimEnd('\n') + "\n" + st;
                }
                if (HasUpgrade(TowerUpgradeIdx.Drill))
                {
                    string st = "SW_StatusDrillDone".Translate(TowerUpgrades.All[TowerUpgradeIdx.Drill].Effect);
                    s = string.IsNullOrEmpty(s) ? st : s.TrimEnd('\n') + "\n" + st;
                }
            }
            if (linkBoost)
            {
                string st = "SW_StatusLink".Translate();
                s = string.IsNullOrEmpty(s) ? st : s.TrimEnd('\n') + "\n" + st;
            }
            return s;
        }

        private static string ProgressBarStr(float p)
        {
            int n = Mathf.RoundToInt(Mathf.Clamp01(p) * 10f);
            return new string('■', n) + new string('□', 10 - n);
        }

        /// <summary>选中塔时在塔顶绘制进度文字（待料阶段显示材料进度，材料齐后显示施工进度）。</summary>
        public override void DrawExtraSelectionOverlays()
        {
            base.DrawExtraSelectionOverlays();
            if (activeUpgrade >= 0)
            {
                float p = MatsDelivered ? UpgradeProgress : MatProgress;
                int pct = Mathf.RoundToInt(p * 100f);
                string label = TowerUpgrades.All[activeUpgrade].Label;
                string txt = MatsDelivered
                    ? "SW_DrawConstructing".Translate(label, pct)
                    : "SW_DrawAwaiting".Translate(label, pct);
                GenMapUI.DrawThingLabel(this, txt, Color.white);
            }
        }
    }
}
