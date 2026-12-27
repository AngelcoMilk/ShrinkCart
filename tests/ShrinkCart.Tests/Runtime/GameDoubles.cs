using System;
using System.Collections.Generic;
using UnityEngine;

// 仅供离线运行生产代码。模拟组件生命周期、根引用、ID 复用和游戏送来的在场信号，不模拟物理与联网。
namespace UnityEngine
{
    public class Object
    {
        private static int _nextId;
        internal static int SceneQueries;
        internal int Id { get; set; } = ++_nextId;
        internal bool Destroyed { get; set; }
        public int GetInstanceID() => Id;

        public static bool operator ==(Object a, Object b)
        {
            if (ReferenceEquals(a, null)) return ReferenceEquals(b, null) || b.Destroyed;
            if (ReferenceEquals(b, null)) return a.Destroyed;
            return a.Id == b.Id;
        }

        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object obj) => obj is Object other && this == other;
        public override int GetHashCode() => Id;

        internal static T[] FindObjectsByType<T>(FindObjectsSortMode mode)
        {
            SceneQueries++;
            return Array.Empty<T>();
        }
    }

    internal enum FindObjectsSortMode { None }
    internal static class Time
    {
        internal static float time;
        internal static float deltaTime = 0.02f;
    }

    public class GameObject : Object
    {
        private readonly Dictionary<Type, Component> _components = new Dictionary<Type, Component>();
        internal string name { get; set; } = "Prop";
        internal bool activeInHierarchy { get; set; } = true;
        internal int ComponentReads { get; private set; }
        internal bool FailComponentRead { get; set; }

        internal T AddComponent<T>() where T : Component, new()
        {
            T component = new T { gameObject = this };
            _components[typeof(T)] = component;
            return component;
        }

        internal T GetComponent<T>() where T : Component
        {
            ComponentReads++;
            if (FailComponentRead) throw new InvalidOperationException("component unavailable");
            return _components.TryGetValue(typeof(T), out Component c) && c != null ? (T)c : null;
        }

        internal T GetComponentInParent<T>() where T : Component => GetComponent<T>();
        internal T GetComponentInChildren<T>(bool includeInactive = false) where T : Component => GetComponent<T>();
    }

    public class Component : Object
    {
        public GameObject gameObject { get; internal set; }
        internal string name => gameObject.name;
        internal Transform transform => GetComponent<Transform>();
        internal T GetComponent<T>() where T : Component => gameObject.GetComponent<T>();
        internal T GetComponentInParent<T>() where T : Component => gameObject.GetComponentInParent<T>();
        internal T GetComponentInChildren<T>(bool includeInactive = false) where T : Component =>
            gameObject.GetComponentInChildren<T>(includeInactive);

        internal bool TryGetComponent<T>(out T value) where T : Component
        {
            value = GetComponent<T>();
            return value != null;
        }
    }

    internal sealed class Rigidbody : Component
    {
        internal bool isKinematic { get; set; }
        internal float mass { get; set; } = 4f;
        internal bool Sleeping { get; set; }
        internal bool IsSleeping() => Sleeping;
        internal Vector3 position { get; set; }
        internal Quaternion rotation { get; set; } = Quaternion.identity;
        internal Vector3 worldCenterOfMass { get; set; }
        internal Vector3 angularVelocity { get; set; }
        internal int VelocityWrites { get; private set; }
        private Vector3 _velocity;
        internal Vector3 linearVelocity
        {
            get => _velocity;
            set { _velocity = value; VelocityWrites++; }
        }
    }

    internal struct Vector3
    {
        internal float x, y, z;
        internal Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        internal static Vector3 up => new Vector3(0, 1, 0);
        internal float sqrMagnitude => x * x + y * y + z * z;
        internal static Vector3 Cross(Vector3 a, Vector3 b) =>
            new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public static Vector3 operator *(Vector3 a, float b) => new Vector3(a.x * b, a.y * b, a.z * b);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => a + b * -1f;
    }

    internal struct Quaternion
    {
        private readonly Vector3 _xyz;
        private readonly float _w;
        internal Quaternion(float x, float y, float z, float w) { _xyz = new Vector3(x, y, z); _w = w; }
        internal static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);
        internal static Quaternion Inverse(Quaternion q) => new Quaternion(-q._xyz.x, -q._xyz.y, -q._xyz.z, q._w);
        public static Vector3 operator *(Quaternion q, Vector3 v)
        {
            Vector3 t = Vector3.Cross(q._xyz, v) * 2f;
            return v + t * q._w + Vector3.Cross(q._xyz, t);
        }
    }

    internal static class Mathf
    {
        internal static float Max(float a, float b) => Math.Max(a, b);
        internal static float Abs(float value) => Math.Abs(value);
    }

    internal sealed class Transform : Component
    {
        internal Vector3 localScale { get; set; } = new Vector3(1, 1, 1);
        internal Vector3 position { get; set; }
        internal Quaternion rotation { get; set; } = Quaternion.identity;
        internal Vector3 TransformPoint(Vector3 p) => position + TransformVector(p);
        internal Vector3 TransformVector(Vector3 v) =>
            rotation * new Vector3(v.x * localScale.x, v.y * localScale.y, v.z * localScale.z);
    }

    internal struct Bounds { internal Vector3 center { get; set; } internal Vector3 min { get; set; } }
    internal class Collider : Component { internal Bounds bounds { get; set; } }
    internal sealed class BoxCollider : Collider
    {
        internal Vector3 size { get; set; } = new Vector3(1, 1, 1);
        internal Vector3 center { get; set; }
        internal bool enabled { get; set; } = true;
    }
}

public sealed class PhysGrabObject : Component
{
    internal bool isGun { get; set; }
    internal bool dead { get; set; }
    internal Rigidbody rb { get; set; }
    internal float massOriginal { get; set; } = 4f;
    internal bool grabbed { get; set; }
    internal bool grabbedLocal { get; set; }
    internal List<object> playerGrabbing { get; } = new List<object>();
    internal bool heavyBreakImpulse, mediumBreakImpulse, lightBreakImpulse;
    internal float timerAlterIndestructible = -123f;
    internal int ProtectionRequests { get; private set; }
    internal void OverrideIndestructible(float time)
    {
        timerAlterIndestructible = time;
        ProtectionRequests++;
    }

    // 原版先消费临时保护，再结算并清空待处理破损。
    internal bool ConsumeTimers()
    {
        bool active = timerAlterIndestructible > 0f;
        timerAlterIndestructible = active ? timerAlterIndestructible - Time.deltaTime : -123f;
        heavyBreakImpulse = mediumBreakImpulse = lightBreakImpulse = false;
        return active;
    }
}

internal sealed class PhysGrabInCart : Component
{
    internal PhysGrabCart cart { get; set; }
    internal int AddCalls { get; private set; }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal void Add(PhysGrabObject _physGrabObject) => AddCalls++;
}
internal sealed class PhysGrabCart : Component
{
    internal void Start() { }
    internal void ObjectsInCart() { }
    internal bool isSmallCart { get; set; }
    internal Transform inCart { get; set; }
    internal float objectInCartCheckTimer { get; set; }
    internal List<PhysGrabObject> itemsInCart { get; } = new List<PhysGrabObject>();
    internal int itemsInCartCount { get; set; }
    internal int haulCurrent { get; set; }
    internal CartScreen valueScreen { get; set; }
}

internal sealed class CartScreen { internal void UpdateValue(int value) { } }
internal sealed class ValuableObject : Component
{
    internal ValuableVolume.Type volumeType { get; set; }
    internal float dollarValueCurrent { get; set; }
}

internal static class ValuableVolume { internal enum Type { Tiny, Small, Medium, Big, Wide, Tall, VeryTall } }
internal sealed class SurplusValuable : Component { }
internal sealed class ItemValuableBox : Component { }
internal sealed class CosmeticWorldObject : Component { }
internal sealed class ItemVehicle : Component { }
internal sealed class ItemCartCannon : Component { }
internal sealed class ItemCartCannonMain : Component { }
internal sealed class ItemCartLaser : Component { }
internal sealed class ItemBattery : Component { }
internal sealed class ItemAttributes : Component { internal SemiFunc.itemType itemType { get; set; } }
internal sealed class ItemEquippable : Component
{
    internal bool Equipped { get; set; }
    internal bool IsEquipped() => Equipped;
}

internal sealed class SemiMounting : Component
{
    internal bool Occupied { get; set; }
    internal float BlockedUntil { get; private set; }
    internal bool AnyoneSeated() => Occupied;
    internal void OverrideDisableMounting(float seconds) => BlockedUntil = Time.time + seconds;
}

internal sealed class Enemy : Component { internal EnemyHealth Health { get; set; } }
internal sealed class EnemyRigidbody : Component { internal Enemy enemy { get; set; } }
internal sealed class EnemyHealth
{
    internal int health { get; set; } = 100;
    internal int healthCurrent { get; set; } = 100;
    internal bool dead { get; set; }
    internal int Hits { get; private set; }
    internal int LastDamage { get; private set; }
    internal bool Immune { get; set; }
    internal bool FailDamage { get; set; }
    internal void Hurt(int damage, Vector3 direction)
    {
        Hits++;
        LastDamage = damage;
        if (FailDamage) throw new InvalidOperationException("damage unavailable");
        if (Immune) return;
        healthCurrent -= damage;
        dead = healthCurrent <= 0;
    }
}

internal sealed class PlayerDeathHead : Component
{
    internal PhysGrabObject physGrabObject { get; set; }
    internal bool triggered { get; set; }
    internal bool inExtractionPoint { get; set; }
    internal bool inTruck { get; set; }
}

internal sealed class PlayerAvatar : Component
{
    internal Transform playerTransform { get; set; }
    internal Collider playerCollider { get; set; }
}

internal sealed class GameDirector
{
    internal static GameDirector instance { get; set; }
    internal List<PlayerAvatar> PlayerList { get; } = new List<PlayerAvatar>();
}

internal static class GameManager
{
    internal static bool Multiplayer() => Photon.Pun.PhotonNetwork.CurrentRoom != null;
}

namespace Photon.Pun
{
    internal static class PhotonNetwork
    {
        internal static object CurrentRoom;
        internal static readonly TestPlayer LocalPlayer = new TestPlayer();
        internal sealed class TestPlayer { internal int ActorNumber = 1; }
    }
}

internal static class SemiFunc
{
    internal enum itemType { other, cart, vehicle, pocket_cart }
    internal static bool Host { get; set; }
    internal static bool FailHostCheck { get; set; }
    internal static bool IsMasterClientOrSingleplayer() =>
        FailHostCheck ? throw new InvalidOperationException("host unavailable") : Host;
    internal static List<PlayerAvatar> PlayerGetAll() => null;
}
