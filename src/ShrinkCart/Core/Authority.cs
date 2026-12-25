using System;
using Photon.Pun;

namespace ShrinkCart.Core
{
    /// <summary>
    /// 仅在确认主机身份后执行。读取异常暂停当前任期，失权、换房或重新入房结束旧任期。
    /// </summary>
    internal sealed class Authority
    {
        private const float CheckIntervalSeconds = 0.25f;

        private float _nextCheckTime;
        private object _room;
        private int _actor;
        private bool _lost;

        internal bool IsHost { get; private set; }
        internal bool Suspended { get; private set; }

        internal bool Poll(float unscaledNow)
        {
            if (!_lost && unscaledNow < _nextCheckTime)
            {
                return IsHost;
            }

            _nextCheckTime = unscaledNow + CheckIntervalSeconds;
            if (!_lost)
            {
                if (!TryRead(out bool host, out object room, out int actor))
                {
                    // 首次异常下一帧即复核，持续失败仍按原轮询间隔退避。
                    if (!Suspended) _nextCheckTime = unscaledNow;
                    Suspended = true;
                    return false;
                }

                if (host && (!IsHost || SameSession(room, actor)))
                {
                    Suspended = false;
                    _room = room;
                    _actor = actor;
                    return IsHost = true;
                }

                if (host) _nextCheckTime = unscaledNow;
            }
            else
            {
                _nextCheckTime = unscaledNow;
            }

            _lost = false;
            Suspended = false;
            _room = null;
            _actor = 0;
            return IsHost = false;
        }

        private bool SameSession(object room, int actor) => ReferenceEquals(_room, room) && _actor == actor;

        internal bool CheckNow() => TryCheckNow(out bool host) && host;

        // 换关和卸载没有下一帧可以等。仍须确认原任期，不能借清理之机取得新权限。
        internal void RecheckForCleanup()
        {
            if (Suspended && IsHost && !_lost && TryRead(out bool host, out object room, out int actor))
            {
                _lost = !host || !SameSession(room, actor);
                if (!_lost) Suspended = false;
            }
        }

        // 查询不改变轮询与失权标志。读取异常由公开接口映射为 ReadFailed。
        internal bool ReadCurrentHost()
        {
            if (!IsHost || Suspended || _lost) return false;
            Read(out bool current, out object room, out int actor);
            return current && SameSession(room, actor);
        }

        // 一旦确定失权，即使下一次轮询前又成为主机，也不能复用旧会话。
        internal bool TryCheckNow(out bool host)
        {
            host = false;
            if (Suspended) return false;
            if (_lost || !IsHost) return true;
            if (!TryRead(out bool current, out object room, out int actor)) return false;
            host = current && SameSession(room, actor);
            _lost = !host;
            return true;
        }

        private static bool TryRead(out bool host, out object room, out int actor)
        {
            try
            {
                Read(out host, out room, out actor);
                return true;
            }
            catch (Exception ex)
            {
                host = false;
                room = null;
                actor = 0;
                ModLog.WarnOnce("authority", "Host check failed; ShrinkCart stays passive until it succeeds: " + ex.Message);
                return false;
            }
        }

        private static void Read(out bool host, out object room, out int actor)
        {
            host = SemiFunc.IsMasterClientOrSingleplayer();
            room = null;
            actor = 0;
            if (!host || !GameManager.Multiplayer()) return;
            room = PhotonNetwork.CurrentRoom;
            actor = PhotonNetwork.LocalPlayer?.ActorNumber ?? 0;
            host = room != null && actor > 0;
        }
    }
}
