using System;
using System.Threading;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Features;
using ShrinkCart.Game;
using ShrinkCart.Scaling;
using UnityEngine;

namespace ShrinkCart.Bootstrap
{
    /// <summary>
    /// 组合根：创建并持有全部服务与功能实例。Harmony patch 只通过 <see cref="Current"/> 访问这里暴露的入口；
    /// 初始化失败时 Current 为 null，所有 patch 直接放行原版逻辑。
    /// </summary>
    internal sealed class ShrinkCartRuntime
    {
        private const float CartPruneIntervalSeconds = 1.0f;

        private float _nextCartPrune;
        private int _routeRevision;
        private bool _shutdown;

        internal ShrinkCartRuntime(FeatureAvailability availability)
        {
            MainThreadId = Thread.CurrentThread.ManagedThreadId;
            Availability = availability;
            Authority = new Authority();
            Carts = new CartRegistry();
            Classifier = new ObjectClassifier();
            Ownership = new ScaleOwnership();
            Scaling = new ScalerCoreGateway(Ownership, Authority, ItemShrinkFeature.HoldMountingWhileRestoring);

            Transport = new CargoTransport(Carts, Authority, availability);
            Items = new ItemShrinkFeature(Carts, Classifier, Scaling, Transport);
            Nesting = new CartNestingGuardFeature(Classifier, Authority);
            Enemies = new EnemyCrushFeature(Authority);
            DeadHeads = new DeadHeadShrinkFeature(Carts, Classifier, Scaling);
            Players = new PlayerScalingFeature(Carts, Scaling);

            Lifecycle = new ModLifecycle(Authority, availability, ModConfig.ModEnabledValue, OnAuthorityGained, OnLevelReset);
            Lifecycle.Register(Items);
            Lifecycle.Register(Nesting);
            Lifecycle.Register(Enemies);
            Lifecycle.Register(DeadHeads);
            Lifecycle.Register(Players);

            Router = new CartObservationRouter(Lifecycle, Carts, Classifier, Items, Nesting, Enemies, DeadHeads);
            Classifier.Retired += OnObjectRetired;
            Scaling.WatchRespawns(Classifier.Forget);
            AcceptingRequests = true;
        }

        internal static ShrinkCartRuntime Current { get; set; }

        internal int MainThreadId { get; }
        internal bool AcceptingRequests { get; private set; }
        internal InvalidationQueue Invalidations => Classifier.Invalidations;
        internal FeatureAvailability Availability { get; }
        internal Authority Authority { get; }
        internal ModLifecycle Lifecycle { get; }
        internal CartRegistry Carts { get; }
        internal ObjectClassifier Classifier { get; }
        internal ScaleOwnership Ownership { get; }
        internal ScalerCoreGateway Scaling { get; }
        internal CartObservationRouter Router { get; }
        internal ItemShrinkFeature Items { get; }
        internal CargoTransport Transport { get; }
        internal CartNestingGuardFeature Nesting { get; }
        internal EnemyCrushFeature Enemies { get; }
        internal DeadHeadShrinkFeature DeadHeads { get; }
        internal PlayerScalingFeature Players { get; }

        // 原生组件启动与公开通知共用这个入口。已知记录也要核对物理代际。
        internal InvalidateResult RequestRefresh(PhysGrabObject root, ObjectInfo info = null)
        {
            if (!AcceptingRequests || !Availability.IsAvailable(FeatureId.CartObservation) || !ModConfig.ModEnabledValue())
                return InvalidateResult.Unavailable;
            if (!Lifecycle.IsHost || !Authority.CheckNow()) return InvalidateResult.NotHost;
            if (root == null) return InvalidateResult.InvalidRoot;
            if (info == null && !Classifier.TryPeek(root.gameObject, out info)) return InvalidateResult.Ignored;
            if (!ReferenceEquals(root, info.Root) || !info.IsLive) return InvalidateResult.InvalidRoot;
            if (!Router.HasGameplay || info.Status == FactStatus.Unclassified) return InvalidateResult.Ignored;
            return Invalidations.TryEnqueue(info, Time.time) ? InvalidateResult.Accepted : InvalidateResult.RetryLater;
        }

        // 注册跟随插件实例，不依赖当前关卡、主机权限或玩法开关。
        internal bool TrySubscribePresence(Action<PhysGrabObject, bool> handler)
        {
            if (_shutdown || !Availability.IsAvailable(FeatureId.CartObservation)) return false;
            CartPresenceObserver observer = Router.Presence;
            if (observer == null)
            {
                observer = new CartPresenceObserver(Lifecycle);
                observer.Subscribe(handler);
                Carts.CartRemoved += observer.OnCartRemoved;
                Router.Presence = observer;
            }
            else
            {
                observer.Subscribe(handler);
            }

            return true;
        }

        internal void UnsubscribePresence(Action<PhysGrabObject, bool> handler)
        {
            CartPresenceObserver observer = Router.Presence;
            if (observer == null) return;
            observer.Unsubscribe(handler);
            if (!observer.HasListeners) StopObserving();
        }

        private void StopObserving()
        {
            CartPresenceObserver observer = Router.Presence;
            if (observer == null) return;
            Router.Presence = null;
            Carts.CartRemoved -= observer.OnCartRemoved;
            observer.Stop();
        }

        internal void Update(float now, float unscaledNow)
        {
            bool wasHost = Lifecycle.HasHostState;
            Lifecycle.Update(now, unscaledNow);
            if (Authority.Suspended) return;
            if (_routeRevision != Lifecycle.ActivityRevision)
            {
                Router.SyncRules(Ownership);
                _routeRevision = Lifecycle.ActivityRevision;
            }
            if (Lifecycle.IsHost)
            {
                Scaling.RetryPending(now);
                if (Invalidations.HasWork)
                {
                    if (Router.HasGameplay && Availability.IsAvailable(FeatureId.CartObservation) &&
                        Authority.CheckNow())
                    {
                        Invalidations.Process(Classifier, now);
                    }
                    else
                    {
                        Invalidations.Clear();
                    }
                }
            }
            else if (wasHost)
            {
                // 客户端既不重试也不沿用前一段主机任期的缓存。
                Invalidations.Clear();
                Scaling.Reset(false);
                Classifier.Clear();
            }

            if (now >= _nextCartPrune)
            {
                _nextCartPrune = now + CartPruneIntervalSeconds;
                try
                {
                    Carts.Prune(now);
                }
                catch (Exception ex)
                {
                    Lifecycle.ReportFailure(FeatureId.CartObservation, "cart prune", ex);
                }
            }

            DebugCounters.MaybeReport(now);
            Router.Presence?.Dispatch(now);
        }

        internal void OnLevelChanging(float now)
        {
            if (!AcceptingRequests) return;
            AcceptingRequests = false;
            Invalidations.Clear();
            try
            {
                Authority.RecheckForCleanup();
                Lifecycle.OnLevelChanging(now);
            }
            finally
            {
                Router.Presence?.Reset();
                AcceptingRequests = !_shutdown;
            }
        }

        internal void Shutdown(float now)
        {
            AcceptingRequests = false;
            _shutdown = true;
            StopObserving();
            Invalidations.Clear();
            try
            {
                Authority.RecheckForCleanup();
                Lifecycle.Shutdown(now);
                Scaling.Reset(Lifecycle.IsHost);
            }
            finally
            {
                Scaling.StopWatching();
                Classifier.Retired -= OnObjectRetired;
                Classifier.Clear();
                Carts.Clear();
            }
        }

        /// <summary>Patch 捕获到异常时调用：只停用对应功能，异常不向游戏传播。</summary>
        internal void ReportFailure(FeatureId feature, string context, Exception ex)
        {
            Lifecycle.ReportFailure(feature, context, ex);
        }

        private void OnAuthorityGained()
        {
            Carts.RegisterExisting();
        }

        private void OnLevelReset(float now)
        {
            Scaling.Reset(Lifecycle.IsHost);
            Carts.Clear();
            Classifier.Clear();
            DebugCounters.Reset();
        }

        private void OnObjectRetired(ObjectInfo info)
        {
            Router.Presence?.Forget(info);
            Items.Retire(info);
            DeadHeads.Retire(info);
            // 恢复待处理的记录可能已不在功能自己的跟踪表内。
            if (info.Target != null)
            {
                ScaleOwnership.OwnedScale owned = Ownership.Find(info.Target);
                if (owned != null && ReferenceEquals(owned.Subject, info))
                {
                    Scaling.Forget(owned);
                }
            }
        }
    }
}
