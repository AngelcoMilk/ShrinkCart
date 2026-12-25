using System;

namespace ShrinkCart.Domain
{
    /// <summary>游戏对象名称的规范化与解析（敌人球按名称区分体型）。</summary>
    internal static class ObjectNames
    {
        /// <summary>去掉 "Valuable " 前缀与 "(Clone)" 后缀，例如 "Valuable Enemy - Small(Clone)" → "Enemy - Small"。</summary>
        internal static ReadOnlySpan<char> Clean(string name)
        {
            // 格式正常时只切片。模组名里嵌入或重复标记时保留旧版 Replace 的行为。
            const string prefix = "Valuable ";
            const string suffix = "(Clone)";
            ReadOnlySpan<char> value = name.AsSpan();
            if (value.StartsWith(prefix.AsSpan())) value = value.Slice(prefix.Length);
            if (value.EndsWith(suffix.AsSpan())) value = value.Slice(0, value.Length - suffix.Length);
            if (value.IndexOf(prefix.AsSpan()) >= 0 || value.IndexOf(suffix.AsSpan()) >= 0)
            {
                return name.Replace(prefix, string.Empty).Replace(suffix, string.Empty).Trim().AsSpan();
            }

            return value.Trim();
        }

        /// <summary>解析敌人球名称 "Enemy - Small/Medium/Big/Berserker"（大小写不敏感）。</summary>
        internal static bool TryParseEnemyOrb(ReadOnlySpan<char> cleanName, out ShrinkCategory category)
        {
            category = ShrinkCategory.Fallback;
            if (!cleanName.StartsWith("Enemy".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int dash = cleanName.IndexOf('-');
            if (dash < 0)
            {
                return false;
            }

            ReadOnlySpan<char> size = cleanName.Slice(dash + 1);
            int next = size.IndexOf('-');
            size = (next < 0 ? size : size.Slice(0, next)).Trim();
            if (size.Equals("Small".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                category = ShrinkCategory.EnemyOrbSmall;
                return true;
            }

            if (size.Equals("Medium".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                category = ShrinkCategory.EnemyOrbMedium;
                return true;
            }

            if (size.Equals("Big".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                category = ShrinkCategory.EnemyOrbBig;
                return true;
            }

            if (size.Equals("Berserker".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                category = ShrinkCategory.EnemyOrbBerserker;
                return true;
            }

            return false;
        }
    }
}
