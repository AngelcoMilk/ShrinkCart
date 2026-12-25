using ShrinkCart.Game;
using ShrinkCart.Scaling;

namespace ShrinkCart
{
    /// <summary>已接收的请求可能合并。返回值不表示已缩放或已进车。</summary>
    public enum InvalidateResult
    {
        Unavailable = 0,
        Accepted = 1,
        Ignored = 2,
        RetryLater = 3,
        InvalidRoot = 4,
        NotHost = 5,
        WrongThread = 6
    }

    public enum ShrinkCartStatus
    {
        Unavailable = 0,
        Ok = 1,
        WrongThread = 2,
        InvalidRoot = 3,
        NotObserved = 4,
        Stale = 5,
        ReadFailed = 6
    }

    /// <summary>分类的有效性与能否取得快照、是否仍有缩放会话相互独立。</summary>
    public enum ShrinkCartClassificationStatus
    {
        Unknown = 0,
        Current = 1,
        Pending = 2,
        Stale = 3,
        Failed = 4,
        Unclassified = 5
    }

    public enum ShrinkCartKind
    {
        Unknown = 0,
        Unsupported = 1,
        Item = 2,
        CartLike = 3,
        DeathHead = 4,
        Enemy = 5
    }

    public enum ShrinkCartPhase
    {
        Unknown = 0,
        Observed = 1,
        ActiveOwned = 2,
        ExternalOwned = 3,
        RecoveryPending = 4
    }

    /// <summary>本机不可变快照。没有 Unity 引用、控制器或可写选项，也不表示物品目前在车内。</summary>
    public readonly struct ShrinkCartState
    {
        private readonly float _activeFactor;

        internal ShrinkCartState(ShrinkCartStatus status) : this()
        {
            Status = status;
        }

        internal ShrinkCartState(ObjectInfo info, int revision, ScaleReading reading, bool host)
        {
            Status = ShrinkCartStatus.Ok;
            ClassificationStatus = ClassificationOf(info, revision);
            Kind = ClassificationStatus == ShrinkCartClassificationStatus.Current
                ? KindOf(info.Kind) : ShrinkCartKind.Unknown;
            Phase = reading.RecoveryPending ? ShrinkCartPhase.RecoveryPending :
                reading.Ours ? ShrinkCartPhase.ActiveOwned :
                reading.IsScaled ? ShrinkCartPhase.ExternalOwned : ShrinkCartPhase.Observed;
            IsAuthoritative = host;
            HasController = reading.HasController;
            _activeFactor = reading.Factor;
        }

        public ShrinkCartStatus Status { get; }
        public ShrinkCartClassificationStatus ClassificationStatus { get; }
        public ShrinkCartKind Kind { get; }
        public ShrinkCartPhase Phase { get; }
        public bool IsAuthoritative { get; }
        public bool HasController { get; }

        /// <summary>活动会话倍率，非动画中间尺寸。无活动会话或快照不可用时为 1。</summary>
        public float ActiveFactor => _activeFactor > 0f && !float.IsInfinity(_activeFactor) ? _activeFactor : 1f;

        private static ShrinkCartClassificationStatus ClassificationOf(ObjectInfo info, int revision)
        {
            switch (info.Status)
            {
                case FactStatus.Unclassified: return ShrinkCartClassificationStatus.Unclassified;
                case FactStatus.Pending: return ShrinkCartClassificationStatus.Pending;
                case FactStatus.Failed: return ShrinkCartClassificationStatus.Failed;
                case FactStatus.Current when info.FactsRevision == revision: return ShrinkCartClassificationStatus.Current;
                default: return ShrinkCartClassificationStatus.Stale;
            }
        }

        private static ShrinkCartKind KindOf(ObjectKind kind)
        {
            switch (kind)
            {
                case ObjectKind.ShrinkCandidate: return ShrinkCartKind.Item;
                case ObjectKind.CartLike: return ShrinkCartKind.CartLike;
                case ObjectKind.DeathHead: return ShrinkCartKind.DeathHead;
                case ObjectKind.Enemy: return ShrinkCartKind.Enemy;
                default: return ShrinkCartKind.Unsupported;
            }
        }
    }
}
