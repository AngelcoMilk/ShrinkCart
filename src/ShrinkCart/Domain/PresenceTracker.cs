using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ShrinkCart.Domain
{
    /// <summary>
    /// 跟踪对象是否仍在车内。缩放功能和按需启用的在场通知分别使用独立实例，共用判定规则。
    /// <list type="bullet">
    /// <item>某辆车完成一次真实扫描但没看到对象 → 从此刻开始计离车时间（AbsentSince）。</item>
    /// <item>任何在场信号（trigger 进车、扫描看到）都会清除离车计时，并把对象归到对应的车。</item>
    /// <item>车被销毁 → 该车上的对象开始计时。</item>
    /// <item>车没有扫描（原版在附近没有玩家时不扫描）→ 对象保持冻结，不会被误恢复。</item>
    /// </list>
    /// 离车时间达到防抖阈值的对象由 <see cref="CollectDue"/> 返回，调用方决定执行恢复或通知。
    /// 调用方每帧用 <see cref="HasDue"/>（O(1)）判断是否需要收集，使恢复在到期时刻准时发生（与 0.2.x 的手感一致），
    /// 而不是等到下一次维护间隔。
    /// </summary>
    internal sealed class PresenceTracker
    {
        // 缩放路径可随物理身份保留条目引用。只有建立该条目的跟踪器在条目存活时才能使用它。
        internal sealed class Entry
        {
            internal PresenceTracker Owner;
            internal CartEntries Cart;
            internal int Slot;
            internal float AbsentSince = float.NaN;
            internal int SeenInScan;
        }

        // 恢复或缩放回调中可能嵌套扫描。每辆车独立标记，空车复用记录到车辆移除。
        internal sealed class CartEntries : List<Entry>
        {
            internal CartEntries(int id) => Id = id;
            internal readonly int Id;
            internal int ActiveScan;
            internal int ScanDepth;
        }

        private readonly Dictionary<int, Entry> _entries = new Dictionary<int, Entry>();
        // 每辆车结束扫描时只遍历自己的条目，物体换车或移除时用末项填空。
        private readonly Dictionary<int, CartEntries> _byCart = new Dictionary<int, CartEntries>();
        private int _scanCounter;

        // 所有处于离车计时中的对象里最早的开始时间。只会偏早（对象又被看到或被移除后未重算），不会偏晚。
        private float _earliestAbsentSince = float.NaN;

        internal int Count => _entries.Count;

        internal bool Contains(int id)
        {
            return _entries.ContainsKey(id);
        }

        internal bool IsAbsent(int id)
        {
            return _entries.TryGetValue(id, out Entry entry) && !float.IsNaN(entry.AbsentSince);
        }

        /// <summary>开始跟踪一个刚在 <paramref name="cartId"/> 中缩小的对象。</summary>
        internal Entry Track(int id, int cartId, float now = 0f)
        {
            if (_entries.TryGetValue(id, out Entry entry))
            {
                Detach(entry);
            }
            else
            {
                entry = new Entry { Owner = this };
                _entries.Add(id, entry);
            }

            Attach(entry, cartId);
            entry.AbsentSince = float.NaN;
            entry.SeenInScan = entry.Cart.ActiveScan;
            return entry;
        }

        /// <summary>在场信号。对象未被跟踪时返回 false。</summary>
        internal bool TryMarkSeen(int id, int cartId, float now)
        {
            return _entries.TryGetValue(id, out Entry entry) && TryMarkSeen(entry, cartId);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryMarkSeen(Entry entry, int cartId)
        {
            if (entry == null || entry.Owner != this) return false;
            if (entry.Cart.Id != cartId)
            {
                Detach(entry);
                Attach(entry, cartId);
            }

            entry.AbsentSince = float.NaN;
            entry.SeenInScan = entry.Cart.ActiveScan;
            return true;
        }

        /// <summary>某辆车开始处理一次真实扫描结果，随后逐件确认仍在车内。</summary>
        internal void BeginScan(int cartId)
        {
            // 同车嵌套的扫描共用一轮记录。即使最初是空车，内层也不能把刚入车的物品判为离车。
            CartEntries entries = GetCart(cartId);
            if (entries.ScanDepth++ != 0) return;
            _scanCounter++;
            if (_scanCounter == 0)
            {
                _scanCounter = 1;
            }

            entries.ActiveScan = _scanCounter;
        }

        /// <summary>扫描结束：归属于该车、但本轮没被看到的对象开始计离车时间。</summary>
        internal void EndScan(int cartId, float now)
        {
            if (!_byCart.TryGetValue(cartId, out CartEntries entries) ||
                entries.ScanDepth == 0 || --entries.ScanDepth != 0) return;
            int serial = entries.ActiveScan;
            entries.ActiveScan = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                Entry entry = entries[i];
                if (entry.SeenInScan != serial && float.IsNaN(entry.AbsentSince))
                {
                    MarkAbsent(entry, now);
                }
            }
        }

        internal void OnCartRemoved(int cartId, float now)
        {
            if (!_byCart.TryGetValue(cartId, out CartEntries entries))
            {
                return;
            }

            entries.ActiveScan = 0;
            entries.ScanDepth = 0;
            if (entries.Count == 0) _byCart.Remove(cartId);
            foreach (Entry entry in entries)
            {
                if (float.IsNaN(entry.AbsentSince))
                {
                    MarkAbsent(entry, now);
                }
            }
        }

        /// <summary>
        /// 是否可能有对象的离车时间已达 <paramref name="debounceSeconds"/>。O(1)，供每帧调用；
        /// 返回 true 时再调用 <see cref="CollectDue"/>（偶尔会是已失效的 true，收集结果为空，无副作用）。
        /// </summary>
        internal bool HasDue(float now, float debounceSeconds)
        {
            return !float.IsNaN(_earliestAbsentSince) && now - _earliestAbsentSince >= debounceSeconds;
        }

        /// <summary>收集离车时间已达 <paramref name="debounceSeconds"/> 的对象 ID（结果写入 <paramref name="result"/>），并重算最早离车时间。</summary>
        internal void CollectDue(float now, float debounceSeconds, List<int> result)
        {
            result.Clear();
            float earliest = float.NaN;
            foreach (KeyValuePair<int, Entry> pair in _entries)
            {
                float absentSince = pair.Value.AbsentSince;
                if (float.IsNaN(absentSince))
                {
                    continue;
                }

                if (now - absentSince >= debounceSeconds)
                {
                    result.Add(pair.Key);
                }

                // 到期对象也计入：调用方移除它们之后，下一次收集会把这个值重算为剩余对象的最早时间。
                if (float.IsNaN(earliest) || absentSince < earliest)
                {
                    earliest = absentSince;
                }
            }

            _earliestAbsentSince = earliest;
        }

        internal void CopyIds(List<int> result)
        {
            result.Clear();
            foreach (int id in _entries.Keys)
            {
                result.Add(id);
            }
        }

        internal void Remove(int id)
        {
            if (_entries.TryGetValue(id, out Entry entry))
            {
                entry.Owner = null;
                Detach(entry);
                _entries.Remove(id);
            }
        }

        internal void Clear()
        {
            foreach (Entry entry in _entries.Values)
            {
                entry.Owner = null;
                entry.Cart = null;
            }
            _entries.Clear();
            _byCart.Clear();
            _earliestAbsentSince = float.NaN;
        }

        private CartEntries GetCart(int cartId)
        {
            if (!_byCart.TryGetValue(cartId, out CartEntries entries))
            {
                entries = new CartEntries(cartId);
                _byCart.Add(cartId, entries);
            }

            return entries;
        }

        private void Attach(Entry entry, int cartId)
        {
            CartEntries entries = GetCart(cartId);
            entry.Cart = entries;
            entry.Slot = entries.Count;
            entries.Add(entry);
        }

        private void Detach(Entry entry)
        {
            CartEntries entries = entry.Cart;
            entry.Cart = null;
            int last = entries.Count - 1;
            Entry moved = entries[last];
            entries[entry.Slot] = moved;
            moved.Slot = entry.Slot;
            entries.RemoveAt(last);
            if (last == 0 && entries.ScanDepth == 0)
            {
                _byCart.Remove(entries.Id);
            }
        }

        private void MarkAbsent(Entry entry, float now)
        {
            entry.AbsentSince = now;
            if (float.IsNaN(_earliestAbsentSince) || now < _earliestAbsentSince)
            {
                _earliestAbsentSince = now;
            }
        }
    }
}
