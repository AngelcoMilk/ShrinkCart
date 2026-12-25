using System.Reflection;
using NUnit.Framework;
using ScalerCore;
using ShrinkCart.Bootstrap;
using ShrinkCart.Core;
using ShrinkCart.Game;
using ShrinkCart.Patches;
using ShrinkCart.Tests.Config;
using UnityEngine;

namespace ShrinkCart.Tests.Runtime
{
    [NonParallelizable]
    internal abstract class CartFixture
    {
        private ConfigScenario _config;
        protected ShrinkCartRuntime Runtime;
        protected PhysGrabCart Cart;
        protected PhysGrabInCart Trigger;

        [SetUp]
        public void Start()
        {
            _config = ConfigScenario.Fresh();
            _config.Bind().SaveOnConfigSet = false;
            Time.time = 0;
            SemiFunc.Host = true;
            Photon.Pun.PhotonNetwork.CurrentRoom = null;
            Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber = 1;
            GameDirector.instance = new GameDirector();
            UnityEngine.Object.SceneQueries = 0;
            DebugCounters.Reset();
            ScaleManager.Reset();
            Runtime = new ShrinkCartRuntime(new FeatureAvailability());
            ShrinkCartRuntime.Current = Runtime;
            Tick(0);
            Cart = new GameObject().AddComponent<PhysGrabCart>();
            Cart.inCart = Cart.gameObject.AddComponent<Transform>();
            Trigger = Cart.gameObject.AddComponent<PhysGrabInCart>();
            Trigger.cart = Cart;
            Runtime.Carts.GetOrRegister(Cart);
        }

        [TearDown]
        public void Stop()
        {
            SemiFunc.FailHostCheck = false;
            ScaleManager.Reset();
            if (Runtime.AcceptingRequests) Runtime.Shutdown(Time.time);
            ShrinkCartRuntime.Current = null;
            _config.Dispose();
            Assert.That(ScaleManager.HasSubscriber, Is.False, "Leaked ScalerCore event subscription");
        }

        protected void Tick(float now)
        {
            Time.time = now;
            Runtime.Update(now, now);
        }

        protected static PhysGrabObject NewRoot(ValuableVolume.Type? type = null, string name = "Prop")
        {
            GameObject target = new GameObject { name = name };
            PhysGrabObject root = target.AddComponent<PhysGrabObject>();
            root.rb = target.AddComponent<Rigidbody>();
            target.AddComponent<ScaleController>();
            if (type.HasValue) target.AddComponent<ValuableObject>().volumeType = type.Value;
            return root;
        }

        protected static ScaleController Controller(PhysGrabObject root) => root.GetComponent<ScaleController>();

        protected static ShrinkCartState Read(PhysGrabObject root)
        {
            Assert.That(ShrinkCartApi.TryGetState(root, out ShrinkCartState state), Is.True, state.Status.ToString());
            return state;
        }

        protected ObjectInfo Facts(PhysGrabObject root)
        {
            Assert.That(Runtime.Classifier.TryPeek(root.gameObject, out ObjectInfo info), Is.True);
            Assert.That(info.Matches(root), Is.True);
            return info;
        }

        protected void Enter(PhysGrabObject root)
        {
            if (!Runtime.Router.ShouldBlockTriggerAdd(Trigger, root, out var observed))
            {
                Runtime.Router.OnTriggerPresence(Trigger, root, observed);
            }
        }

        protected void Scan(params PhysGrabObject[] roots)
        {
            Cart.objectInCartCheckTimer = 0f;
            if (!Runtime.Router.ShouldObserveScan(Cart)) return;
            Cart.itemsInCart.Clear();
            Cart.itemsInCart.AddRange(roots);
            Cart.objectInCartCheckTimer = 0.5f;
            Runtime.Router.OnScanMaybeCompleted(Cart);
        }

        protected static void StartValuable(ValuableObject valuable)
        {
            typeof(ValuableObjectStartPatch).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { valuable });
        }

        protected static void DestroyRoot(PhysGrabObject root)
        {
            typeof(PhysGrabObjectDestroyPatch).GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { root });
            root.Destroyed = true;
        }
    }
}
