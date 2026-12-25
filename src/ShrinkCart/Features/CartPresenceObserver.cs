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
    /// 原版进车信号只更新在场记录。等本轮缩放、恢复和扫描结束后再通知订阅者，
    /// 避免第三方回调在原版遍历 itemsInCart 或 ScalerCore 派发期间修改对象。
    /// </summary>
    internal sealed class CartPresenceObserver
    {
        private readonly ModLifecycle _lifecycle;
        private readonly Dictionary<int, ObjectInfo> _tracked = new Dictionary<int, ObjectInfo>();
        private readonly List<int> _due = new List<int>();
        private readonly Queue<(ObjectInfo Info, bool InCart)> _pending = new Queue<(ObjectInfo, bool)>();
        private int _generation;
        private bool _dispatching;
        // 消息尚未发完时若权限暂时不可读，保留原接收人快照和下一位接收人。
        private Delegate[] _recipients;
        private int _nextRecipient;

        internal CartPresenceObserver(ModLifecycle lifecycle)
        {
            _lifecycle = lifecycle;
        }

        internal PresenceTracker Tracker { get; } = new PresenceTracker();
        private Delegate[] _listeners = Array.Empty<Delegate>();
        internal bool HasListeners => _listeners.Length != 0;
        internal bool Enabled => _lifecycle.IsHost && _lifecycle.IsAvailable(FeatureId.CartObservation) &&
                                 ModConfig.ModEnabledValue();

        // 写时复制。派发时每条消息取一次快照，回调内的修改从下一条生效。
        internal void Subscribe(Action<PhysGrabObject, bool> handler)
        {
            var next = new List<Delegate>(_listeners);
            foreach (Delegate listener in handler.GetInvocationList())
            {
                if (!next.Contains(listener)) next.Add(listener);
            }

            _listeners = next.ToArray();
        }

        internal void Unsubscribe(Action<PhysGrabObject, bool> handler)
        {
            var next = new List<Delegate>(_listeners);
            foreach (Delegate listener in handler.GetInvocationList()) next.Remove(listener);
            _listeners = next.ToArray();
        }

        internal void Stop()
        {
            _listeners = Array.Empty<Delegate>();
            Reset();
        }

        // 观察器是可选旁路。它的记录损坏不能让主调用链停用车内观察及依赖它的玩家功能。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void MarkSeen(ObjectInfo info, int cartId)
        {
            // 同一辆车持续触发且不在扫描或离车计时中，记录已经是最新的。
            PresenceTracker.Entry entry = info.NotificationPresence;
            if (entry?.Owner == Tracker && entry.Cart != null && entry.Cart.Id == cartId &&
                entry.Cart.ScanDepth == 0 && float.IsNaN(entry.AbsentSince)) return;
            Record(info, cartId);
        }

        private void Record(ObjectInfo info, int cartId)
        {
            try
            {
                int id = info.TrackingId;
                if (!HasListeners || !Enabled || Tracker.TryMarkSeen(info.NotificationPresence, cartId)) return;
                info.NotificationPresence = Tracker.Track(id, cartId);
                _tracked.Add(id, info);
                _pending.Enqueue((info, true));
            }
            catch (Exception ex)
            {
                OnFailure(ex);
            }
        }

        internal void BeginScan(int cartId)
        {
            try { Tracker.BeginScan(cartId); }
            catch (Exception ex) { OnFailure(ex); }
        }

        internal void EndScan(int cartId, float now)
        {
            try { Tracker.EndScan(cartId, now); }
            catch (Exception ex) { OnFailure(ex); }
        }

        internal void OnCartRemoved(int cartId, float now)
        {
            try { Tracker.OnCartRemoved(cartId, now); }
            catch (Exception ex) { OnFailure(ex); }
        }

        internal void Forget(ObjectInfo info)
        {
            try
            {
                Tracker.Remove(info.TrackingId);
                info.NotificationPresence = null;
                _tracked.Remove(info.TrackingId);
            }
            catch (Exception ex)
            {
                OnFailure(ex);
            }
        }

        private void OnFailure(Exception error)
        {
            Reset();
            try
            {
                ModLog.WarnOnce("presence.reset", "Reset optional cart presence tracking after " + error.GetType().Name);
            }
            catch (Exception)
            {
                // 第三方日志监听器抛错也不能影响原生玩法。
            }
        }

        internal void Reset()
        {
            _generation++;
            _recipients = null;
            _nextRecipient = 0;
            foreach (ObjectInfo info in _tracked.Values) info.NotificationPresence = null;
            Tracker.Clear();
            _tracked.Clear();
            _pending.Clear();
        }

        private bool CanDispatch()
        {
            if (Enabled)
            {
                // 轮询间隔内一次临时读取失败只暂停通知，不制造第二次进车。
                if (!_lifecycle.TryCheckHost(out bool host)) return false;
                if (host) return true;
            }

            Reset();
            return false;
        }

        internal void Dispatch(float now)
        {
            if (_dispatching || (_tracked.Count == 0 && _pending.Count == 0))
            {
                return;
            }

            _dispatching = true;
            try
            {
                if (!CanDispatch()) return;

                float debounce = ModConfig.SafeCartLeaveDebounceSeconds();
                if (Tracker.HasDue(now, debounce))
                {
                    Tracker.CollectDue(now, debounce, _due);
                    foreach (int id in _due)
                    {
                        ObjectInfo info = _tracked[id];
                        info.NotificationPresence = null;
                        Tracker.Remove(id);
                        _tracked.Remove(id);
                        _pending.Enqueue((info, false));
                    }
                }

                // 回调中产生的新进车信号留给下次 Update。换关、卸载或最后一个订阅者退出会取消本批。
                int generation = _generation;
                int count = _pending.Count;
                while (count-- > 0 && generation == _generation)
                {
                    var change = _pending.Peek();
                    _recipients ??= _listeners;
                    while (_nextRecipient < _recipients.Length)
                    {
                        if (!change.Info.IsLive)
                        {
                            Forget(change.Info);
                            break;
                        }

                        if (!CanDispatch()) return;

                        Delegate listener = _recipients[_nextRecipient++];
                        try
                        {
                            ((Action<PhysGrabObject, bool>)listener)(change.Info.Root, change.InCart);
                        }
                        catch (Exception ex)
                        {
                            WarnListenerOnce(listener, ex);
                        }

                        if (generation != _generation) return;
                    }

                    if (generation != _generation) return;
                    _pending.Dequeue();
                    _recipients = null;
                    _nextRecipient = 0;
                }
            }
            catch (Exception ex)
            {
                OnFailure(ex);
            }
            finally
            {
                _dispatching = false;
            }
        }

        private static void WarnListenerOnce(Delegate listener, Exception error)
        {
            try
            {
                string source = listener.Method.DeclaringType + "." + listener.Method.Name;
                ModLog.WarnOnce("presence:" + source, "Cart presence listener failed in " + source + ": " + error.GetType().Name);
            }
            catch (Exception)
            {
                // 即使第三方的日志监听器也抛错，仍要继续通知其他订阅者。
            }
        }
    }
}
