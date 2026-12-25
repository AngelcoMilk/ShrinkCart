using System;
using System.Collections.Generic;
using ShrinkCart.Core;

namespace ShrinkCart.Game
{
    /// <summary>
    /// 只刷新当前物理根的事实，不调用玩法。一个观察记录至多占一个槽，通常在 Update 消费。
    /// 连续在真实观察前提交变化时，给上批已经被推迟的对象少量提前复核机会。
    /// </summary>
    internal sealed class InvalidationQueue
    {
        internal const int Capacity = 256;
        internal const int EarlyReadLimit = 4;
        private readonly Queue<ObjectInfo> _order = new Queue<ObjectInfo>();

        // 每批新放行的票号少于总额度，留一次给之前已轮到、隔了多帧才再次出现的对象。
        // 否则持续触发的物体会在每次半秒扫描之前耗尽全部额度。
        private readonly long[] _waiting = new long[EarlyReadLimit - 1];
        private long _nextTicket;
        private long _eligibleThrough;
        private long _oldestMissed;
        private long _reservedThrough;
        private int _earlyReads;

        internal int Count => _order.Count;
        internal int Batch { get; private set; }
        internal bool HasWork { get; private set; }

        internal bool TryEnqueue(ObjectInfo info, float now)
        {
            if (info.Status == FactStatus.Failed && now < info.NextProbe)
            {
                return false;
            }

            // 合并重读队列中的槽位，但新通知可能表示同一物品在本批内又改变了身份。
            info.Guard = PendingGuard.Unknown;
            if (info.InRefreshQueue)
            {
                info.Status = FactStatus.Pending;
                DebugCounters.Coalesced++;
                return true;
            }

            if (_order.Count == Capacity)
            {
                // 即使本批没有空位，也不允许带着旧的装备、乘坐或敌人身份执行。
                info.Status = FactStatus.Stale;
                DebugCounters.QueueFull++;
                return false;
            }

            _order.Enqueue(info);
            HasWork = true;
            info.InRefreshQueue = true;
            info.Status = FactStatus.Pending;
            DebugCounters.Invalidations++;
            return true;
        }

        /// <summary>只能由已确认的原版进车或扫描调用。取消的 Add 前置和外部查询不能消费机会。</summary>
        internal void OnDeferredObservation(ObjectClassifier classifier, ObjectInfo info, float now)
        {
            HasWork = true;
            if (info.CheckOnReturn == ReturnCheck.Eligible)
            {
                if (_earlyReads < EarlyReadLimit - 1)
                {
                    info.CheckOnReturn = ReturnCheck.None;
                    _earlyReads++;
                    info.WaitingSince = 0;
                    classifier.Refresh(info, now);
                    return;
                }
                // 不挤占最后一个低频名额。等队列重读后由下一个真实信号决定是否继续缩小。
                info.CheckOnReturn = ReturnCheck.Deferred;
            }
            if (info.WaitingSince == 0)
            {
                info.WaitingSince = ++_nextTicket;
            }
            else if (info.WaitingSince <= _eligibleThrough)
            {
                if (_earlyReads < EarlyReadLimit - 1 ||
                    (_earlyReads < EarlyReadLimit && info.WaitingSince <= _reservedThrough))
                {
                    _earlyReads++;
                    info.WaitingSince = 0;
                    classifier.Refresh(info, now);
                    return;
                }

                // 同批的低频信号也要按等待顺序轮换，避免每次都被扫描列表首项占用。
                if (_oldestMissed == 0 || info.WaitingSince < _oldestMissed) _oldestMissed = info.WaitingSince;
            }

            // 满队后在下一次真实信号补入，调用者无需每帧重试。
            if (!info.InRefreshQueue && _order.Count < Capacity)
            {
                TryEnqueue(info, now);
            }

            long ticket = info.WaitingSince;
            for (int i = 0; i < _waiting.Length; i++)
            {
                long other = _waiting[i];
                if (other == ticket) return;
                if (other != 0 && other < ticket) continue;
                _waiting[i] = ticket;
                if (other == 0) return;
                ticket = other;
            }
        }

        internal void Process(ObjectClassifier classifier, float now)
        {
            Batch++;
            // 真实扫描之间可能隔着很多次 Update。保留轮到的票号，空帧既不取消资格也不累加额度。
            for (int i = 0; i < _waiting.Length && _waiting[i] != 0; i++)
            {
                _eligibleThrough = Math.Max(_eligibleThrough, _waiting[i]);
                _waiting[i] = 0;
            }

            if (_oldestMissed != 0) _reservedThrough = _oldestMissed;
            _oldestMissed = 0;
            _earlyReads = 0;
            HasWork = false;
            int count = _order.Count;
            while (count-- > 0 && _order.Count != 0)
            {
                ObjectInfo info = _order.Dequeue();
                info.InRefreshQueue = false;
                if (info.Status == FactStatus.Pending)
                {
                    // 刷新只读取事实。推迟的玩法还没有收到执行机会，票号留到真实信号核对时清除。
                    classifier.Refresh(info, now);
                }
            }
        }

        internal void Clear()
        {
            // 满队时被拒绝的对象不在 _order 中，批次变更也要使它们的前置判断失效。
            Batch++;
            while (_order.Count > 0)
            {
                ObjectInfo info = _order.Dequeue();
                info.InRefreshQueue = false;
                info.WaitingSince = 0;
                info.Guard = PendingGuard.Unknown;
                if (info.Status == FactStatus.Pending) info.Status = FactStatus.Stale;
            }

            _eligibleThrough = 0;
            _reservedThrough = 0;
            _oldestMissed = 0;
            _earlyReads = 0;
            Array.Clear(_waiting, 0, _waiting.Length);
            HasWork = false;
        }
    }
}
