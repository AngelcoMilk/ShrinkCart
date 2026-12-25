using System;
using HarmonyLib;
using ShrinkCart.Bootstrap;
using ShrinkCart.Core;
using ShrinkCart.Game;

namespace ShrinkCart.Patches
{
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
