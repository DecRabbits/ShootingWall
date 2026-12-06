using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace ShootingWall
{
    /// <summary>
    /// 走到哨戒塔旁并进入塔内（柜式收纳：小人从地图消失，塔内受保护）。
    /// </summary>
    public class JobDriver_EnterSentryTower : JobDriver
    {
        private Building_TurretGun_Sentry Tower => TargetA.Thing as Building_TurretGun_Sentry;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return true;
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedOrNull(TargetIndex.A);
            this.FailOn(() => Tower == null || Tower.Occupied || pawn.Downed);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            Toil enter = new Toil();
            enter.initAction = delegate
            {
                if (Tower == null || !Tower.TryAcceptPawn(pawn))
                {
                    pawn.jobs.EndCurrentJob(JobCondition.Incompletable);
                }
            };
            enter.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return enter;
        }
    }
}
