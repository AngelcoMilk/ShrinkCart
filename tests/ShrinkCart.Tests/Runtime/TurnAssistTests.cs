using System;
using NUnit.Framework;
using ShrinkCart.Patches;
using UnityEngine;

namespace ShrinkCart.Tests.Runtime
{
    internal sealed class TurnAssistTests : CartFixture
    {
        private const float Dt = 0.02f;
        private const float Tolerance = 0.001f;
        private const float NormalSlip = 2.5f - 0.75f;
        private PhysGrabObject _cargo;
        private Rigidbody _body;
        private float _angle, _distance;

        [SetUp]
        public void Load()
        {
            Time.deltaTime = Dt;
            _body = Cart.gameObject.AddComponent<Rigidbody>();
            Cart.inCart = new GameObject().AddComponent<Transform>();
            Cart.inCart.position = new Vector3(0, 0.45f, 0);
            Cart.inCart.gameObject.AddComponent<BoxCollider>().size = new Vector3(1.4f, 1.128f, 2.09f);
            _cargo = NewRoot(ValuableVolume.Type.Big);
            _angle = _distance = 0f;
        }

        // 每步都给物品相同的局部外滑速度，只观察这一步的修正量。
        private float Move(float yaw = 3f, float slip = 2.5f, float x = 0.5f, float height = 0.65f,
            float dt = Dt, float vertical = 0.25f, bool inside = true, float speed = 4f, bool holdPose = false)
        {
            Time.time += dt;
            if (!holdPose)
            {
                _angle += yaw * dt;
                _distance += speed * dt;
            }
            var rotation = new Quaternion(0, (float)Math.Sin(_angle / 2), 0, (float)Math.Cos(_angle / 2));
            _body.worldCenterOfMass = _body.position = new Vector3(0, 0, _distance);
            _body.rotation = rotation;
            _body.angularVelocity = new Vector3(0, yaw, 0);
            _body.linearVelocity = new Vector3(0, 0, speed);
            Vector3 offset = rotation * new Vector3(x, height, 0);
            Vector3 pointVelocity = _body.linearVelocity + Vector3.Cross(_body.angularVelocity, offset);
            _cargo.rb.worldCenterOfMass = _body.position + offset;
            _cargo.rb.linearVelocity = pointVelocity + rotation * new Vector3(slip, vertical, 0.1f);
            if (inside) Enter(_cargo);
            Runtime.Transport.Step(Time.time, dt);
            return (Quaternion.Inverse(rotation) * (_cargo.rb.linearVelocity - pointVelocity)).x;
        }

        private void Turn(int steps = 23)
        {
            for (int i = 0; i < steps; i++) Move();
        }

        [TestCase(3f)]
        [TestCase(-3f)]
        public void SustainedTurnOnlyReducesOutwardSlip(float yaw)
        {
            for (int i = 0; i < 23; i++) Move(yaw);
            int writes = _body.VelocityWrites;
            _cargo.rb.angularVelocity = new Vector3(1, 2, 3);
            Assert.That(Move(yaw), Is.EqualTo(0.05f).Within(Tolerance));
            Vector3 offset = _cargo.rb.worldCenterOfMass - _body.position;
            Vector3 pointVelocity = _body.linearVelocity + Vector3.Cross(_body.angularVelocity, offset);
            Vector3 local = Quaternion.Inverse(_body.rotation) * (_cargo.rb.linearVelocity - pointVelocity);
            Assert.That(local.y, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(local.z, Is.EqualTo(0.1f).Within(Tolerance));
            Assert.That(_cargo.rb.angularVelocity.y, Is.EqualTo(2));
            Assert.That(_body.VelocityWrites, Is.EqualTo(writes + 1));
            Assert.That(Move(yaw, slip: 0.5f), Is.EqualTo(0.1f).Within(Tolerance));
        }

        [TestCase(0.01f, 1.5f)]
        [TestCase(0.02f, 3f)]
        [TestCase(0.04f, 4.018f)]
        public void CorrectionIsBoundedByStepAndSlip(float dt, float max)
        {
            for (int i = 0; i < 45; i++) Move(dt: dt);
            Assert.That(4.1f - Move(slip: 4.1f, dt: dt), Is.EqualTo(max).Within(Tolerance));
        }

        [Test]
        public void BriefTurnRemainsNormalAndSustainedAssistFadesAfterStraightening()
        {
            for (int i = 0; i < 17; i++) Move(yaw: 0);
            for (int i = 0; i < 3; i++)
                Assert.That(Move(), Is.EqualTo(NormalSlip).Within(Tolerance));
            Turn();
            Assert.That(Move(yaw: 0), Is.LessThan(0.12f));
            for (int i = 0; i < 20; i++) Move(yaw: 0);
            Assert.That(Move(yaw: 0), Is.EqualTo(NormalSlip).Within(Tolerance));
        }

        [Test]
        public void FullCartAccumulatesTurnTimeOncePerPhysicsStep()
        {
            var others = new PhysGrabObject[47];
            for (int i = 0; i < others.Length; i++) others[i] = NewRoot(ValuableVolume.Type.Big);
            for (int step = 0; step < 23; step++)
            {
                foreach (PhysGrabObject other in others) Enter(other);
                float remaining = Move(yaw: step < 17 ? 0 : 3);
                if (step >= 17 && step < 20) Assert.That(remaining, Is.EqualTo(NormalSlip).Within(Tolerance));
                if (step == 22) Assert.That(remaining, Is.EqualTo(0.05f).Within(Tolerance));
            }
        }

        [TestCase(3f, 4f, true)]
        [TestCase(3f, 0f, false)]
        [TestCase(0f, 5f, false)]
        [TestCase(2f, 4f, false)]
        public void RequiresActualFastTranslationAndTurning(float yaw, float speed, bool holdPose)
        {
            for (int i = 0; i < 25; i++) Move(yaw, speed: speed, holdPose: holdPose);
            Assert.That(Move(yaw, speed: speed, holdPose: holdPose), Is.EqualTo(NormalSlip).Within(Tolerance));
        }

        [Test]
        public void PositionOrHeadingJumpAndSleepDiscardPreviousTurn()
        {
            Turn();
            _distance += 4f;
            Assert.That(Move(), Is.EqualTo(NormalSlip).Within(Tolerance));
            Turn();
            _angle += (float)Math.PI;
            Assert.That(Move(), Is.EqualTo(NormalSlip).Within(Tolerance));
            Turn();
            _body.Sleeping = true;
            Move();
            _body.Sleeping = false;
            Assert.That(Move(), Is.EqualTo(NormalSlip).Within(Tolerance));
        }

        [Test]
        public void EmptyCartDoesNotCarryTurnAssistIntoNextLoad()
        {
            Turn();
            DestroyRoot(_cargo);
            Assert.That(Runtime.Transport.Count, Is.Zero);
            _cargo = NewRoot(ValuableVolume.Type.Big);
            Time.time += 5f;
            for (int i = 0; i < 14; i++) Move(yaw: 0);
            Assert.That(Move(yaw: 0), Is.EqualTo(NormalSlip).Within(Tolerance));
        }

        [Test]
        public void UnknownAuthorityBreaksTurnHistoryEvenIfHostRecoversNextStep()
        {
            Turn();
            SemiFunc.FailHostCheck = true;
            Time.time += Dt;
            Runtime.Transport.Step(Time.time, Dt);
            SemiFunc.FailHostCheck = false;
            for (int i = 0; i < 14; i++) Move(yaw: 0);
            Assert.That(Move(yaw: 0), Is.EqualTo(NormalSlip).Within(Tolerance));
        }

        [TestCase("throw")]
        [TestCase("hand")]
        [TestCase("remote")]
        [TestCase("host")]
        [TestCase("kinematic")]
        [TestCase("external")]
        [TestCase("missingContact")]
        public void StopsImmediatelyEvenWhenTurning(string reason)
        {
            Turn();
            switch (reason)
            {
                case "throw": CargoThrowPatch.Prefix(_cargo); break;
                case "hand": _cargo.grabbedLocal = true; break;
                case "remote": _cargo.playerGrabbing.Add(new object()); break;
                case "host": SemiFunc.Host = false; break;
                case "kinematic": _cargo.rb.isKinematic = true; break;
                case "external": Controller(_cargo).CurrentOptions = ScalerCore.ScaleOptions.Default; break;
            }
            Assert.That(Move(inside: reason != "missingContact"), Is.EqualTo(2.5f).Within(Tolerance));
        }

        [Test]
        public void ImpactsBottomOutsideAndInwardMotionPassThrough()
        {
            Turn();
            Assert.That(Move(slip: 6f), Is.EqualTo(6f).Within(Tolerance));
            Assert.That(Move(slip: -2f), Is.EqualTo(-2f).Within(Tolerance));
            Assert.That(Move(vertical: 2.4f), Is.EqualTo(2.5f).Within(Tolerance));
            Assert.That(Move(x: 0.8f), Is.EqualTo(2.5f).Within(Tolerance));
            Assert.That(Move(height: 0.2f), Is.EqualTo(2.5f).Within(Tolerance));
            Assert.That(Move(x: 0), Is.EqualTo(2.5f).Within(Tolerance));
        }

        [Test]
        public void SustainedTurnAllocatesNothingAfterWarmup()
        {
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>),
                typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes));
            Turn(128);
            long before = allocated();
            Turn(10000);
            long bytes = allocated() - before;
            Assert.That(bytes, Is.Zero);
        }
    }
}
