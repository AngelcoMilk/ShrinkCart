using System.Reflection;
using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Patches;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class ClassificationLifecycleTests : CartFixture
    {
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        public void FirstSignalAfterEnablingShrinkHonorsCurrentEquipmentSeatAndSize(bool subscribe, bool guard)
        {
            ModConfig.CartShrinkingEnabled.Value = false;
            ModConfig.CartNestingGuardEnabled.Value = guard;
            ModConfig.EnemyInCartInstantKill.Value = false;
            Tick(0.01f);
            int entered = 0;
            if (subscribe) ShrinkCartApi.TrySubscribePresence((r, present) => entered++);
            var equipped = NewRoot(ValuableVolume.Type.Big);
            var seat = NewRoot(ValuableVolume.Type.Big);
            var changed = NewRoot(ValuableVolume.Type.Big);
            Scan(equipped, seat, changed);
            Tick(0.02f);
            equipped.gameObject.AddComponent<ItemEquippable>().Equipped = true;
            seat.gameObject.AddComponent<SemiMounting>().Occupied = true;
            changed.GetComponent<ValuableObject>().volumeType = ValuableVolume.Type.Tiny;
            ModConfig.CartShrinkingEnabled.Value = true;
            Tick(0.04f);
            Enter(equipped);
            Enter(seat);
            Enter(changed);
            Tick(0.05f);
            Assert.Multiple(() =>
            {
                Assert.That(Controller(equipped).Applies, Is.Zero);
                Assert.That(Controller(seat).Applies, Is.Zero);
                Assert.That(Controller(changed).CurrentOptions.Factor, Is.EqualTo(0.8f));
                Assert.That(entered, Is.EqualTo(subscribe ? 3 : 0));
            });
        }

        [Test]
        public void FirstReadFailureAfterEnableCannotFallBackToAnUnprotectedItem()
        {
            ModConfig.CartShrinkingEnabled.Value = false;
            Tick(0.01f);
            var root = NewRoot(ValuableVolume.Type.Big);
            Scan(root);
            root.gameObject.AddComponent<ItemEquippable>().Equipped = true;
            ModConfig.CartShrinkingEnabled.Value = true;
            Tick(0.02f);
            root.gameObject.FailComponentRead = true;
            Enter(root);
            root.gameObject.FailComponentRead = false;
            Enter(root);
            Tick(1.1f);
            Scan(root);
            Assert.That(Controller(root).Applies, Is.Zero);
            Assert.That(Runtime.Lifecycle.IsAvailable(FeatureId.CartObservation), Is.True);
        }

        [Test]
        public void GlobalReenableRecognizesAConvertedRootOnItsFirstTrigger()
        {
            var root = NewRoot();
            Enter(root);
            ModConfig.ModEnabled.Value = false;
            Tick(0.1f);
            var valuable = root.gameObject.AddComponent<ValuableObject>();
            valuable.volumeType = ValuableVolume.Type.Tall;
            StartValuable(valuable);
            ModConfig.ModEnabled.Value = true;
            Tick(0.2f);
            Assert.That(Controller(root).Applies, Is.Zero);
            int before = DebugCounters.Classifications;
            Enter(root);
            for (int i = 0; i < 1000; i++) Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
            Assert.That(Controller(root).CurrentOptions.Factor, Is.EqualTo(0.35f));
            Assert.That(DebugCounters.Classifications - before, Is.EqualTo(1));
        }

        [Test]
        public void PurePresenceDoesNotReadComponentsEvenAfterStartAndNotifications()
        {
            ModConfig.CartShrinkingEnabled.Value = false;
            ModConfig.CartNestingGuardEnabled.Value = false;
            ModConfig.EnemyInCartInstantKill.Value = false;
            ModConfig.DeadHeadScalingEnabled.Value = false;
            Tick(0.1f);
            int entered = 0;
            ShrinkCartApi.TrySubscribePresence((r, present) => entered++);
            var roots = new PhysGrabObject[100];
            for (int i = 0; i < roots.Length; i++)
            {
                var root = roots[i] = NewRoot();
                Enter(root);
                var v = root.gameObject.AddComponent<ValuableObject>();
                v.volumeType = ValuableVolume.Type.Big;
                StartValuable(v);
                ShrinkCartApi.Invalidate(root);
            }

            Scan(roots);
            Tick(0.2f);
            Assert.That(entered, Is.EqualTo(100));
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(DebugCounters.Classifications, Is.Zero);
            foreach (var root in roots) Assert.That(root.gameObject.ComponentReads, Is.Zero);

            ModConfig.CartShrinkingEnabled.Value = true;
            Tick(0.3f);
            Enter(roots[0]);
            Tick(0.4f);
            Assert.That(Controller(roots[0]).Applies, Is.EqualTo(1));
            Assert.That(DebugCounters.Classifications, Is.EqualTo(1));
            Assert.That(entered, Is.EqualTo(100), "classification must keep the original identity");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void VolumeChangeInScanAlsoChecksNewProtectionComponents(bool equipment)
        {
            var root = NewRoot(ValuableVolume.Type.Big);
            Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _);
            root.GetComponent<ValuableObject>().volumeType = ValuableVolume.Type.Tiny;
            if (equipment) root.gameObject.AddComponent<ItemEquippable>().Equipped = true;
            else root.gameObject.AddComponent<SemiMounting>().Occupied = true;
            Scan(root);
            Assert.That(Controller(root).Applies, Is.Zero);
        }

        [Test]
        public void NewEnemyAndHeadCanBeDetectedWithoutReclassifyingAnUnrelatedOwnedItem()
        {
            ModConfig.EnemyInCartInstantKill.Value = false;
            Tick(0.1f);
            var item = NewRoot(ValuableVolume.Type.Big);
            var enemy = NewRoot();
            var head = NewRoot();
            Scan(item, enemy, head);
            var health = enemy.gameObject.AddComponent<Enemy>().Health = new EnemyHealth();
            var component = head.gameObject.AddComponent<PlayerDeathHead>();
            component.triggered = true;
            component.physGrabObject = head;
            ModConfig.EnemyInCartInstantKill.Value = true;
            ModConfig.DeadHeadScalingEnabled.Value = true;
            Tick(0.2f);
            int reads = item.gameObject.ComponentReads;
            Enter(item);
            Assert.That(item.gameObject.ComponentReads, Is.EqualTo(reads));
            Enter(enemy);
            Assert.That(health.Hits, Is.EqualTo(1));
            Enter(head);
            Assert.That(Controller(head).Applies, Is.Zero);
            Scan(item, head);
            Assert.That(Controller(head).Applies, Is.EqualTo(1));
        }

        [Test]
        public void GuardActivationChecksForNewCartBeforeTheOriginalAdd()
        {
            ModConfig.CartNestingGuardEnabled.Value = false;
            Tick(0.01f);
            var root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ItemVehicle>();
            ModConfig.CartNestingGuardEnabled.Value = true;
            Tick(0.02f);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
            Scan(root);
            Assert.That(Cart.itemsInCart, Is.Empty);
        }

        [Test]
        public void OptionalLifecyclePatchesHaveIndependentFailureScopes()
        {
            var start = typeof(ValuableObjectStartPatch).GetCustomAttribute<PatchFeatureAttribute>();
            var retire = typeof(PhysGrabObjectDestroyPatch).GetCustomAttribute<PatchFeatureAttribute>();
            Assert.That(start.Feature, Is.EqualTo(FeatureId.DynamicValuables));
            Assert.That(retire.Feature, Is.EqualTo(FeatureId.ObjectRetirement));
            var root = NewRoot();
            Enter(root);
            Runtime.Availability.MarkUnavailable(retire.Feature, "missing OnDestroy");
            var valuable = root.gameObject.AddComponent<ValuableObject>();
            valuable.volumeType = ValuableVolume.Type.Big;
            StartValuable(valuable);
            Assert.That(Runtime.Invalidations.Count, Is.EqualTo(1));
            Tick(0.02f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void AvailabilityMatchesTheDeclaredDependenciesRegardlessOfFailureOrder()
        {
            var features = (FeatureId[])System.Enum.GetValues(typeof(FeatureId));
            Assert.That(features.Length, Is.EqualTo(FeatureIds.Count));
            foreach (FeatureId failed in features)
            {
                var availability = new FeatureAvailability();
                availability.MarkUnavailable(failed, "failure");
                availability.MarkUnavailable(failed, "failure");
                foreach (FeatureId current in features)
                {
                    bool affected = current == failed ||
                        System.Array.IndexOf(FeatureIds.DependenciesOf(current), failed) >= 0;
                    Assert.That(availability.IsAvailable(current), Is.EqualTo(!affected), failed + " -> " + current);
                }

                availability.MarkUnavailable(FeatureId.Core, "core");
                foreach (FeatureId current in features)
                {
                    Assert.That(availability.IsAvailable(current), Is.EqualTo(
                        current == FeatureId.ValuableBoxSupport && current != failed));
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PendingVehicleConversionIsGuardedBeforeAnyAddOrPriceUpdate(bool saturated)
        {
            var root = NewRoot(ValuableVolume.Type.Small);
            Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _);
            if (saturated)
            {
                for (int i = 0; i < Game.InvalidationQueue.Capacity; i++)
                {
                    var other = NewRoot();
                    Enter(other);
                    ShrinkCartApi.Invalidate(other);
                }
            }

            int events = 0;
            ShrinkCartApi.TrySubscribePresence((r, present) => events++);
            root.GetComponent<ValuableObject>().dollarValueCurrent = 23.9f;
            var vehicle = root.gameObject.AddComponent<ItemVehicle>();
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(saturated ? InvalidateResult.RetryLater : InvalidateResult.Accepted));
            var info = Facts(root);
            int count = DebugCounters.Classifications;
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
            int reads = root.gameObject.ComponentReads;
            for (int i = 0; i < 100; i++) Enter(root);
            Assert.That(root.gameObject.ComponentReads, Is.EqualTo(reads));
            Assert.That(info.WaitingSince, Is.Zero);
            Assert.That(DebugCounters.Classifications, Is.EqualTo(count));
            Cart.itemsInCartCount = 1;
            Cart.haulCurrent = 23;
            Scan(root);
            Assert.That(Cart.itemsInCart, Is.Empty);
            Assert.That(Cart.itemsInCartCount, Is.Zero);
            Assert.That(Cart.haulCurrent, Is.Zero);
            Tick(0.05f);
            Assert.That(events, Is.Zero);
            Assert.That(Controller(root).Applies, Is.Zero);
            vehicle.Destroyed = true;
            ShrinkCartApi.Invalidate(root);
            Scan(root);
            Assert.That(Cart.itemsInCart, Is.EqualTo(new[] { root }));
            Tick(0.1f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void ADeferredCartDoesNotBypassNestingOrChangeTheRemainingOrderAndValue()
        {
            var retained = NewRoot(ValuableVolume.Type.Tiny);
            var vehicle = NewRoot(ValuableVolume.Type.Big);
            vehicle.gameObject.AddComponent<ItemVehicle>();
            vehicle.GetComponent<ValuableObject>().dollarValueCurrent = 29.9f;
            var cannon = NewRoot(ValuableVolume.Type.Big, "Item Cart Cannon");
            cannon.GetComponent<ValuableObject>().dollarValueCurrent = 9.9f;
            Enter(vehicle);
            Enter(cannon);
            ShrinkCartApi.Invalidate(vehicle);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, vehicle, out _), Is.True);
            Cart.itemsInCartCount = 3;
            Cart.haulCurrent = 120;
            Scan(null, vehicle, retained, cannon);
            Assert.That(Cart.itemsInCart, Is.EqualTo(new PhysGrabObject[] { null, retained }));
            Assert.That(Cart.haulCurrent, Is.EqualTo(82));
            Assert.That(Cart.itemsInCartCount, Is.EqualTo(1));
            Assert.That(Controller(retained).Applies, Is.EqualTo(1));
            Assert.That(Controller(vehicle).Applies, Is.Zero);
            Assert.That(Controller(cannon).Applies, Is.Zero);
        }

        [Test]
        public void ScanDetectsAFormerVehicleBecomingValuableWithoutNotification()
        {
            var root = NewRoot();
            var vehicle = root.gameObject.AddComponent<ItemVehicle>();
            Scan(root);
            Assert.That(Cart.itemsInCart, Is.Empty);
            vehicle.Destroyed = true;
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            Tick(1.1f);
            Scan(root);
            Assert.That(Cart.itemsInCart, Is.EqualTo(new[] { root }));
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void SameScanExcludesANewVehicleBeforePublishingOrCharging()
        {
            var root = NewRoot();
            Scan(root);
            int messages = 0;
            ShrinkCartApi.TrySubscribePresence((r, present) => messages++);
            root.gameObject.AddComponent<ItemVehicle>();
            root.gameObject.AddComponent<ValuableObject>().dollarValueCurrent = 29.9f;
            Cart.itemsInCartCount = 1;
            Cart.haulCurrent = 29;
            Tick(1.1f);
            Scan(root);
            Tick(1.2f);
            Assert.That(Cart.itemsInCart, Is.Empty);
            Assert.That(Cart.haulCurrent, Is.Zero);
            Assert.That(Cart.itemsInCartCount, Is.Zero);
            Assert.That(messages, Is.Zero);
        }

        [Test]
        public void FailedCartReadKeepsProtectionAndDoesNotDisableOtherCarts()
        {
            var root = NewRoot();
            var vehicle = root.gameObject.AddComponent<ItemVehicle>();
            var other = NewRoot(null, "Item Cart Cannon");
            Enter(root);
            root.gameObject.FailComponentRead = true;
            ShrinkCartApi.Invalidate(root);
            Tick(0.01f);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
            Scan(other, root);
            Assert.That(Runtime.Availability.IsAvailable(FeatureId.CartNestingGuard), Is.True);
            Assert.That(Cart.itemsInCart, Does.Not.Contain(other));
            root.gameObject.FailComponentRead = false;
            vehicle.Destroyed = true;
            Tick(1.1f);
            Scan(root);
            Assert.That(Cart.itemsInCart, Is.EqualTo(new[] { root }));
        }

        [Test]
        public void OverflowCartCanLoseItsExclusionAfterConversionAndARealScan()
        {
            var root = NewRoot(ValuableVolume.Type.Big);
            var vehicle = root.gameObject.AddComponent<ItemVehicle>();
            Enter(root);
            for (int i = 0; i < Game.InvalidationQueue.Capacity; i++)
            {
                var other = NewRoot();
                Enter(other);
                ShrinkCartApi.Invalidate(other);
            }

            vehicle.Destroyed = true;
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.RetryLater));
            Enter(root);
            Assert.That(Controller(root).Applies, Is.Zero);
            Tick(0.1f);
            Scan(root);
            Tick(0.2f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void LastCartLookupDoesNotSurvivePruneLevelChangeOrAnIdCollision()
        {
            var info = Runtime.Carts.GetOrRegister(Cart);
            var other = new UnityEngine.GameObject().AddComponent<PhysGrabCart>();
            other.Id = Cart.Id;
            var replacement = Runtime.Carts.GetOrRegister(other);
            Assert.That(replacement, Is.Not.SameAs(info));
            Assert.That(Runtime.Carts.GetOrRegister(other), Is.SameAs(replacement));
            other.Destroyed = true;
            Runtime.Carts.Prune(1f);
            Assert.That(Runtime.Carts.Count, Is.Zero);
            var fresh = Runtime.Carts.GetOrRegister(Cart);
            Assert.That(fresh, Is.Not.SameAs(info));
            Runtime.OnLevelChanging(2f);
            Assert.That(Runtime.Carts.GetOrRegister(Cart), Is.Not.SameAs(fresh));
            Assert.That(Runtime.Carts.Count, Is.EqualTo(1));
        }

        [Test]
        public void ItemAndHeadCanExchangeRolesWithoutSharingAnActivePresenceEntry()
        {
            ModConfig.DeadHeadScalingEnabled.Value = true;
            Tick(0.02f);
            var root = NewRoot(ValuableVolume.Type.Tiny);
            Enter(root);
            var itemPresence = Facts(root).ScalePresence;
            var head = root.gameObject.AddComponent<PlayerDeathHead>();
            head.triggered = true;
            head.physGrabObject = root;
            ShrinkCartApi.Invalidate(root);
            Tick(0.1f);
            Scan(root);
            var headPresence = Facts(root).ScalePresence;
            Assert.That(headPresence, Is.Not.SameAs(itemPresence));
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(Controller(root).Applies, Is.EqualTo(2));
            head.Destroyed = true;
            ShrinkCartApi.Invalidate(root);
            Tick(2f);
            Enter(root);
            Assert.That(Controller(root).Restores, Is.EqualTo(2));
            Assert.That(Controller(root).Applies, Is.EqualTo(3));
            Scan();
            Tick(2.6f);
            Assert.That(Controller(root).Restores, Is.EqualTo(3));
        }

        [Test]
        public void ReentrantScanOfTheSameCartCannotStartAnEarlyLeaveTimer()
        {
            var retained = NewRoot(ValuableVolume.Type.Small);
            var changed = NewRoot(ValuableVolume.Type.Big);
            int left = 0;
            ShrinkCartApi.TrySubscribePresence((r, present) => { if (r == retained && !present) left++; });
            Scan(retained, changed);
            Tick(0.01f);
            changed.GetComponent<ValuableObject>().Destroyed = true;
            ShrinkCartApi.Invalidate(changed);
            Tick(0.1f);
            ScaleManager.OnUpdateOptions = _ => Scan();
            Scan(retained, changed);
            ScaleManager.OnUpdateOptions = null;
            Tick(0.7f);
            Assert.That(Controller(changed).Restores, Is.EqualTo(1));
            Assert.That(Controller(retained).Restores, Is.Zero);
            Assert.That(left, Is.Zero);
            Scan();
            Tick(1.3f);
            Assert.That(Controller(retained).Restores, Is.EqualTo(1));
            Assert.That(left, Is.EqualTo(1));
        }

        [Test]
        public void NestedScanDuringRestoreCannotReportObjectsStillInTheOuterCartAsGone()
        {
            var changed = NewRoot(ValuableVolume.Type.Big);
            var retained = NewRoot(ValuableVolume.Type.Small);
            var nested = new UnityEngine.GameObject().AddComponent<PhysGrabCart>();
            nested.objectInCartCheckTimer = 0.5f;
            int left = 0;
            ShrinkCartApi.TrySubscribePresence((r, present) => { if (r == retained && !present) left++; });
            Scan(changed, retained);
            Tick(0.01f);
            changed.GetComponent<ValuableObject>().Destroyed = true;
            ShrinkCartApi.Invalidate(changed);
            Tick(0.1f);
            ScaleManager.OnUpdateOptions = _ => Runtime.Router.OnScanMaybeCompleted(nested);
            Scan(changed, retained);
            ScaleManager.OnUpdateOptions = null;
            Tick(0.7f);
            Assert.That(Controller(changed).Restores, Is.EqualTo(1));
            Assert.That(Controller(retained).Restores, Is.Zero);
            Assert.That(left, Is.Zero);
            Scan();
            Tick(1.3f);
            Assert.That(Controller(retained).Restores, Is.EqualTo(1));
            Assert.That(left, Is.EqualTo(1));
        }

        [Test]
        public void ReusedScanRecordsStillVerifyTheNextBodyBeforeScaling()
        {
            var first = NewRoot(ValuableVolume.Type.Big);
            var next = NewRoot(ValuableVolume.Type.Tiny);
            Enter(first);
            first.GetComponent<ValuableObject>().Destroyed = true;
            ShrinkCartApi.Invalidate(first);
            Tick(0.1f);
            ScaleManager.OnUpdateOptions = _ =>
            {
                next.rb = next.gameObject.AddComponent<UnityEngine.Rigidbody>();
                next.gameObject.AddComponent<ItemEquippable>().Equipped = true;
            };
            Scan(first, next);
            Assert.That(Controller(first).Restores, Is.EqualTo(1));
            Assert.That(Facts(next).Body, Is.SameAs(next.rb));
            Assert.That(Controller(next).Applies, Is.Zero);
        }

        [Test]
        public void PresenceWriterFailureDoesNotDisableOtherGameplay()
        {
            Assert.That(ShrinkCartApi.TrySubscribePresence((r, present) => { }), Is.True);
            var root = NewRoot(ValuableVolume.Type.Big);
            Enter(root);
            Tick(0.01f);
            var info = Runtime.Classifier.Get(root);
            // 仅破坏旁路观察器的内部一致性，下一次 MarkSeen 会遇到重复记录。
            Runtime.Router.Presence.Tracker.Remove(info.TrackingId);
            typeof(PhysGrabInCartAddPatch).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { Trigger, root, info, true });
            Tick(0.02f);
            Assert.That(Runtime.Availability.IsAvailable(FeatureId.CartObservation), Is.True);
            Assert.That(Runtime.Availability.IsAvailable(FeatureId.PlayerScaling), Is.True);
            var other = NewRoot(ValuableVolume.Type.Tiny);
            Enter(other);
            Assert.That(Controller(other).Applies, Is.EqualTo(1));
            Scan();
            Tick(0.6f);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
        }
    }
}
