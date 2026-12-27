using System.Collections.Generic;
using ShrinkCart.Core;
using ShrinkCart.Game;
using UnityEngine;
using OwnedScale = ShrinkCart.Scaling.ScaleOwnership.OwnedScale;

namespace ShrinkCart.Features
{
    /// <summary>只跟随本模组已缩小的贵重物。运输计时不改变原版在车状态或缩放恢复时间。</summary>
    internal sealed class CargoTransport
    {
        private const float SettleSeconds = 0.30f;
        private const float ExitSeconds = 5f;

        private sealed class Load
        {
            internal OwnedScale Scale;
            internal CartRegistry.CartInfo Cart;
            internal float Contact;
            internal float LastContact;
            internal float Until;
            internal bool Exiting;
            internal bool High;
            internal bool Asleep;
            internal bool Stable => Contact >= SettleSeconds - 0.00001f;

            internal void Reset()
            {
                Cart = null;
                Contact = Until = 0f;
                High = Asleep = false;
            }
        }

        private readonly CartRegistry _carts;
        private readonly Authority _authority;
        private readonly FeatureAvailability _availability;
        private readonly Dictionary<PhysGrabObject, Load> _loads = new Dictionary<PhysGrabObject, Load>();
        private readonly List<PhysGrabObject> _expired = new List<PhysGrabObject>();
        private int _step;
        private bool _hasGrace;

        internal CargoTransport(CartRegistry carts, Authority authority, FeatureAvailability availability)
        {
            _carts = carts;
            _authority = authority;
            _availability = availability;
        }

        internal bool HasGrace => _hasGrace && _loads.Count != 0;
        internal int Count => _loads.Count;

        internal void Track(OwnedScale scale)
        {
            ObjectInfo info = scale.Subject;
            if (!_availability.IsAvailable(FeatureId.CargoTransport) || info.Facts.IsShopItem ||
                info.Facts.Valuable == null || info.Body == null) return;

            // 没有货物时 FixedUpdate 会跳过 Step。再次装车不能沿用上一次急转的采样。
            if (_loads.Count == 0) _step++;
            if (!_loads.TryGetValue(info.Root, out Load load) || !ReferenceEquals(load.Scale.Subject, info))
                _loads[info.Root] = load = new Load();
            load.Scale = scale;
            load.Exiting = false;
        }

        internal void EndScale(OwnedScale scale, bool leaving)
        {
            // 恢复回调可能已经为同一物品建立了新会话。
            PhysGrabObject root = scale.Subject.Root;
            if (!_loads.TryGetValue(root, out Load load) || !ReferenceEquals(load.Scale, scale)) return;
            if (leaving && load.Until > 0f) load.Exiting = true;
            else _loads.Remove(root);
        }

        // 重缩冷却期间也能收到另一辆车的真实信号。
        internal void CheckReturn(ObjectInfo info, int cartId)
        {
            if (_loads.TryGetValue(info.Root, out Load load) && ReferenceEquals(load.Scale.Subject, info) &&
                load.Cart?.Id != cartId) load.Reset();
        }

        internal void Forget(ObjectInfo info)
        {
            if (_loads.TryGetValue(info.Root, out Load load) && ReferenceEquals(load.Scale.Subject, info))
                _loads.Remove(info.Root);
        }

        internal void OnCartRemoved(int id)
        {
            foreach (Load load in _loads.Values)
                if (load.Cart?.Id == id) load.Reset();
        }

        internal void Clear()
        {
            _loads.Clear();
            _expired.Clear();
            _hasGrace = false;
        }

        internal void OnThrow(PhysGrabObject root)
        {
            // 同一物理步内抓起再扔出也必须解除，不能等下一次检查抓取人数。
            if (!_loads.TryGetValue(root, out Load load) || !ReferenceEquals(load.Scale.Subject.Root, root)) return;
            load.Reset();
            load.Scale.Subject.TriggerCartId = 0;
        }

        internal void Step(float now, float dt)
        {
            if (_loads.Count == 0 || dt <= 0f) return;
            if (!_availability.IsAvailable(FeatureId.CargoTransport))
            {
                Clear();
                return;
            }
            // 失去权限期间也要断开相邻车身采样。
            _step++;
            if (!_authority.CheckNow())
            {
                foreach (Load load in _loads.Values)
                {
                    load.Reset();
                    load.Scale.Subject.TriggerCartId = 0;
                }
                _hasGrace = false;
                return;
            }

            _hasGrace = false;
            foreach (Load load in _loads.Values)
            {
                ObjectInfo info = load.Scale.Subject;
                int trigger = info.TriggerCartId;
                info.TriggerCartId = 0;
                if (load.Until <= now) load.Until = 0f;

                if (!Eligible(load) || (trigger == 0 && !info.Target.activeInHierarchy))
                    load.Reset();
                else if (!load.Exiting)
                    Observe(load, trigger, now, dt);

                if (load.Until > 0f) _hasGrace = true;
                else if (load.Exiting) _expired.Add(info.Root);
            }

            for (int i = 0; i < _expired.Count; i++) _loads.Remove(_expired[i]);
            _expired.Clear();
        }

        private static bool Eligible(Load load)
        {
            ObjectInfo info = load.Scale.Subject;
            PhysGrabObject root = info.Root;
            return info.Status == FactStatus.Current && !info.NeedsReconcile &&
                   info.Kind == ObjectKind.ShrinkCandidate && !info.Facts.IsShopItem &&
                   root != null && !root.dead && !root.grabbed && !root.grabbedLocal && root.playerGrabbing.Count == 0 &&
                   info.Matches(root) && info.Body != null && !info.Body.isKinematic &&
                   (info.Equippable == null || !info.Equippable.IsEquipped()) &&
                   (info.Mounting == null || !info.Mounting.AnyoneSeated()) &&
                   load.Scale.Options.Factor < 1f;
        }

        private void Observe(Load load, int trigger, float now, float dt)
        {
            ObjectInfo info = load.Scale.Subject;
            if (info.ScalePresence?.Cart == null)
            {
                load.Reset();
                return;
            }
            int id = info.ScalePresence.Cart.Id;
            if (load.Cart != null && load.Cart.Id != id) load.Reset();
            if (trigger != id)
            {
                if (load.Contact <= 0f) return;
                load.High = false;
                // 休眠时没有新的 OnTriggerStay。停在原处不产生一次虚假的离车。
                if (float.IsNaN(info.ScalePresence.AbsentSince) && load.Cart.Cart != null)
                {
                    if (info.Body.IsSleeping())
                    {
                        CartMotion parked = load.Cart.Motion;
                        parked.Sample(_step, dt);
                        if (parked.Sleeping)
                        {
                            load.Asleep = true;
                            load.LastContact = now;
                            return;
                        }
                    }
                    // 车刚唤醒时，本步的触发回调还没发生。等待一轮，但不凭旧信号施力或延长截止时间。
                    if (load.Asleep)
                    {
                        load.Asleep = false;
                        return;
                    }
                }
                if (load.Stable) load.Until = load.LastContact + ExitSeconds;
                load.Contact = 0f;
                load.Asleep = false;
                return;
            }

            load.Cart ??= _carts.Find(id);
            if (load.Cart?.Cart == null) return;
            CartMotion motion = load.Cart.Motion ??= new CartMotion(load.Cart.Cart);
            motion.Sample(_step, dt);
            load.LastContact = now;
            load.Asleep = motion.Sleeping && info.Body.IsSleeping();
            if (!load.Stable) load.Contact += dt;
            if (!load.Stable) return;

            load.Until = 0f;
            if (!motion.Moving) load.High = false;
            else if (motion.TryGetVelocity(info.Body, dt, ref load.High, out Vector3 v) &&
                load.Scale.Matches(load.Scale.Controller) && info.Facts.Valuable != null && !info.Body.IsSleeping())
                info.Body.linearVelocity = v;
        }

        // 在原版消费防损计时和破损请求之前执行。车内普通帧由原版负责，离车防损按帧续到绝对截止时间。
        internal void BeforeTimers(PhysGrabObject root, bool pendingBreak)
        {
            if (!_loads.TryGetValue(root, out Load load) || (!pendingBreak && load.Until <= 0f)) return;
            OwnedScale scale = load.Scale;
            if (!ReferenceEquals(scale.Subject.Root, root)) return;
            if (!Eligible(load) || !scale.Subject.Target.activeInHierarchy || load.Cart?.Cart == null ||
                (!load.Exiting && scale.Subject.ScalePresence?.Cart?.Id != load.Cart.Id))
            {
                load.Reset();
                return;
            }

            if (!(pendingBreak && load.Stable) && !(load.Until > Time.time)) return;
            if (scale.Controller == null || scale.Subject.Facts.Valuable == null ||
                (scale.Restored ? !load.Exiting || scale.Controller.IsScaled : !scale.Matches(scale.Controller)))
            {
                load.Reset();
                return;
            }

            // 原版的 setter 会覆盖更长的出生/抓取保护。只在没有正计时时补本帧，禁止重启出生或清除原版标志。
            if (Time.deltaTime > 0f && !GameAccess.HasDamageProtection(root) &&
                _availability.IsAvailable(FeatureId.CargoTransport) && _authority.CheckNow())
                root.OverrideIndestructible(Time.deltaTime);
        }
    }
}
