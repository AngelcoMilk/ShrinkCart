using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ShrinkCart.Core;
using ShrinkCart.Game;
using ShrinkCart.Scaling;
using UnityEngine;

namespace ShrinkCart.Features
{
    /// <summary>
    /// 把游戏的两类车内信号分发给各功能：
    /// <list type="bullet">
    /// <item>trigger 在场信号：PhysGrabInCart.Add，来自 OnTriggerStay（主机、物理帧频率、每个未休眠物体）。
    /// 用观测代际核对在场记录，已跟踪物体不重复分类。</item>
    /// <item>原版扫描完成：PhysGrabCart.ObjectsInCart 每帧被调用，但原版只在 12 m 内有玩家且计时器到期时才每 0.5 秒扫描一次；
    /// 只有真正扫描后才处理结果，并据此判定离车。</item>
    /// </list>
    /// 功能代码抛出的异常只停用该功能。
    /// </summary>
    internal sealed class CartObservationRouter
    {
        private readonly ModLifecycle _lifecycle;
        private readonly CartRegistry _carts;
        private readonly ObjectClassifier _classifier;
        private readonly ItemShrinkFeature _items;
        private readonly CartNestingGuardFeature _nesting;
        private readonly EnemyCrushFeature _enemies;
        private readonly DeadHeadShrinkFeature _heads;
        private Rules _rules;

        [Flags]
        private enum Rules { None = 0, Items = 1, Nesting = 2, Enemies = 4, Heads = 8 }

        internal CartObservationRouter(
            ModLifecycle lifecycle,
            CartRegistry carts,
            ObjectClassifier classifier,
            ItemShrinkFeature items,
            CartNestingGuardFeature nesting,
            EnemyCrushFeature enemies,
            DeadHeadShrinkFeature heads)
        {
            _lifecycle = lifecycle;
            _carts = carts;
            _classifier = classifier;
            _items = items;
            _nesting = nesting;
            _enemies = enemies;
            _heads = heads;
        }

        // 仅在有订阅者时存在。即使物体由外部缩放，仍能看到同一份原版车内信号。
        internal CartPresenceObserver Presence { get; set; }

        internal bool HasGameplay => _rules != Rules.None;

        // 与生命周期同步一次，避免在每个物理触发中重复检查四个开关。只在有功能开启时更新分类代际。
        internal void SyncRules(ScaleOwnership ownership)
        {
            Rules next = Rules.None;
            if (_lifecycle.IsActive(FeatureId.ItemShrink)) next |= Rules.Items;
            if (_lifecycle.IsActive(FeatureId.CartNestingGuard)) next |= Rules.Nesting;
            if (_lifecycle.IsActive(FeatureId.EnemyCrush)) next |= Rules.Enemies;
            if (_lifecycle.IsActive(FeatureId.DeadHeadShrink)) next |= Rules.Heads;
            Rules added = next & ~_rules;
            _rules = next;
            if (added == Rules.None || _classifier.Count == 0) return;

            int previous = _classifier.Revision;
            _classifier.AdvanceRevision();
            if ((added & Rules.Nesting) != 0) return;

            // 不为新启用的无关玩法重查仍在追踪的缩放。未确认角色的记录会在首次观察时重新读取。
            foreach (var owned in ownership.All)
            {
                ObjectInfo info = owned.Subject;
                if (info == null || owned.RecoveryPending || info.FactsRevision != previous) continue;
                Rules owner = owned.Kind == ScaleKind.DeadHead ? Rules.Heads : Rules.Items;
                if ((added & owner) == 0) info.FactsRevision = _classifier.Revision;
            }
        }

        /// <summary>PhysGrabInCart.Add 前置：返回 true 表示拦截（车类物体不进入车内列表）。</summary>
        internal bool ShouldBlockTriggerAdd(PhysGrabInCart inCart, PhysGrabObject item, out ObjectInfo observed)
        {
            observed = null;
            return inCart != null && inCart.cart != null && _nesting.ShouldBlock(item, out observed);
        }

        /// <summary>PhysGrabInCart.Add 之后（未被拦截时）调用。</summary>
        internal void OnTriggerPresence(PhysGrabInCart inCart, PhysGrabObject item, ObjectInfo observed)
        {
            DebugCounters.TriggerCalls++;
            if (inCart == null || item == null || _lifecycle.Suspended)
            {
                return;
            }

            PhysGrabCart cart = inCart.cart;
            if (cart == null)
            {
                return;
            }

            int cartId = cart.GetInstanceID();
            if (!HasGameplay)
            {
                if (Presence != null && Presence.Enabled) Presence.MarkSeen(_classifier.GetIdentity(item), cartId);
                return;
            }

            ObjectInfo info = observed != null && observed.Matches(item) ? observed : _classifier.Get(item);
            // 已缩小且未变化的物品不用每个物理帧穿过 Unity 的 Time.time 入口。
            if (info.Status == FactStatus.Current && !info.NeedsReconcile)
            {
                Presence?.MarkSeen(info, cartId);
                if (_items.TryMarkSeen(info, cartId)) DebugCounters.TriggerFastPath++;
                else Dispatch(item, info, cartId, Time.time, false);
                return;
            }

            if (!ConfirmTrigger(info)) return;
            Presence?.MarkSeen(info, cartId);
            Observe(item, info, cartId, Time.time, false);
        }

        private bool ConfirmTrigger(ObjectInfo info)
        {
            if (info.Status != FactStatus.Pending && info.Status != FactStatus.Stale) return true;
            // 其他补丁可能在 Add 内改造物品。新监听者也不能沿用上次已放行的身份。
            bool newListener = info.Guard == PendingGuard.Reused && Presence != null &&
                               info.NotificationPresence?.Owner != Presence.Tracker;
            return _nesting.ConfirmPendingAdd(info, newListener);
        }

        /// <summary>ObjectsInCart 前置：计时器已到期，本次调用可能进行真实扫描。</summary>
        internal bool ShouldObserveScan(PhysGrabCart cart)
        {
            return cart != null && !_lifecycle.Suspended && (HasGameplay || (Presence != null && Presence.Enabled)) &&
                   GameAccess.CartCheckTimer(cart) <= 0f;
        }

        /// <summary>ObjectsInCart 之后（前置返回 true 时）调用：计时器被重置说明原版刚完成一次扫描。</summary>
        internal void OnScanMaybeCompleted(PhysGrabCart cart)
        {
            if (_lifecycle.Suspended || GameAccess.CartCheckTimer(cart) <= 0f)
            {
                // 12 m 内没有玩家：原版提前返回，没有扫描，车内对象保持冻结。
                return;
            }

            List<PhysGrabObject> items = GameAccess.ItemsInCart(cart);
            if (items == null)
            {
                return;
            }

            DebugCounters.ScansProcessed++;
            float now = Time.time;
            CartRegistry.CartInfo cartInfo = _carts.GetOrRegister(cart);

            ObjectInfo[] observed = null;
            try
            {
                observed = _nesting.CleanScanResult(cart, items, now);
            }
            catch (Exception ex)
            {
                _lifecycle.ReportFailure(FeatureId.CartNestingGuard, "scan cleanup", ex);
            }

            // 缩放过程中其他插件可能开始订阅，新的观察器必须从完整的下一次信号开始。
            CartPresenceObserver presence = Presence;
            _items.BeginScan(cartInfo.Id);
            _heads.BeginScan(cartInfo.Id);
            presence?.BeginScan(cartInfo.Id);
            int count = observed == null ? 0 : items.Count;
            int i = 0;
            try
            {
                for (; i < items.Count; i++)
                {
                    // 其他插件在处理前一件时可能换根、修改列表，甚至触发新扫描。缓存失配就重查。
                    ObjectInfo info = null;
                    if (i < count)
                    {
                        info = observed[i];
                        observed[i] = null;
                    }

                    PhysGrabObject item = items[i];
                    if (item == null) continue;
                    if (!HasGameplay)
                    {
                        presence?.MarkSeen(_classifier.GetIdentity(item), cartInfo.Id);
                        continue;
                    }

                    if (info == null || !info.Matches(item))
                    {
                        info = _classifier.Get(item);
                        _classifier.CheckForChanges(info, now);
                    }
                    presence?.MarkSeen(info, cartInfo.Id);
                    Observe(item, info, cartInfo.Id, now, true);
                }
            }
            finally
            {
                if (i < count) Array.Clear(observed, i, count - i);
            }

            _items.EndScan(cartInfo.Id, now);
            _heads.EndScan(cartInfo.Id, now);
            presence?.EndScan(cartInfo.Id, now);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Observe(PhysGrabObject item, ObjectInfo info, int cartId, float now, bool fromScan)
        {
            if (info.Status != FactStatus.Current || info.NeedsReconcile)
            {
                ApplyChanges(info, now, fromScan);
            }

            // 等待重读不影响已有会话的离车计时。稳定路径只更新在场记录。
            if (_items.TryMarkSeen(info, cartId, fromScan) || (fromScan && _heads.TryMarkSeen(info, cartId)))
            {
                if (!fromScan) DebugCounters.TriggerFastPath++;
                return;
            }

            if (info.Status == FactStatus.Current && !info.Retired)
            {
                Dispatch(item, info, cartId, now, fromScan);
            }
        }

        // 队列只改分类。只有新的真实信号才允许切换角色、调整本模组的倍率或调用敌人功能。
        private void ApplyChanges(ObjectInfo info, float now, bool fromScan)
        {
            // 真实扫描已在防套车及计价之前复核，触发器只能在确认原版 Add 完成后复核。
            if (!fromScan && (info.Status == FactStatus.Pending || info.Status == FactStatus.Stale))
            {
                _classifier.Invalidations.OnDeferredObservation(_classifier, info, now);
            }

            if (!info.NeedsReconcile || info.Status != FactStatus.Current || info.Retired) return;
            info.WaitingSince = 0;
            try
            {
                bool reconciled = _items.Reconcile(info, now);
                _heads.Reconcile(info);
                info.NeedsReconcile = !reconciled;
            }
            catch (Exception ex)
            {
                ObjectClassifier.MarkRefreshFailed(info, now, ex);
            }
        }

        private void Dispatch(PhysGrabObject item, ObjectInfo info, int cartId, float now, bool fromScan)
        {
            switch (info.Kind)
            {
                case ObjectKind.Enemy:
                    try
                    {
                        _enemies.OnEnemyInCart(info, now);
                    }
                    catch (Exception ex)
                    {
                        _lifecycle.ReportFailure(FeatureId.EnemyCrush, "enemy in cart", ex);
                    }

                    break;

                case ObjectKind.DeathHead:
                    // 头颅只按原版扫描结果处理（与 0.2.x 相同）。
                    if (!fromScan)
                    {
                        break;
                    }

                    try
                    {
                        _heads.OnHeadInCart(item, info, cartId, now);
                    }
                    catch (Exception ex)
                    {
                        _lifecycle.ReportFailure(FeatureId.DeadHeadShrink, "death head in cart", ex);
                    }

                    break;

                case ObjectKind.ShrinkCandidate:
                    try
                    {
                        _items.OnCandidateInCart(item, info, cartId, now, fromScan);
                    }
                    catch (Exception ex)
                    {
                        _lifecycle.ReportFailure(FeatureId.ItemShrink, "item in cart", ex);
                    }

                    break;
            }
        }
    }
}
