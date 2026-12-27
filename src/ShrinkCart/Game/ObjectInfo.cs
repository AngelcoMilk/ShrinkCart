using System.Runtime.CompilerServices;
using ShrinkCart.Domain;
using UnityEngine;

namespace ShrinkCart.Game
{
    internal enum FactStatus
    {
        Unclassified,
        Current,
        Pending,
        Stale,
        Failed
    }

    // 只在离车恢复失败时使用。每次离车最多借用一次复核机会或等待一轮扫描。
    internal enum ReturnCheck : byte { None, Eligible, Deferred }

    // 只有已完成 Add 的放行才可复用。前置检查借用后，必须再次等到后置确认。
    internal enum PendingGuard : byte { Unknown, Checked, Confirmed, Reused, Excluded }

    // 只在整次分类成功后替换，避免一次组件异常留下半新半旧的状态。
    internal struct ObjectFacts
    {
        internal ObjectKind Kind;
        internal Enemy Enemy;
        internal PlayerDeathHead Head;
        internal ItemEquippable Equippable;
        internal SemiMounting Mounting;
        internal ValuableObject Valuable;
        internal ValuableVolume.Type Volume;
        internal ShrinkCategory Category;
        internal bool IsShopItem;
    }

    /// <summary>
    /// 一次物理根观测的身份。Unity ID 只做缓存索引，离车计时和冷却使用本次观测的独立键。
    /// 延迟工作持有此记录本身，换关、组件替换或重生会使整条记录失效。
    /// </summary>
    internal sealed class ObjectInfo
    {
        internal ObjectInfo(PhysGrabObject root, int trackingId)
        {
            Root = root;
            Target = root.gameObject;
            Body = root.rb;
            TrackingId = trackingId;
        }

        internal readonly PhysGrabObject Root;
        internal readonly GameObject Target;
        internal readonly Rigidbody Body;
        internal readonly int TrackingId;
        // 只更新缩放功能的离车计时，与订阅、控制器归属及写入权限无关。
        internal PresenceTracker.Entry ScalePresence;
        // 只由本次物理步内真实的车内触发置位。扫描和缩放防抖不能证明物体仍与车接触。
        internal int TriggerCartId;
        // 按需观察独立跟踪。重用前由观察器验证条目仍归自己。
        internal PresenceTracker.Entry NotificationPresence;
        internal ObjectFacts Facts;
        internal bool Retired;
        internal int FactsRevision;
        internal FactStatus Status;
        // 提前复核只消耗本次变化，队列槽一直保留到 Update，后续通知复用该槽。
        internal bool InRefreshQueue;
        // 只供防套车使用。组件变化尚未整体重读时，不用这一结果授权缩放或伤害。
        internal PendingGuard Guard;
        internal int GuardBatch;
        internal ReturnCheck CheckOnReturn;
        internal long WaitingSince;
        internal bool ReportedFailure;
        internal bool NeedsReconcile;
        internal float NextProbe;
        internal int ShrinkConfigVersion = -1;
        internal bool CanShrink;
        internal float Factor = 1f;

        internal ObjectKind Kind => Facts.Kind;
        internal ShrinkCategory Category => Facts.Category;
        internal ItemEquippable Equippable => Facts.Equippable;
        internal SemiMounting Mounting => Facts.Mounting;
        internal PlayerDeathHead Head => Facts.Head;
        internal Enemy Enemy => Facts.Enemy;

        // 调用方已经检查过 root 的 Unity 假空。热路径只做托管引用比较。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Matches(PhysGrabObject root)
        {
            return !Retired && ReferenceEquals(Root, root) && ReferenceEquals(Body, root.rb);
        }

        internal bool IsLive => Root != null && Target != null && Matches(Root) &&
                                (ReferenceEquals(Body, null) || Body != null);
    }
}
