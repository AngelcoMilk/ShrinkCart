using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Domain;
using ShrinkCart.Game;
using ShrinkCart.Scaling;
using UnityEngine;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class ScaleOwnershipTests : CartFixture
    {
        [TestCase(true)]
        [TestCase(false)]
        public void AStillActiveExternalScaleSkipsRepeatedLookupsAndReleaseIsImmediate(bool locked)
        {
            var root = NewRoot(ValuableVolume.Type.Big, "Valuable Enemy - Big(Clone)");
            var controller = Controller(root);
            controller.CurrentOptions = new ScaleOptions { Factor = 2f, RejectExternalApply = locked };
            controller.IsScaled = true;
            Enter(root);
            int before = root.gameObject.ComponentReads;
            for (int i = 0; i < 10000; i++) Enter(root);
            Assert.That(root.gameObject.ComponentReads, Is.EqualTo(before));
            Assert.That(controller.Applies + controller.Restores + controller.Updates, Is.Zero);
            controller.IsScaled = false;
            Enter(root);
            Assert.That(controller.Applies, Is.EqualTo(1), "no cooldown or extra scan on external release");
            Assert.That(controller.CurrentOptions.Factor, Is.EqualTo(0.45f));
        }

        [TestCase("scan")]
        [TestCase("destroy")]
        [TestCase("notify")]
        public void AnExternalObservationCannotAuthorizeOrHideAReplacement(string change)
        {
            var root = NewRoot(ValuableVolume.Type.Big);
            var old = Controller(root);
            old.IsScaled = true;
            Enter(root);
            var fresh = root.gameObject.AddComponent<ScaleController>();
            if (change == "destroy") old.Destroyed = true;
            if (change == "notify")
            {
                ShrinkCartApi.Invalidate(root);
                Tick(0.01f);
            }

            if (change == "scan") Scan(root);
            else Enter(root);
            Assert.That(fresh.Applies, Is.EqualTo(1));
            Assert.That(old.Updates + old.Restores, Is.Zero);
        }

        [TestCase(true, 2f, 0f)]
        [TestCase(true, 2f, 9f)]
        [TestCase(false, 0.45f, 9f)]
        [TestCase(false, 0.45f, 0f)]
        public void ExistingOrbSessionsRetainLockTimingAndMass(bool locked, float factor, float duration)
        {
            PhysGrabObject orb = NewRoot(ValuableVolume.Type.Small, "Valuable Enemy - Big(Clone)");
            ScaleController controller = Controller(orb);
            controller.IsScaled = true;
            controller.CurrentOptions = new ScaleOptions
            {
                Factor = factor, Duration = duration, RejectExternalApply = locked, IgnoreBonkExpand = true,
                SuppressValueDropExpand = true, AllowedTargets = ScaleTargets.Valuables
            };
            controller.Remaining = duration == 0f ? 0f : 3f;
            orb.rb.mass = 10f;
            orb.massOriginal = 12f;
            Enter(orb);
            Scan(orb);
            ShrinkCartState state = Read(orb);
            Assert.That(Facts(orb).Category, Is.EqualTo(ShrinkCategory.EnemyOrbBig));
            Assert.That(state.ActiveFactor, Is.EqualTo(factor));
            Assert.That(state.Kind, Is.EqualTo(ShrinkCartKind.Item));
            Assert.That(state.Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
            Assert.That(controller.CurrentOptions.RejectExternalApply, Is.EqualTo(locked));
            ShrinkCartApi.Invalidate(orb);
            Tick(0.1f);
            Enter(orb);
            Scan();
            Tick(2f);
            Runtime.OnLevelChanging(2f);
            Assert.That(controller.Applies + controller.Updates + controller.Restores, Is.Zero);
            Assert.That(controller.Remaining, Is.EqualTo(duration == 0f ? 0f : 3f));
            Assert.That(orb.rb.mass, Is.EqualTo(10f));
            Assert.That(orb.massOriginal, Is.EqualTo(12f));
        }

        [TestCase("lock")]
        [TestCase("duration")]
        [TestCase("speed")]
        [TestCase("mass cap")]
        [TestCase("keep on respawn")]
        [TestCase("inverted")]
        [TestCase("voice")]
        [TestCase("speed factor")]
        [TestCase("footstep pitch")]
        [TestCase("enemy physics")]
        [TestCase("enemy width")]
        [TestCase("enemy navigation")]
        [TestCase("nearby factor")]
        [TestCase("mass mode")]
        [TestCase("target mask")]
        [TestCase("value protection")]
        [TestCase("bonk protection")]
        [TestCase("immunity")]
        [TestCase("audio")]
        [TestCase("enemy height")]
        [TestCase("restore speed")]
        [TestCase("animation")]
        [TestCase("camera")]
        [TestCase("flash")]
        [TestCase("other factor")]
        [TestCase("controller")]
        public void TakeoverBetweenEnterAndLeaveCannotBeRestoredByOldRecord(string takeover)
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Medium);
            Enter(root);
            ScaleController controller = Controller(root);
            ScaleOptions options = controller.CurrentOptions;
            switch (takeover)
            {
                case "lock": options.RejectExternalApply = true; break;
                case "duration": options.Duration = 9f; break;
                case "speed": options.Speed = 1.5f; break;
                case "mass cap": options.MassCap = 170f; break;
                case "keep on respawn": options.KeepThroughRespawn = true; break;
                case "inverted": options.InvertedMode = true; break;
                case "voice": options.SuppressVoicePitch = true; break;
                case "speed factor": options.SpeedFactor = 3f; break;
                case "footstep pitch": options.FootstepPitchMultiplier = 2f; break;
                case "enemy physics": options.EnemyPhysicalFactorCap = 2f; break;
                case "enemy width": options.EnemyWidthFactorCap = 2f; break;
                case "enemy navigation": options.EnemyNavRadiusFactorCap = 2f; break;
                case "nearby factor": options.Factor += 0.0000001f; break;
                case "mass mode": options.PreserveMass = !options.PreserveMass; break;
                case "target mask": options.AllowedTargets = ScaleTargets.All; break;
                case "value protection": options.SuppressValueDropExpand = !options.SuppressValueDropExpand; break;
                case "bonk protection": options.IgnoreBonkExpand = !options.IgnoreBonkExpand; break;
                case "immunity": options.BonkImmuneDuration = 9f; break;
                case "audio": options.AudioPresence = 4f; break;
                case "enemy height": options.EnemyHeightFactorCap = 2f; break;
                case "restore speed": options.RestoreSpeed = 12f; break;
                case "animation": options.AnimSpeedMultiplier = 2f; break;
                case "camera": options.SuppressCameraShake = false; break;
                case "flash": options.SuppressImpactFlash = false; break;
                case "other factor": options.Factor = 2f; break;
                case "controller": controller = root.gameObject.AddComponent<ScaleController>(); break;
            }

            controller.CurrentOptions = options;
            controller.IsScaled = true;
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
            Scan();
            Tick(0.5f);
            Assert.That(controller.Restores + controller.Updates, Is.Zero);
            Assert.That(controller.IsScaled, Is.True);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [TestCase("no-op")]
        [TestCase("throw")]
        public void AChangedRestoreSpeedIsStillOursAfterASkippedRestore(string failure)
        {
            var root = NewRoot(ValuableVolume.Type.Small);
            Enter(root);
            ModConfig.RestoreScaleSpeed.Value = 8f;
            ScaleManager.SkipRestore = failure == "no-op";
            ScaleManager.ThrowOnRestore = failure == "throw";
            Scan();
            Tick(0.6f);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            Assert.That(Controller(root).CurrentOptions.RestoreSpeed, Is.EqualTo(0.8f));
            ScaleManager.SkipRestore = ScaleManager.ThrowOnRestore = false;
            Tick(1f);
            Assert.That(Controller(root).IsScaled, Is.False);
        }

        [TestCase("no-op")]
        [TestCase("refused")]
        [TestCase("throw")]
        [TestCase("query failure")]
        public void FailedRestoreIsRetriedWithBackoffEvenWhenDisabled(string failure)
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Medium);
            Enter(root);
            ScaleController controller = Controller(root);
            ScaleManager.SkipRestore = failure == "no-op";
            ScaleManager.RefuseUpdate = failure == "refused";
            ScaleManager.ThrowOnRestore = failure == "throw";
            ScaleManager.ThrowOnRead = failure == "query failure";
            Scan();
            Tick(0.5f);
            Assert.That(ScaleManager.NativeSync, Is.True);
            Assert.That(Runtime.Ownership.Count, Is.EqualTo(1));
            Assert.That(Runtime.Items.TrackedCount, Is.Zero);
            ScaleManager.ThrowOnRead = false;
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            ModConfig.ModEnabled.Value = false;
            int calls = controller.Updates;
            Tick(0.7f);
            Assert.That(controller.Updates, Is.EqualTo(calls));
            ScaleManager.SkipRestore = true;
            ScaleManager.RefuseUpdate = false;
            ScaleManager.ThrowOnRestore = false;
            Tick(0.75f);
            Assert.That(controller.Updates, Is.EqualTo(calls + 1));
            Tick(1.24f);
            Assert.That(controller.Updates, Is.EqualTo(calls + 1));
            ScaleManager.SkipRestore = false;
            Tick(1.25f);
            Assert.That(controller.IsScaled, Is.False);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.Observed));
            Tick(4f);
            Assert.That(controller.Updates, Is.EqualTo(calls + 2));
        }

        [Test]
        public void FailedReclassificationCannotTurnIntoARestoreWhileStillInCart()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            Enter(root);
            ScaleController controller = Controller(root);
            root.GetComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            ShrinkCartApi.Invalidate(root);
            Tick(0.01f);
            ScaleManager.ThrowOnRead = true;
            Enter(root);
            ScaleManager.ThrowOnRead = false;
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(Runtime.Items.TrackedCount, Is.EqualTo(1));
            Tick(0.35f);
            Enter(root);
            Assert.That(controller.Applies, Is.EqualTo(1), "Back off until a later signal");
            Tick(1.05f);
            ScaleManager.SkipDispatch = true;
            Enter(root);
            Assert.That(controller.Restores, Is.Zero, "A rejected rescale does not imply departure");
            ScaleManager.SkipDispatch = false;
            Tick(2.1f);
            Assert.That(controller.Applies, Is.EqualTo(1), "The clock alone is not a presence signal");
            Enter(root);
            Assert.That(controller.Applies, Is.EqualTo(2));
            Assert.That(controller.CurrentOptions.Factor, Is.EqualTo(0.4f));
            Assert.That(controller.Restores, Is.Zero);
        }

        [Test]
        public void LockAcquiredWhileUpdatingOptionsStopsRestore()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            Enter(root);
            ScaleManager.OnUpdateOptions = c =>
            {
                ScaleOptions next = c.CurrentOptions;
                next.RejectExternalApply = true;
                c.CurrentOptions = next;
            };
            Scan();
            Tick(0.5f);
            Assert.That(Controller(root).Restores, Is.Zero);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(Controller(root).CurrentOptions.RejectExternalApply, Is.True);
        }

        [Test]
        public void LapsedHostAuthorityCancelsPendingWritesAndDoesNotClaimTheNextSession()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Big);
            Enter(root);
            ScaleManager.ThrowOnRestore = true;
            ModConfig.CartShrinkingEnabled.Value = false;
            Tick(0.1f);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            ScaleManager.ThrowOnRestore = false;
            SemiFunc.Host = false;
            Tick(0.4f);
            SemiFunc.Host = true;
            ModConfig.CartShrinkingEnabled.Value = true;
            Tick(1f);
            Enter(root);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
        }

        [Test]
        public void PendingRecoveryCannotOverwriteAnExternalReplacement()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Tiny);
            Enter(root);
            ScaleManager.SkipRestore = true;
            Scan();
            Tick(0.5f);
            ScaleManager.SkipRestore = false;
            ScaleController controller = Controller(root);
            controller.CurrentOptions = new ScaleOptions { Factor = 2f, RejectExternalApply = true };
            Tick(0.75f);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(controller.Restores, Is.EqualTo(1));
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
        }

        [Test]
        public void TemporaryReadFailureDuringMaintenanceDoesNotReleaseAnOwnedItem()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Medium);
            Enter(root);
            ScaleManager.ThrowOnRead = true;
            Tick(0.2f);
            Assert.That(Runtime.Items.TrackedCount, Is.EqualTo(1));
            ScaleManager.ThrowOnRead = false;
            Scan();
            Tick(0.7f);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [Test]
        public void IdReuseDoesNotInheritPresenceOrQueuedWork()
        {
            PhysGrabObject old = NewRoot(ValuableVolume.Type.Tiny);
            Enter(old);
            ObjectInfo stale = Runtime.Classifier.Get(old);
            ScaleOwnership.OwnedScale oldScale = Runtime.Ownership.Find(old.gameObject);
            Scan();
            ShrinkCartApi.Invalidate(old);
            PhysGrabObject fresh = NewRoot(ValuableVolume.Type.Big);
            fresh.gameObject.Id = old.gameObject.Id;
            Enter(fresh);
            int before = DebugCounters.Classifications;
            Tick(0.5f);
            Assert.That(stale.Retired, Is.True);
            Assert.That(Runtime.Scaling.Restore(oldScale), Is.EqualTo(RestoreResult.NotOwned));
            Assert.That(Read(fresh).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(Facts(fresh).Category, Is.EqualTo(ShrinkCategory.Big));
            Assert.That(DebugCounters.Classifications, Is.EqualTo(before));
            Assert.That(Controller(fresh).Restores, Is.Zero);
            Assert.That(Runtime.Items.TrackedCount, Is.EqualTo(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RootOrBodyReplacementStartsANewGeneration(bool replaceRoot)
        {
            PhysGrabObject old = NewRoot(ValuableVolume.Type.Small);
            Enter(old);
            ObjectInfo previous = Runtime.Classifier.Get(old);
            ShrinkCartApi.Invalidate(old);
            PhysGrabObject fresh = replaceRoot ? old.gameObject.AddComponent<PhysGrabObject>() : old;
            fresh.rb = old.gameObject.AddComponent<Rigidbody>();
            ScaleController freshController = old.gameObject.AddComponent<ScaleController>();
            Assert.That(ShrinkCartApi.Invalidate(fresh), Is.EqualTo(InvalidateResult.InvalidRoot));
            Assert.That(ShrinkCartApi.TryGetState(fresh, out ShrinkCartState stale), Is.False);
            Assert.That(stale.Status, Is.EqualTo(ShrinkCartStatus.Stale));
            Enter(fresh);
            if (replaceRoot) DestroyRoot(old);
            Tick(0.3f);
            Assert.That(previous.Retired, Is.True);
            Assert.That(Runtime.Classifier.Get(fresh).TrackingId, Is.Not.EqualTo(previous.TrackingId));
            Assert.That(freshController.Applies, Is.EqualTo(1));
            Assert.That(freshController.Restores, Is.Zero);
            Assert.That(Read(fresh).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
        }

        [Test]
        public void NativeRespawnWhileOldBodyIsStillAliveRetiresWithoutRedirectingRestore()
        {
            PhysGrabObject old = NewRoot(ValuableVolume.Type.Medium);
            PhysGrabObject fresh = NewRoot(ValuableVolume.Type.Medium);
            Enter(old);
            ShrinkCartApi.Invalidate(old);
            ScaleController controller = Controller(fresh);
            controller.IsScaled = true;
            controller.CurrentOptions = Controller(old).CurrentOptions;
            ScaleManager.Respawn(old.gameObject, fresh.gameObject);
            Assert.That(Runtime.Items.TrackedCount, Is.Zero);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(ShrinkCartApi.TryGetState(fresh, out _), Is.False);
            Tick(0.1f);
            Enter(fresh);
            Scan();
            Tick(0.7f);
            Assert.That(controller.Restores, Is.Zero);
            Assert.That(Read(fresh).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
        }

        [Test]
        public void DestructionAndIdReuseWhileRecoveryPendingNeverRestoreNewObject()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Tall);
            Enter(root);
            ScaleManager.SkipRestore = true;
            Scan();
            Tick(0.5f);
            DestroyRoot(root);
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.InvalidRoot));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            PhysGrabObject fresh = NewRoot(ValuableVolume.Type.Tall);
            fresh.gameObject.Id = root.gameObject.Id;
            ScaleManager.SkipRestore = false;
            Enter(fresh);
            Tick(1.1f);
            Assert.That(Controller(fresh).Restores, Is.Zero);
            Assert.That(Read(fresh).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ApplyFailureOrSilentSkipDoesNotClaimOwnership(bool throws)
        {
            ModConfig.DeadHeadScalingEnabled.Value = true;
            Tick(0.1f);
            PhysGrabObject root = NewRoot();
            PlayerDeathHead head = root.gameObject.AddComponent<PlayerDeathHead>();
            head.physGrabObject = root;
            head.triggered = true;
            ScaleManager.ThrowOnApply = throws;
            ScaleManager.SkipDispatch = !throws;
            Scan(root);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(ScaleManager.NativeSync, Is.True);
            Assert.That(ScaleManager.AllowDeadHeads, Is.False);
            ScaleManager.Reset();
            Scan(root);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Runtime.DeadHeads.RestoreBeforeRevive(head);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
        }
    }
}
