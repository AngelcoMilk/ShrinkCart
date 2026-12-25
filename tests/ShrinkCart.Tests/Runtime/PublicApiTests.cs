using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Bootstrap;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Domain;
using ShrinkCart.Game;
using ShrinkCart.Patches;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class PublicApiTests : CartFixture
    {
        [Test]
        public void VersionOneHasOnlyQueryNotificationAndPairedSubscriptionMethods()
        {
            Assert.That(ShrinkCartApi.Version, Is.EqualTo(1));
            Assert.That(ShrinkCartApi.MinorVersion, Is.Zero);
            Type api = typeof(ShrinkCartApi);
            MethodInfo[] methods = api.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            Assert.That(methods.Select(m => m.Name), Is.EquivalentTo(new[]
            {
                "get_Version", "get_MinorVersion", "TryGetState", "Invalidate", "TrySubscribePresence", "UnsubscribePresence"
            }));
            var callbacks = new[] { typeof(Action<PhysGrabObject, bool>) };
            Assert.That(api.GetMethod("TrySubscribePresence", callbacks).ReturnType, Is.EqualTo(typeof(bool)));
            Assert.That(api.GetMethod("UnsubscribePresence", callbacks).ReturnType, Is.EqualTo(typeof(void)));
            MethodInfo query = api.GetMethod("TryGetState", new[] { typeof(PhysGrabObject), typeof(ShrinkCartState).MakeByRefType() });
            Assert.That(query.ReturnType, Is.EqualTo(typeof(bool)));
            Assert.That(query.GetParameters()[1].IsOut, Is.True);
            Assert.That(api.GetMethod("Invalidate", new[] { typeof(PhysGrabObject) }).ReturnType,
                Is.EqualTo(typeof(InvalidateResult)));
            Assert.That(typeof(ShrinkCartState).IsValueType, Is.True);
            foreach (PropertyInfo property in typeof(ShrinkCartState).GetProperties())
            {
                Assert.That(property.CanWrite, Is.False, property.Name);
                Assert.That(property.PropertyType.IsEnum || property.PropertyType.IsPrimitive, Is.True, property.Name);
            }
        }

        [Test]
        public void UnknownRootsCannotBeRegisteredByQueriesOrNotifications()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Big);
            int reads = root.gameObject.ComponentReads;
            Assert.That(ShrinkCartApi.TryGetState(root, out ShrinkCartState state), Is.False);
            Assert.That(state.Status, Is.EqualTo(ShrinkCartStatus.NotObserved));
            Assert.That(state.Kind, Is.EqualTo(ShrinkCartKind.Unknown));
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Ignored));
            Assert.That(root.gameObject.ComponentReads, Is.EqualTo(reads));
            Assert.That(Runtime.Classifier.Count, Is.Zero);
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(Runtime.Items.TrackedCount, Is.Zero);
        }

        [Test]
        public void SnapshotReportsActiveSessionWithoutApplyingNewConfiguration()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Tiny);
            Enter(root);
            ObjectInfo info = Runtime.Classifier.Get(root);
            int previous = info.ShrinkConfigVersion;
            ModConfig.TinyScaleFactor.Value = 0.23f;
            ModConfig.ScaleMassWithSize.Value = false;
            ShrinkCartState state = Read(root);
            Assert.That(state.Status, Is.EqualTo(ShrinkCartStatus.Ok));
            Assert.That(state.IsAuthoritative, Is.True);
            Assert.That(state.Kind, Is.EqualTo(ShrinkCartKind.Item));
            Assert.That(state.ActiveFactor, Is.EqualTo(0.8f));
            Assert.That(state.Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(Controller(root).CurrentOptions.PreserveMass, Is.False);
            Assert.That(info.ShrinkConfigVersion, Is.EqualTo(previous));
            Assert.That(Controller(root).Updates, Is.Zero);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void RejectsInvalidInputAndWrongThreadBeforeTouchingUnity()
        {
            PhysGrabObject root = NewRoot();
            Enter(root);
            Assert.That(ShrinkCartApi.TryGetState(null, out ShrinkCartState state), Is.False);
            Assert.That(state.Status, Is.EqualTo(ShrinkCartStatus.InvalidRoot));
            Assert.That(ShrinkCartApi.Invalidate(null), Is.EqualTo(InvalidateResult.InvalidRoot));
            Assert.That(Task.Run(() => ShrinkCartApi.Invalidate(root)).Result,
                Is.EqualTo(InvalidateResult.WrongThread));
            Assert.That(Task.Run(() =>
            {
                ShrinkCartApi.TryGetState(root, out ShrinkCartState background);
                return background.Status;
            }).Result, Is.EqualTo(ShrinkCartStatus.WrongThread));
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
        }

        [Test]
        public void ClientCannotMutateEvenBeforeAuthorityPollAndLosesOldCache()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            SemiFunc.Host = false;
            Assert.That(Read(root).IsAuthoritative, Is.False);
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.NotHost));
            Tick(0.3f);
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(Runtime.Classifier.Count, Is.Zero);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(Controller(root).Restores, Is.Zero);
            SemiFunc.Host = true;
            Tick(0.6f);
            Enter(root);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
        }

        [Test]
        public void ACoalescedBatchUpdatesFactsOnceAndNeverInjectsPresenceOrDamage()
        {
            PhysGrabObject prop = NewRoot();
            Enter(prop);
            Enemy enemy = prop.gameObject.AddComponent<Enemy>();
            enemy.Health = new EnemyHealth();
            Assert.That(ShrinkCartApi.Invalidate(prop), Is.EqualTo(InvalidateResult.Accepted));
            for (int i = 0; i < 100; i++)
            {
                Assert.That(ShrinkCartApi.Invalidate(prop), Is.EqualTo(InvalidateResult.Accepted));
            }

            Assert.That(Read(prop).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Pending));
            Assert.That(Read(prop).Kind, Is.EqualTo(ShrinkCartKind.Unknown));
            Assert.That(Runtime.Invalidations.Count, Is.EqualTo(1));
            int before = DebugCounters.Classifications;
            Tick(0.01f);
            Assert.That(Read(prop).Kind, Is.EqualTo(ShrinkCartKind.Enemy));
            Assert.That(Read(prop).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Current));
            Assert.That(DebugCounters.Classifications, Is.EqualTo(before + 1));
            Assert.That(enemy.Health.Hits, Is.Zero);
            Assert.That(Controller(prop).Applies, Is.Zero);
            Enter(prop);
            Assert.That(enemy.Health.Hits, Is.EqualTo(1));
        }

        [Test]
        public void QueueIsBoundedAndFullQueueStillAcceptsDuplicates()
        {
            PhysGrabObject[] roots = new PhysGrabObject[InvalidationQueue.Capacity + 1];
            for (int i = 0; i < roots.Length; i++)
            {
                roots[i] = NewRoot();
                Enter(roots[i]);
                InvalidateResult result = ShrinkCartApi.Invalidate(roots[i]);
                Assert.That(result, Is.EqualTo(i == InvalidationQueue.Capacity ? InvalidateResult.RetryLater : InvalidateResult.Accepted));
            }

            Assert.That(ShrinkCartApi.Invalidate(roots[0]), Is.EqualTo(InvalidateResult.Accepted));
            Assert.That(Read(roots[roots.Length - 1]).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Stale));
            int before = DebugCounters.Classifications;
            Tick(0.01f);
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(DebugCounters.Classifications, Is.EqualTo(before + InvalidationQueue.Capacity));
            Assert.That(UnityEngine.Object.SceneQueries, Is.EqualTo(1), "Only on authority gain");
        }

        [Test]
        public void ComponentExceptionsAreIsolatedAndBackOffUntilAnActualScan()
        {
            PhysGrabObject broken = NewRoot();
            PhysGrabObject healthy = NewRoot();
            Enter(broken);
            Enter(healthy);
            broken.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Wide;
            healthy.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            ShrinkCartApi.Invalidate(broken);
            ShrinkCartApi.Invalidate(healthy);
            broken.gameObject.FailComponentRead = true;
            Tick(0.01f);
            Assert.That(ShrinkCartApi.TryGetState(broken, out ShrinkCartState failure), Is.False);
            Assert.That(failure.Status, Is.EqualTo(ShrinkCartStatus.ReadFailed));
            broken.gameObject.FailComponentRead = false;
            Assert.That(Read(broken).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Failed));
            Assert.That(ShrinkCartApi.Invalidate(broken), Is.EqualTo(InvalidateResult.RetryLater));
            Assert.That(Facts(healthy).Category, Is.EqualTo(ShrinkCategory.Big));
            Assert.That(Runtime.Lifecycle.IsAvailable(FeatureId.CartObservation), Is.True);
            Tick(1.1f);
            Scan(broken);
            Assert.That(Read(broken).Status, Is.EqualTo(ShrinkCartStatus.Ok));
            Assert.That(Facts(broken).Category, Is.EqualTo(ShrinkCategory.Wide));
        }

        [Test]
        public void CancelledNativeTriggerAndScanCannotDispatchActions()
        {
            int notifications = 0;
            ShrinkCartApi.TrySubscribePresence((item, present) => notifications++);
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out ObjectInfo observed), Is.False);
            typeof(PhysGrabInCartAddPatch).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { Trigger, root, observed, false });
            Assert.That(Controller(root).Applies, Is.Zero);
            Cart.itemsInCart.Add(root);
            Cart.objectInCartCheckTimer = 0.5f;
            typeof(PhysGrabCartObjectsInCartPatch).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { Cart, true, false });
            Assert.That(DebugCounters.ScansProcessed, Is.Zero);
            Assert.That(Controller(root).Applies, Is.Zero);
            Tick(0.1f);
            Assert.That(notifications, Is.Zero);
            Scan(root);
            Tick(0.2f);
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void NotificationsCannotAttachAMissingControllerOrApplyWhenOneIsAdded()
        {
            PhysGrabObject root = NewRoot();
            Controller(root).Destroyed = true;
            Enter(root);
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Wide;
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Accepted));
            Tick(0.05f);
            ShrinkCartState state = Read(root);
            Assert.That(state.HasController, Is.False);
            Assert.That(state.Phase, Is.EqualTo(ShrinkCartPhase.Observed));
            Assert.That(Facts(root).Category, Is.EqualTo(ShrinkCategory.Wide));
            Enter(root);
            Assert.That(Controller(root), Is.Null);
            ScaleController added = root.gameObject.AddComponent<ScaleController>();
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Accepted));
            Tick(0.1f);
            Assert.That(added.Applies, Is.Zero);
            Enter(root);
            Assert.That(added.Applies, Is.EqualTo(1));
        }

        [Test]
        public void OptionalLifecycleHookFailureDoesNotDisableExplicitRefreshOrNativeScaling()
        {
            Runtime.Availability.MarkUnavailable(FeatureId.DynamicValuables, "optional hook unavailable");
            PhysGrabObject root = NewRoot();
            Enter(root);
            ValuableObject added = root.gameObject.AddComponent<ValuableObject>();
            added.volumeType = ValuableVolume.Type.Medium;
            StartValuable(added);
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Accepted));
            Tick(0.01f);
            Assert.That(Controller(root).Applies, Is.Zero);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void DisabledModSkipsQueuedRefreshUntilAnotherRealChangeIsObserved()
        {
            PhysGrabObject root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Wide;
            ShrinkCartApi.Invalidate(root);
            ModConfig.ModEnabled.Value = false;
            Tick(0.01f);
            Assert.That(Read(root).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Stale));
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Unknown));
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Unavailable));
            ModConfig.ModEnabled.Value = true;
            Tick(1.1f);
            Assert.That(Controller(root).Applies, Is.Zero);
            Scan(root);
            Assert.That(Facts(root).Category, Is.EqualTo(ShrinkCategory.Wide));
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void FirstClassificationFailureDoesNotDisableOtherItemsOrKeepBrokenCache()
        {
            PhysGrabObject broken = NewRoot(ValuableVolume.Type.Tiny);
            PhysGrabObject healthy = NewRoot(ValuableVolume.Type.Big);
            broken.gameObject.FailComponentRead = true;
            Scan(broken, healthy);
            broken.gameObject.FailComponentRead = false;
            Assert.That(Read(broken).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Failed));
            Assert.That(Controller(broken).Applies, Is.Zero);
            Assert.That(Controller(healthy).Applies, Is.EqualTo(1));
            Tick(1.1f);
            Scan(broken, healthy);
            Assert.That(Facts(broken).Category, Is.EqualTo(ShrinkCategory.Tiny));
            Assert.That(Controller(broken).Applies, Is.EqualTo(1));
            Assert.That(Controller(healthy).Applies, Is.EqualTo(1));
        }

        [Test]
        public void ShutdownAndLevelChangeDiscardOldWork()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Tiny);
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            Runtime.OnLevelChanging(0);
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(ShrinkCartApi.TryGetState(root, out _), Is.False);
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            Runtime.Shutdown(0);
            Assert.That(Runtime.Invalidations.Count, Is.Zero);
            Assert.That(Controller(root).Restores, Is.EqualTo(2));
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Unavailable));
            Assert.That(ShrinkCartApi.TryGetState(root, out ShrinkCartState state), Is.False);
            Assert.That(state.Status, Is.EqualTo(ShrinkCartStatus.Unavailable));
            Assert.That(ScaleManager.HasSubscriber, Is.False);
        }
    }
}
