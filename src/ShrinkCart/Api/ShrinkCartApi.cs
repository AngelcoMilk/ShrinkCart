using System;
using System.Threading;
using ShrinkCart.Bootstrap;
using ShrinkCart.Game;

namespace ShrinkCart
{
    /// <summary>随 ShrinkCart.dll 提供的主线程接口。只接受物理根上的 PhysGrabObject。</summary>
    public static class ShrinkCartApi
    {
        public static int Version => 1;
        public static int MinorVersion => 0;

        /// <summary>读取已有观测。返回 true 时 Status 为 Ok，使用 Kind 前仍应检查 ClassificationStatus。</summary>
        public static bool TryGetState(PhysGrabObject root, out ShrinkCartState state)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            state = default;
            if (runtime == null) return false;

            // Unity 的假空比较本身也可能调用引擎，必须先检查线程。
            if (Thread.CurrentThread.ManagedThreadId != runtime.MainThreadId)
            {
                state = new ShrinkCartState(ShrinkCartStatus.WrongThread);
                return false;
            }

            if (!runtime.AcceptingRequests) return false;
            try
            {
                if (root == null)
                {
                    state = new ShrinkCartState(ReferenceEquals(root, null) ? ShrinkCartStatus.InvalidRoot : ShrinkCartStatus.Stale);
                    return false;
                }

                if (!runtime.Classifier.TryPeek(root.gameObject, out ObjectInfo info))
                {
                    state = new ShrinkCartState(ShrinkCartStatus.NotObserved);
                    return false;
                }

                if (!ReferenceEquals(root, info.Root) || !info.IsLive)
                {
                    state = new ShrinkCartState(ShrinkCartStatus.Stale);
                    return false;
                }

                bool host = runtime.Lifecycle.IsHost && runtime.Authority.ReadCurrentHost();
                state = new ShrinkCartState(info, runtime.Classifier.Revision, runtime.Scaling.Read(info), host);
                return true;
            }
            catch (Exception)
            {
                state = new ShrinkCartState(ShrinkCartStatus.ReadFailed);
                return false;
            }
        }

        /// <summary>组件或用途改变完成后由主机调用一次。仅提示本地记录可能过期，不强制缩放或移交控制。</summary>
        public static InvalidateResult Invalidate(PhysGrabObject root)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            if (runtime == null) return InvalidateResult.Unavailable;
            if (Thread.CurrentThread.ManagedThreadId != runtime.MainThreadId) return InvalidateResult.WrongThread;
            try
            {
                return runtime.RequestRefresh(root);
            }
            catch (Exception)
            {
                return InvalidateResult.Unavailable;
            }
        }

        /// <summary>注册任意车的在场变化。相同委托幂等，成功仅确认注册。单机或主机在 Update 末尾通知，不回放历史。</summary>
        public static bool TrySubscribePresence(Action<PhysGrabObject, bool> handler)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            return handler != null && runtime != null && Thread.CurrentThread.ManagedThreadId == runtime.MainThreadId &&
                   runtime.TrySubscribePresence(handler);
        }

        /// <summary>用原委托退订。未注册、已卸载或非主线程调用无操作。</summary>
        public static void UnsubscribePresence(Action<PhysGrabObject, bool> handler)
        {
            ShrinkCartRuntime runtime = ShrinkCartRuntime.Current;
            if (handler != null && runtime != null && Thread.CurrentThread.ManagedThreadId == runtime.MainThreadId)
            {
                runtime.UnsubscribePresence(handler);
            }
        }
    }
}
