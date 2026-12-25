using System;
using System.Collections.Generic;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Domain;
using ShrinkCart.Game;
using ShrinkCart.Scaling;
using UnityEngine;
using OwnedScale = ShrinkCart.Scaling.ScaleOwnership.OwnedScale;

namespace ShrinkCart.Features
{
    /// <summary>
    /// 死亡头颅进车缩小。已触发的头颅在原版扫描中出现时缩小；离车满防抖时间、进入提取点、进入卡车、
    /// 不再处于触发状态或复活前恢复。缩放时通过网关临时放行 ScalerCore 的 AllowDeadHeads，不长期改动全局开关。
    /// </summary>
    internal sealed class DeadHeadShrinkFeature : IFeature
    {
        private readonly CartRegistry _carts;
        private readonly ObjectClassifier _classifier;
        private readonly ScalerCoreGateway _scaling;
        private readonly PresenceTracker _presence = new PresenceTracker();
        private readonly Dictionary<int, TrackedHead> _heads = new Dictionary<int, TrackedHead>();
        private readonly List<int> _ids = new List<int>(8);
        private readonly List<int> _due = new List<int>(8);
        private float _nextMaintenance;
        private bool _active;

        internal DeadHeadShrinkFeature(CartRegistry carts, ObjectClassifier classifier, ScalerCoreGateway scaling)
        {
            _carts = carts;
            _classifier = classifier;
            _scaling = scaling;
        }

        public FeatureId Id => FeatureId.DeadHeadShrink;

        public bool IsConfiguredEnabled => ModConfig.DeadHeadScalingEnabledValue();

        public void Activate(float now)
        {
            _active = true;
            _nextMaintenance = now;
            _carts.CartRemoved += OnCartRemoved;
        }

        public void Deactivate(DeactivateReason reason, float now)
        {
            _carts.CartRemoved -= OnCartRemoved;
            if (reason == DeactivateReason.AuthorityLost)
            {
                ForgetAll();
            }
            else
            {
                _scaling.RequirePendingRestores(heads: true);
                RestoreAll("deactivate " + reason);
            }

            _active = false;
        }

        public void ResetForLevel(float now)
        {
            RestoreAll("level change");
        }

        internal bool TryMarkSeen(ObjectInfo info, int cartId)
        {
            return _active && _presence.TryMarkSeen(info.ScalePresence, cartId);
        }

        internal void BeginScan(int cartId)
        {
            if (_active)
            {
                _presence.BeginScan(cartId);
            }
        }

        internal void EndScan(int cartId, float now)
        {
            if (_active)
            {
                _presence.EndScan(cartId, now);
            }
        }

        internal void OnHeadInCart(PhysGrabObject item, ObjectInfo info, int cartId, float now)
        {
            if (!_active)
            {
                return;
            }

            PlayerDeathHead head = info.Head;
            if (head == null || !GameAccess.IsHeadTriggered(head) || GameAccess.HeadPhysGrabObject(head) != item ||
                GameAccess.IsHeadInExtractionPoint(head) || GameAccess.IsHeadInTruck(head))
            {
                return;
            }

            GameObject target = item.gameObject;
            ScaleOptions options = ScaleOptionsFactory.ForDeadHead();
            OwnedScale owned = _scaling.TryResumeExit(info, ScaleKind.DeadHead) ??
                _scaling.TryApply(target, options, ScaleKind.DeadHead, info);
            if (owned == null)
            {
                return;
            }

            bool wasEmpty = _heads.Count == 0;
            _heads[info.TrackingId] = new TrackedHead(owned, head);
            info.ScalePresence = _presence.Track(info.TrackingId, cartId, now);
            if (wasEmpty)
            {
                _nextMaintenance = Math.Min(_nextMaintenance, now + CurrentInterval());
            }

            ModLog.Debug("Shrunk death head in cart: " + target.name + " factor=" + options.Factor.ToString("0.###"));
        }

        /// <summary>PlayerDeathHead.Revive 之前调用：复活前先恢复原尺寸。</summary>
        internal void RestoreBeforeRevive(PlayerDeathHead head)
        {
            // 功能停用不应取消旧会话的恢复。没有任何待办时，客户端和默认关闭场景直接返回。
            if ((_heads.Count == 0 && !_scaling.HasPendingRestores) || head == null)
            {
                return;
            }

            PhysGrabObject item = GameAccess.HeadPhysGrabObject(head);
            if (item == null)
            {
                return;
            }

            // 头颅组件可能已替换，只有当前物理根实际关联的头颅才能触发恢复。
            if (!_classifier.TryPeek(item.gameObject, out ObjectInfo info) || !info.Matches(item) ||
                !ReferenceEquals(ObjectClassifier.FindDeathHead(item), head)) return;
            if (_heads.ContainsKey(info.TrackingId))
            {
                Restore(info.TrackingId, "before revive");
            }
            else
            {
                _scaling.RestorePendingHead(info);
            }
        }

        internal void Reconcile(ObjectInfo info)
        {
            if (_heads.TryGetValue(info.TrackingId, out TrackedHead tracked) &&
                (info.Kind != ObjectKind.DeathHead || !ReferenceEquals(info.Head, tracked.Head)))
            {
                Restore(info.TrackingId, "role changed");
            }
        }

        internal void Retire(ObjectInfo info)
        {
            Drop(info.TrackingId);
        }

        public void Tick(float now)
        {
            // 离车恢复到期即触发（与 0.2.x 手感一致），不等维护间隔。
            float debounce = ModConfig.SafeCartLeaveDebounceSeconds();
            if (_presence.HasDue(now, debounce))
            {
                _presence.CollectDue(now, debounce, _due);
                for (int i = 0; i < _due.Count; i++)
                {
                    Restore(_due[i], "left cart", leavingCart: true);
                }
            }

            // 其余检查（目标销毁、被外部恢复、提取点/卡车/未触发）按「性能」分组的维护间隔进行。
            if (now < _nextMaintenance)
            {
                return;
            }

            _nextMaintenance = now + CurrentInterval();
            if (_heads.Count == 0)
            {
                return;
            }

            _ids.Clear();
            foreach (int id in _heads.Keys)
            {
                _ids.Add(id);
            }

            for (int i = 0; i < _ids.Count; i++)
            {
                int id = _ids[i];
                if (!_heads.TryGetValue(id, out TrackedHead tracked))
                {
                    continue;
                }

                if (!tracked.Owned.Subject.IsLive)
                {
                    Drop(id);
                }
                else if (_scaling.WasReleased(tracked.Owned))
                {
                    ModLog.Debug("Death head scale was released outside ShrinkCart: " + tracked.Target.name);
                    Drop(id);
                }
                else if (tracked.Head == null || !GameAccess.IsHeadTriggered(tracked.Head) ||
                         GameAccess.IsHeadInExtractionPoint(tracked.Head) ||
                         GameAccess.IsHeadInTruck(tracked.Head))
                {
                    Restore(id, "extraction/truck/untriggered");
                }
            }
        }

        private float CurrentInterval()
        {
            return ScanCadence.Interval(
                ModConfig.DynamicItemScanEnabledValue(),
                _heads.Count,
                ModConfig.SafeMinimumItemScanIntervalSeconds(),
                ModConfig.SafeMaximumItemScanIntervalSeconds());
        }

        private void Restore(int id, string reason, bool leavingCart = false)
        {
            _presence.Remove(id);
            if (!_heads.TryGetValue(id, out TrackedHead tracked))
            {
                return;
            }

            _heads.Remove(id);
            if (_scaling.Restore(tracked.Owned, leavingCart) == RestoreResult.Restored)
            {
                ModLog.Debug("Restored death head " + tracked.Target.name + " reason=" + reason);
            }
        }

        private void Drop(int id)
        {
            if (_heads.TryGetValue(id, out TrackedHead tracked))
            {
                _heads.Remove(id);
                _presence.Remove(id);
                _scaling.Forget(tracked.Owned);
            }
        }

        private void RestoreAll(string reason)
        {
            _ids.Clear();
            foreach (int id in _heads.Keys)
            {
                _ids.Add(id);
            }

            for (int i = 0; i < _ids.Count; i++)
            {
                Restore(_ids[i], reason);
            }

            _heads.Clear();
            _presence.Clear();
        }

        private void ForgetAll()
        {
            foreach (TrackedHead tracked in _heads.Values)
            {
                _scaling.Forget(tracked.Owned);
            }

            _heads.Clear();
            _presence.Clear();
        }

        private void OnCartRemoved(int cartId, float now)
        {
            _presence.OnCartRemoved(cartId, now);
        }

        private sealed class TrackedHead
        {
            internal TrackedHead(OwnedScale owned, PlayerDeathHead head)
            {
                Owned = owned;
                Head = head;
            }

            internal OwnedScale Owned { get; }

            internal GameObject Target => Owned.Target;

            internal PlayerDeathHead Head { get; }
        }
    }
}
