using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
    /// 车内物品缩小：物品进车（trigger 或原版扫描看到）时缩小；真正离车满防抖时间、被装备或目标销毁时恢复/放弃；
    /// 缩放被 ScalerCore 自行解除（如碰撞恢复）时放弃跟踪并进入重缩冷却，冷却后若仍在车内会再次缩小。
    /// 离车判定见 <see cref="PresenceTracker"/>，到期即恢复；其余周期检查的节奏由「性能」分组配置控制（<see cref="ScanCadence"/>）。
    /// <para>可乘坐的贵重物（SemiMounting）：本地玩家乘坐时模型可能脱离根节点，下车归位时按世界尺寸换算，
    /// 这期间根节点尺寸一变，模型比例就会永久错乱。所以有人坐着不缩小，下车后等模型归位再缩小；
    /// 缩放及恢复动画期间禁止乘坐。主机决定谁能上座，只在主机设置即可。</para>
    /// </summary>
    internal sealed class ItemShrinkFeature : IFeature
    {
        private const float MountSettleSeconds = 1.5f;
        private const float MountHoldMarginSeconds = 0.25f;
        private const float RescaleRetrySeconds = 1f;

        private readonly CartRegistry _carts;
        private readonly ObjectClassifier _classifier;
        private readonly ScalerCoreGateway _scaling;
        private readonly CargoTransport _transport;
        private readonly PresenceTracker _presence = new PresenceTracker();
        private readonly RetryCooldown _reshrinkCooldown = new RetryCooldown();
        private readonly Dictionary<int, OwnedScale> _items = new Dictionary<int, OwnedScale>();
        private Dictionary<int, ScalerCore.ScaleController> _external;
        private readonly List<int> _ids = new List<int>(16);
        private readonly List<int> _due = new List<int>(16);
        private float _nextMaintenance;
        private bool _active;

        internal ItemShrinkFeature(CartRegistry carts, ObjectClassifier classifier, ScalerCoreGateway scaling, CargoTransport transport)
        {
            _carts = carts;
            _classifier = classifier;
            _scaling = scaling;
            _transport = transport;
        }

        public FeatureId Id => FeatureId.ItemShrink;

        public bool IsConfiguredEnabled => ModConfig.CartShrinkingEnabled.Value;

        internal int TrackedCount => _items.Count;

        public void Activate(float now)
        {
            _active = true;
            _nextMaintenance = now;
            _carts.CartRemoved += OnCartRemoved;
        }

        public void Deactivate(DeactivateReason reason, float now)
        {
            _transport.Clear();
            _carts.CartRemoved -= OnCartRemoved;
            if (reason == DeactivateReason.AuthorityLost)
            {
                ForgetAll();
            }
            else
            {
                _scaling.RequirePendingRestores(heads: false);
                RestoreAll(now);
            }

            _reshrinkCooldown.Clear();
            _external?.Clear();
            _active = false;
        }

        public void ResetForLevel(float now)
        {
            _transport.Clear();
            RestoreAll(now);
            _reshrinkCooldown.Clear();
            _external?.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryMarkSeen(ObjectInfo info, int cartId, bool fromScan = false)
        {
            if (!_active || !_presence.TryMarkSeen(info.ScalePresence, cartId)) return false;
            if (!fromScan) info.TriggerCartId = cartId;
            return true;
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

        /// <summary>未被跟踪的候选物品出现在车内（trigger 或扫描）。</summary>
        internal void OnCandidateInCart(PhysGrabObject item, ObjectInfo info, int cartId, float now, bool fromScan)
        {
            if (_transport.HasGrace) _transport.CheckReturn(info, cartId);
            if (!_active || !_classifier.TryGetShrinkFactor(info, out float factor))
            {
                return;
            }

            if ((info.Equippable != null && info.Equippable.IsEquipped()) || !CanResizeNow(info, now))
            {
                return;
            }

            bool valuableBox = info.Category == ShrinkCategory.ValuableBox;
            ScaleKind kind = valuableBox ? ScaleKind.ValuableBox : ScaleKind.Item;
            OwnedScale resumed = _scaling.TryResumeExit(info, kind);
            if (resumed != null)
            {
                _external?.Remove(info.TrackingId);
                Track(resumed, info, cartId, now, fromScan);
                if (!MathUtil.Approximately(resumed.Options.Factor, factor))
                    info.NeedsReconcile = !Reconcile(info, now);
                return;
            }

            // 真实扫描始终穿透缓存。持续 trigger 只在同一外部控制器仍然活动时跳过。
            // 一旦恢复或控制器销毁，立即重新走网关，不延长上游的锁定时间。
            if (_external != null && _external.TryGetValue(info.TrackingId, out var existing))
            {
                if (!fromScan && existing != null && existing.IsScaled) return;
                _external.Remove(info.TrackingId);
            }

            GameObject target = item.gameObject;
            if (valuableBox && !ValuableBoxSupport.EnsureController(target))
            {
                return;
            }

            OwnedScale tracked = _scaling.TryApply(target, ScaleOptionsFactory.ForItem(factor, valuableBox),
                kind, info, out var busy);
            if (tracked == null)
            {
                if (busy != null)
                {
                    _external ??= new Dictionary<int, ScalerCore.ScaleController>();
                    _external[info.TrackingId] = busy;
                }
                return;
            }

            Track(tracked, info, cartId, now, fromScan);
            if (ModLog.DebugEnabled)
            {
                ModLog.Debug("Shrunk " + target.name + " as " + info.Category + " factor=" + factor.ToString("0.###"));
            }
        }

        private void Track(OwnedScale tracked, ObjectInfo info, int cartId, float now, bool fromScan)
        {
            bool wasEmpty = _items.Count == 0;
            _items[info.TrackingId] = tracked;
            info.ScalePresence = _presence.Track(info.TrackingId, cartId, now);
            info.TriggerCartId = fromScan ? 0 : cartId;
            _transport.Track(tracked);
            if (wasEmpty)
            {
                // 空闲时维护间隔可能是最大值；有新物品后尽快按新节奏检查。
                _nextMaintenance = Math.Min(_nextMaintenance, now + CurrentInterval());
            }

            HoldMountingUntilNextCheck(tracked, now);
        }

        private bool CanResizeNow(ObjectInfo info, float now)
        {
            if (info.Mounting != null && info.Mounting.AnyoneSeated())
            {
                _reshrinkCooldown.Start(info.TrackingId, now, MountSettleSeconds);
                return false;
            }

            return !info.Root.dead && (info.Body == null || !info.Body.isKinematic) &&
                   !_reshrinkCooldown.IsCooling(info.TrackingId, now);
        }

        // 返回 false 时保留待核对标记，等下一次原版信号。刷新本身没有在场或缩放权限。
        internal bool Reconcile(ObjectInfo info, float now)
        {
            _external?.Remove(info.TrackingId);
            if (!_items.TryGetValue(info.TrackingId, out OwnedScale owned))
            {
                return true;
            }

            if (!_classifier.TryGetShrinkFactor(info, out float factor) ||
                (info.Category == ShrinkCategory.ValuableBox) != (owned.Kind == ScaleKind.ValuableBox) ||
                (info.Equippable != null && info.Equippable.IsEquipped()))
            {
                Restore(info.TrackingId, now);
            }
            else if (!CanResizeNow(info, now))
            {
                return false;
            }
            else if (!_scaling.TryChangeFactor(owned, factor))
            {
                // 临时读取失败或派发被拒绝时仍在车里，不能把它当成离车安排恢复。
                if (!_scaling.WasReleased(owned))
                {
                    _reshrinkCooldown.Start(info.TrackingId, now, RescaleRetrySeconds);
                    return false;
                }

                OnExternalRelease(info.TrackingId, owned, now);
            }

            return true;
        }

        internal void Retire(ObjectInfo info)
        {
            _transport.Forget(info);
            _external?.Remove(info.TrackingId);
            Drop(info.TrackingId);
            _reshrinkCooldown.Cancel(info.TrackingId);
        }

        public void Tick(float now)
        {
            // 离车恢复在"最后一次确认在车内 + 离车防抖延迟"时准时触发（与 0.2.x 手感一致），不等维护间隔。
            float debounce = ModConfig.SafeCartLeaveDebounceSeconds();
            if (_presence.HasDue(now, debounce))
            {
                _presence.CollectDue(now, debounce, _due);
                for (int i = 0; i < _due.Count; i++)
                {
                    Restore(_due[i], now, leavingCart: true);
                }
            }

            // 其余检查（目标销毁、被外部恢复、装备前恢复、禁止乘坐）按「性能」分组的维护间隔进行。
            if (now < _nextMaintenance)
            {
                return;
            }

            _nextMaintenance = now + CurrentInterval();
            _reshrinkCooldown.Prune(now);
            if (_items.Count == 0)
            {
                return;
            }

            _ids.Clear();
            foreach (int id in _items.Keys)
            {
                _ids.Add(id);
            }

            for (int i = 0; i < _ids.Count; i++)
            {
                int id = _ids[i];
                if (!_items.TryGetValue(id, out OwnedScale tracked))
                {
                    continue;
                }

                if (!tracked.Subject.IsLive)
                {
                    Drop(id);
                    continue;
                }

                if (_scaling.WasReleased(tracked))
                {
                    if (ModLog.DebugEnabled)
                    {
                        ModLog.Debug("Scale was released outside ShrinkCart, re-shrink allowed after cooldown: " + tracked.Target.name);
                    }
                    OnExternalRelease(id, tracked, now);
                    continue;
                }

                if (tracked.Subject.Equippable != null && tracked.Subject.Equippable.IsEquipped())
                {
                    if (ModLog.DebugEnabled)
                    {
                        ModLog.Debug("Restoring tracked equippable before equipped use: " + tracked.Target.name);
                    }
                    Restore(id, now);
                    continue;
                }

                HoldMountingUntilNextCheck(tracked, now);
            }
        }

        private float CurrentInterval()
        {
            return ScanCadence.Interval(
                ModConfig.DynamicItemScanEnabledValue(),
                _items.Count,
                ModConfig.SafeMinimumItemScanIntervalSeconds(),
                ModConfig.SafeMaximumItemScanIntervalSeconds());
        }

        private void Restore(int id, float now, bool leavingCart = false)
        {
            _presence.Remove(id);
            if (!_items.TryGetValue(id, out OwnedScale tracked))
            {
                return;
            }

            _items.Remove(id);
            // 离车派发本身可能收到真实回车。先让回调验证原会话，再决定是否开始重缩冷却。
            if (!leavingCart) _reshrinkCooldown.Start(id, now, ModConfig.SafeReshrinkCooldownSeconds());
            RestoreResult result = _scaling.Restore(tracked, leavingCart);
            _transport.EndScale(tracked, leavingCart && result != RestoreResult.NotOwned);
            if (leavingCart && result != RestoreResult.Failed && !_items.ContainsKey(id))
                _reshrinkCooldown.Start(id, now, ModConfig.SafeReshrinkCooldownSeconds());
            if (result == RestoreResult.Restored)
            {
                if (ModLog.DebugEnabled)
                {
                    ModLog.Debug("Restored " + tracked.Target.name + " speed=" + ModConfig.SafeRestoreScaleSpeed().ToString("0.###"));
                }
            }
        }

        private void HoldMountingUntilNextCheck(OwnedScale tracked, float now)
        {
            if (tracked.Subject.Mounting != null && _scaling.CanWrite)
            {
                tracked.Subject.Mounting.OverrideDisableMounting(_nextMaintenance - now + MountHoldMarginSeconds);
            }
        }

        // 失败后物品已退出在场表。每次重试都要覆盖等待期和 ScalerCore 的恢复动画。
        internal static void HoldMountingWhileRestoring(OwnedScale tracked, float retryDelay)
        {
            try
            {
                if (tracked.Subject?.Mounting != null && tracked.IsLive)
                {
                    tracked.Subject.Mounting.OverrideDisableMounting(retryDelay +
                        (1f - tracked.Options.Factor) / ModConfig.SafeRestoreScaleSpeed() + MountHoldMarginSeconds);
                }
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("restore.mount", "Could not protect the seat during restore: " + ex.Message);
            }
        }

        private void OnExternalRelease(int id, OwnedScale tracked, float now)
        {
            if (tracked.IsLive && !tracked.Controller.IsScaled && tracked.Subject.Mounting != null && _scaling.CanWrite)
            {
                HoldMountingWhileRestoring(tracked, 0f);
            }

            Drop(id);
            _reshrinkCooldown.Start(id, now, ModConfig.SafeReshrinkCooldownSeconds());
        }

        private void Drop(int id)
        {
            if (_items.TryGetValue(id, out OwnedScale owned))
            {
                _items.Remove(id);
                _presence.Remove(id);
                _transport.Forget(owned.Subject);
                _scaling.Forget(owned);
            }
        }

        private void RestoreAll(float now)
        {
            _ids.Clear();
            foreach (int id in _items.Keys)
            {
                _ids.Add(id);
            }

            for (int i = 0; i < _ids.Count; i++)
            {
                Restore(_ids[i], now);
            }

            _items.Clear();
            _presence.Clear();
        }

        private void ForgetAll()
        {
            foreach (OwnedScale owned in _items.Values)
            {
                _scaling.Forget(owned);
            }

            _items.Clear();
            _presence.Clear();
        }

        private void OnCartRemoved(int cartId, float now)
        {
            _transport.OnCartRemoved(cartId);
            _presence.OnCartRemoved(cartId, now);
        }
    }
}
