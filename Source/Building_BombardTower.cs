using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 炮塔（帝国时代火炮塔转译）：与哨戒塔共用塔框架（每塔换肤、强制射击等），
    /// 但不开放舱室载人——纯自动炮塔，发射慢速实心炮弹。
    /// </summary>
    public class Building_BombardTower : Building_TurretGun_Sentry
    {
        public override bool SupportsManning => false;
    }
}
