using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using UnityEngine;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class CartPresenceTests : CartFixture
    {
        private readonly List<(PhysGrabObject Root, bool InCart)> _events = new List<(PhysGrabObject, bool)>();

        [SetUp]
        public void Subscribe()
        {
            _events.Clear();
            ShrinkCartApi.TrySubscribePresence(Record);
        }

        private void Record(PhysGrabObject root, bool inCart) => _events.Add((root, inCart));

        [Test]
        public void SteadyCartSignalsStayAllocationFreeBeforeDuringAndAfterSubscription()
        {
            // net472 的引用程序集没有公开该计数器。通过委托读取，避免把反射开销计入结果。
            var counter = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes);
            if (counter == null) Assert.Ignore("This runtime has no per-thread allocation counter.");
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), counter);
            long calibration = allocated();
            var sample = new byte[8192];
            long measured = allocated() - calibration;
            GC.KeepAlive(sample);
            if (measured < sample.Length) Assert.Ignore("The allocation counter did not register a known allocation.");
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            void Observe()
            {
                Enter(root);
                Runtime.Router.OnScanMaybeCompleted(Cart);
                Tick(0.01f);
            }

            void CheckSteadyPath()
            {
                // 原版提供的列表已就绪。测试替身填充列表的 AddRange 在 .NET Framework 上会分配临时数组。
                Scan(root);
                for (int i = 0; i < 128; i++) Observe();
                int reads = root.gameObject.ComponentReads;
                int classifications = DebugCounters.Classifications;
                long before = allocated();
                for (int i = 0; i < 10000; i++) Observe();
                long bytes = allocated() - before;
                Assert.That(bytes, Is.Zero);
                Assert.That(root.gameObject.ComponentReads, Is.EqualTo(reads));
                Assert.That(DebugCounters.Classifications, Is.EqualTo(classifications));
            }

            ShrinkCartApi.UnsubscribePresence(Record);
            CheckSteadyPath();
            ShrinkCartApi.TrySubscribePresence(Record);
            CheckSteadyPath();
            ShrinkCartApi.UnsubscribePresence(Record);
            CheckSteadyPath();
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
            Assert.That(UnityEngine.Object.SceneQueries, Is.EqualTo(1));
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void OnlyTransitionsAreDeliveredAfterNormalProcessing()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Big);
            var phases = new List<ShrinkCartPhase>();
            int thread = 0;
            ShrinkCartApi.TrySubscribePresence((item, present) =>
            {
                thread = Thread.CurrentThread.ManagedThreadId;
                ShrinkCartApi.TryGetState(item, out var state);
                phases.Add(state.Phase);
            });

            Enter(root);
            Scan(root, root);
            Assert.That(_events, Is.Empty, "No callbacks in a trigger or scan");
            Tick(0f);
            int reads = root.gameObject.ComponentReads;
            int classifications = DebugCounters.Classifications;
            for (int i = 0; i < 10000; i++) Enter(root);
            Assert.That(root.gameObject.ComponentReads, Is.EqualTo(reads));
            Assert.That(DebugCounters.Classifications, Is.EqualTo(classifications));
            Tick(0.25f);
            Scan();
            Tick(0.74f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
            Tick(0.75f);
            Tick(2f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true), (root, false) }));
            Assert.That(phases, Is.EqualTo(new[] { ShrinkCartPhase.ActiveOwned, ShrinkCartPhase.Observed }));
            Assert.That(thread, Is.EqualTo(Runtime.MainThreadId));
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(Runtime.Router.Presence.Tracker.Count, Is.Zero);
        }

        [Test]
        public void LeaveDoesNotWaitForRestoreRetriesOrRepeatOnSuccess()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Small);
            Enter(root);
            Tick(0f);
            ScaleManager.SkipRestore = true;
            Scan();
            Tick(0.5f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true), (root, false) }));
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            ScaleManager.SkipRestore = false;
            Tick(0.75f);
            Assert.That(Controller(root).IsScaled, Is.False);
            Assert.That(_events.Count, Is.EqualTo(2));
        }

        [Test]
        public void SubscriptionDuringScaleChangeStartsWithTheNextCompleteSignal()
        {
            ShrinkCartApi.UnsubscribePresence(Record);
            PhysGrabObject first = NewRoot(ValuableVolume.Type.Small);
            PhysGrabObject second = NewRoot();
            Enter(first);
            first.GetComponent<ValuableObject>().Destroyed = true;
            ShrinkCartApi.Invalidate(first);
            Tick(0.1f);
            ScaleManager.OnUpdateOptions = _ => ShrinkCartApi.TrySubscribePresence(Record);
            Scan(first, second);
            Assert.That(Runtime.Router.Presence, Is.Not.Null);
            Tick(1f);
            Assert.That(_events, Is.Empty, "A partial scan must not report any transitions");
            Scan(first, second);
            Tick(2f);
            Assert.That(_events, Is.EqualTo(new[] { (first, true), (second, true) }));
        }

        [Test]
        public void LockedOrbIsObservedWithoutChangingScaleWeightOrTimer()
        {
            PhysGrabObject orb = NewRoot(ValuableVolume.Type.Small, "Valuable Enemy - Big(Clone)");
            ScaleController controller = Controller(orb);
            controller.IsScaled = true;
            controller.CurrentOptions = new ScaleOptions { Factor = 2f, Duration = 9f, RejectExternalApply = true };
            controller.Remaining = 3f;
            orb.rb.mass = 10f;
            orb.massOriginal = 12f;
            Scan(orb);
            Tick(0f);
            Scan();
            Tick(0.5f);
            Assert.That(_events, Is.EqualTo(new[] { (orb, true), (orb, false) }));
            Assert.That(Read(orb).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
            Assert.That(controller.Applies + controller.Restores + controller.Updates, Is.Zero);
            Assert.That(controller.CurrentOptions.Factor, Is.EqualTo(2f));
            Assert.That(controller.CurrentOptions.RejectExternalApply, Is.True);
            Assert.That(controller.Remaining, Is.EqualTo(3f));
            Assert.That(orb.rb.mass, Is.EqualTo(10f));
            Assert.That(orb.massOriginal, Is.EqualTo(12f));
        }

        [Test]
        public void DynamicDoorDoesNotReenterOnReclassificationOrInvalidation()
        {
            PhysGrabObject door = NewRoot(null, "Door");
            Enter(door);
            Tick(0f);
            ValuableObject valuable = door.gameObject.AddComponent<ValuableObject>();
            valuable.volumeType = ValuableVolume.Type.Tall;
            StartValuable(valuable);
            Tick(0.1f);
            Assert.That(Controller(door).Applies, Is.Zero);
            Scan(door);
            Tick(0.2f);
            Assert.That(Controller(door).Applies, Is.EqualTo(1));
            Scan();
            ShrinkCartApi.Invalidate(door);
            Tick(0.3f);
            Tick(0.8f);
            Assert.That(_events, Is.EqualTo(new[] { (door, true), (door, false) }));
        }

        [Test]
        public void NoScanKeepsPresenceAndTransferDuringDebounceIsContinuous()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Medium);
            ModConfig.CartLeaveDebounceSeconds.Value = 1f;
            Scan(root);
            Tick(0f);
            Tick(30f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
            Scan();
            Tick(30.75f);
            var firstCart = Cart;
            Cart = new GameObject().AddComponent<PhysGrabCart>();
            Trigger.cart = Cart;
            Scan(root);
            firstCart.Destroyed = true;
            Tick(32f);
            Scan();
            Tick(32.75f);
            Enter(root);
            Tick(34f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
            Assert.That(Controller(root).Restores, Is.Zero);
            Scan();
            Tick(35f);
            Scan(root);
            Tick(36f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true), (root, false), (root, true) }));
        }

        [Test]
        public void CartDestructionUsesLeaveDelayWhileObjectDestructionIsSilent()
        {
            PhysGrabObject a = NewRoot();
            PhysGrabObject b = NewRoot();
            Scan(a, b);
            Tick(0f);
            Cart.Destroyed = true;
            Tick(1f);
            DestroyRoot(b);
            Tick(1.49f);
            Assert.That(_events.Count, Is.EqualTo(2));
            Tick(1.5f);
            Assert.That(_events.Count, Is.EqualTo(3));
            Assert.That(_events[2], Is.EqualTo((a, false)));
            Assert.That(Runtime.Router.Presence.Tracker.Count, Is.Zero);
        }

        [Test]
        public void RetiredRootsAndIdReuseCannotDeliverStaleCallbacks()
        {
            PhysGrabObject gone = NewRoot();
            PhysGrabObject replaced = NewRoot();
            PhysGrabObject respawned = NewRoot();
            Scan(gone, replaced, respawned);
            int oldId = gone.gameObject.Id;
            DestroyRoot(gone);
            replaced.rb = replaced.gameObject.AddComponent<Rigidbody>();
            ScaleManager.Respawn(respawned.gameObject, new GameObject());
            PhysGrabObject fresh = NewRoot();
            fresh.gameObject.Id = oldId;
            Enter(fresh);
            Tick(0f);
            Assert.That(_events.Count, Is.EqualTo(1));
            Assert.That(_events[0].Root, Is.SameAs(fresh));
            Assert.That(_events[0].InCart, Is.True);
            Assert.That(Runtime.Router.Presence.Tracker.Count, Is.EqualTo(1));
            Scan(fresh, replaced);
            Tick(1f);
            Assert.That(_events.Count, Is.EqualTo(2));
            Assert.That(_events[1], Is.EqualTo((replaced, true)));
        }

        [Test]
        public void NoObserversOrCancelledObjectsCannotCreateSpuriousNotifications()
        {
            ShrinkCartApi.UnsubscribePresence(Record);
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Big);
            Enter(root);
            Assert.That(Runtime.Router.Presence, Is.Null);
            ShrinkCartApi.TrySubscribePresence(Record);
            PhysGrabObject blocked = NewRoot();
            blocked.gameObject.AddComponent<PhysGrabCart>();
            Enter(blocked);
            Scan(blocked);
            Tick(0.1f);
            Assert.That(_events, Is.Empty, "No replay of old observations or blocked objects");
            Enter(root);
            ShrinkCartApi.UnsubscribePresence(Record);
            Assert.That(Runtime.Router.Presence, Is.Null);
            ShrinkCartApi.TrySubscribePresence(Record);
            Tick(0.2f);
            Assert.That(_events, Is.Empty, "A new subscriber must not inherit the old queue");
            Enter(root);
            Tick(0.3f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
            Assert.That(UnityEngine.Object.SceneQueries, Is.EqualTo(1));
        }

        [Test]
        public void BrokenListenerAndSelfUnsubscriptionDoNotAffectOtherListenersOrRestoration()
        {
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Wide);
            int before = 0;
            int after = 0;
            Action<PhysGrabObject, bool> failing = (item, present) => throw new InvalidOperationException("consumer");
            void Once(PhysGrabObject item, bool present)
            {
                before++;
                ShrinkCartApi.UnsubscribePresence(Once);
            }

            ShrinkCartApi.TrySubscribePresence(Once);
            ShrinkCartApi.TrySubscribePresence(failing);
            ShrinkCartApi.TrySubscribePresence((item, present) => throw new BrokenException());
            ShrinkCartApi.TrySubscribePresence((item, present) => after++);
            Enter(root);
            Tick(0f);
            Scan();
            Tick(0.5f);
            Assert.That(before, Is.EqualTo(1));
            Assert.That(after, Is.EqualTo(2));
            Assert.That(Controller(root).Restores, Is.EqualTo(1));
            Assert.That(Runtime.Lifecycle.IsAvailable(FeatureId.CartObservation), Is.True);
        }

        private sealed class BrokenException : Exception
        {
            public override string Message => throw new InvalidOperationException("consumer formatting error");
        }

        [Test]
        public void ReplacingTheLastListenerInACallbackCancelsTheOldBatch()
        {
            PhysGrabObject first = NewRoot();
            PhysGrabObject second = NewRoot();
            int called = 0;
            void Replace(PhysGrabObject item, bool present)
            {
                called++;
                ShrinkCartApi.UnsubscribePresence(Replace);
                ShrinkCartApi.TrySubscribePresence(Record);
            }

            ShrinkCartApi.UnsubscribePresence(Record);
            ShrinkCartApi.TrySubscribePresence(Replace);
            Scan(first, second);
            Tick(0f);
            Assert.That(called, Is.EqualTo(1));
            Assert.That(_events, Is.Empty);
            Scan(first, second);
            Tick(0.1f);
            Assert.That(_events, Is.EqualTo(new[] { (first, true), (second, true) }));
        }

        [Test]
        public void NewSignalsAndNotificationsFromAHandlerWaitForTheNextUpdate()
        {
            PhysGrabObject a = NewRoot();
            PhysGrabObject b = NewRoot();
            InvalidateResult result = default;
            ShrinkCartApi.TrySubscribePresence((item, present) =>
            {
                if (item == a)
                {
                    result = ShrinkCartApi.Invalidate(a);
                    Enter(b);
                }
            });
            Enter(a);
            Tick(0f);
            Assert.That(result, Is.EqualTo(InvalidateResult.Accepted));
            Assert.That(_events, Is.EqualTo(new[] { (a, true) }));
            Assert.That(Read(a).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Pending));
            Tick(0.1f);
            Assert.That(_events, Is.EqualTo(new[] { (a, true), (b, true) }));
            Assert.That(Read(a).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Current));
        }

        [Test]
        public void LevelResetDuringCallbackCancelsRemainingBatchAndKeepsSubscriptions()
        {
            PhysGrabObject a = NewRoot();
            PhysGrabObject b = NewRoot();
            Action<PhysGrabObject, bool> reset = (item, present) => Runtime.OnLevelChanging(Time.time);
            ShrinkCartApi.TrySubscribePresence(reset);
            int lateCalls = 0;
            ShrinkCartApi.TrySubscribePresence((item, present) => lateCalls++);
            Scan(a, b);
            Tick(0f);
            Assert.That(_events, Is.EqualTo(new[] { (a, true) }));
            Assert.That(lateCalls, Is.Zero);
            ShrinkCartApi.UnsubscribePresence(reset);
            Enter(b);
            Tick(1f);
            Assert.That(_events, Is.EqualTo(new[] { (a, true), (b, true) }));
            Assert.That(lateCalls, Is.EqualTo(1));
        }

        [Test]
        public void ATransientAuthorityReadErrorPausesDispatchWithoutDuplicatingEntry()
        {
            var first = NewRoot();
            var second = NewRoot();
            Enter(first);
            Tick(0.01f);
            SemiFunc.FailHostCheck = true;
            Enter(first);
            Enter(second);
            Tick(0.1f);
            Assert.That(_events, Is.EqualTo(new[] { (first, true) }));
            SemiFunc.FailHostCheck = false;
            Enter(first);
            Tick(0.2f);
            Assert.That(_events, Is.EqualTo(new[] { (first, true), (second, true) }));
            Scan();
            Tick(1f);
            Assert.That(_events.Count, Is.EqualTo(4));
        }

        [Test]
        public void TransientAuthorityErrorInAListenerDoesNotRepeatOrLoseTheMessage()
        {
            var root = NewRoot();
            int calls = 0;
            ShrinkCartApi.TrySubscribePresence((r, present) => SemiFunc.FailHostCheck = true);
            ShrinkCartApi.TrySubscribePresence((r, present) => calls++);
            Enter(root);
            Tick(0.01f);
            Assert.That(calls, Is.Zero);
            SemiFunc.FailHostCheck = false;
            Tick(0.02f);
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
        }

        [Test]
        public void ADisabledObserverDoesNotQueueAnEntryBetweenUpdates()
        {
            var root = NewRoot();
            ModConfig.ModEnabled.Value = false;
            Enter(root);
            ModConfig.ModEnabled.Value = true;
            Tick(0.1f);
            Assert.That(_events, Is.Empty);
            Enter(root);
            Tick(0.2f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
        }

        [Test]
        public void ClientAndDisabledModDropQueuedWorkAndShutdownReleasesHandlers()
        {
            PhysGrabObject root = NewRoot();
            Enter(root);
            SemiFunc.Host = false;
            Tick(0.1f); // 权限轮询仍缓存为主机
            Assert.That(_events, Is.Empty);
            Tick(0.3f);
            Enter(root);
            Tick(0.4f);
            Assert.That(_events, Is.Empty);
            SemiFunc.Host = true;
            Tick(0.6f);
            Enter(root);
            ModConfig.ModEnabled.Value = false;
            Tick(0.7f);
            Assert.That(_events, Is.Empty);
            Assert.That(Runtime.Router.Presence.Tracker.Count, Is.Zero);
            ModConfig.ModEnabled.Value = true;
            Tick(0.8f);
            Enter(root);
            Tick(0.9f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
            Runtime.Shutdown(1f);
            Assert.That(Runtime.Router.Presence, Is.Null);
            ShrinkCartApi.TrySubscribePresence(Record);
            Assert.That(Runtime.Router.Presence, Is.Null);
        }

        [Test]
        public void ListeningAloneCannotEnableGameplayFeatures()
        {
            ModConfig.CartShrinkingEnabled.Value = false;
            ModConfig.CartNestingGuardEnabled.Value = false;
            ModConfig.EnemyInCartInstantKill.Value = false;
            Tick(0.1f);
            PhysGrabObject root = NewRoot(ValuableVolume.Type.Tiny);
            PhysGrabObject enemy = NewRoot();
            EnemyHealth health = enemy.gameObject.AddComponent<Enemy>().Health = new EnemyHealth();
            Scan(root, enemy);
            Tick(0.2f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true), (enemy, true) }));
            Assert.That(Controller(root).Applies, Is.Zero);
            Assert.That(health.Hits, Is.Zero);
            Runtime.Availability.MarkUnavailable(FeatureId.CartObservation, "patch missing");
            Tick(0.3f);
            Assert.That(Runtime.Router.Presence.Tracker.Count, Is.Zero);
        }

        [Test]
        public void WrongThreadCannotRegisterOrRemoveCallbacks()
        {
            int workerCalls = 0;
            Task.Run(() =>
            {
                ShrinkCartApi.UnsubscribePresence(Record);
                ShrinkCartApi.TrySubscribePresence((item, present) => workerCalls++);
            }).Wait();
            PhysGrabObject root = NewRoot();
            Enter(root);
            Tick(0f);
            Assert.That(_events, Is.EqualTo(new[] { (root, true) }));
            Assert.That(workerCalls, Is.Zero);
        }
    }
}
