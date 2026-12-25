using System;
using UnityEngine;

// 行为替身只复现网关依赖的同步语义，允许注入拒绝、异常、静默失败、控制器替换和原生重生。
namespace ScalerCore
{
    [Flags]
    internal enum ScaleTargets { Valuables = 1, Items = 2, Players = 4, All = 15 }

    internal struct ScaleOptions
    {
        internal float Factor, Speed, RestoreSpeed, Duration, MassCap;
        internal float BonkImmuneDuration, SpeedFactor, AnimSpeedMultiplier, FootstepPitchMultiplier, AudioPresence;
        internal float EnemyPhysicalFactorCap, EnemyWidthFactorCap, EnemyNavRadiusFactorCap, EnemyHeightFactorCap;
        internal bool SuppressVoicePitch;
        internal ScaleTargets AllowedTargets;
        internal bool SuppressValueDropExpand, PreserveMass, SuppressImpactFlash, SuppressCameraShake;
        internal bool IgnoreBonkExpand, RejectExternalApply, KeepThroughRespawn, InvertedMode;
        internal static ScaleOptions Default => new ScaleOptions { Factor = 0.4f, Speed = 2f };
    }

    internal sealed class ScaleController : Component
    {
        internal ScaleOptions CurrentOptions { get; set; }
        internal bool IsScaled { get; set; }
        internal int Applies { get; set; }
        internal int Updates { get; set; }
        internal int Restores { get; set; }
        internal float Remaining { get; set; }
    }

    internal static class ScaleManager
    {
        internal static bool NativeSync { get; set; }
        internal static bool AllowDeadHeads { get; set; }
        internal static bool RefuseUpdate { get; set; }
        internal static bool SkipDispatch { get; set; }
        internal static bool SkipRestore { get; set; }
        internal static bool ThrowOnApply { get; set; }
        internal static bool ThrowOnRestore { get; set; }
        internal static bool ThrowOnRead { get; set; }
        internal static Action<ScaleController> OnUpdateOptions { get; set; }
        internal static ScaleController Redirect { get; set; }
        internal static event Action<GameObject, GameObject, ScaleController> ObjectRespawned;
        internal static bool HasSubscriber => ObjectRespawned != null;

        internal static void Reset()
        {
            NativeSync = true;
            AllowDeadHeads = RefuseUpdate = SkipDispatch = SkipRestore = false;
            ThrowOnApply = ThrowOnRestore = ThrowOnRead = false;
            OnUpdateOptions = null;
            Redirect = null;
        }

        internal static void Respawn(GameObject old, GameObject fresh)
        {
            Redirect = fresh.GetComponent<ScaleController>();
            ObjectRespawned?.Invoke(old, fresh, Redirect);
        }

        internal static ScaleController GetController(GameObject target)
        {
            if (ThrowOnRead) throw new InvalidOperationException("controller query");
            return Redirect ?? target.GetComponent<ScaleController>();
        }

        internal static bool ApplyIfNotScaled(GameObject target, ScaleOptions options)
        {
            if (ThrowOnApply) throw new InvalidOperationException("apply");
            ScaleController controller = GetController(target);
            if (controller == null || controller.IsScaled) return false;
            if (!SkipDispatch) Apply(target, options);
            return true;
        }

        internal static void Apply(GameObject target, ScaleOptions options)
        {
            ScaleController controller = GetController(target);
            if (SkipDispatch || !SemiFunc.Host || (controller.IsScaled && controller.CurrentOptions.RejectExternalApply)) return;
            if (controller.IsScaled && Math.Abs(controller.CurrentOptions.Factor - options.Factor) < 1e-6f)
            {
                Restore(target);
                return;
            }

            controller.Applies++;
            controller.CurrentOptions = options;
            controller.Remaining = options.Duration;
            controller.IsScaled = true;
        }

        internal static bool UpdateOptions(GameObject target, ScaleOptions options)
        {
            ScaleController controller = GetController(target);
            controller.Updates++;
            if (RefuseUpdate || !controller.IsScaled || controller.CurrentOptions.RejectExternalApply) return false;
            controller.CurrentOptions = options;
            OnUpdateOptions?.Invoke(controller);
            return true;
        }

        internal static void Restore(GameObject target)
        {
            ScaleController controller = GetController(target);
            controller.Restores++;
            if (ThrowOnRestore) throw new InvalidOperationException("restore");
            if (!SkipRestore && SemiFunc.Host && !controller.CurrentOptions.RejectExternalApply)
            {
                controller.IsScaled = false;
            }
        }
    }
}

namespace ScalerCore.Handlers
{
    internal interface IScaleHandler { }
    internal static class ScaleHandlerRegistry
    {
        internal static void Register(IScaleHandler handler, Func<GameObject, bool> matches, int priority) { }
    }
}
