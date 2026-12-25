using System.Collections.Generic;
using NUnit.Framework;
using Photon.Pun;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Game;
using UnityEngine;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class RecoveryBoundaryTests : CartFixture
    {
        [Test]
        public void FailedHostPollPausesWritesAndResumesWithoutDuplicateEntry()
        {
            var item = NewRoot(ValuableVolume.Type.Big);
            var events = new List<bool>();
            ShrinkCartApi.TrySubscribePresence((root, present) => events.Add(present));
            Enter(item);
            Tick(0.05f);
            SemiFunc.FailHostCheck = true;
            Tick(0.3f);
            Tick(0.6f);
            Assert.That(Runtime.Ownership.Count, Is.EqualTo(1));
            SemiFunc.FailHostCheck = false;
            Assert.That(Read(item).IsAuthoritative, Is.False);
            Assert.That(ShrinkCartApi.Invalidate(item), Is.EqualTo(InvalidateResult.NotHost));
            var other = NewRoot(ValuableVolume.Type.Tall);
            Enter(other);
            Assert.That(Controller(other).Applies, Is.Zero);
            Tick(0.9f);
            Enter(item);
            Scan(item);
            Tick(1f);
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Scan();
            Tick(1.6f);
            Assert.That(events, Is.EqualTo(new[] { true, false }));
            Assert.That(Controller(item).Restores, Is.EqualTo(1));
        }

        [Test]
        public void HostReadFailureCannotResetThePlayerCycle()
        {
            var target = new GameObject();
            var player = target.AddComponent<PlayerAvatar>();
            player.playerTransform = target.AddComponent<Transform>();
            var controller = target.AddComponent<ScaleController>();
            GameDirector.instance.PlayerList.Add(player);
            Tick(1f);
            Tick(3f);
            Assert.That(controller.CurrentOptions.Factor, Is.EqualTo(0.55f));
            SemiFunc.FailHostCheck = true;
            Tick(3.3f);
            SemiFunc.FailHostCheck = false;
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
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MultiplayerPlayersKeepIndependentCyclesAndCannotWriteAfterRoomChange(bool changed)
        {
            PhotonNetwork.CurrentRoom = new object();
            Tick(0.3f);
            Tick(0.6f);
            var players = GameDirector.instance.PlayerList;
            var scales = new ScaleController[8];
            for (int i = 0; i < scales.Length; i++)
            {
                var target = new GameObject();
                var player = target.AddComponent<PlayerAvatar>();
                player.playerTransform = target.AddComponent<Transform>();
                players.Add(player);
                scales[i] = target.AddComponent<ScaleController>();
            }
            Tick(1.5f);
            Tick(3.6f);
            foreach (var scale in scales) Assert.That(scale.CurrentOptions.Factor, Is.EqualTo(0.55f));
            for (int i = 0; i < players.Count; i += 2) players[i].playerTransform.position = new Vector3(5, 0, 0);
            Tick(4.6f);
            SemiFunc.FailHostCheck = true;
            Tick(5f);
            SemiFunc.FailHostCheck = false;
            if (changed) PhotonNetwork.CurrentRoom = new object();
            foreach (var player in players) player.playerTransform.position = default;
            Tick(5.6f);
            Tick(6.6f);
            Tick(8.6f);
            for (int i = 0; i < scales.Length; i++)
            {
                Assert.That(scales[i].Applies, Is.EqualTo(1));
                Assert.That(scales[i].Restores, Is.EqualTo(!changed && i % 2 == 0 ? 1 : 0));
            }
            Assert.That(Runtime.Ownership.Count, Is.EqualTo(changed ? 0 : 4));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void CleanupRechecksTheOriginalSessionAfterATransientPollFailure(bool shutdown, bool changed)
        {
            PhotonNetwork.CurrentRoom = new object();
            Tick(0.3f);
            Tick(0.6f);
            var item = NewRoot(ValuableVolume.Type.Small);
            Enter(item);
            SemiFunc.FailHostCheck = true;
            Tick(0.9f);
            SemiFunc.FailHostCheck = false;
            if (changed) PhotonNetwork.CurrentRoom = new object();
            if (shutdown) Runtime.Shutdown(0.91f);
            else Runtime.OnLevelChanging(0.91f);
            Assert.That(Controller(item).Restores, Is.EqualTo(changed ? 0 : 1));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [TestCase("room")]
        [TestCase("actor")]
        [TestCase("regained")]
        public void QueryCannotClaimAnOldTermEvenBeforeTheNextPoll(string change)
        {
            PhotonNetwork.CurrentRoom = new object();
            Tick(0.3f);
            Tick(0.6f);
            var root = NewRoot(ValuableVolume.Type.Big);
            Enter(root);
            Assert.That(Read(root).IsAuthoritative, Is.True);
            if (change == "room") PhotonNetwork.CurrentRoom = new object();
            if (change == "actor") PhotonNetwork.LocalPlayer.ActorNumber++;
            if (change == "regained")
            {
                SemiFunc.Host = false;
                Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.NotHost));
                SemiFunc.Host = true;
            }
            Assert.That(Read(root).IsAuthoritative, Is.False);
            Assert.That(Runtime.Ownership.Count, Is.EqualTo(1), "a query must not mutate the registry");
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.NotHost));
            Tick(0.61f);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(Controller(root).Restores, Is.Zero);
        }

        [TestCase("room")]
        [TestCase("actor")]
        [TestCase("client")]
        [TestCase("same")]
        public void ResumeRequiresTheSameHostAndRoom(string change)
        {
            PhotonNetwork.CurrentRoom = new object();
            Tick(0.3f);
            Tick(0.6f);
            var item = NewRoot(ValuableVolume.Type.Small);
            Enter(item);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(1.1f);
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            ScaleManager.SkipRestore = false;
            SemiFunc.FailHostCheck = true;
            Tick(1.4f);
            SemiFunc.FailHostCheck = false;
            if (change == "room") PhotonNetwork.CurrentRoom = new object();
            if (change == "actor") PhotonNetwork.LocalPlayer.ActorNumber++;
            if (change == "client") SemiFunc.Host = false;
            Tick(1.7f);
            Tick(2.1f);
            Assert.That(Controller(item).Restores, Is.EqualTo(change == "same" ? 2 : 1));
            Assert.That(Controller(item).IsScaled, Is.EqualTo(change != "same"));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ReentryResumesTheSameScaleAndASecondLeaveStillWorks(bool scan, bool head)
        {
            var item = NewRoot(ValuableVolume.Type.Big);
            if (head)
            {
                ModConfig.DeadHeadScalingEnabled.Value = true;
                var death = item.gameObject.AddComponent<PlayerDeathHead>();
                death.triggered = true;
                death.physGrabObject = item;
                Tick(0.01f);
            }
            Scan(item);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.52f);
            Tick(0.78f);
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            ScaleManager.SkipRestore = false;
            if (scan) Scan(item);
            else Enter(item);
            Tick(1.3f);
            Assert.That(Controller(item).Restores, Is.EqualTo(2));
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Scan();
            Tick(1.9f);
            Assert.That(Controller(item).Restores, Is.EqualTo(3));
            Assert.That(Controller(item).Applies, Is.EqualTo(1));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReturnWithAnInvalidationBeforeTheRetryDoesNotExpandTheItem(bool scan)
        {
            var item = NewRoot(ValuableVolume.Type.Medium);
            Enter(item);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.5f);
            ScaleManager.SkipRestore = false;
            ShrinkCartApi.Invalidate(item);
            if (scan) Scan(item);
            else Enter(item);
            Tick(0.8f);
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(Controller(item).Restores, Is.EqualTo(1));
            Assert.That(Controller(item).Applies, Is.EqualTo(1));
        }

        [Test]
        public void PendingCartCannotBeConfirmedDuringAnAuthorityFailure()
        {
            var root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ItemVehicle>();
            ShrinkCartApi.Invalidate(root);
            int events = 0;
            ShrinkCartApi.TrySubscribePresence((r, p) => events++);
            SemiFunc.FailHostCheck = true;
            // 不确定权限时要放行游戏原逻辑，但不能把这次放行作为下次的非车证明。
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out var observed), Is.False);
            Runtime.Router.OnTriggerPresence(Trigger, root, observed);
            SemiFunc.FailHostCheck = false;
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
            Tick(0.1f);
            Assert.That(events, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AFailedAuthorityReadCannotCachePermissionForAnUnannouncedConversion(bool alreadySeen)
        {
            var root = NewRoot();
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            if (alreadySeen) Enter(root);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out var observed), Is.False);
            SemiFunc.FailHostCheck = true;
            root.gameObject.AddComponent<ItemVehicle>();
            Runtime.Router.OnTriggerPresence(Trigger, root, observed);
            SemiFunc.FailHostCheck = false;
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
        }

        [TestCase("feature")]
        [TestCase("mod")]
        [TestCase("reenabled")]
        [TestCase("extraction")]
        [TestCase("truck")]
        [TestCase("untriggered")]
        [TestCase("locked")]
        [TestCase("lost")]
        public void ReviveRetriesAnyOwnedHeadEvenAfterDeactivation(string reason)
        {
            ModConfig.DeadHeadScalingEnabled.Value = true;
            Tick(0.01f);
            var item = NewRoot();
            var head = item.gameObject.AddComponent<PlayerDeathHead>();
            head.triggered = true;
            head.physGrabObject = item;
            Scan(item);
            ScaleManager.SkipRestore = true;
            switch (reason)
            {
                case "extraction": head.inExtractionPoint = true; break;
                case "truck": head.inTruck = true; break;
                case "untriggered": head.triggered = false; break;
                case "reenabled": Scan(); break;
                case "mod": ModConfig.ModEnabled.Value = false; break;
                default: ModConfig.DeadHeadScalingEnabled.Value = false; break;
            }
            Tick(1.1f);
            if (reason == "reenabled")
            {
                ModConfig.ModEnabled.Value = false;
                Tick(1.12f);
                ModConfig.ModEnabled.Value = true;
                Tick(1.14f);
            }
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            ScaleManager.SkipRestore = false;
            if (reason == "locked")
            {
                var options = Controller(item).CurrentOptions;
                options.RejectExternalApply = true;
                Controller(item).CurrentOptions = options;
            }
            if (reason == "lost") SemiFunc.Host = false;
            Runtime.DeadHeads.RestoreBeforeRevive(head);
            bool protectedHead = reason == "locked" || reason == "lost";
            Assert.That(Controller(item).IsScaled, Is.EqualTo(protectedHead));
            Tick(1.5f);
            Assert.That(Controller(item).Restores, Is.EqualTo(protectedHead ? 1 : 2));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [Test]
        public void ReviveWhileWaitingForExitRecoveryStillRestoresBeforeRevive()
        {
            ModConfig.DeadHeadScalingEnabled.Value = true;
            var item = NewRoot();
            var death = item.gameObject.AddComponent<PlayerDeathHead>();
            death.triggered = true;
            death.physGrabObject = item;
            Tick(0.01f);
            Scan(item);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.52f);
            ScaleManager.SkipRestore = false;
            Runtime.DeadHeads.RestoreBeforeRevive(death);
            Assert.That(Controller(item).IsScaled, Is.False);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Tick(0.9f);
            Assert.That(Controller(item).Restores, Is.EqualTo(2));
        }

        [Test]
        public void ReturningBurstSharesTheReadLimitWithoutExpandingBeforeTheNextScan()
        {
            var items = new PhysGrabObject[InvalidationQueue.EarlyReadLimit * 3];
            for (int i = 0; i < items.Length; i++) items[i] = NewRoot(ValuableVolume.Type.Small);
            Scan(items);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.5f);
            ScaleManager.SkipRestore = false;
            foreach (var item in items) ShrinkCartApi.Invalidate(item);
            int before = DebugCounters.Classifications;
            Scan(items);
            Assert.That(DebugCounters.Classifications - before, Is.LessThanOrEqualTo(InvalidationQueue.EarlyReadLimit));
            Tick(0.8f);
            Scan(items);
            Tick(1.4f);
            foreach (var item in items)
            {
                Assert.That(Controller(item).Applies, Is.EqualTo(1));
                Assert.That(Controller(item).Restores, Is.EqualTo(1));
                Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            }
        }

        [Test]
        public void QueuedReturnsWithoutAFollowupScanCannotDelayRecoveryTwice()
        {
            var items = new PhysGrabObject[InvalidationQueue.EarlyReadLimit * 2];
            for (int i = 0; i < items.Length; i++) items[i] = NewRoot(ValuableVolume.Type.Small);
            Scan(items);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.5f);
            ScaleManager.SkipRestore = false;
            foreach (var item in items) ShrinkCartApi.Invalidate(item);
            Scan(items);
            var deferred = System.Array.Find(items, item => Read(item).Phase == ShrinkCartPhase.RecoveryPending);
            Assert.That(deferred, Is.Not.Null);
            Tick(0.8f);
            Tick(1.1f);
            Assert.That(Controller(deferred).Restores, Is.EqualTo(1));
            Tick(1.4f);
            Assert.That(Controller(deferred).Restores, Is.EqualTo(2));
            Assert.That(Read(deferred).Phase, Is.EqualTo(ShrinkCartPhase.Observed));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReplacementPhysicsCannotInheritWriteAccessViaAnUnchangedController(bool replaceRoot)
        {
            var original = NewRoot(ValuableVolume.Type.Small);
            Scan(original);
            var fresh = replaceRoot ? original.gameObject.AddComponent<PhysGrabObject>() : original;
            fresh.rb = original.gameObject.AddComponent<Rigidbody>();
            Scan(fresh);
            Scan();
            Tick(0.8f);
            Assert.That(Controller(fresh).Restores, Is.Zero);
            Assert.That(Read(fresh).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [Test]
        public void DisablingAnItemWhilePendingMakesTheRestoreMandatory()
        {
            var item = NewRoot(ValuableVolume.Type.Medium);
            Scan(item);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.5f);
            ModConfig.CartShrinkingEnabled.Value = false;
            Tick(0.55f);
            ModConfig.CartShrinkingEnabled.Value = true;
            Tick(0.6f);
            ScaleManager.SkipRestore = false;
            Enter(item);
            Tick(0.8f);
            Assert.That(Controller(item).IsScaled, Is.False);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [TestCase(false, false, false)]
        [TestCase(false, true, true)]
        [TestCase(false, true, false)]
        [TestCase(true, true, false)]
        [TestCase(true, true, true)]
        public void RealReentryInsideTheFirstRestoreCancelsTheOldExit(bool head, bool scan, bool rejected)
        {
            var item = NewRoot(ValuableVolume.Type.Medium);
            if (head)
            {
                ModConfig.DeadHeadScalingEnabled.Value = true;
                var death = item.gameObject.AddComponent<PlayerDeathHead>();
                death.triggered = true;
                death.physGrabObject = item;
                Tick(0.01f);
            }
            Scan(item);
            Scan();
            ScaleManager.SkipRestore = rejected;
            if (rejected) ModConfig.RestoreScaleSpeed.Value = 8f;
            ScaleManager.OnUpdateOptions = _ =>
            {
                ScaleManager.OnUpdateOptions = null;
                if (scan) Scan(item);
                else Enter(item);
            };
            Tick(0.52f);
            ScaleManager.SkipRestore = false;
            Tick(0.8f);
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.ActiveOwned));
            Assert.That(Controller(item).Restores, Is.Zero);
            Scan();
            Tick(1.4f);
            Assert.That(Controller(item).Applies, Is.EqualTo(1));
            Assert.That(Controller(item).Restores, Is.EqualTo(1));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [Test]
        public void AReentrantLockAndReentryCannotAuthorizeRestoration()
        {
            var item = NewRoot(ValuableVolume.Type.Small);
            Scan(item);
            Scan();
            ScaleManager.OnUpdateOptions = controller =>
            {
                ScaleManager.OnUpdateOptions = null;
                var options = controller.CurrentOptions;
                options.RejectExternalApply = true;
                controller.CurrentOptions = options;
                Enter(item);
            };
            Tick(0.52f);
            Tick(1.3f);
            Assert.That(Controller(item).Restores, Is.Zero);
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.ExternalOwned));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void ReviveVerifiesTheCurrentHeadOnTheSamePhysicalRoot(bool pending, bool unrelated)
        {
            ModConfig.DeadHeadScalingEnabled.Value = true;
            Tick(0.01f);
            var item = NewRoot();
            var head = item.gameObject.AddComponent<PlayerDeathHead>();
            head.triggered = true;
            head.physGrabObject = item;
            Scan(item);
            Scan();
            if (pending)
            {
                ScaleManager.SkipRestore = true;
                Tick(0.52f);
                ScaleManager.SkipRestore = false;
            }
            var replacement = (unrelated ? new GameObject() : item.gameObject).AddComponent<PlayerDeathHead>();
            replacement.physGrabObject = item;
            replacement.triggered = true;
            Runtime.DeadHeads.RestoreBeforeRevive(replacement);
            Assert.That(Controller(item).IsScaled, Is.EqualTo(unrelated));
            Assert.That(Runtime.Ownership.Count, Is.EqualTo(unrelated ? 1 : 0));
        }

        [Test]
        public void LevelChangeInsideRetryCannotRemoveAnEntryOfTheNextLevel()
        {
            var item = NewRoot(ValuableVolume.Type.Small);
            Scan(item);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(0.5f);
            ScaleManager.SkipRestore = false;
            ScaleManager.OnUpdateOptions = _ =>
            {
                ScaleManager.OnUpdateOptions = null;
                Runtime.OnLevelChanging(Time.time);
            };
            Assert.DoesNotThrow(() => Tick(0.8f));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
            Assert.That(Runtime.Classifier.Count, Is.Zero);
            Assert.That(Controller(item).Restores, Is.EqualTo(2));
        }

        [TestCase("inactive")]
        [TestCase("equipped")]
        [TestCase("lost category")]
        [TestCase("notification only")]
        [TestCase("new lock")]
        public void OnlyAnEligibleReentryMayCancelAnExitRetry(string reason)
        {
            var item = NewRoot(ValuableVolume.Type.Medium);
            var equipment = item.gameObject.AddComponent<ItemEquippable>();
            Enter(item);
            ScaleManager.SkipRestore = true;
            if (reason == "inactive") ModConfig.CartShrinkingEnabled.Value = false;
            else Scan();
            Tick(0.5f);
            Assert.That(Read(item).Phase, Is.EqualTo(ShrinkCartPhase.RecoveryPending));
            if (reason == "inactive") ModConfig.CartShrinkingEnabled.Value = true;
            if (reason == "equipped") equipment.Equipped = true;
            if (reason == "lost category") item.GetComponent<ValuableObject>().Destroyed = true;
            if (reason == "new lock")
            {
                var options = Controller(item).CurrentOptions;
                options.RejectExternalApply = true;
                Controller(item).CurrentOptions = options;
            }
            ShrinkCartApi.Invalidate(item);
            Tick(0.55f);
            ScaleManager.SkipRestore = false;
            if (reason != "notification only") Scan(item);
            Tick(0.8f);
            Assert.That(Controller(item).IsScaled, Is.EqualTo(reason == "new lock"));
            Assert.That(Runtime.Ownership.Count, Is.Zero);
        }

        [TestCase(false, false, true)]
        [TestCase(true, false, true)]
        [TestCase(false, false, false)]
        [TestCase(true, false, false)]
        [TestCase(false, true, true)]
        [TestCase(true, true, true)]
        public void RoleChangesCannotReuseACancelledOrInvalidatedEntry(bool full, bool confirmed, bool notify)
        {
            var root = NewRoot();
            Enter(root);
            if (full)
            {
                for (int i = 0; i < InvalidationQueue.Capacity; i++)
                {
                    var other = NewRoot();
                    Enter(other);
                    ShrinkCartApi.Invalidate(other);
                }
            }
            int events = 0;
            ShrinkCartApi.TrySubscribePresence((r, p) => events++);
            ShrinkCartApi.Invalidate(root);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out var first), Is.False);
            if (confirmed) Runtime.Router.OnTriggerPresence(Trigger, root, first);
            root.gameObject.AddComponent<ItemVehicle>();
            if (notify) ShrinkCartApi.Invalidate(root);
            bool blocked = Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out var observed);
            if (!blocked) Runtime.Router.OnTriggerPresence(Trigger, root, observed);
            Cart.itemsInCartCount = 1;
            Scan(root);
            Tick(0.1f);
            Assert.That(Cart.itemsInCartCount, Is.Zero);
            Assert.That(events, Is.EqualTo(confirmed ? 1 : 0));
            Assert.That(blocked, Is.True);
        }

        [Test]
        public void CancelledAddAfterAConfirmedOneCannotKeepTheOldPermission()
        {
            var root = NewRoot();
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.False);
            root.gameObject.AddComponent<ItemVehicle>();
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
        }

        [Test]
        public void ABlockedNestedAddMustNotTurnIntoAConfirmedOuterEntry()
        {
            var root = NewRoot();
            Enter(root);
            int events = 0;
            ShrinkCartApi.TrySubscribePresence((r, p) => events++);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out var outer), Is.False);
            root.gameObject.AddComponent<ItemVehicle>();
            ShrinkCartApi.Invalidate(root);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
            Runtime.Router.OnTriggerPresence(Trigger, root, outer);
            Tick(0.1f);
            Assert.That(events, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ClearingRefreshWorkInvalidatesOldPermissionsIncludingOverflow(bool full)
        {
            var root = NewRoot();
            Enter(root);
            if (full)
            {
                for (int i = 0; i < InvalidationQueue.Capacity; i++)
                {
                    var other = NewRoot();
                    Enter(other);
                    ShrinkCartApi.Invalidate(other);
                }
            }
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Runtime.Invalidations.Clear();
            root.gameObject.AddComponent<ItemVehicle>();
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
        }

        [Test]
        public void ConversionInsideAddCannotSendAnEntryToANewListener()
        {
            var root = NewRoot();
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            int events = 0;
            ShrinkCartApi.TrySubscribePresence((r, p) => events++);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out var observed), Is.False);
            root.gameObject.AddComponent<ItemVehicle>();
            ShrinkCartApi.Invalidate(root);
            Runtime.Router.OnTriggerPresence(Trigger, root, observed);
            Tick(0.1f);
            Assert.That(events, Is.Zero);
        }
    }
}
