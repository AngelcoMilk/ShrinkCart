using System;
using ShrinkCart.Core;
using UnityEngine;

namespace ShrinkCart.Bootstrap
{
    // 单独安排在原版推车和物品跟车之后，保持插件其余 Update 的顺序。
    [DefaultExecutionOrder(1000)]
    internal sealed class CargoPhysicsStep : MonoBehaviour
    {
        private void FixedUpdate()
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            if (runtime == null || !runtime.AcceptingRequests || runtime.Transport.Count == 0) return;
            try
            {
                runtime.Transport.Step(Time.fixedTime, Time.fixedDeltaTime);
            }
            catch (Exception ex)
            {
                runtime.Transport.Clear();
                runtime.ReportFailure(FeatureId.CargoTransport, "cargo physics", ex);
            }
        }
    }
}
