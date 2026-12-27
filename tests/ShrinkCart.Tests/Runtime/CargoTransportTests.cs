using System;
using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Patches;
using UnityEngine;

namespace ShrinkCart.Tests.Runtime
{
    internal sealed class CargoTransportTests : CartFixture
    {
        private const float Dt = 0.02f;
        private Rigidbody _cart;
        private PhysGrabObject _item;

        [SetUp]
        public void Load()
        {
            Time.deltaTime = Dt;
            _cart = Cart.gameObject.AddComponent<Rigidbody>();
            _cart.linearVelocity = new Vector3(0, 0, 3);
            // 原版大车触发盒旋转 90 度，触发范围高于原版扫描范围。
            Cart.inCart = new GameObject().AddComponent<Transform>();
            Cart.inCart.rotation = new Quaternion(0.70710678f, 0, 0, 0.70710678f);
            Cart.inCart.localScale = new Vector3(1.4012f, 2.0906f, 0.6129f);
            Cart.inCart.position = new Vector3(0.0085f, 0.1981f, -0.0665f);
            BoxCollider box = Cart.inCart.gameObject.AddComponent<BoxCollider>();
            box.size = new Vector3(1, 1, 1.8406f);
            box.center = new Vector3(0, 0, -0.4203f);
            _item = NewRoot(ValuableVolume.Type.Big);
            SetMotion();
        }

        [TearDown]
        public void ResetTime() => Time.deltaTime = Dt;

        private void SetMotion()
        {
            _item.rb.worldCenterOfMass = new Vector3(0.5f, 0.7f, 0);
            _item.rb.linearVelocity = new Vector3(0.5f, -0.3f, 3.4f);
        }

        private void Step(bool inside = true, float dt = Dt)
        {
            Time.time += dt;
            if (inside) Enter(_item);
            Runtime.Transport.Step(Time.time, dt);
        }

        private void Settle(int steps = 15)
        {
            for (int i = 0; i < steps; i++) Step();
        }

        private bool Protected(bool hit = false)
        {
            _item.heavyBreakImpulse = hit;
            CargoProtectionPatch.Prefix(_item);
            return _item.ConsumeTimers();
        }

        [Test]
        public void OnlyOutwardSpeedIsReducedAfterContinuousContact()
        {
            int initial = _item.rb.VelocityWrites;
            Settle(14);
            for (int i = 0; i < 30; i++) Enter(_item);
            Assert.That(_item.rb.VelocityWrites, Is.EqualTo(initial));
            Assert.That(Protected(true), Is.False);
            Step();
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.1f).Within(0.00001f));
            Assert.That(_item.rb.linearVelocity.z, Is.EqualTo(3.4f));
            Assert.That(_item.rb.linearVelocity.y, Is.EqualTo(-0.3f));
            Assert.That(_cart.VelocityWrites, Is.EqualTo(1));
            Assert.That(_item.rb.mass, Is.EqualTo(4f));
            Assert.That(Protected(), Is.False);
            Assert.That(Protected(true), Is.True);
            Assert.That(Protected(), Is.False);
        }

        [TestCase(0.5f, 0.32f, 0.5f, 0)] // 低放
        [TestCase(0.1f, 0.7f, 0.5f, 0)]  // 居中
        [TestCase(0.8f, 0.7f, 0.5f, 0)]  // 质心已出车
        [TestCase(0.5f, 1.1f, 0.5f, 0)]
        [TestCase(0.5f, 0.7f, -1f, 0)]   // 向内
        [TestCase(0.5f, 0.7f, 0.05f, 0)] // 小抖动
        [TestCase(0.5f, 0.7f, 6f, 0)]    // 大冲量
        [TestCase(0.5f, 0.7f, 1f, 3f)]   // 明显竖直运动
        public void SafeMotionAndStrongImpulsesPassThrough(float x, float y, float vx, float vy)
        {
            _item.rb.worldCenterOfMass = new Vector3(x, y, 0);
            _item.rb.linearVelocity = new Vector3(vx, vy, 3);
            int writes = _item.rb.VelocityWrites;
            Settle(20);
            Assert.That(_item.rb.VelocityWrites, Is.EqualTo(writes));
        }

        [Test]
        public void TurningUsesVelocityAtTheLoadAndScalesLimitsByStep()
        {
            _cart.rotation = new Quaternion(0, 0.70710678f, 0, 0.70710678f);
            _cart.position = new Vector3(8, 1, 4);
            _cart.worldCenterOfMass = new Vector3(8, 1, 3.9f);
            _cart.angularVelocity = new Vector3(0, 2, 0);
            _cart.linearVelocity = default;
            _item.rb.worldCenterOfMass = new Vector3(8.8f, 1.7f, 4);
            _item.rb.linearVelocity = new Vector3(0.2f, 0, -1.6f);
            int initial = _item.rb.VelocityWrites;
            for (int i = 0; i < 30; i++) Step(dt: 0.01f);
            Assert.That(_item.rb.VelocityWrites, Is.EqualTo(initial), "following the rotating cart");
            _item.rb.linearVelocity = new Vector3(2.2f, 0, -1.6f);
            Step(dt: 0.01f);
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(1.825f).Within(0.00001f));
            Assert.That(_item.rb.linearVelocity.z, Is.EqualTo(-1.6f).Within(0.00001f));
        }

        [Test]
        public void FastTurningDoesNotMaskGentleEndSlipOrDampenIndependentImpacts()
        {
            _cart.angularVelocity = new Vector3(0, -4, 0);
            _item.rb.worldCenterOfMass = new Vector3(0.2f, 0.5f, -1f);
            _item.rb.linearVelocity = new Vector3(-1.5f, 0, 3.2f);
            Settle();
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(-1.5f));
            Assert.That(_item.rb.linearVelocity.z, Is.EqualTo(3.68f).Within(0.0001f));
            _item.rb.linearVelocity = new Vector3(-3, 0, 3.2f);
            Step();
            Assert.That(_item.rb.linearVelocity.z, Is.EqualTo(3.2f));
        }

        [Test]
        public void SlowRollingOnlyExtendsAnAlreadyMovingCart()
        {
            _cart.linearVelocity = new Vector3(0, 0, 0.3f);
            _item.rb.linearVelocity = new Vector3(0.5f, 0, 0.3f);
            Settle(25);
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.5f));
            _cart.linearVelocity = new Vector3(0, 0, 0.8f);
            Step();
            _cart.linearVelocity = new Vector3(0, 0, 0.3f);
            Settle(25);
            _item.rb.linearVelocity = new Vector3(0.5f, 0, 0.3f);
            Step();
            Assert.That(_item.rb.linearVelocity.x, Is.LessThan(0.5f));
        }

        [Test]
        public void SmallCartUsesItsOwnTriggerSize()
        {
            Cart.inCart.localScale = new Vector3(0.7159f, 0.746f, 0.5594f);
            _item.rb.worldCenterOfMass = new Vector3(0.23f, 0.6f, 0);
            Settle();
            Assert.That(_item.rb.linearVelocity.x, Is.LessThan(0.5f));
        }

        [Test]
        public void ASettlingStackKeepsItsMarginOnlyWhileHighAndMoving()
        {
            _item.rb.worldCenterOfMass = new Vector3(0.5f, 0.38f, 0);
            Settle();
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.5f), "initially low");
            SetMotion();
            Step();
            SetMotion();
            _item.rb.worldCenterOfMass = new Vector3(0.5f, 0.38f, 0);
            Step();
            Assert.That(_item.rb.linearVelocity.x, Is.LessThan(0.5f), "sagging stack");
            SetMotion();
            _item.rb.worldCenterOfMass = new Vector3(0.5f, 0.30f, 0);
            Step();
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.5f));
        }

        [Test]
        public void RestAndSleepDoNotWriteOrInventAnExit()
        {
            _cart.linearVelocity = default;
            int writes = _item.rb.VelocityWrites;
            Settle();
            _cart.Sleeping = _item.rb.Sleeping = true;
            for (int i = 0; i < 60; i++) Step(false);
            Assert.That(Runtime.Transport.HasGrace, Is.False);
            Assert.That(_item.rb.VelocityWrites, Is.EqualTo(writes));
            Assert.That(Protected(true), Is.True);
            _cart.Sleeping = _item.rb.Sleeping = false;
            _cart.linearVelocity = new Vector3(0, 0, 3);
            Step(false);
            Assert.That(_item.rb.VelocityWrites, Is.EqualTo(writes), "no stale impulse on wake");
            Step();
            Assert.That(_item.rb.VelocityWrites, Is.EqualTo(writes + 1));
            _cart.linearVelocity = default;
            SetMotion();
            Step();
            Assert.That(_item.rb.linearVelocity.x, Is.LessThan(0.5f));
            Settle();
            SetMotion();
            Step();
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.5f));
        }

        [Test]
        public void ScansAndShortContactsCannotArmOrExtendProtection()
        {
            for (int i = 0; i < 20; i++) { Scan(_item); Step(false); }
            Assert.That(Protected(true), Is.False);
            Settle(10);
            Step(false);
            Settle(10);
            Step(false);
            Assert.That(Protected(true), Is.False);

            Settle();
            float leftAt = Time.time;
            Step(false);
            Settle(5);
            Step(false);
            Time.time = leftAt + 4.99f;
            Assert.That(Protected(), Is.True);
            Time.time = leftAt + 5.01f;
            Assert.That(Protected(), Is.False);
            Settle();
            Step(false);
            Assert.That(Protected(), Is.True);
        }

        [TestCase("Prop")]
        [TestCase("Valuable Enemy - Small(Clone)")]
        [TestCase("Valuable Enemy - Medium(Clone)")]
        [TestCase("Valuable Enemy - Big(Clone)")]
        [TestCase("Valuable Enemy - Berserker(Clone)")]
        public void AccidentalExitRetainsFiveSecondsWithoutDelayingScaleRestore(string name)
        {
            _item.gameObject.name = name;
            Settle();
            float leftAt = Time.time;
            Step(false);
            Assert.That(Protected(), Is.True);
            Scan();
            Tick(leftAt + 0.6f);
            Assert.That(Controller(_item).IsScaled, Is.False);
            Assert.That(Runtime.Items.TrackedCount, Is.Zero);
            Assert.That(Protected(true), Is.True);
            Time.time = leftAt + 4.99f;
            Assert.That(Protected(), Is.True);
            Time.time = leftAt + 5f;
            Assert.That(Protected(true), Is.False);
            Step(false);
            Assert.That(Runtime.Transport.Count, Is.Zero);
        }

        [TestCase(20)]
        [TestCase(60)]
        [TestCase(144)]
        public void NativeTimerWinsAndPickupStopsRenewal(int fps)
        {
            Time.deltaTime = 1f / fps;
            Settle();
            Step(false);
            _item.OverrideIndestructible(9f);
            Assert.That(Protected(true), Is.True);
            Assert.That(_item.ProtectionRequests, Is.EqualTo(1));
            Assert.That(_item.timerAlterIndestructible, Is.GreaterThan(8f));
            _item.timerAlterIndestructible = -123f;
            Assert.That(Protected(), Is.True);
            _item.playerGrabbing.Add(new object());
            Assert.That(Protected(true), Is.False);
            _item.playerGrabbing.Clear();
            Assert.That(Protected(true), Is.False);
        }

        [TestCase("throw")]
        [TestCase("grab")]
        [TestCase("remote")]
        [TestCase("kinematic")]
        [TestCase("dead")]
        [TestCase("swapped")]
        [TestCase("external")]
        [TestCase("host")]
        [TestCase("unknown")]
        [TestCase("destroy")]
        [TestCase("disabled")]
        [TestCase("hidden")]
        [TestCase("level")]
        [TestCase("cart")]
        public void InvalidatedCargoNeverReceivesAnotherWrite(string cause)
        {
            Settle();
            switch (cause)
            {
                case "throw": CargoThrowPatch.Prefix(_item); break;
                case "grab": _item.grabbedLocal = true; break;
                case "remote": _item.playerGrabbing.Add(new object()); break;
                case "kinematic": _item.rb.isKinematic = true; break;
                case "dead": _item.dead = true; break;
                case "swapped": _item.rb = _item.gameObject.AddComponent<Rigidbody>(); break;
                case "external": Controller(_item).CurrentOptions = ScaleOptions.Default; break;
                case "host": SemiFunc.Host = false; break;
                case "unknown": SemiFunc.FailHostCheck = true; break;
                case "destroy": DestroyRoot(_item); break;
                case "disabled": ModConfig.CartShrinkingEnabled.Value = false; Tick(Time.time); break;
                case "hidden": _item.gameObject.activeInHierarchy = false; break;
                case "level": Runtime.OnLevelChanging(Time.time); break;
                case "cart": Cart.Destroyed = true; Runtime.Carts.Prune(Time.time); break;
            }
            SetMotion();
            Step(false);
            Assert.That(Protected(true), Is.False, cause);
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.5f));
        }

        [Test]
        public void ChangingCartsRequiresFreshStableContact()
        {
            Settle();
            Step(false);
            Assert.That(Protected(), Is.True);
            Trigger.cart = new GameObject().AddComponent<PhysGrabCart>();
            Runtime.Carts.GetOrRegister(Trigger.cart);
            Enter(_item);
            Assert.That(Protected(true), Is.False);
            Step();
            Assert.That(Protected(true), Is.False);
            Settle();
            Assert.That(Protected(true), Is.True);
        }

        [TestCase("cooldown")]
        [TestCase("external")]
        [TestCase("despawn")]
        [TestCase("lost")]
        [TestCase("grab")]
        [TestCase("throw")]
        public void DetachedProtectionCanBeCancelledBeforeTheNextPhysicsStep(string cause)
        {
            Settle();
            Step(false);
            Scan();
            Tick(Time.time + 0.51f);
            Assert.That(Controller(_item).IsScaled, Is.False);
            Assert.That(Protected(), Is.True);
            switch (cause)
            {
                case "cooldown":
                    Trigger.cart = new GameObject().AddComponent<PhysGrabCart>();
                    Runtime.Carts.GetOrRegister(Trigger.cart);
                    Enter(_item);
                    break;
                case "external": Controller(_item).IsScaled = true; break;
                case "despawn": DestroyRoot(_item); break;
                case "lost": SemiFunc.Host = false; break;
                case "grab": _item.grabbed = true; break;
                case "throw": CargoThrowPatch.Prefix(_item); break;
            }
            Assert.That(Protected(true), Is.False);
        }

        [Test]
        public void DelayedRestoreKeepsOriginalDeadline()
        {
            Settle();
            float leftAt = Time.time;
            Step(false);
            Scan();
            ScaleManager.SkipRestore = true;
            Tick(leftAt + 0.6f);
            Assert.That(Runtime.Scaling.HasPendingRestores, Is.True);
            Assert.That(Protected(), Is.True);
            ScaleManager.SkipRestore = false;
            Tick(leftAt + 2f);
            Assert.That(Controller(_item).IsScaled, Is.False);
            Assert.That(Protected(), Is.True);
            Tick(leftAt + 5.01f);
            Assert.That(Protected(), Is.False);
        }

        [Test]
        public void TransportUnavailableDoesNotDisableShrinkingOrRestoring()
        {
            Runtime.Availability.MarkUnavailable(FeatureId.CargoTransport, "unsupported game version");
            Settle();
            Assert.That(Controller(_item).IsScaled, Is.True);
            Assert.That(Runtime.Transport.Count, Is.Zero);
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.5f));
            Assert.That(Protected(true), Is.False);
            Scan();
            Tick(Time.time + 0.6f);
            Assert.That(Controller(_item).IsScaled, Is.False);
        }

        [Test]
        public void OtherControllersAndUnrelatedObjectsStayUntouched()
        {
            Controller(_item).IsScaled = true;
            Controller(_item).CurrentOptions = ScaleOptions.Default;
            Settle(20);
            Assert.That(Runtime.Transport.Count, Is.Zero);
            Assert.That(_item.rb.linearVelocity.x, Is.EqualTo(0.5f));
            Assert.That(Protected(true), Is.False);
            _item = NewRoot(ValuableVolume.Type.Small);
            Settle();
            Step(false);
            Assert.That(Protected(), Is.True);
            _item = NewRoot();
            Assert.That(Protected(true), Is.False);
        }

        [Test]
        public void NoAllocationsInSteadyTransportIncludingExitAndTimerChecks()
        {
            var counter = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes);
            if (counter == null) Assert.Ignore("This runtime has no per-thread allocation counter.");
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), counter);
            var other = NewRoot(ValuableVolume.Type.Big);
            for (int i = 0; i < 15; ++i) { Enter(other); Step(); }
            // 同时覆盖离车续期、车内速度修正和待处理破损。固定测试时钟以免窗口过期。
            void Frame()
            {
                SetMotion();
                Enter(_item);
                Runtime.Transport.Step(0.32f, Dt);
                Protected(true);
                CargoProtectionPatch.Prefix(other);
                other.ConsumeTimers();
            }
            for (int i = 0; i < 128; i++) Frame();
            Assert.That(Runtime.Transport.HasGrace, Is.True);
            Assert.That(other.ProtectionRequests, Is.GreaterThan(100));
            long before = allocated();
            for (int i = 0; i < 10000; i++) Frame();
            long bytes = allocated() - before;
            Assert.That(bytes, Is.Zero);
        }

        [Test]
        public void HotPathReusesCartGeometryAndDoesNotReclassifyOrFindControllers()
        {
            Settle();
            int cartReads = Cart.gameObject.ComponentReads;
            int boxReads = Cart.inCart.gameObject.ComponentReads;
            int itemReads = _item.gameObject.ComponentReads;
            int classifications = DebugCounters.Classifications;
            for (int i = 0; i < 1000; ++i)
            {
                SetMotion();
                Step();
                CargoProtectionPatch.Prefix(_item);
            }
            Assert.That(Cart.gameObject.ComponentReads, Is.EqualTo(cartReads));
            Assert.That(Cart.inCart.gameObject.ComponentReads, Is.EqualTo(boxReads));
            Assert.That(_item.gameObject.ComponentReads, Is.EqualTo(itemReads));
            Assert.That(DebugCounters.Classifications, Is.EqualTo(classifications));
        }
    }
}
