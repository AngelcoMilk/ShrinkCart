using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Domain;
using ShrinkCart.Game;

namespace ShrinkCart.Features
{
    /// <summary>
    /// 车类物品拦截：车类物体（购物车、小推车、载具、车载炮/激光）不进入另一辆车的 trigger 车内列表，
    /// 也从原版扫描结果 itemsInCart 中移除，并按差值修正 itemsInCartCount / haulCurrent 与价格屏。
    /// 差值按原版规则计算（(int)dollarValueCurrent），不再复制原版整套统计逻辑。
    /// </summary>
    internal sealed class CartNestingGuardFeature : IFeature
    {
        private readonly ObjectClassifier _classifier;
        private readonly Authority _authority;
        private bool _active;
        private ObjectInfo[] _observed = Array.Empty<ObjectInfo>();

        internal CartNestingGuardFeature(ObjectClassifier classifier, Authority authority)
        {
            _classifier = classifier;
            _authority = authority;
        }

        public FeatureId Id => FeatureId.CartNestingGuard;

        public bool IsConfiguredEnabled => ModConfig.CartNestingGuardEnabledValue();

        public void Activate(float now)
        {
            _active = true;
        }

        public void Deactivate(DeactivateReason reason, float now)
        {
            _active = false;
            _observed = Array.Empty<ObjectInfo>();
        }

        public void ResetForLevel(float now)
        {
            _observed = Array.Empty<ObjectInfo>();
        }

        public void Tick(float now)
        {
        }

        /// <summary>PhysGrabInCart.Add 的前置判断：返回 true 表示应跳过原版 Add。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool ShouldBlock(PhysGrabObject item, out ObjectInfo observed)
        {
            observed = _active && item != null ? _classifier.Get(item) : null;
            return observed != null && IsExcluded(observed);
        }

        // 前置无权修改原版列表时会放行。后置不能把这次放行当作“已确认非车”。
        internal bool ConfirmPendingAdd(ObjectInfo info, bool newListener)
        {
            if (!_active) return true;
            if (!_authority.CheckNow())
            {
                info.Guard = PendingGuard.Unknown;
                return false;
            }

            bool recheck = info.Guard == PendingGuard.Unknown || info.Guard == PendingGuard.Excluded ||
                           info.GuardBatch != _classifier.Invalidations.Batch || newListener;
            if (recheck && IsCartWhilePending(info, true)) return false;
            info.Guard = PendingGuard.Confirmed;
            return true;
        }

        // 待刷新也要按实际车类拦截。只核对防套车条件，不消耗提前重读额度，不更新对外分类。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsExcluded(ObjectInfo info, bool fromScan = false)
        {
            bool cart = info.Status == FactStatus.Pending || info.Status == FactStatus.Stale
                ? IsCartWhilePending(info, fromScan)
                : info.Kind == ObjectKind.CartLike;
            return cart && _authority.CheckNow();
        }

        private bool IsCartWhilePending(ObjectInfo info, bool fromScan)
        {
            int batch = _classifier.Invalidations.Batch;
            if (info.GuardBatch != batch)
            {
                info.Guard = PendingGuard.Unknown;
                info.GuardBatch = batch;
            }
            if (!fromScan)
            {
                if (info.Guard == PendingGuard.Excluded) return true;
                if (info.Guard == PendingGuard.Confirmed)
                {
                    info.Guard = PendingGuard.Reused;
                    return false;
                }
            }
            bool cart;
            try
            {
                cart = CartLikeDetector.Compute(info.Root, ObjectNames.Clean(info.Root.name));
            }
            catch (Exception ex)
            {
                cart = info.Guard == PendingGuard.Excluded ||
                       (info.Guard == PendingGuard.Unknown && info.Kind == ObjectKind.CartLike);
                ModLog.WarnOnce("cart-guard", "Could not verify cart type: " + ex.GetType().Name);
            }

            info.Guard = cart ? PendingGuard.Excluded : PendingGuard.Checked;
            return cart;
        }

        /// <summary>先清理原版列表并修正总价。没有删项时借给路由本轮查到的记录，消费后清空引用。</summary>
        internal ObjectInfo[] CleanScanResult(PhysGrabCart cart, List<PhysGrabObject> items, float now)
        {
            if (!_active || items.Count == 0) return null;
            if (items.Count > _observed.Length) _observed = new ObjectInfo[Math.Max(8, items.Count * 2)];

            int removed = 0;
            int removedHaul = 0;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                PhysGrabObject item = items[i];
                ObjectInfo info = item != null ? _classifier.Get(item) : null;
                _observed[i] = info;
                if (info == null) continue;
                // 在拦截和计价前确认变化，避免漏掉已转为物品的车，或多计一轮刚变成车的物品。
                _classifier.CheckForChanges(info, now);
                if (!IsExcluded(info, true)) continue;

                try
                {
                    ValuableObject valuable = item.GetComponentInParent<ValuableObject>();
                    if (valuable != null) removedHaul += (int)GameAccess.DollarValueCurrent(valuable);
                }
                catch (Exception ex)
                {
                    // 无法确认该项差价时保留原版结果，其他项目仍然正常核算。
                    ModLog.WarnOnce("cart-item-value", "Could not read cart item value: " + ex.Message);
                    continue;
                }

                items.RemoveAt(i);
                removed++;
            }

            if (removed == 0) return _observed;
            Array.Clear(_observed, 0, items.Count + removed);

            GameAccess.SetItemsInCartCount(cart, Math.Max(0, GameAccess.ItemsInCartCount(cart) - removed));
            int haul = Math.Max(0, GameAccess.HaulCurrent(cart) - removedHaul);
            GameAccess.SetHaulCurrent(cart, haul);
            if (cart.valueScreen != null)
            {
                cart.valueScreen.UpdateValue(haul);
            }

            if (ModLog.DebugEnabled)
                ModLog.Debug("Removed " + removed + " cart-like object(s) from cart contents: " + cart.name);
            return null;
        }
    }
}
