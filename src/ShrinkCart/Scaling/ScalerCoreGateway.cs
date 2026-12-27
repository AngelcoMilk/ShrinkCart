using System;
using System.Collections.Generic;
using ScalerCore;
using ShrinkCart.Config;
using ShrinkCart.Core;
using ShrinkCart.Domain;
using ShrinkCart.Game;
using UnityEngine;
using OwnedScale = ShrinkCart.Scaling.ScaleOwnership.OwnedScale;

namespace ShrinkCart.Scaling
{
    internal enum RestoreResult
    {
        Restored,
        NotOwned,
        Failed
    }

    internal readonly struct ScaleReading
    {
        internal ScaleReading(ScaleController controller, OwnedScale owned)
        {
            HasController = controller != null;
            IsScaled = HasController && controller.IsScaled;
            Factor = IsScaled ? controller.CurrentOptions.Factor : 1f;
            Ours = IsScaled && owned != null && owned.Matches(controller);
            RecoveryPending = Ours && owned.RecoveryPending;
        }

        internal readonly bool HasController;
        internal readonly bool IsScaled;
        internal readonly float Factor;
        internal readonly bool Ours;
        internal readonly bool RecoveryPending;
    }

    /// <summary>唯一的 ScaleManager 入口。只处理本机确认的会话，所有操作都尊重外部锁。</summary>
    internal sealed class ScalerCoreGateway
    {
        private const float InitialRetrySeconds = 0.25f;
        private const float MaximumRetrySeconds = 2f;
        private const float ReturnScanGraceSeconds = 0.55f;
        private readonly ScaleOwnership _ownership;
        private readonly Authority _authority;
        private readonly Action<OwnedScale, float> _protectMount;
        private readonly List<OwnedScale> _pending = new List<OwnedScale>();
        private float _nextRetry = float.PositiveInfinity;
        private OwnedScale _exiting;
        private PlayerDeathHead _exitingHead;
        private Action<GameObject> _retire;

        internal ScalerCoreGateway(ScaleOwnership ownership, Authority authority, Action<OwnedScale, float> protectMount)
        {
            _ownership = ownership;
            _authority = authority;
            _protectMount = protectMount;
        }

        internal bool CanWrite => _authority.CheckNow();
        internal bool HasPendingRestores => _pending.Count != 0;

        internal void WatchRespawns(Action<GameObject> retire)
        {
            _retire = retire;
            ScaleManager.ObjectRespawned += OnRespawned;
        }

        internal void StopWatching()
        {
            ScaleManager.ObjectRespawned -= OnRespawned;
            _retire = null;
        }

        private void OnRespawned(GameObject old, GameObject fresh, ScaleController controller)
        {
            // ScalerCore 已把对旧目标的调用重定向到新目标。此处只能遗忘，不能恢复或移交。
            if (old != null)
            {
                Forget(_ownership.Find(old));
                _retire?.Invoke(old);
            }
        }

        // API 只读，不调用 EnsureReady，也不通过 ScalerCore 的重定向读取另一个物理根。
        internal ScaleReading Read(ObjectInfo info)
        {
            ScaleController controller = ScaleManager.GetController(info.Target);
            if (controller != null && !ReferenceEquals(controller.gameObject, info.Target))
            {
                controller = null;
            }

            OwnedScale owned = _ownership.Find(info.Target);
            return new ScaleReading(controller, owned != null && ReferenceEquals(owned.Subject, info) ? owned : null);
        }

        /// <summary>读取失败不等于外部接管。保留记录，下次维护或离车时再次核对。</summary>
        internal bool WasReleased(OwnedScale owned)
        {
            try
            {
                return !Matches(owned);
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("scalercore:controller", "ScalerCore controller query failed: " + ex.Message);
                return false;
            }
        }

        private bool Matches(OwnedScale owned)
        {
            return _ownership.Contains(owned) && owned.IsLive &&
                   owned.Matches(ScaleManager.GetController(owned.Target));
        }

        internal OwnedScale TryApply(GameObject target, ScaleOptions options, ScaleKind kind, ObjectInfo subject = null)
        {
            return TryApply(target, options, kind, subject, out _);
        }

        // 只传回同根且已经缩放的控制器。调用方可据此跳过重复尝试，不能据此授权写入。
        internal OwnedScale TryApply(GameObject target, ScaleOptions options, ScaleKind kind, ObjectInfo subject,
            out ScaleController busy)
        {
            busy = null;
            try
            {
                if (target == null || (subject != null && (!subject.IsLive || !ReferenceEquals(target, subject.Target))))
                {
                    return null;
                }

                ScaleController controller = ScaleManager.GetController(target);
                if (controller == null || !ReferenceEquals(controller.gameObject, target)) return null;
                if (controller.IsScaled)
                {
                    busy = controller;
                    return null;
                }

                if (!CanWrite) return null;

                // ApplyIfNotScaled 返回 true 只表示已调用 DispatchShrink，派发本身仍可能提前退出。
                if (!ApplyOnRpcPath(target, options, kind) || controller == null || !controller.IsScaled ||
                    !ReferenceEquals(ScaleManager.GetController(target), controller) ||
                    (subject != null && !subject.IsLive) || !OwnedScale.Compatible(controller.CurrentOptions, options, kind))
                {
                    return null;
                }

                return _ownership.Register(target, controller, kind, subject);
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("scalercore:apply:" + kind, "Failed to apply " + kind + " scale: " + ex.Message);
                return null;
            }
        }

        // 只有真实车内观测发现自有物品的分类已变时使用。相同倍率调用 Apply 会切换成恢复。
        internal bool TryChangeFactor(OwnedScale owned, float factor)
        {
            try
            {
                if (!Matches(owned) || owned.RecoveryPending || !CanWrite)
                {
                    return false;
                }

                ScaleOptions options = owned.Controller.CurrentOptions;
                if (MathUtil.Approximately(options.Factor, factor))
                {
                    return true;
                }

                options.Factor = factor;
                bool previous = ScaleManager.NativeSync;
                try
                {
                    ScaleManager.NativeSync = false;
                    ScaleManager.Apply(owned.Target, options);
                }
                finally
                {
                    ScaleManager.NativeSync = previous;
                }

                if (!_ownership.Contains(owned) || !owned.IsLive || !owned.Controller.IsScaled ||
                    !ReferenceEquals(owned.Controller, ScaleManager.GetController(owned.Target)) ||
                    !OwnedScale.Compatible(owned.Controller.CurrentOptions, options, owned.Kind))
                {
                    return false;
                }

                owned.Options = options;
                return true;
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("scalercore:rescale", "Could not change the cart scale: " + ex.Message);
                return false;
            }
        }

        // 只接受新的真实在车信号。另建归属记录令旧重试自然失效，不在回调中修改重试列表。
        internal OwnedScale TryResumeExit(ObjectInfo info, ScaleKind kind)
        {
            if ((_pending.Count == 0 && _exiting == null) || !info.IsLive) return null;
            OwnedScale previous = _ownership.Find(info.Target);
            if (previous == null || previous.Kind != kind || !ReferenceEquals(previous.Subject, info)) return null;
            bool duringExit = ReferenceEquals(previous, _exiting);
            if (!duringExit && previous.Retry?.ForExit != true) return null;
            if (kind == ScaleKind.DeadHead &&
                !ReferenceEquals(duringExit ? _exitingHead : previous.Retry.ExitHead, info.Head)) return null;

            try
            {
                if (!CanWrite || !Matches(previous)) return null;
                info.CheckOnReturn = ReturnCheck.None;
                return _ownership.Register(info.Target, previous.Controller, kind, info);
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("scalercore:resume", "Could not verify the returning object: " + ex.Message);
                return null;
            }
        }

        // 功能关闭后即使立刻重新开启，也要完成之前已开始的恢复。
        internal void RequirePendingRestores(bool heads)
        {
            foreach (OwnedScale owned in _pending)
            {
                if (!owned.Retry.ForExit || (owned.Kind == ScaleKind.DeadHead) != heads || !_ownership.Contains(owned))
                    continue;
                owned.Retry.ForExit = false;
                owned.Subject.CheckOnReturn = ReturnCheck.None;
            }
        }

        // 复活前重试所有自有头颅的恢复。ForExit 只决定重新进车能否撤销恢复。
        internal void RestorePendingHead(ObjectInfo info)
        {
            if (_pending.Count == 0) return;
            OwnedScale owned = _ownership.Find(info.Target);
            if (owned?.Retry == null || owned.Kind != ScaleKind.DeadHead ||
                !ReferenceEquals(owned.Subject, info)) return;
            owned.Retry.ForExit = false;
            info.CheckOnReturn = ReturnCheck.None;
            TryRestore(owned);
        }

        internal RestoreResult Restore(OwnedScale owned, bool leavingCart = false)
        {
            // UpdateOptions 的同步回调也可能产生一次真实进车，此时还没有创建重试记录。
            PlayerDeathHead exitHead = leavingCart && owned.Kind == ScaleKind.DeadHead ? owned.Subject.Head : null;
            RestoreResult result = TryRestore(owned, leavingCart, exitHead);
            if (result == RestoreResult.Failed && !owned.RecoveryPending && _ownership.Contains(owned))
            {
                owned.Retry = new ScaleOwnership.RestoreRetry { ForExit = leavingCart };
                if (leavingCart) owned.Subject.CheckOnReturn = ReturnCheck.Eligible;
                owned.Retry.ExitHead = exitHead;
                _pending.Add(owned);
                ScheduleRetry(owned, Time.time);
                ModLog.WarnOnce("restore.pending:" + owned.Kind, "Cart scale restore pending for " + owned.Kind + ". Will retry while authoritative.");
            }

            return result;
        }

        private RestoreResult TryRestore(OwnedScale owned, bool leavingCart = false, PlayerDeathHead exitHead = null)
        {
            try
            {
                if (!Matches(owned))
                {
                    Forget(owned);
                    return RestoreResult.NotOwned;
                }

                if (!CanWrite)
                {
                    return RestoreResult.Failed;
                }

                ScaleOptions options = owned.Controller.CurrentOptions;
                options.RestoreSpeed = ModConfig.SafeRestoreScaleSpeed();
                options.SuppressImpactFlash = true;
                options.SuppressCameraShake = true;

                // Restore 返回 void，锁、主机变更和补丁均可令它静默跳过。先确认同一控制器已退出缩放。
                RestoreOnRpcPath(owned, options, leavingCart, exitHead);
                if (!_ownership.Contains(owned)) return RestoreResult.NotOwned;
                if (owned.IsLive && ReferenceEquals(owned.Controller, ScaleManager.GetController(owned.Target)) &&
                    !owned.Controller.IsScaled)
                {
                    owned.Restored = true;
                    Forget(owned);
                    ProtectMount(owned, 0f);
                    return RestoreResult.Restored;
                }

                if (!Matches(owned))
                {
                    Forget(owned);
                    return RestoreResult.NotOwned;
                }
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("scalercore:restore:" + owned.Kind, "Failed to restore " + owned.Kind + ": " + ex.Message);
            }

            return RestoreResult.Failed;
        }

        private void ScheduleRetry(OwnedScale owned, float now)
        {
            var retry = owned.Retry;
            retry.Delay = retry.Delay > 0f
                ? Math.Min(MaximumRetrySeconds, retry.Delay * 2f) : InitialRetrySeconds;
            retry.At = now + retry.Delay;
            _nextRetry = Math.Min(_nextRetry, retry.At);
            ProtectMount(owned, retry.Delay);
        }

        private void ProtectMount(OwnedScale owned, float delay)
        {
            if (owned.Subject?.Mounting != null && CanWrite) _protectMount(owned, delay);
        }

        /// <summary>由运行时驱动，功能关闭后仍能完成已请求的恢复。空闲时只比较下一次到期时间。</summary>
        internal void RetryPending(float now)
        {
            if (now < _nextRetry)
            {
                return;
            }

            _nextRetry = float.PositiveInfinity;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                OwnedScale owned = _pending[i];
                var retry = owned.Retry;
                if (now < retry.At)
                {
                    _nextRetry = Math.Min(_nextRetry, retry.At);
                    continue;
                }

                if (retry.ForExit && owned.Subject.CheckOnReturn == ReturnCheck.Deferred &&
                    _ownership.Contains(owned) && owned.IsLive)
                {
                    owned.Subject.CheckOnReturn = ReturnCheck.None;
                    retry.At = now + ReturnScanGraceSeconds;
                    _nextRetry = Math.Min(_nextRetry, retry.At);
                    if (owned.Subject.Mounting != null && !WasReleased(owned)) ProtectMount(owned, ReturnScanGraceSeconds);
                    continue;
                }

                RestoreResult result = TryRestore(owned);
                // ScalerCore 回调可能同步换关或卸载，原列表已清空，不能再按旧下标删除。
                if (i >= _pending.Count || !ReferenceEquals(_pending[i], owned)) return;
                if (result == RestoreResult.Failed)
                {
                    ScheduleRetry(owned, now);
                }
                else
                {
                    _pending.RemoveAt(i);
                }
            }
        }

        internal void Forget(OwnedScale owned)
        {
            if (owned?.Retry?.ForExit == true && _ownership.Contains(owned)) owned.Subject.CheckOnReturn = ReturnCheck.None;
            _ownership.Release(owned);
        }

        internal void Reset(bool restoreRemaining)
        {
            if (restoreRemaining && _ownership.Count != 0)
            {
                // 换关或卸载前最后一次尽力恢复。绝不把重试带到新关卡。
                foreach (OwnedScale owned in new List<OwnedScale>(_ownership.All))
                {
                    if (TryRestore(owned) == RestoreResult.Failed)
                    {
                        ModLog.WarnOnce("restore.final:" + owned.Kind, "Could not complete " + owned.Kind + " restore before reset.");
                    }
                }
            }

            _pending.Clear();
            _nextRetry = float.PositiveInfinity;
            _ownership.Clear();
        }

        private static bool ApplyOnRpcPath(GameObject target, ScaleOptions options, ScaleKind kind)
        {
            bool previousNative = ScaleManager.NativeSync;
            bool previousHeads = ScaleManager.AllowDeadHeads;
            try
            {
                ScaleManager.NativeSync = false;
                if (kind == ScaleKind.DeadHead)
                {
                    ScaleManager.AllowDeadHeads = true;
                }

                return ScaleManager.ApplyIfNotScaled(target, options);
            }
            finally
            {
                if (kind == ScaleKind.DeadHead)
                {
                    ScaleManager.AllowDeadHeads = previousHeads;
                }

                ScaleManager.NativeSync = previousNative;
            }
        }

        private void RestoreOnRpcPath(OwnedScale owned, ScaleOptions options, bool leavingCart, PlayerDeathHead exitHead)
        {
            bool previous = ScaleManager.NativeSync;
            OwnedScale outer = _exiting;
            PlayerDeathHead outerHead = _exitingHead;
            ScaleOptions priorOptions = owned.Options;
            bool updated = false;
            try
            {
                ScaleManager.NativeSync = false;
                if (leavingCart)
                {
                    _exiting = owned;
                    _exitingHead = exitHead;
                }
                // 同步回调已经能读到新恢复速度。只预期本次请求的选项，拒绝写入时回滚。
                if (owned.Kind != ScaleKind.Player) owned.Options = options;
                updated = ScaleManager.UpdateOptions(owned.Target, options);
                if (!updated) return;
                if (Matches(owned) && CanWrite)
                {
                    ScaleManager.Restore(owned.Target);
                }
            }
            finally
            {
                if (!updated) owned.Options = priorOptions;
                _exiting = outer;
                _exitingHead = outerHead;
                ScaleManager.NativeSync = previous;
            }
        }
    }
}
