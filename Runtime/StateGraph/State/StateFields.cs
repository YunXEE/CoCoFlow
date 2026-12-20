using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CoCoFlow.Runtime.Core;

// 标准绑定与图编辑器共用字段筛选、配置路径及集合构造规则，确定哪些字段能够写入图节点。
namespace CoCoFlow.Runtime.StateGraph
{
    /// <summary>供标准绑定和节点编辑器识别可配置字段、记忆字段与可冻结的集合。</summary>
    internal static class StateFields
    {
        #region Internal Logic
        internal static FieldInfo[] Fields(Type logic, Type attribute) => logic
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(field => field.IsDefined(attribute, false)).OrderBy(field => field.Name, StringComparer.Ordinal).ToArray();

        internal static Type StoredType(Type logic)
        {
            Type stored = typeof(byte);
            foreach (var field in Fields(logic, typeof(StateMemoryAttribute)).Reverse())
                stored = typeof(ValueTuple<,>).MakeGenericType(field.FieldType, stored);
            return stored;
        }

        internal static bool IsConfigScalar(Type type) =>
            type.IsPrimitive || type.IsEnum || type == typeof(decimal) || type == typeof(string);

        internal static Type ConfigElementType(Type type) => CoCoDataValue.Element(type);

        internal static FieldInfo[] ConfigMembers(Type type) => type
            .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .OrderBy(field => field.Name, StringComparer.Ordinal).ToArray();

        internal static bool IsConfigType(Type type)
        {
            try { ValidateConfigType(type, type.Name); return true; }
            catch (ArgumentException) { return false; }
        }

        internal static void ValidateConfigType(Type type, string path)
        {
            CoCoDataValue.For(type, path);
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (IsConfigScalar(type)) return;
            if (ConfigElementType(type) is Type element)
            {
                ValidateConfigType(element, path + "[]");
                return;
            }

            var fields = ConfigMembers(type);
            if (fields.Length == 0) throw new ArgumentException("Empty Config struct: " + path);
            foreach (var field in fields)
            {
                string child = path + "." + field.Name;
                if (!field.IsPublic || field.IsInitOnly) throw new ArgumentException("Config field must be writable: " + child);
                ValidateConfigType(field.FieldType, child);
            }
        }

        internal static IList CreateConfigCollection(Type type, int count)
        {
            Type element = ConfigElementType(type);
            var result = type.IsArray ? Array.CreateInstance(element, count) : (IList)Activator.CreateInstance(type);
            if (element == typeof(string) && type.IsArray)
                Array.Fill((string[])result, string.Empty);
            if (!type.IsArray)
                for (int i = 0; i < count; i++) result.Add(element == typeof(string) ? string.Empty : Activator.CreateInstance(element));
            return result;
        }

        internal static IEnumerable<string> ConfigPaths(Type type, string prefix = "")
        {
            var fields = prefix.Length == 0 ? Fields(type, typeof(StateConfigAttribute)) :
                ConfigMembers(type);
            foreach (var field in fields)
            {
                string path = prefix + field.Name;
                if (Nullable.GetUnderlyingType(field.FieldType) != null || IsConfigScalar(field.FieldType) || ConfigElementType(field.FieldType) != null || !IsConfigType(field.FieldType))
                    yield return path;
                else
                    foreach (string child in ConfigPaths(field.FieldType, path + "."))
                        yield return child;
            }
        }

        internal static object ReadPath(object owner, string path)
        {
            foreach (string name in path.Split('.'))
                owner = owner.GetType().GetField(name).GetValue(owner);
            return owner;
        }
        #endregion
    }
}
