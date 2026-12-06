using System.Collections.Generic;
using System.IO;
using RimWorld;
using UnityEngine;
using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 单发光束炮：模拟 AoE3 哨戒塔的开炮方式——
    /// 开火瞬间“咚”一声、伤害一次性结算在目标点上（不走原版沿路径分摊），
    /// 光束贴图作为“视觉残留”打完后按 fadeOutTime 缓慢淡出消散。
    /// 塔顶开火时喷一小团烟，命中点也出一团烟。
    /// </summary>
    public class Verb_ShootBeamDong : Verb_ShootBeam
    {
        // Verb_ShootBeam.mote 是 private 字段（光束 Mote 引用），反射缓存
        private static readonly System.Reflection.FieldInfo MoteFieldInfo =
            typeof(Verb_ShootBeam).GetField("mote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        // 发射点 = 塔顶瞭望窗（两扇窗对中心）：贴图 (211,140)，drawSize 7.36/512px（4x4 等比缩放），
        // 世界偏移 x = 211/512*7.36-3.68 = -0.65，z = (511-140)/512*7.36-3.68+1.68 = 3.33
        // 弹道直线锚定射击孔（延长线对准孔位），可见起点外推到塔身轮廓外（见 TryCastShot）
        public static readonly Vector3 TurretTopOffset = new Vector3(-0.65f, 0f, 3.33f);

        // 弹道可见起点与塔身轮廓的空隙（格）；"塔外一定距离开始"
        private const float BeamGapMargin = 0.5f;

        // 本次 warmup 是否真的开火（弹量足够且 TryCastShot 成功）——弹尽哑火时不播音效/烟
        private bool lastShotFired;

        // 塔身包围盒（相对 TrueCenter）：x 半宽 / z 下沿 / z 上沿，贴图轮廓不可用时兜底
        private const float TowerHalfWidth = 1.84f;
        private const float TowerZLow = -2.0f;
        private const float TowerZHigh = 3.76f;
        private const float TrailExitMargin = 0.12f;

        // ---------- 建筑贴图 alpha 轮廓（精确截断用） ----------
        // 建筑贴图 512x512，drawSize 7.36、drawOffset(0,0,1.68)（4x4 等比缩放）：
        // 世界偏移 (wx, wz) -> u = (wx+3.68)/7.36，v = (wz+2.0)/7.36（v=0 为贴图下沿）
        private const int SilTexSize = 512;
        private const float GraphicHalfX = 3.68f;
        private const float GraphicZLow = -2.0f;
        private const float GraphicSpan = 7.36f;

        // 轮廓掩码按皮肤贴图路径缓存（每塔皮肤独立，键 = texPath）
        private static readonly Dictionary<string, bool[]> _silMasks = new Dictionary<string, bool[]>();
        private static readonly HashSet<string> _silFailed = new HashSet<string>();

        private const string FallbackTexPath = "Things/Building/Security/SentryTower_Front";

        /// <summary>
        /// 开发者验收用：跳过距离校验（自动把目标钳制到射程内）并临时关闭视线要求。
        /// 注意：不绕过"不打室内"规则（ValidateTarget/CanHitTarget 的屋顶判定照常生效），
        /// 因此可以用它验收室内目标拒绝、露天目标正常两种情形。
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
            verbProps.requireLineOfSight = false;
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
            }
        }

        // 双塔科技：瞭望镜逐塔 +6 格（购买实装后生效）；双塔联动 ×1.05（联动判定见 ShootingWallTech）。
        // EffectiveRange 是 1.7 Verb 的虚属性，索敌/校验全走它——一处覆写全生效，无需 Harmony。
        public override float EffectiveRange
        {
            get
            {
                float r = base.EffectiveRange;
                Building_TurretGun_Sentry tw = ShootingWallTech.TowerOf(this);
                if (tw != null && tw.HasUpgrade(TowerUpgradeIdx.Lens))
                {
                    r += ShootingWallTech.LensRangeBonus;
                }
                return r * ShootingWallTech.LinkMult(this);
            }
        }

        public override bool ValidateTarget(LocalTargetInfo target, bool ignoreInterceptMPTogether = false)
        {
            // 强制射击路径已把目标钳制到射程内并临时关闭 LOS；
            // "不打室内"屋顶规则对开发者强制射击同样生效（保证可验收）
            if (!base.ValidateTarget(target, ignoreInterceptMPTogether))
            {
                return false;
            }
            // "不打室内"：目标格头顶有屋顶（含厚岩顶）则拒绝（静默，与原版无效目标表现一致）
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

        /// <summary>
        /// 目标格是否在室内（头顶有屋顶）。塔是俯射高塔：可越过墙壁，但屋顶下的目标打不到；
        /// 厚岩顶（山体内部）同样视为室内。requireLineOfSight=false 时墙壁不阻挡、屋顶靠这里拦截。
        /// </summary>
        private bool IsRoofedTarget(LocalTargetInfo targ)
        {
            Map map = caster?.Map;
            if (map == null || !targ.IsValid)
            {
                return false;
            }
            IntVec3 cell = targ.Cell;
            if (!cell.InBounds(map))
            {
                return false;
            }
            return map.roofGrid.Roofed(cell);
        }

        /// <summary>
        /// 单发结算：不调 base（原版会把 beamTotalDamage 沿整条路径分摊）。
        /// 伤害一次性落在目标点上；光束改为自建 Mote——起点抬到塔顶、细弹道线，
        /// Maintain 一次后无人维持 → 按 fadeOutTime 线性淡出（视觉残留）。
        /// </summary>
        protected override bool TryCastShot()
        {
            Map map = caster?.Map;
            if (map == null || !currentTarget.IsValid)
            {
                return false;
            }

            // 1) 原版 WarmupComplete 生成的光束起点在建筑中心，销毁之
            (MoteFieldInfo?.GetValue(this) as Mote)?.Destroy();

            // 2) 自建弹道雾线：直线与"射击孔→目标"共线，但可见起点外推到塔身轮廓之外，
            //    与塔身保留一小段空隙（弹道不接触塔，延长线对准射击孔）
            MoteDualAttached beam = (MoteDualAttached)ThingMaker.MakeThing(verbProps.beamMoteDef);
            if (beam != null)
            {
                Vector3 startOff = TurretTopOffset;
                Vector3 delta = currentTarget.CenterVector3 - (caster.TrueCenter() + startOff);
                float dist = delta.magnitude;
                if (dist > 0.01f)
                {
                    Vector3 dir = delta / dist;
                    // 沿射向算出炮口之后塔身轮廓的穿出距离，再留 BeamGapMargin 空隙
                    float skip = Mathf.Clamp(SilhouetteExitDistance(startOff, dir) + BeamGapMargin, 0f, dist - 1f);
                    startOff += dir * skip;
                }
                beam.Attach(caster, new TargetInfo(currentTarget.Cell, map), startOff, Vector3.zero);
                GenSpawn.Spawn(beam, caster.Position, map);
                beam.Maintain();
            }

            // 伤害：只打在目标点上
            float dmg = verbProps.beamTotalDamage > 0f ? verbProps.beamTotalDamage : 30f;
            DamageDef dmgDef = verbProps.beamDamageDef ?? DamageDefOf.Crush;
            Thing victim = currentTarget.Thing;
            if (victim == null)
            {
                // 目标是地面：结算到该格的 pawn / 建筑
                foreach (Thing t in map.thingGrid.ThingsListAtFast(currentTarget.Cell))
                {
                    if (t != caster && (t is Pawn || t is Building))
                    {
                        victim = t;
                        break;
                    }
                }
            }
            if (victim != null)
            {
                // 穿甲 0.15：燧发枪级（原版左轮同款）。前身为无科技枪塔，低穿甲符合定位
                // 光学聚焦科技：光束伤害 ×1.15
                float finalDmg = dmg * ShootingWallTech.BeamDamageMult;
                victim.TakeDamage(new DamageInfo(dmgDef, finalDmg, 0f, 0.15f, caster));
            }

            // 命中点烟（原版 endEffecter 在单发下不会 tick，这里手动出一团；缩小版——远处只留小弹着点）
            FleckMaker.Static(currentTarget.CenterVector3, map, FleckDefOf.DustPuffThick, 0.55f);

            lastShotFired = true;
            return true;
        }

        /// <summary>
        /// 射线-AABB 穿出距离：起点 rel 在包围盒内时，返回沿方向 d 走出包围盒的距离。
        /// 对 360° 所有射向成立：往北几乎不裁（起点贴近盒顶），往南裁掉整段塔身。
        /// </summary>
        private static float RayExitDistance(Vector2 rel, Vector2 d, float halfW, float zLow, float zHigh)
        {
            float tX;
            if (Mathf.Abs(d.x) < 1e-5f)
            {
                tX = Mathf.Abs(rel.x) <= halfW ? float.MaxValue : 0f;
            }
            else
            {
                float t1 = (halfW - rel.x) / d.x;
                float t2 = (-halfW - rel.x) / d.x;
                tX = Mathf.Max(t1, t2);
            }
            float tZ;
            if (Mathf.Abs(d.y) < 1e-5f)
            {
                tZ = (rel.y >= zLow && rel.y <= zHigh) ? float.MaxValue : 0f;
            }
            else
            {
                float t1 = (zHigh - rel.y) / d.y;
                float t2 = (zLow - rel.y) / d.y;
                tZ = Mathf.Max(t1, t2);
            }
            return Mathf.Min(tX, tZ);
        }

        /// <summary>
        /// 沿射向对建筑贴图逐像素采样：返回炮口之后最后一段不透明像素的距离
        /// （即弹道与塔身轮廓重叠部分的长度）。东/北方向炮口贴着轮廓边缘 → 返回值≈0.1，
        /// 南/西方向穿过塔身 → 返回值最大 5 格左右。贴图不可用时退回 AABB 穿出距离。
        /// 掩码跟随本塔当前皮肤（每塔独立）。
        /// </summary>
        private float SilhouetteExitDistance(Vector3 startOff, Vector3 dir)
        {
            string path = caster is Building_TurretGun_Sentry tw ? tw.SkinPath : FallbackTexPath;
            EnsureSilhouetteMask(path);
            _silMasks.TryGetValue(path, out bool[] mask);
            if (mask == null)
            {
                Vector2 rel = new Vector2(startOff.x, startOff.z);
                float exitT = RayExitDistance(rel, new Vector2(dir.x, dir.z),
                    TowerHalfWidth, TowerZLow, TowerZHigh);
                return Mathf.Clamp(exitT, 0f, 7f);
            }
            const float step = 0.05f;
            const float maxT = 8f;
            float lastOpaque = -1f;
            for (float t = 0f; t < maxT; t += step)
            {
                if (SampleOpaque(mask, startOff.x + dir.x * t, startOff.z + dir.z * t))
                {
                    lastOpaque = t;
                }
            }
            return lastOpaque >= 0f ? lastOpaque : 0f;
        }

        private static bool SampleOpaque(bool[] mask, float wx, float wz)
        {
            float u = (wx + GraphicHalfX) / GraphicSpan;
            float v = (wz - GraphicZLow) / GraphicSpan;
            if (u < 0f || u >= 1f || v < 0f || v >= 1f)
            {
                return false;
            }
            int col = (int)(u * SilTexSize);
            int row = (int)(v * SilTexSize);   // row0 = 贴图下沿，与 GetPixels32 的行序一致
            return mask[row * SilTexSize + col];
        }

        /// <summary>
        /// 懒加载指定贴图路径的 alpha 通道为布尔掩码（按路径缓存，失败路径记入 _silFailed 不重试）。
        /// 优先取游戏已加载的 Texture2D；不可读时直接从 mod 文件夹读 PNG 解码。
        /// </summary>
        private static void EnsureSilhouetteMask(string path)
        {
            if (_silMasks.ContainsKey(path) || _silFailed.Contains(path))
            {
                return;
            }
            Texture2D tex = null;
            try
            {
                tex = ContentFinder<Texture2D>.Get(path, false);
            }
            catch
            {
            }
            if (tex != null && TryBuildMask(tex, out bool[] mask))
            {
                _silMasks[path] = mask;
                return;
            }
            // 兜底：从 mod 文件夹直接读 PNG
            foreach (ModContentPack mod in LoadedModManager.RunningMods)
            {
                string png = Path.Combine(mod.RootDir, path.Replace('/', Path.DirectorySeparatorChar) + ".png");
                if (!File.Exists(png))
                {
                    continue;
                }
                try
                {
                    Texture2D loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                    loaded.LoadImage(File.ReadAllBytes(png));
                    bool ok = TryBuildMask(loaded, out mask);
                    UnityEngine.Object.Destroy(loaded);
                    if (ok)
                    {
                        _silMasks[path] = mask;
                        return;
                    }
                }
                catch
                {
                }
            }
            _silFailed.Add(path);
        }

        private static bool TryBuildMask(Texture2D tex, out bool[] mask)
        {
            mask = null;
            try
            {
                Color32[] data = tex.GetPixels32();
                if (data.Length != SilTexSize * SilTexSize)
                {
                    return false;
                }
                mask = new bool[data.Length];
                for (int i = 0; i < data.Length; i++)
                {
                    mask[i] = data[i].a >= 64;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public override void WarmupComplete()
        {
            // 弹尽哑火标记：引擎 TryCastNextBurstShot 里 Available()（弹量 < consumeFuelPerShot）
            // 不通过时 TryCastShot 不会被调——只有真开火才允许播音效/喷烟
            lastShotFired = false;
            base.WarmupComplete();
            Map map = caster?.Map;
            if (map == null || !lastShotFired)
            {
                return;
            }
            // 开火瞬间“咚”一声（1.7 Verb_ShootBeam 不播 soundCast，这里固定播我们自己的音效）
            SoundDef dong = verbProps.soundCast;
            if (dong == null)
            {
                dong = DefDatabase<SoundDef>.GetNamedSilentFail("Shot_SentryTower");
            }
            if (dong != null)
            {
                Verse.Sound.SoundStarter.PlayOneShot(dong, new TargetInfo(caster.Position, map));
            }
            // 炮口烟团：AoE3 式开炮喷烟——炮口一大团 + 沿射向前飘一小团
            Vector3 top = caster.TrueCenter() + new Vector3(TurretTopOffset.x, 0.25f, TurretTopOffset.z);
            FleckMaker.Static(top, map, FleckDefOf.DustPuffThick, 1.5f);
            IntVec3 delta = currentTarget.Cell - caster.Position;
            Vector3 dirV = new Vector3(delta.x, 0f, delta.z);
            if (dirV.sqrMagnitude > 0.01f)
            {
                dirV.Normalize();
                FleckMaker.Static(top + dirV * 1.2f + new Vector3(0f, 0.3f, 0f), map, FleckDefOf.DustPuffThick, 0.8f);
            }
        }
    }
}
