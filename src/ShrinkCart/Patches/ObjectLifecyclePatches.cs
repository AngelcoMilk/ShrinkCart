using System;
using HarmonyLib;
using ShrinkCart.Bootstrap;
using ShrinkCart.Core;
using ShrinkCart.Game;

namespace ShrinkCart.Patches
{
    [PatchFeature(FeatureId.CargoTransport,
        Frequency = "每帧物理物体更新，仅有待结算破损或存在离车保护时查表",
        Side = "仅主机，对本模组装稳的贵重物补充临时防损")]
    [HarmonyPatch(typeof(PhysGrabObject), "OverrideTimersTick")]
    internal static class CargoProtectionPatch
    {
        internal static void Prefix(PhysGrabObject __instance)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            if (runtime == null) return;
            bool pending = __instance.heavyBreakImpulse || __instance.mediumBreakImpulse || __instance.lightBreakImpulse;
            if (!pending && !runtime.Transport.HasGrace) return;
            try
            {
                if (runtime.AcceptingRequests && runtime.Lifecycle.IsHost)
                    runtime.Transport.BeforeTimers(__instance, pending);
            }
            catch (Exception ex)
            {
                runtime.Transport.Clear();
                runtime.ReportFailure(FeatureId.CargoTransport, "cargo protection", ex);
            }
        }
    }

    [PatchFeature(FeatureId.CargoTransport,
        Frequency = "每次主动放手投掷时",
        Side = "主机取消该物品的运输保护")]
    [HarmonyPatch(typeof(PhysGrabObject), "Throw")]
    internal static class CargoThrowPatch
    {
        internal static void Prefix(PhysGrabObject __instance)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            if (runtime == null || runtime.Transport.Count == 0) return;
            try
            {
                runtime.Transport.OnThrow(__instance);
            }
            catch (Exception ex)
            {
                runtime.Transport.Clear();
                runtime.ReportFailure(FeatureId.CargoTransport, "cargo release", ex);
            }
        }
    }

    [PatchFeature(FeatureId.DynamicValuables,
        Frequency = "每个贵重物组件开始运行时一次",
        Side = "主机只通知已观察过的物理根")]
    [HarmonyPatch(typeof(ValuableObject), "Start")]
    internal static class ValuableObjectStartPatch
    {
        // 组件创建者可能在 AddComponent 返回之后才设置体型。只通知，不在钩子里提前读取。
        private static void Postfix(ValuableObject __instance)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            if (runtime == null || !runtime.Lifecycle.IsHost || !runtime.Router.HasGameplay || runtime.Classifier.Count == 0 ||
                !runtime.Availability.IsAvailable(FeatureId.DynamicValuables))
            {
                return;
            }

            try
            {
                if (__instance != null && runtime.Classifier.TryPeek(__instance.gameObject, out ObjectInfo info))
                {
                    runtime.RequestRefresh(info.Root, info);
                }
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("classifier.start", "Could not queue a new valuable: " + ex.Message);
            }
        }
    }

    [PatchFeature(FeatureId.ObjectRetirement,
        Frequency = "每个物理根销毁时一次",
        Side = "只清理同一组件的本地观测记录")]
    [HarmonyPatch(typeof(PhysGrabObject), "OnDestroy")]
    internal static class PhysGrabObjectDestroyPatch
    {
        private static void Prefix(PhysGrabObject __instance)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            if (runtime == null || runtime.Classifier.Count == 0)
            {
                return;
            }

            try
            {
                if (__instance != null && runtime.Classifier.TryPeek(__instance.gameObject, out ObjectInfo info) &&
                    ReferenceEquals(info.Root, __instance))
                {
                    runtime.Classifier.Forget(info.Target);
                }
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("ownership.stale", "Could not clear a destroyed cart object: " + ex.Message);
            }
        }
    }
}
