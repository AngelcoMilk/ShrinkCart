using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;

namespace ShrinkCart.BuildTools
{
    /// <summary>检查实际发行 DLL 的外部契约。清单手工维护，不能由 docs 命令随编译结果一起更新。</summary>
    internal static class PublicApiChecker
    {
        internal static void Check(BuildContext context, AssemblyModel model, Report report)
        {
            const string baseline = "PublicApi.v1.txt";
            string path = context.RepoPath("tools", "ShrinkCart.BuildTools", baseline);
            if (!File.Exists(path))
            {
                report.Fail("Missing reviewed public API baseline: " + path);
                return;
            }

            int before = report.FailureCount;
            var expected = File.ReadLines(path).Select(s => s.Trim())
                .Where(s => s.Length != 0 && !s.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
            var actual = Surface(model.Mod).ToHashSet(StringComparer.Ordinal);
            foreach (string missing in expected.Except(actual)) report.Fail("Missing public contract: " + missing);
            foreach (string added in actual.Except(expected)) report.Fail("Unreviewed public contract: " + added);
            if (report.FailureCount == before)
                report.Pass("Public signatures and enum values match " + baseline + ".");
        }

        private static IEnumerable<string> Surface(ModuleDefinition module)
        {
            yield return "assembly " + module.Assembly.Name.Name;
            foreach (TypeDefinition type in module.GetTypes().Where(AssemblyModel.IsPublicApi))
            {
                if (type.IsEnum)
                {
                    var storage = type.Fields.Single(f => f.Name == "value__");
                    var values = type.Fields.Where(f => f.IsLiteral).Select(f => f.Name + "=" + f.Constant);
                    yield return $"enum {type.FullName} : {storage.FieldType.FullName} {{ {string.Join(", ", values)} }}";
                }
                else
                {
                    bool readOnly = type.CustomAttributes.Any(a =>
                        a.AttributeType.FullName == "System.Runtime.CompilerServices.IsReadOnlyAttribute");
                    string kind = type.IsValueType ? (readOnly ? "readonly struct" : "struct") :
                        type.IsAbstract && type.IsSealed ? "static class" : "class";
                    yield return kind + " " + type.FullName;
                }

                foreach (var field in type.Fields.Where(f => f.IsPublic && !type.IsEnum))
                {
                    // BepInEx 自动生成的 PLUGIN_VERSION 随发布变化，插件元数据由 PackageChecker 另验。
                    string modifier = field.IsLiteral ? "const " : field.IsStatic ? "static " : "";
                    yield return $"{modifier}{field.FieldType.FullName} {type.FullName}.{field.Name}";
                }

                foreach (var method in type.Methods.Where(m => m.IsPublic))
                {
                    string modifier = method.IsStatic ? "static " : "";
                    var property = type.Properties.FirstOrDefault(p => p.GetMethod == method);
                    if (property != null && !method.HasParameters && method.IsGetter && method.Name == "get_" + property.Name)
                    {
                        yield return $"{modifier}{Signature(method.ReturnType)} {type.FullName}.{property.Name} {{ get; }}";
                        continue;
                    }

                    string name = method.Name;
                    if (method.HasGenericParameters) name += "`" + method.GenericParameters.Count;
                    var args = string.Join(", ", method.Parameters.Select(Parameter));
                    yield return $"{modifier}{Signature(method.ReturnType)} {type.FullName}.{name}({args})";
                }
            }
        }

        private static string Parameter(ParameterDefinition p)
        {
            string flags = p.IsOut ? "out " : p.IsIn ? "in " : "";
            return flags + Signature(p.ParameterType) + " " + p.Name + (p.IsOptional ? " = " + p.Constant : "");
        }

        private static string Signature(TypeReference type)
        {
            // 委托的泛型实参也要确认为游戏类型，不能被插件里同名的替身蒙混过关。
            foreach (TypeReference part in AssemblyModel.Flatten(type))
            {
                if (part.FullName == "PhysGrabObject" && IlWalker.AssemblyOf(part) != AssemblyModel.GameAssemblyName)
                    throw new BuildToolException("Public API must use PhysGrabObject from Assembly-CSharp.");
            }

            return type.FullName;
        }
    }
}
