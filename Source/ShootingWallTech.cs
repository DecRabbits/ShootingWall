using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 双塔科技树乘数中枢：全局供应链类科技（弹药/光学/操训）在这里结算，
    /// 逐塔加固工程的状态存在塔实例上（见 Building_TurretGun_Sentry.fortified）。
    /// 设计原则：供应链科技研究完成 = 全体该类塔立即受益（灼热弹是兵工厂的事，不是塔的事）；
    /// 加固是石匠上塔敲的活，必须逐塔施工，不搞"虚空攀升"。
    ///
    /// 性能：所有查询 = 一次 DefDatabase 字典查 IsFinished 布尔（开火/索敌节流级别调用，零分配）；
    /// 联动判定每塔每 120 tick 重算一次（见 Building_TurretGun_Sentry.Tick），平时只读缓存布尔。
    /// </summary>
    public static class ShootingWallTech
    {
        // ---------- 研究项 defName ----------
        public const string R_BeamOptics = "ShootingWall_BeamOptics";       // 光学聚焦：光束伤害 +15%
        public const string R_SiegeShell = "ShootingWall_SiegeShell";       // 破城弹：建筑加成 1.5→2.0
        public const string R_HeatedShot = "ShootingWall_HeatedShot";       // 灼热弹：对机械族 ×1.3
        // （哨戒塔/火炮塔/瞭望镜/复装操典/加固工事的研究名只被 XML 与 TowerUpgrades 表引用）

        private static bool Fin(string defName)
        {
            ResearchProjectDef d = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(defName);
            return d != null && d.IsFinished;
        }

        // ---------- 全局供应链科技 ----------
        // （塔身工程类——加固/瞭望镜/炮组操练——已改为逐塔购买施工，见 TowerUpgrades 与塔实例位掩码）
        public static float BeamDamageMult => Fin(R_BeamOptics) ? 1.15f : 1f;
        public static float SiegeBuildingBonus => Fin(R_SiegeShell) ? 2.0f : 1.5f;
        public static float MechDamageMult => Fin(R_HeatedShot) ? 1.3f : 1f;

        // 逐塔科技效果量（实装时由塔实例位掩码决定是否生效）
        public const float LensRangeBonus = 6f;
        public const float DrillCooldownMult = 0.85f;

        // ---------- 双塔联动（+5% 射程） ----------
        // 规则（用户定稿）：另一座本方塔距离 ≥7（不小于炮塔盲区，杜绝叠塔互刷）
        // 且 ≤ 双方自身射程（双向都判，A 在 B 的射程内、B 也在 A 的射程内）。
        public const float LinkMinDistance = 7f;
        public const float LinkRangeMult = 1.05f;

        /// <summary>塔的"自身射程"= 自带炮 verb 的标称射程（不含瞭望/联动加成）。
        /// 1.7 ThingDef.verbs 已私有化，改读塔实例的 AttackVerb（Building_TurretGun 虚属性）。</summary>
        public static float BaseAttackRange(Building_TurretGun_Sentry tower)
        {
            return tower?.AttackVerb?.verbProps?.range ?? 0f;
        }

        /// <summary>重算联动状态（每塔 120 tick 一次；塔数极少，O(n²) 无压力，且只读 lister 数组）。</summary>
        public static bool ComputeLink(Building_TurretGun_Sentry self)
        {
            Map map = self.Map;
            if (map == null || self.Faction != Faction.OfPlayer)
            {
                return false;
            }
            float ownRange = BaseAttackRange(self);
            float minD2 = LinkMinDistance * LinkMinDistance;
            for (int di = 0; di < 2; di++)
            {
                ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(di == 0 ? "Turret_SentryTower" : "Turret_BombardTower");
                if (td == null)
                {
                    continue;
                }
                List<Thing> list = map.listerThings.ThingsOfDef(td);
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is Building_TurretGun_Sentry other && other != self
                        && other.Spawned && other.Faction == Faction.OfPlayer)
                    {
                        float dSq = (other.Position - self.Position).LengthHorizontalSquared;
                        if (dSq < minD2)
                        {
                            continue;   // 太近：在对方盲区/叠塔刷成
                        }
                        float d = Mathf.Sqrt(dSq);
                        if (d <= ownRange && d <= BaseAttackRange(other))
                        {
                            return true;   // 双向都在彼此射程内
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>verb 侧反查塔建筑：verb 的 caster 即塔建筑本体（原版炮座 verb 由 Building_TurretGun 直接持有）。</summary>
        public static Building_TurretGun_Sentry TowerOf(Verb verb)
        {
            Thing c = verb.caster;
            if (c?.Map == null)
            {
                return null;
            }
            return c.Position.GetFirstBuilding(c.Map) as Building_TurretGun_Sentry;
        }

        /// <summary>verb 侧读联动状态（每塔 120 tick 重算的缓存布尔，见 Building_TurretGun_Sentry.Tick）。</summary>
        public static float LinkMult(Verb verb)
        {
            Building_TurretGun_Sentry tw = TowerOf(verb);
            return tw != null && tw.LinkBoost ? LinkRangeMult : 1f;
        }
    }
}
