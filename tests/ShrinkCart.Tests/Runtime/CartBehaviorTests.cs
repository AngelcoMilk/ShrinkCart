using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Domain;
using UnityEngine;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class CartBehaviorTests : CartFixture
    {
        [TestCase(ValuableVolume.Type.Tiny, ShrinkCategory.Tiny, 0.8f)]
        [TestCase(ValuableVolume.Type.Small, ShrinkCategory.Small, 0.6f)]
        [TestCase(ValuableVolume.Type.Medium, ShrinkCategory.Medium, 0.45f)]
        [TestCase(ValuableVolume.Type.Big, ShrinkCategory.Big, 0.4f)]
        [TestCase(ValuableVolume.Type.Wide, ShrinkCategory.Wide, 0.35f)]
        [TestCase(ValuableVolume.Type.Tall, ShrinkCategory.Tall, 0.35f)]
        [TestCase(ValuableVolume.Type.VeryTall, ShrinkCategory.VeryTall, 0.25f)]
        [TestCase((ValuableVolume.Type)1000, ShrinkCategory.Fallback, 0.5f)]
        public void UnmodifiedValuablesFollowDefaultsAndLeaveDebounce(ValuableVolume.Type volume,
            ShrinkCategory category, float factor)
        {
            PhysGrabObject root = NewRoot(volume);
            Enter(root);
            Scan(root);
            Assert.That(Facts(root).Category, Is.EqualTo(category));
            Assert.That(Controller(root).CurrentOptions.Factor, Is.EqualTo(factor));
            Assert.That(Controller(root).CurrentOptions.PreserveMass, Is.False);
            Scan();
            Tick(0.49f);
            Assert.That(Controller(root).IsScaled, Is.True);
            Tick(0.5f);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(Controller(root).CurrentOptions.RestoreSpeed, Is.EqualTo(0.2f));
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
            Tick(1f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(2));
        }

        [TestCase("Small", ShrinkCategory.EnemyOrbSmall, 0.8f)]
        [TestCase("Medium", ShrinkCategory.EnemyOrbMedium, 0.65f)]
        [TestCase("Big", ShrinkCategory.EnemyOrbBig, 0.45f)]
        [TestCase("Berserker", ShrinkCategory.EnemyOrbBerserker, 0.45f)]
        public void UnlockedEnemyOrbsUseTheirOwnCategoryAndRespectMassSwitch(string size, ShrinkCategory category, float factor)
        {
            ModConfig.ScaleMassWithSize.Value = false;
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Tiny, "Valuable Enemy - " + size + "(Clone)");
            Enter(root);
            Assert.That(Facts(root).Category, Is.EqualTo(category));
            Assert.That(Controller(root).CurrentOptions.Factor, Is.EqualTo(factor));
            Assert.That(Controller(root).CurrentOptions.PreserveMass, Is.True);
            Assert.That(Controller(root).CurrentOptions.RejectExternalApply, Is.False);
        }

        [TestCase("Door", ValuableVolume.Type.Tiny, ShrinkCategory.Tiny)]
        [TestCase("Door", ValuableVolume.Type.Tall, ShrinkCategory.Tall)]
        [TestCase("Custom Prop", ValuableVolume.Type.Big, ShrinkCategory.Big)]
        public void LateValuableUsesFinalVolumeWithoutAPluginSpecificOverride(string name, ValuableVolume.Type volume,
            ShrinkCategory category)
        {
            PhysGrabObject root = NewRoot(null, name);
            Enter(root);
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Unsupported));
            ValuableObject valuable = root.gameObject.AddComponent<ValuableObject>();
            StartValuable(valuable);
            valuable.volumeType = volume;
            valuable.dollarValueCurrent = 123f;
            Tick(0.05f);
            Assert.That(Facts(root).Category, Is.EqualTo(category));
            Assert.That(Controller(root).Applies, Is.Zero);
            Enter(root);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(valuable.dollarValueCurrent, Is.EqualTo(123f));
            Assert.That(valuable.volumeType, Is.EqualTo(volume));
        }

        [Test]
        public void ChangedOwnedCategoryRescalesOnceAndRemovalWaitsForRealObservation()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Medium);
            ValuableObject valuable = root.GetComponent<ValuableObject>();
            Enter(root);
            ScaleController controller = Controller(root);
            valuable.volumeType = ValuableVolume.Type.Wide;
            ShrinkCartApi.Invalidate(root);
            Tick(0.05f);
            Assert.That(controller.Applies, Is.EqualTo(1));
            Assert.That(Facts(root).Category, Is.EqualTo(ShrinkCategory.Wide));
            Assert.That(Read(root).ActiveFactor, Is.EqualTo(0.45f));
            Enter(root);
            Assert.That(controller.Applies, Is.EqualTo(2));
            Assert.That(controller.CurrentOptions.Factor, Is.EqualTo(0.35f));
            valuable.volumeType = ValuableVolume.Type.Tall;
            ShrinkCartApi.Invalidate(root);
            Tick(0.1f);
            Scan(root);
            Assert.That(controller.Applies, Is.EqualTo(2), "Wide and Tall have the same configured factor");
            Assert.That(controller.Restores, Is.Zero);
            valuable.Destroyed = true;
            ShrinkCartApi.Invalidate(root);
            Tick(0.2f);
            Assert.That(controller.Restores, Is.Zero);
            Scan(root);
            Assert.That(controller.Restores, Is.EqualTo(1));
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Unsupported));
        }

        [Test]
        public void ScanCatchesUnannouncedChangesButOnlyForObjectsInTheGameList()
        {
            PhysGrabObject root = NewRoot();
            Scan(root);
            ValuableObject valuable = root.gameObject.AddComponent<ValuableObject>();
            valuable.volumeType = ValuableVolume.Type.Big;
            Tick(1.1f);
            Scan();
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Unsupported));
            Scan(root);
            Assert.That(Facts(root).Category, Is.EqualTo(ShrinkCategory.Big));
            valuable.volumeType = ValuableVolume.Type.Small;
            Tick(2.2f);
            Scan(root);
            Assert.That(Controller(root).CurrentOptions.Factor, Is.EqualTo(0.6f));
            valuable.Destroyed = true;
            Tick(3.3f);
            Scan(root);
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Unsupported));
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
        }

        [Test]
        public void UsageChangeCannotBypassShopSwitchOrCartExclusion()
        {
            PhysGrabObject root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ItemAttributes>();
            ShrinkCartApi.Invalidate(root);
            Tick(0.05f);
            Enter(root);
            Assert.That(Facts(root).Facts.IsShopItem, Is.True);
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Item));
            Assert.That(Read(root).ActiveFactor, Is.EqualTo(1f));
            Assert.That(Controller(root).IsScaled, Is.False);
            root.gameObject.AddComponent<ItemVehicle>();
            root.gameObject.AddComponent<ValuableObject>();
            ShrinkCartApi.Invalidate(root);
            Tick(0.1f);
            Enter(root);
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.CartLike));
            Assert.That(Controller(root).Applies, Is.Zero);
        }

        [Test]
        public void EquippingAndDismountingStillRespectTheirGuards()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Wide);
            SemiMounting mount = root.gameObject.AddComponent<SemiMounting>();
            ItemEquippable item = root.gameObject.AddComponent<ItemEquippable>();
            mount.Occupied = true;
            Enter(root);
            mount.Occupied = false;
            Tick(1.49f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.Zero);
            Tick(1.51f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
            Assert.That(mount.BlockedUntil, Is.GreaterThan(Time.time));
            item.Equipped = true;
            Tick(1.8f);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(mount.BlockedUntil, Is.GreaterThan(Time.time + 3f));
        }

        [Test]
        public void PlayerCycleRestoresOnlyItsOwnSession()
        {
            GameObject target = new GameObject();
            PlayerAvatar player = target.AddComponent<PlayerAvatar>();
            player.playerTransform = target.AddComponent<Transform>();
            ScaleController controller = target.AddComponent<ScaleController>();
            GameDirector.instance.PlayerList.Add(player);
            Tick(1f);
            Tick(3f);
            Assert.That(controller.CurrentOptions.Factor, Is.EqualTo(0.55f));
            player.playerTransform.position = new Vector3(5, 0, 0);
            Tick(4f);
            player.playerTransform.position = default;
            Tick(5f);
            Tick(7f);
            Assert.That(controller.Restores, Is.EqualTo(1));
            player.playerTransform.position = new Vector3(5, 0, 0);
            Tick(8f);
            player.playerTransform.position = default;
            Tick(9f);
            Tick(11f);
            Assert.That(controller.CurrentOptions.Factor, Is.EqualTo(1.5f));
            ScaleOptions takeover = controller.CurrentOptions;
            takeover.RejectExternalApply = true;
            controller.CurrentOptions = takeover;
            Runtime.OnLevelChanging(11f);
            Assert.That(controller.Restores, Is.EqualTo(1));
            Assert.That(controller.IsScaled, Is.True);
        }

        [Test]
        public void MountedOrKinematicObjectsWaitForSafeReclassification()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            SemiMounting mount = root.gameObject.AddComponent<SemiMounting>();
            Enter(root);
            mount.Occupied = true;
            root.GetComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            ShrinkCartApi.Invalidate(root);
            Tick(0.1f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
            mount.Occupied = false;
            Tick(1.5f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1), "Dismount settling time");
            root.rb.isKinematic = true;
            Tick(1.7f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
            root.rb.isKinematic = false;
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(2));
            Assert.That(Controller(root).CurrentOptions.Factor, Is.EqualTo(0.4f));
        }

        [Test]
        public void MountProtectionIsNotRenewedBetweenHostLossAndTheNextPoll()
        {
            var root = NewRoot(ValuableVolume.Type.Big);
            var mount = root.gameObject.AddComponent<SemiMounting>();
            Enter(root);
            Tick(1f);
            float previous = mount.BlockedUntil;
            SemiFunc.Host = false;
            UnityEngine.Time.time = 2f;
            Runtime.Update(2f, 1.05f);
            Assert.That(Runtime.Lifecycle.IsHost, Is.True);
            Assert.That(mount.BlockedUntil, Is.EqualTo(previous));
        }

        [Test]
        public void RecoveryKeepsSeatBlockedThroughLateRestoreAnimation()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            SemiMounting mount = root.gameObject.AddComponent<SemiMounting>();
            Enter(root);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.5f);
            Tick(0.75f);
            Assert.That(mount.BlockedUntil, Is.GreaterThan(1.25f + 2f));
            ScaleManager.SkipRestore = false;
            Tick(2f);
            Assert.That(Controller(root).IsScaled, Is.False);
            Assert.That(mount.BlockedUntil, Is.GreaterThan(4f), "0.6 to 1.0 at 0.2 per second");
        }

        [Test]
        public void ReusedCartIdStartsLeaveTimerOnlyForTheOldCart()
        {
            PhysGrabObject oldItem = NewRoot(ValuableVolume.Type.Medium);
            PhysGrabObject freshItem = NewRoot(ValuableVolume.Type.Big);
            Enter(oldItem);
            int id = Cart.Id;
            Cart.Destroyed = true;
            Cart = new GameObject().AddComponent<PhysGrabCart>();
            Cart.Id = id;
            Trigger.cart = Cart;
            Runtime.Carts.GetOrRegister(Cart);
            Enter(freshItem);
            Tick(0.51f);
            Assert.That(Controller(oldItem).Restores, Is.EqualTo(1));
            Assert.That(Controller(freshItem).Restores, Is.Zero);
            Assert.That(Runtime.Carts.Count, Is.EqualTo(1));
        }

        [Test]
        public void DeathHeadRequiresScanAndRespectsLockAtRevive()
        {
            PhysGrabObject root = NewRoot();
            PlayerDeathHead head = root.gameObject.AddComponent<PlayerDeathHead>();
            head.triggered = true;
            head.physGrabObject = root;
            Scan(root);
            Assert.That(Controller(root).Applies, Is.Zero, "Opt-in feature is off by default");
            ModConfig.DeadHeadScalingEnabled.Value = true;
            Tick(0.1f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.Zero);
            Scan(root);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(ScaleManager.AllowDeadHeads, Is.False);
            Runtime.DeadHeads.RestoreBeforeRevive(head);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Scan(root);
            ScaleOptions external = Controller(root).CurrentOptions;
            external.RejectExternalApply = true;
            Controller(root).CurrentOptions = external;
            Runtime.DeadHeads.RestoreBeforeRevive(head);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
        }

        [Test]
        public void LargeMaximumHealthCannotOverflowDamage()
        {
            var root = NewRoot();
            var health = root.gameObject.AddComponent<Enemy>().Health = new EnemyHealth { health = int.MaxValue };
            Enter(root);
            Assert.That(health.LastDamage, Is.EqualTo(int.MaxValue));
            Assert.That(health.healthCurrent, Is.LessThanOrEqualTo(0));
        }

        [Test]
        public void ThrowingDamageHandlerIsThrottledUntilTheNextRetry()
        {
            var root = NewRoot();
            var health = root.gameObject.AddComponent<Enemy>().Health = new EnemyHealth { FailDamage = true };
            for (int i = 0; i < 50; i++) Enter(root);
            Assert.That(health.Hits, Is.EqualTo(1));
            health.FailDamage = false;
            Tick(1.1f);
            Enter(root);
            Assert.That(health.dead, Is.True);
        }

        [Test]
        public void IntermittentAuthorityCheckCannotEscapeUpdateOrDisableGameplay()
        {
            var root = NewRoot();
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            SemiFunc.FailHostCheck = true;
            Assert.DoesNotThrow(() => Tick(0.01f));
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(Facts(root).Status, Is.EqualTo(Game.FactStatus.Stale));
            SemiFunc.FailHostCheck = false;
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            Enter(root);
            Tick(0.05f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void SameEnemyTypeCanDiePerInstanceAndAgainAfterRespawn()
        {
            PhysGrabObject first = NewRoot();
            PhysGrabObject second = NewRoot();
            EnemyHealth a = first.gameObject.AddComponent<Enemy>().Health = new EnemyHealth();
            EnemyHealth b = second.gameObject.AddComponent<Enemy>().Health = new EnemyHealth();
            Enter(first);
            Enter(second);
            Assert.That(a.dead && b.dead, Is.True);
            Enter(first);
            Assert.That(a.Hits, Is.EqualTo(1));
            a.dead = false;
            a.healthCurrent = a.health;
            Tick(0.1f);
            Enter(first);
            Assert.That(a.Hits, Is.EqualTo(2));
            Assert.That(b.Hits, Is.EqualTo(1));
        }

        [Test]
        public void ImmunityIsRespectedAndRetryThrottleDoesNotTransferToReusedId()
        {
            PhysGrabObject protectedRoot = NewRoot();
            Enemy original = protectedRoot.gameObject.AddComponent<Enemy>();
            original.Health = new EnemyHealth { Immune = true };
            Enter(protectedRoot);
            Tick(0.25f);
            Enter(protectedRoot);
            Assert.That(original.Health.Hits, Is.EqualTo(1));
            Assert.That(original.Health.healthCurrent, Is.EqualTo(100));
            Assert.That(original.Health.dead, Is.False);
            original.Destroyed = true;
            PhysGrabObject freshRoot = NewRoot();
            Enemy replacement = freshRoot.gameObject.AddComponent<Enemy>();
            replacement.Id = original.Id;
            replacement.Health = new EnemyHealth();
            Enter(freshRoot);
            Assert.That(replacement.Health.dead, Is.True);
        }

        [Test]
        public void SteadyTriggerDoesNotQueryComponentsOrReclassify()
        {
            Assert.That(Runtime.Router.Presence, Is.Null);
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            Enter(root);
            int before = root.gameObject.ComponentReads;
            int count = DebugCounters.Classifications;
            for (int i = 0; i < 10000; i++) Enter(root);
            Assert.That(root.gameObject.ComponentReads, Is.EqualTo(before));
            Assert.That(DebugCounters.Classifications, Is.EqualTo(count));
            Assert.That(DebugCounters.TriggerFastPath, Is.EqualTo(10000));
            Assert.That(UnityEngine.Object.SceneQueries, Is.EqualTo(1));
            Assert.That(Runtime.Router.Presence, Is.Null);
        }
    }
}
