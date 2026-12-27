using System;
using UnityEngine;

namespace ShrinkCart.Game
{
    /// <summary>同车的货物共用一个物理步的车身运动。只读车，不写车速、旋转或位置。</summary>
    internal sealed class CartMotion
    {
        private const float TurnThreshold = 9f;       // 水平速度 × 转向角速度，单位 m/s²
        private const float TurnWindow = 0.12f;
        private const float AssistDecay = 2.5f;      // 满强度在 0.4 秒内退回常规防滑
        private const float MaxSampleSpeed = 12f;
        private const float MaxSampleYaw = 9f;       // rad/s

        private readonly Rigidbody _body;
        private readonly BoxCollider _box;
        private readonly Vector3 _offset;
        private readonly Vector3 _half;
        private int _step = -1;
        private float _coast;
        private Vector3 _previousPosition, _previousForward;
        private float _turnTime, _turnAssist;
        private Vector3 _center, _massCenter, _velocity, _spin;
        private Quaternion _rotation, _inverse;

        internal CartMotion(PhysGrabCart cart)
        {
            _body = cart.GetComponent<Rigidbody>();
            Transform zone = GameAccess.InCartVolume(cart);
            if (zone == null) return;
            _box = zone.GetComponent<BoxCollider>();
            if (_box == null) return;

            // 原版 In Cart 局部 Z 轴朝下。把实际触发盒换算成沿车身三轴的米数，兼容大小车。
            Transform root = cart.transform;
            Quaternion inverse = Quaternion.Inverse(root.rotation);
            _offset = inverse * (zone.TransformPoint(_box.center) - root.position);
            Vector3 size = _box.size;
            _half = (Abs(inverse * zone.TransformVector(new Vector3(size.x, 0, 0))) +
                     Abs(inverse * zone.TransformVector(new Vector3(0, size.y, 0))) +
                     Abs(inverse * zone.TransformVector(new Vector3(0, 0, size.z)))) * 0.5f;
        }

        private static Vector3 Abs(Vector3 v) => new Vector3(Math.Abs(v.x), Math.Abs(v.y), Math.Abs(v.z));

        internal bool Moving { get; private set; }
        internal bool Sleeping { get; private set; }

        internal void Sample(int step, float dt)
        {
            if (step == _step) return;
            bool consecutive = _step == step - 1;
            bool wasMoving = consecutive && Moving;
            if (!consecutive) _coast = 0f;
            _step = step;
            Moving = Sleeping = false;
            if (_body == null || _body.isKinematic || _box == null || !_box.enabled) return;

            Sleeping = _body.IsSleeping();
            if (Sleeping)
            {
                _coast = 0f;
                return;
            }

            _velocity = _body.linearVelocity;
            _spin = _body.angularVelocity;
            // 要有明确的启动或转向才介入。刹车时先等车速降下来，避免车还在溜动就中断。
            float threshold = MovingRecently ? 0.20f : 0.45f;
            if (_velocity.x * _velocity.x + _velocity.z * _velocity.z > threshold * threshold || Math.Abs(_spin.y) > 0.35f)
                _coast = 0.3f;
            else
                _coast -= dt;

            if (!MovingRecently) return;
            _rotation = _body.rotation;
            if ((_rotation * Vector3.up).y < 0.999f) return;
            _inverse = Quaternion.Inverse(_rotation);
            Vector3 position = _body.position;
            _center = position + _rotation * _offset;
            SampleTurn(position, dt, wasMoving);
            _massCenter = _body.worldCenterOfMass;
            Moving = true;
        }

        // 只用相邻物理步的实际位移和朝向。刚体上的目标速度可能尚未经过碰撞求解。
        private void SampleTurn(Vector3 position, float dt, bool wasMoving)
        {
            Vector3 forward = _rotation * new Vector3(0f, 0f, 1f);
            Vector3 delta = position - _previousPosition;
            float sin = forward.x * _previousForward.z - forward.z * _previousForward.x;
            float cos = forward.x * _previousForward.x + forward.z * _previousForward.z;
            _previousPosition = position;
            _previousForward = forward;

            // 跳帧、休眠、翻转或瞬移后先重建基准，避免把位置校正当作急转。
            float dt2 = dt * dt;
            if (!wasMoving || cos <= 0f || delta.sqrMagnitude > MaxSampleSpeed * MaxSampleSpeed * dt2 ||
                Math.Abs(sin) > MaxSampleYaw * dt)
            {
                _turnTime = _turnAssist = 0f;
                return;
            }

            // 小角度下 sin(转角) 近似转角。比较平方值，直行时不需要开方或求角度。
            float distance2 = delta.x * delta.x + delta.z * delta.z;
            float threshold = TurnThreshold * dt2;
            bool turning = distance2 * sin * sin >= threshold * threshold;
            if (!turning && _turnTime == 0f && _turnAssist == 0f) return;

            // 持续半个窗口才增强，回正后逐步消退，接住仍在向外滑的货物。
            _turnTime = Math.Max(0f, Math.Min(TurnWindow, _turnTime + (turning ? dt : -2f * dt)));
            float target = Math.Max(0f, (2f * _turnTime - TurnWindow) / TurnWindow);
            _turnAssist = Math.Max(target, _turnAssist - AssistDecay * dt);
        }

        private bool MovingRecently => _coast >= 0.0001f;

        internal bool TryGetVelocity(Rigidbody item, float dt, ref bool high, out Vector3 adjusted)
        {
            adjusted = default;
            Vector3 point = item.worldCenterOfMass;
            Vector3 p = _inverse * (point - _center);
            // 高堆刹车时会稍微下沉。超过触发区高度的 45.5% 才介入，沉到 40% 以下退出。
            // 质心越过边界后即使物体还与触发器相交也不再介入。
            high = p.y >= (high ? -0.20f : -0.09f) * _half.y && p.y <= _half.y &&
                   Math.Abs(p.x) <= _half.x && Math.Abs(p.z) <= _half.z;
            if (!high) return false;
            bool side = Math.Abs(p.x) >= _half.x * 0.428f;
            bool end = Math.Abs(p.z) >= _half.z * 0.517f;
            if (!side && !end) return false;

            Vector3 v = item.linearVelocity;
            Vector3 relative = v - (_velocity + Vector3.Cross(_spin, point - _massCenter));
            // 急转弯时车角的切向速度可能很大。仅当货物仍随车平移时，允许继续检查实际外滑分量。
            if (Math.Abs(relative.y) > 2f ||
                (relative.sqrMagnitude > 25f && (v - _velocity).sqrMagnitude > 4f)) return false;
            relative.y = 0;
            Vector3 outward = _inverse * relative;
            if (!side || p.x * outward.x <= 0f) outward.x = 0f;
            if (!end || p.z * outward.z <= 0f) outward.z = 0f;
            outward.y = 0;
            Vector3 slip = _rotation * outward;
            slip.y = 0;
            float speed2 = slip.sqrMagnitude;
            if (!(speed2 >= 0.01f && speed2 <= 25f)) return false;

            // 20 ms 内常规上限为 80% 和 0.75 m/s 中的较小值。急转时最多提高到
            // 98% 和 3 m/s，轻微外滑仍沿用常规手感。始终保留向内、沿边和竖直速度。
            float speed = (float)Math.Sqrt(speed2);
            float fraction = Math.Min(0.8f, 40f * dt);
            float limit = 37.5f;
            if (_turnAssist > 0f && speed > 0.75f)
            {
                float slipFactor = Math.Min(1f, (speed - 0.75f) * 4f);
                fraction = Math.Min(0.8f + 0.18f * _turnAssist * slipFactor,
                                    (40f + 9f * _turnAssist * slipFactor) * dt);
                limit += 112.5f * _turnAssist;
            }
            adjusted = v - slip * Math.Min(fraction, limit * dt / speed);
            return true;
        }
    }
}
