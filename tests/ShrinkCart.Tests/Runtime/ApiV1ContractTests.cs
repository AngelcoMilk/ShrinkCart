using System;
using System.Collections.Generic;
using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Bootstrap;
using ShrinkCart.Config;
using ShrinkCart.Core;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class ApiV1ContractTests : CartFixture
    {
        [Test]
        public void BeforeStartupOrAfterShutdownThereIsNoRegistrationOrAdmission()
        {
            Action<PhysGrabObject, bool> listener = (r, p) => { };
            ShrinkCartRuntime.Current = null;
            try
            {
                Assert.That(ShrinkCartApi.TryGetState(null, out var state), Is.False);
                Assert.That(state.Status, Is.EqualTo(ShrinkCartStatus.Unavailable));
                Assert.That(state.ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Unknown));
                Assert.That(state.Kind, Is.EqualTo(ShrinkCartKind.Unknown));
                Assert.That(state.Phase, Is.EqualTo(ShrinkCartPhase.Unknown));
                Assert.That(state.ActiveFactor, Is.EqualTo(1f));
                Assert.That(ShrinkCartApi.Invalidate(null), Is.EqualTo(InvalidateResult.Unavailable));
                Assert.That(ShrinkCartApi.TrySubscribePresence(listener), Is.False);
                ShrinkCartApi.UnsubscribePresence(listener);
            }
            finally
            {
                ShrinkCartRuntime.Current = Runtime;
            }

            Assert.That(ShrinkCartApi.TrySubscribePresence(null), Is.False);
            Assert.That(Runtime.Router.Presence, Is.Null);
            Runtime.Shutdown(0f);
            Assert.That(ShrinkCartApi.TrySubscribePresence(listener), Is.False);
            Assert.That(Runtime.Router.Presence, Is.Null);
        }

        [Test]
        public void QueryAndClassificationStatusesAreIndependentAcrossRuleChanges()
        {
            ModConfig.CartShrinkingEnabled.Value = false;
            ModConfig.CartNestingGuardEnabled.Value = false;
            ModConfig.EnemyInCartInstantKill.Value = false;
            ModConfig.DeadHeadScalingEnabled.Value = false;
            Tick(0.01f);
            ShrinkCartApi.TrySubscribePresence((r, p) => { });
            var root = NewRoot(ValuableVolume.Type.Big);
            Enter(root);
            Assert.That(Read(root).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Unclassified));
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Ignored));
            ModConfig.CartNestingGuardEnabled.Value = true;
            Tick(0.02f);
            Assert.That(Read(root).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Unclassified));
            Enter(root);
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Item));
            ModConfig.CartShrinkingEnabled.Value = true;
            Tick(0.03f);
            var stale = Read(root);
            Assert.That(stale.Status, Is.EqualTo(ShrinkCartStatus.Ok));
            Assert.That(stale.ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Stale));
            Assert.That(stale.Kind, Is.EqualTo(ShrinkCartKind.Unknown));
            Assert.That(stale.Phase, Is.EqualTo(ShrinkCartPhase.Observed));
            Assert.That(stale.ActiveFactor, Is.EqualTo(1f));
            Assert.That(Controller(root).Applies, Is.Zero);
            Enter(root);
            Assert.That(Read(root).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(stale.Phase, Is.EqualTo(ShrinkCartPhase.Observed), "prior snapshot is immutable");
        }

        [Test]
        public void ControllerReadFailureDoesNotGateComponentRefresh()
        {
            var root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Tall;
            ScaleManager.ThrowOnRead = true;
            Assert.That(ShrinkCartApi.TryGetState(root, out var failure), Is.False);
            Assert.That(failure.Status, Is.EqualTo(ShrinkCartStatus.ReadFailed));
            Assert.That(failure.ActiveFactor, Is.EqualTo(1f));
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.Accepted));
            Tick(0.1f);
            ScaleManager.ThrowOnRead = false;
            Assert.That(Read(root).Kind, Is.EqualTo(ShrinkCartKind.Item));
            Assert.That(Controller(root).Applies, Is.Zero);
            Enter(root);
            Assert.That(Controller(root).CurrentOptions.Factor, Is.EqualTo(0.35f));
        }

        [Test]
        public void FailedClassificationDoesNotHideTheCurrentScaleSession()
        {
            var root = NewRoot(ValuableVolume.Type.Tiny);
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            root.gameObject.FailComponentRead = true;
            Tick(0.05f);
            root.gameObject.FailComponentRead = false;
            var state = Read(root);
            Assert.That(state.Status, Is.EqualTo(ShrinkCartStatus.Ok));
            Assert.That(state.ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Failed));
            Assert.That(state.Kind, Is.EqualTo(ShrinkCartKind.Unknown));
            Assert.That(state.HasController, Is.True);
            Assert.That(state.Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(state.ActiveFactor, Is.EqualTo(0.8f));
        }

        [Test]
        public void CallbacksAreUniqueAndChangesTakeEffectOnTheNextMessage()
        {
            var messages = new List<string>();
            void Late(PhysGrabObject root, bool present) => messages.Add("late");
            void Old(PhysGrabObject root, bool present) => messages.Add("old");
            void First(PhysGrabObject root, bool present)
            {
                messages.Add("first");
                ShrinkCartApi.UnsubscribePresence(Old);
                ShrinkCartApi.TrySubscribePresence(Late);
            }

            Action<PhysGrabObject, bool> both = First;
            both += Old;
            Assert.That(ShrinkCartApi.TrySubscribePresence(both), Is.True);
            Assert.That(ShrinkCartApi.TrySubscribePresence(First), Is.True);
            Assert.That(ShrinkCartApi.TrySubscribePresence(both), Is.True);
            Scan(NewRoot(), NewRoot());
            Tick(0.1f);
            Assert.That(messages, Is.EqualTo(new[] { "first", "old", "first", "late" }));
            ShrinkCartApi.UnsubscribePresence(both);
            ShrinkCartApi.UnsubscribePresence(both);
            ShrinkCartApi.UnsubscribePresence(null);
            ShrinkCartApi.UnsubscribePresence(Late);
            Assert.That(Runtime.Router.Presence, Is.Null);
        }

        [Test]
        public void LateListenerCanReceiveOnlyALeave()
        {
            var events = new List<bool>();
            ShrinkCartApi.TrySubscribePresence((r, p) => { });
            var root = NewRoot();
            Enter(root);
            Tick(0.1f);
            ShrinkCartApi.TrySubscribePresence((r, p) => events.Add(p));
            Enter(root);
            Tick(0.2f);
            Assert.That(events, Is.Empty);
            Scan();
            Tick(1f);
            Assert.That(events, Is.EqualTo(new[] { false }));
        }

        [Test]
        public void SubscriptionIsAllowedWhileDisabledOrOnAClientButRequiresAnAvailableObserver()
        {
            int calls = 0;
            void Count(PhysGrabObject r, bool p) => calls++;
            ModConfig.ModEnabled.Value = false;
            SemiFunc.Host = false;
            Tick(0.3f);
            Assert.That(ShrinkCartApi.TrySubscribePresence(Count), Is.True);
            Enter(NewRoot());
            Tick(0.6f);
            Assert.That(calls, Is.Zero);
            SemiFunc.Host = true;
            ModConfig.ModEnabled.Value = true;
            Tick(0.9f);
            Enter(NewRoot());
            Tick(1f);
            Assert.That(calls, Is.EqualTo(1));
            Enter(NewRoot());
            Runtime.Availability.MarkUnavailable(FeatureId.CartObservation, "test");
            Tick(1.2f);
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(ShrinkCartApi.TrySubscribePresence((r, p) => { }), Is.False);
            ShrinkCartApi.UnsubscribePresence(Count);
            Assert.That(Runtime.Router.Presence, Is.Null);
        }
    }
}
