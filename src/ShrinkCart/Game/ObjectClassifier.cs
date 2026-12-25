using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Domain;
using UnityEngine;

namespace ShrinkCart.Game
{
    internal enum ObjectKind
    {
        /// <summary>不参与任何功能（普通非贵重物等）。</summary>
        Unsupported,

        /// <summary>车类物体：永不缩小，可被车类物品拦截。</summary>
        CartLike,

        /// <summary>玩家死亡头颅：只由死亡头颅功能处理。</summary>
        DeathHead,

        /// <summary>敌人（或敌人刚体）：只由敌人进车秒杀处理。</summary>
        Enemy,

        /// <summary>可能被缩小的物品：是否缩小及倍率取决于当前配置。</summary>
        ShrinkCandidate
    }

    /// <summary>只允许真实车内信号建立记录。查询和失效通知共享只读查找，不创建或接管任何对象。</summary>
    internal sealed class ObjectClassifier
    {
        private const float ProbeInterval = 1f;
        private readonly Dictionary<int, ObjectInfo> _cache = new Dictionary<int, ObjectInfo>();
        private int _nextTrackingId;

        internal event Action<ObjectInfo> Retired;

        internal int Count => _cache.Count;

        internal InvalidationQueue Invalidations { get; } = new InvalidationQueue();
        internal int Revision { get; private set; } = 1;

        // 功能切换只标记过期。原记录仍供离车防抖、恢复重试和座位保护使用。
        internal void AdvanceRevision() => Revision++;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ObjectInfo Get(PhysGrabObject item)
        {
            ObjectInfo info = GetIdentity(item);
            if (info.FactsRevision != Revision && info.Status != FactStatus.Pending)
            {
                ClassifyForUse(info);
            }

            return info;
        }

        // 纯监听只需要身份，不读物品组件，也不建立第二份分类缓存。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ObjectInfo GetIdentity(PhysGrabObject item)
        {
            int id = item.gameObject.GetInstanceID();
            if (_cache.TryGetValue(id, out ObjectInfo info) && info.Matches(item)) return info;
            return Register(item, id, info);
        }

        private ObjectInfo Register(PhysGrabObject item, int id, ObjectInfo previous)
        {
            if (previous != null) Retire(id, previous);
            var info = new ObjectInfo(item, ++_nextTrackingId);
            _cache[id] = info;
            return info;
        }

        private void ClassifyForUse(ObjectInfo info)
        {
            if (info.Status != FactStatus.Unclassified)
            {
                Refresh(info, Time.time);
                return;
            }

            info.FactsRevision = Revision;
            try
            {
                info.Facts = Classify(info.Root);
                info.Status = FactStatus.Current;
                DebugCounters.Classifications++;
            }
            catch (Exception ex)
            {
                MarkRefreshFailed(info, Time.time, ex);
            }
        }

        // API 不走 Get。找不到表示未观察过，找到后仍需核对根引用和物理代际。
        internal bool TryPeek(GameObject target, out ObjectInfo info)
        {
            return _cache.TryGetValue(target.GetInstanceID(), out info) && ReferenceEquals(info.Target, target);
        }

        internal void Forget(GameObject target)
        {
            if (TryPeek(target, out ObjectInfo info))
            {
                Retire(target.GetInstanceID(), info);
            }
        }

        private void Retire(int id, ObjectInfo info)
        {
            _cache.Remove(id);
            info.Retired = true;
            Retired?.Invoke(info);
        }

        // 仅在游戏实际扫描到该对象时兜底。已有贵重物看缓存的组件及体型，非贵重物只查本体。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void CheckForChanges(ObjectInfo info, float now)
        {
            if (info.Status == FactStatus.Pending || info.Status == FactStatus.Stale)
                Invalidations.OnDeferredObservation(this, info, now);
            else if (now >= info.NextProbe)
                ProbeValuable(info, now);
        }

        private void ProbeValuable(ObjectInfo info, float now)
        {
            info.NextProbe = now + ProbeInterval;
            try
            {
                ValuableObject valuable = info.Facts.Valuable;
                bool changed = valuable != null
                    ? valuable.volumeType != info.Facts.Volume
                    : !ReferenceEquals(valuable, null) || info.Root.TryGetComponent<ValuableObject>(out _);
                if (changed || info.Status == FactStatus.Failed)
                {
                    // 新体型可能伴随装备、座位或整个物品角色变化，不能只改倍率。
                    Refresh(info, now);
                }
            }
            catch (Exception ex)
            {
                MarkRefreshFailed(info, now, ex);
            }
        }

        internal void Refresh(ObjectInfo info, float now)
        {
            try
            {
                if (!info.IsLive)
                {
                    info.Status = FactStatus.Stale;
                    return;
                }

                info.FactsRevision = Revision;
                info.Facts = Classify(info.Root);
                info.ShrinkConfigVersion = -1;
                info.Status = FactStatus.Current;
                info.NeedsReconcile = true;
                info.NextProbe = now + ProbeInterval;
                DebugCounters.Classifications++;
            }
            catch (Exception ex)
            {
                MarkRefreshFailed(info, now, ex);
            }
        }

        internal static void MarkRefreshFailed(ObjectInfo info, float now, Exception ex)
        {
            info.Status = FactStatus.Failed;
            info.WaitingSince = 0;
            info.NextProbe = now + ProbeInterval;
            if (!info.ReportedFailure)
            {
                info.ReportedFailure = true;
                ModLog.Warn("Could not classify cart object " + info.TrackingId + ": " + ex.GetType().Name);
            }
        }

        /// <summary>按当前配置判断候选物品是否缩小及倍率（配置版本变化时重算）。</summary>
        internal bool TryGetShrinkFactor(ObjectInfo info, out float factor)
        {
            if (info.Kind != ObjectKind.ShrinkCandidate)
            {
                factor = 1f;
                return false;
            }

            int version = ModConfig.ScalingConfigVersion;
            if (info.ShrinkConfigVersion != version)
            {
                info.CanShrink = ResolveFactor(info, out info.Factor);
                info.ShrinkConfigVersion = version;
            }

            factor = info.Factor;
            return info.CanShrink;
        }

        private static bool ResolveFactor(ObjectInfo info, out float factor)
        {
            if (info.Kind == ObjectKind.ShrinkCandidate &&
                (!info.Facts.IsShopItem || ModConfig.ShrinkShopPlayerItems.Value) &&
                ModConfig.TryGetScaleFactor(info.Category, out factor))
            {
                return true;
            }

            factor = 1f;
            return false;
        }

        internal void Clear()
        {
            foreach (ObjectInfo info in _cache.Values)
            {
                info.Retired = true;
            }

            _cache.Clear();
        }

        private static ObjectFacts Classify(PhysGrabObject item)
        {
            ObjectFacts info = new ObjectFacts { Valuable = item.GetComponent<ValuableObject>() };
            if (info.Valuable != null)
            {
                info.Volume = info.Valuable.volumeType;
            }

            ReadOnlySpan<char> cleanName = ObjectNames.Clean(item.name);
            if (CartLikeDetector.Compute(item, cleanName))
            {
                info.Kind = ObjectKind.CartLike;
                return info;
            }

            PlayerDeathHead head = FindDeathHead(item);
            if (head != null)
            {
                info.Kind = ObjectKind.DeathHead;
                info.Head = head;
                return info;
            }

            Enemy enemy = FindEnemy(item);
            if (enemy != null)
            {
                info.Kind = ObjectKind.Enemy;
                info.Enemy = enemy;
                return info;
            }

            info.Equippable = item.GetComponent<ItemEquippable>();
            info.Mounting = item.GetComponent<SemiMounting>();
            if (TryResolveCategory(item, cleanName, info.Valuable, out ShrinkCategory category))
            {
                info.Kind = ObjectKind.ShrinkCandidate;
                info.Category = category;
                if (category == ShrinkCategory.ValuableBox && ModLog.DebugEnabled)
                {
                    ModLog.Debug("Resolved token/cosmetic box category for " + item.name + " kind=" + SpecialBoxDetector.Describe(item));
                }

                return info;
            }

            if (IsShopItem(item, info.Equippable))
            {
                info.Kind = ObjectKind.ShrinkCandidate;
                info.Category = ShrinkCategory.Fallback;
                info.IsShopItem = true;
            }

            return info;
        }

        private static bool TryResolveCategory(PhysGrabObject item, ReadOnlySpan<char> cleanName, ValuableObject valuable, out ShrinkCategory category)
        {
            category = ShrinkCategory.Fallback;
            if (item.GetComponent<SurplusValuable>() != null)
            {
                category = ShrinkCategory.Surplus;
                return true;
            }

            if (SpecialBoxDetector.IsSpecialBox(item))
            {
                category = ShrinkCategory.ValuableBox;
                return true;
            }

            if (ObjectNames.TryParseEnemyOrb(cleanName, out category))
            {
                return true;
            }

            if (valuable == null)
            {
                return false;
            }

            category = FromVolumeType(valuable.volumeType);
            return true;
        }

        private static bool IsShopItem(PhysGrabObject item, ItemEquippable equippable)
        {
            return item.GetComponent<ItemAttributes>() != null ||
                   equippable != null ||
                   GameAccess.IsGun(item) ||
                   item.GetComponent<ItemBattery>() != null;
        }

        private static ShrinkCategory FromVolumeType(ValuableVolume.Type volumeType)
        {
            switch (volumeType)
            {
                case ValuableVolume.Type.Tiny:
                    return ShrinkCategory.Tiny;
                case ValuableVolume.Type.Small:
                    return ShrinkCategory.Small;
                case ValuableVolume.Type.Medium:
                    return ShrinkCategory.Medium;
                case ValuableVolume.Type.Big:
                    return ShrinkCategory.Big;
                case ValuableVolume.Type.Wide:
                    return ShrinkCategory.Wide;
                case ValuableVolume.Type.Tall:
                    return ShrinkCategory.Tall;
                case ValuableVolume.Type.VeryTall:
                    return ShrinkCategory.VeryTall;
                default:
                    return ShrinkCategory.Fallback;
            }
        }

        internal static PlayerDeathHead FindDeathHead(PhysGrabObject item)
        {
            PlayerDeathHead head = item.GetComponent<PlayerDeathHead>();
            if (head != null)
            {
                return head;
            }

            head = item.GetComponentInParent<PlayerDeathHead>();
            return head != null ? head : item.GetComponentInChildren<PlayerDeathHead>(true);
        }

        private static Enemy FindEnemy(PhysGrabObject item)
        {
            EnemyRigidbody enemyRigidbody = item.GetComponentInParent<EnemyRigidbody>();
            if (enemyRigidbody != null && enemyRigidbody.enemy != null)
            {
                return enemyRigidbody.enemy;
            }

            return item.GetComponentInParent<Enemy>();
        }
    }
}
