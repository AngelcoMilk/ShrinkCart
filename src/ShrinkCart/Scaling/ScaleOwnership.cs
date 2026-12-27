using System.Collections.Generic;
using ScalerCore;
using ShrinkCart.Domain;
using ShrinkCart.Game;
using UnityEngine;

namespace ShrinkCart.Scaling
{
    internal enum ScaleKind
    {
        Item,
        ValuableBox,
        DeadHead,
        Player
    }

    /// <summary>只有网关亲自施加并确认成功后才会创建记录。释放和重试都必须持有同一条记录。</summary>
    internal sealed class ScaleOwnership
    {
        private readonly Dictionary<int, OwnedScale> _owned = new Dictionary<int, OwnedScale>();

        internal int Count => _owned.Count;
        internal Dictionary<int, OwnedScale>.ValueCollection All => _owned.Values;

        internal OwnedScale Register(GameObject target, ScaleController controller, ScaleKind kind, ObjectInfo subject)
        {
            OwnedScale owned = new OwnedScale(target, controller, kind, subject);
            _owned[owned.Id] = owned;
            return owned;
        }

        internal OwnedScale Find(GameObject target)
        {
            return _owned.TryGetValue(target.GetInstanceID(), out OwnedScale owned) && ReferenceEquals(target, owned.Target)
                ? owned : null;
        }

        internal bool Contains(OwnedScale owned)
        {
            return owned != null && _owned.TryGetValue(owned.Id, out OwnedScale current) && ReferenceEquals(owned, current);
        }

        internal void Release(OwnedScale owned)
        {
            if (Contains(owned))
            {
                _owned.Remove(owned.Id);
            }
        }

        internal void Clear()
        {
            _owned.Clear();
        }

        // 正常装卸不创建重试记录。
        internal sealed class RestoreRetry
        {
            internal float At;
            internal float Delay;
            internal bool ForExit;
            internal PlayerDeathHead ExitHead;
        }

        internal sealed class OwnedScale
        {
            internal OwnedScale(GameObject target, ScaleController controller, ScaleKind kind, ObjectInfo subject)
            {
                Id = target.GetInstanceID();
                Target = target;
                Controller = controller;
                Kind = kind;
                Subject = subject;
                Options = controller.CurrentOptions;
            }

            internal readonly int Id;
            internal readonly GameObject Target;
            internal readonly ScaleController Controller;
            internal readonly ScaleKind Kind;
            internal readonly ObjectInfo Subject;
            internal ScaleOptions Options;
            internal RestoreRetry Retry;
            internal bool RecoveryPending => Retry != null;
            // 仅网关确认恢复成功时置位，区分离车恢复（含重试）与外部接管。
            internal bool Restored;

            internal bool IsLive => Target != null && Controller != null && (Subject == null || Subject.IsLive);

            // 这些比较只能否决已有记录，绝不用参数相似度认领未登记的缩放。
            internal bool Matches(ScaleController current)
            {
                return ReferenceEquals(Controller, current) && current != null && current.IsScaled &&
                       Compatible(current.CurrentOptions, Options, Kind);
            }

            internal static bool Compatible(in ScaleOptions live, in ScaleOptions expected, ScaleKind kind)
            {
                bool factorMatches = kind == ScaleKind.Player
                    ? MathUtil.Approximately(live.Factor, expected.Factor)
                    : live.Factor == expected.Factor;
                bool matches = !live.RejectExternalApply && factorMatches &&
                       live.Duration == expected.Duration && live.Speed == expected.Speed &&
                       live.AllowedTargets == expected.AllowedTargets && live.PreserveMass == expected.PreserveMass &&
                       live.MassCap == expected.MassCap && live.KeepThroughRespawn == expected.KeepThroughRespawn &&
                       live.InvertedMode == expected.InvertedMode &&
                       live.IgnoreBonkExpand == expected.IgnoreBonkExpand &&
                       live.SuppressValueDropExpand == expected.SuppressValueDropExpand;
                // 玩家沿用原判定。车内物体只恢复可核对的完整会话，避免覆盖第三方后来写入的设置。
                if (!matches || kind == ScaleKind.Player) return matches;
                return live.RestoreSpeed == expected.RestoreSpeed &&
                       live.BonkImmuneDuration == expected.BonkImmuneDuration &&
                       live.SpeedFactor == expected.SpeedFactor &&
                       live.AnimSpeedMultiplier == expected.AnimSpeedMultiplier &&
                       live.FootstepPitchMultiplier == expected.FootstepPitchMultiplier &&
                       live.AudioPresence == expected.AudioPresence &&
                       live.EnemyPhysicalFactorCap == expected.EnemyPhysicalFactorCap &&
                       live.EnemyWidthFactorCap == expected.EnemyWidthFactorCap &&
                       live.EnemyNavRadiusFactorCap == expected.EnemyNavRadiusFactorCap &&
                       live.EnemyHeightFactorCap == expected.EnemyHeightFactorCap &&
                       live.SuppressImpactFlash == expected.SuppressImpactFlash &&
                       live.SuppressCameraShake == expected.SuppressCameraShake &&
                       live.SuppressVoicePitch == expected.SuppressVoicePitch;
            }
        }
    }
}
