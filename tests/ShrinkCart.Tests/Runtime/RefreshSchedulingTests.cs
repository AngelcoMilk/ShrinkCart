using NUnit.Framework;
using ShrinkCart.Game;
using ShrinkCart.Config;
using ShrinkCart.Core;

namespace ShrinkCart.Tests.Runtime
{
    [TestFixture]
    internal sealed class RefreshSchedulingTests : CartFixture
    {
        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void RepeatedNotificationsCannotStarveARealDecision(bool enemy, bool scan)
        {
            var root = NewRoot();
            Enter(root);
            EnemyHealth health = null;
            if (enemy) health = root.gameObject.AddComponent<Enemy>().Health = new EnemyHealth();
            else root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            for (int i = 1; i <= 30; i++)
            {
                ShrinkCartApi.Invalidate(root);
                if (scan) Scan(root);
                else Enter(root);
                Tick(i * (scan ? 0.5f : 0.03f));
                if (i == 1)
                    Assert.That(enemy ? health.Hits : Controller(root).Applies, Is.Zero, "normal updates remain deferred");
            }

            Assert.That(enemy ? health.Hits : Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void SparseScansStillCatchUpAcrossIdleUpdates()
        {
            var root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            for (int frame = 1; frame <= 180; frame++)
            {
                if (frame % 30 == 0)
                {
                    ShrinkCartApi.Invalidate(root);
                    Scan(root);
                }

                Tick(frame / 60f);
            }

            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [TestCase(1)]
        [TestCase(8)]
        [TestCase(48)]
        public void SparseScansStillCatchUpAlongsideContinuouslyChangingObjects(int count)
        {
            var slow = NewRoot();
            Enter(slow);
            var fast = new PhysGrabObject[count];
            for (int i = 0; i < count; i++) Enter(fast[i] = NewRoot());
            slow.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            for (int frame = 1; frame <= 180; frame++)
            {
                foreach (var root in fast)
                {
                    ShrinkCartApi.Invalidate(root);
                    Enter(root);
                }
                if (frame % 30 == 0)
                {
                    ShrinkCartApi.Invalidate(slow);
                    Scan(slow);
                }

                Tick(frame / 60f);
            }

            Assert.That(Controller(slow).Applies, Is.EqualTo(1));
        }

        [Test]
        public void AGroupOfRarelyScannedRootsCanProgressUnderSustainedTriggerLoad()
        {
            var fast = new PhysGrabObject[32];
            var slow = new PhysGrabObject[16];
            for (int i = 0; i < fast.Length; i++) Enter(fast[i] = NewRoot());
            for (int i = 0; i < slow.Length; i++)
            {
                Enter(slow[i] = NewRoot());
                slow[i].gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            }

            for (int frame = 1; frame <= 900; frame++)
            {
                int before = DebugCounters.Classifications;
                foreach (var root in fast)
                {
                    ShrinkCartApi.Invalidate(root);
                    Enter(root);
                }

                if (frame % 30 == 0)
                {
                    foreach (var root in slow) ShrinkCartApi.Invalidate(root);
                    Scan(slow);
                }

                Assert.That(DebugCounters.Classifications - before, Is.LessThanOrEqualTo(InvalidationQueue.EarlyReadLimit));
                Tick(frame / 60f);
            }

            foreach (var root in slow) Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void OnlyRealObservationsMayTriggerAnEarlyReadOrAction()
        {
            var root = NewRoot();
            Enter(root);
            var health = root.gameObject.AddComponent<Enemy>().Health = new EnemyHealth();
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Tick(0.01f);
            for (int i = 1; i <= 10; i++)
            {
                ShrinkCartApi.Invalidate(root);
                int before = DebugCounters.Classifications;
                Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _);
                Assert.That(DebugCounters.Classifications, Is.EqualTo(before), "cancelled Add prefix");
                Tick(0.01f + i * 0.05f);
            }

            Assert.That(health.Hits, Is.Zero);
            Enter(root);
            Assert.That(health.Hits, Is.EqualTo(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AThirdRealChangeCannotBypassProtection(bool seat)
        {
            var root = NewRoot(ValuableVolume.Type.Big);
            Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _);
            for (int i = 1; i <= 2; i++)
            {
                ShrinkCartApi.Invalidate(root);
                Tick(0.03f * i);
            }

            AddProtection(root, seat);
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Tick(0.1f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.Zero);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void OverflowDoesNotAuthorizeTheStaleCategory(bool seat)
        {
            var root = NewRoot(ValuableVolume.Type.Big);
            Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _);
            for (int i = 0; i < InvalidationQueue.Capacity; i++)
            {
                var other = NewRoot();
                Enter(other);
                ShrinkCartApi.Invalidate(other);
            }

            AddProtection(root, seat);
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.RetryLater));
            Enter(root);
            Tick(0.03f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.Zero);
            Assert.That(Runtime.Invalidations.Count, Is.LessThanOrEqualTo(InvalidationQueue.Capacity));
        }

        private static void AddProtection(PhysGrabObject root, bool seat)
        {
            if (seat) root.gameObject.AddComponent<SemiMounting>().Occupied = true;
            else root.gameObject.AddComponent<ItemEquippable>().Equipped = true;
        }

        [Test]
        public void SameRootReusesOneSlotAndKeepsTheLastEditAfterAnEarlyRead()
        {
            var root = NewRoot(ValuableVolume.Type.Big);
            Enter(root);
            var valuable = root.GetComponent<ValuableObject>();
            for (int batch = 1; batch <= 4; batch++)
            {
                int before = DebugCounters.Classifications;
                for (int i = 0; i < 1000; i++)
                {
                    valuable.volumeType = (i & 1) == 0 ? ValuableVolume.Type.Tiny : ValuableVolume.Type.Big;
                    ShrinkCartApi.Invalidate(root);
                    Enter(root);
                }

                Assert.That(Runtime.Invalidations.Count, Is.EqualTo(1));
                Tick(batch * 0.02f);
                Assert.That(DebugCounters.Classifications - before, Is.InRange(1, batch == 1 ? 1 : 2));
            }

            Enter(root);
            Assert.That(Controller(root).CurrentOptions.Factor, Is.EqualTo(0.4f));
            Assert.That(Controller(root).Restores, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EarlyReadsAreBoundedAndFairAcrossRepeatedBursts(bool reorder)
        {
            var roots = new PhysGrabObject[100];
            for (int i = 0; i < roots.Length; i++)
            {
                var root = roots[i] = NewRoot();
                Enter(root);
                root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            }

            for (int batch = 0; batch < 50; batch++)
            {
                int before = DebugCounters.Classifications;
                int offset = reorder ? (roots.Length - batch * 4 % roots.Length) % roots.Length : 0;
                for (int i = 0; i < roots.Length; i++)
                {
                    var root = roots[(i + offset) % roots.Length];
                    ShrinkCartApi.Invalidate(root);
                    Enter(root);
                }

                Assert.That(DebugCounters.Classifications - before, Is.LessThanOrEqualTo(4));
                Tick(0.02f * (batch + 1));
            }

            foreach (var root in roots) Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void RepeatedShuffledOverloadDoesNotStarveTheOverflowOrRetiredReplacements()
        {
            var random = new System.Random(731);
            var roots = new PhysGrabObject[InvalidationQueue.Capacity + 64];
            for (int i = 0; i < roots.Length; i++)
            {
                var root = roots[i] = NewRoot();
                Enter(root);
                root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            }

            for (int batch = 0; batch < 120; batch++)
            {
                for (int i = roots.Length - 1; i > 0; i--)
                {
                    int to = random.Next(i + 1);
                    (roots[i], roots[to]) = (roots[to], roots[i]);
                }

                if (batch == 10)
                {
                    for (int i = 0; i < 50; i++)
                    {
                        var retired = roots[i];
                        DestroyRoot(retired);
                        var root = roots[i] = NewRoot();
                        root.gameObject.Id = retired.gameObject.Id;
                        Enter(root);
                        root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
                    }
                }

                int before = DebugCounters.Classifications;
                foreach (var root in roots)
                {
                    ShrinkCartApi.Invalidate(root);
                    Enter(root);
                }

                Assert.That(Runtime.Invalidations.Count, Is.LessThanOrEqualTo(InvalidationQueue.Capacity));
                Assert.That(DebugCounters.Classifications - before, Is.LessThanOrEqualTo(InvalidationQueue.EarlyReadLimit));
                Tick(0.02f * (batch + 1));
                Assert.That(DebugCounters.Classifications - before,
                    Is.LessThanOrEqualTo(InvalidationQueue.Capacity + InvalidationQueue.EarlyReadLimit));
            }

            foreach (var root in roots) Assert.That(Controller(root).Applies, Is.EqualTo(1));
            Assert.That(Runtime.Classifier.Count, Is.EqualTo(roots.Length));
        }

        [Test]
        public void RepeatedNotificationsBeforeAnAddAndStableTriggersReuseOneGuardRead()
        {
            var root = NewRoot();
            Enter(root);
            int before = root.gameObject.ComponentReads;
            for (int i = 0; i < 1000; i++) ShrinkCartApi.Invalidate(root);
            Assert.That(root.gameObject.ComponentReads, Is.EqualTo(before));
            for (int i = 0; i < 1000; i++) Enter(root);

            Assert.That(root.gameObject.ComponentReads - before, Is.LessThan(32));
            root.gameObject.AddComponent<ItemVehicle>();
            ShrinkCartApi.Invalidate(root);
            Scan(root);
            Assert.That(Cart.itemsInCart, Is.Empty);
            Tick(0.1f);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
        }

        [Test]
        public void InterleavedChangesRecheckTheGuardOncePerChangeWithoutFullClassification()
        {
            var root = NewRoot();
            Enter(root);
            int reads = root.gameObject.ComponentReads;
            int classifications = DebugCounters.Classifications;
            for (int i = 0; i < 1000; i++)
            {
                ShrinkCartApi.Invalidate(root);
                Enter(root);
                Enter(root);
            }

            // 每次新通知后最多核对五类父子组件和一个 ItemAttributes。第二次 Add 直接复用。
            Assert.That(root.gameObject.ComponentReads - reads, Is.LessThanOrEqualTo(11 * 1000));
            Assert.That(DebugCounters.Classifications, Is.EqualTo(classifications));
            Assert.That(Runtime.Invalidations.Count, Is.EqualTo(1));
            root.gameObject.AddComponent<ItemVehicle>();
            ShrinkCartApi.Invalidate(root);
            Assert.That(Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out _), Is.True);
            Tick(0.1f);
            Assert.That(DebugCounters.Classifications, Is.EqualTo(classifications + 1));
        }

        [Test]
        public void ARefreshWithoutARealDecisionPreservesTheDeferredOpportunity()
        {
            var root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Tick(0.01f);
            Assert.That(Controller(root).Applies, Is.Zero);
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
            Assert.That(Facts(root).WaitingSince, Is.Zero);
        }

        [Test]
        public void AResolvedDelayDoesNotGiveAnotherChangeAnEarlyRead()
        {
            var root = NewRoot();
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Tick(0.01f);
            Enter(root);
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.Zero);
            Tick(0.02f);
            Enter(root);
            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }

        [Test]
        public void FailureDuringCatchUpCannotBeForcedToRetryInTheSameBatch()
        {
            var root = NewRoot();
            Enter(root);
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            Tick(0.01f);
            root.gameObject.FailComponentRead = true;
            ShrinkCartApi.Invalidate(root);
            Enter(root);
            root.gameObject.FailComponentRead = false;
            Assert.That(ShrinkCartApi.Invalidate(root), Is.EqualTo(InvalidateResult.RetryLater));
            Tick(0.02f);
            Assert.That(Read(root).ClassificationStatus, Is.EqualTo(ShrinkCartClassificationStatus.Failed));
        }

        [Test]
        public void DisabledNestingGuardStillUsesTheConfirmedTriggerForCatchUp()
        {
            ModConfig.CartNestingGuardEnabled.Value = false;
            Tick(0.01f);
            var root = NewRoot();
            Enter(root);
            root.gameObject.AddComponent<ValuableObject>().volumeType = ValuableVolume.Type.Big;
            for (int i = 1; i <= 3; i++)
            {
                ShrinkCartApi.Invalidate(root);
                Enter(root);
                Tick(0.01f + i * 0.1f);
            }

            Assert.That(Controller(root).Applies, Is.EqualTo(1));
        }
    }
}
