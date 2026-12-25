using System.Collections.Generic;

namespace ShrinkCart.Domain
{
    /// <summary>按实例 ID 记录"在某时刻之前不要再处理"的冷却表（重缩冷却、秒杀重试冷却）。</summary>
    internal sealed class RetryCooldown
    {
        // 物品传入独立观测键。直接使用可复用的游戏 ID 时还要核对对应实例。
        private readonly Dictionary<int, Entry> _until = new Dictionary<int, Entry>();
        private readonly List<int> _expired = new List<int>(8);

        private readonly struct Entry
        {
            internal Entry(float until, object instance)
            {
                Until = until;
                Instance = instance;
            }

            internal readonly float Until;
            internal readonly object Instance;
        }

        internal int Count => _until.Count;

        internal bool IsCooling(int id, float now, object instance = null)
        {
            if (!_until.TryGetValue(id, out Entry entry))
            {
                return false;
            }

            if (now < entry.Until && ReferenceEquals(entry.Instance, instance))
            {
                return true;
            }

            _until.Remove(id);
            return false;
        }

        internal void Start(int id, float now, float durationSeconds, object instance = null)
        {
            _until[id] = new Entry(now + durationSeconds, instance);
        }

        internal void Cancel(int id)
        {
            _until.Remove(id);
        }

        /// <summary>清理已过期的条目，避免长时间运行时表无限增长。</summary>
        internal void Prune(float now)
        {
            if (_until.Count == 0)
            {
                return;
            }

            _expired.Clear();
            foreach (KeyValuePair<int, Entry> pair in _until)
            {
                if (now >= pair.Value.Until)
                {
                    _expired.Add(pair.Key);
                }
            }

            for (int i = 0; i < _expired.Count; i++)
            {
                _until.Remove(_expired[i]);
            }
        }

        internal void Clear()
        {
            _until.Clear();
        }
    }
}
