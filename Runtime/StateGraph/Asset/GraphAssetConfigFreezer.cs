using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoCoFlow.Core;
using CoCoFlow.StateGraph;
using UnityEngine;

// 编译 Unity 节点前检查托管配置并计算内容指纹，再通过目录中的 freezer 产生纯配置快照。
namespace CoCoFlow.Runtime.StateGraph
{
    /// <summary>在读取 Unity 托管配置后计算内容指纹并生成纯配置快照。</summary>
    internal sealed class GraphAssetConfigFreezer
    {
        #region Internal Logic
        private readonly GraphDescriptorCatalog catalog;

        internal GraphAssetConfigFreezer(GraphDescriptorCatalog catalog)
        {
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        internal static ulong ComputeAuthoringFingerprint(object source)
        {
            var builder = new AuthoringFingerprintBuilder();
            builder.AddValue(source?.GetType(), source);
            return builder.Fingerprint;
        }

        internal bool TryFreezeState(
            StateDescriptorId descriptorId,
            StateConfig source,
            GraphDiagnosticLocation location,
            out FrozenConfigSnapshot snapshot,
            out GraphDiagnostic diagnostic)
        {
            if (!TryValidateAuthoringConfig(source, out CoCoDiagnostic validationDiagnostic))
            {
                snapshot = null;
                diagnostic = new GraphDiagnostic(validationDiagnostic, location);
                return false;
            }

            if (!catalog.TryFreezeStateConfig(
                    descriptorId,
                    source,
                    out snapshot,
                    out CoCoDiagnostic freezeDiagnostic))
            {
                diagnostic = new GraphDiagnostic(freezeDiagnostic, location);
                return false;
            }

            if (snapshot == null || !snapshot.IsValid)
            {
                snapshot = null;
                diagnostic = Error(location, "State config freezer returned an invalid frozen snapshot.");
                return false;
            }

            diagnostic = default;
            return true;
        }

        // FieldConfig 将 null、decimal 等值编码成条目。手写 StateConfig 的原生 Unity 字段还需能随资产往返。
        private static bool TryValidateAuthoringConfig(StateConfig source, out CoCoDiagnostic diagnostic)
        {
            diagnostic = CoCoDiagnostic.None;
            if (source == null) return true;
            try
            {
                Type type = source.GetType();
                ValidateStoredType(type, type.Name);
                ValidateStoredValue(type, source, type.Name);
                return true;
            }
            catch (ArgumentException exception)
            {
                diagnostic = AuthoringError(exception.Message);
                return false;
            }
        }

        private static void ValidateStoredType(Type type, string path)
        {
            if (IsAllowedScalar(type)) return;
            if (CoCoDataValue.Element(type) is Type element)
            {
                ValidateStoredType(element, path + "[]");
                return;
            }

            if (!type.IsSerializable || type.IsEnum || IsTopologyId(type) ||
                type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true ||
                type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length != 0)
                throw new ArgumentException($"Unsupported serialized Config field {path} ({type}).");

            foreach (var field in GetSerializableFields(type))
            {
                string child = path + "." + field.Name;
                // 只有节点的 StateConfig 本身由 SerializeReference 承载，内部数据不依赖对象身份。
                if (!IsSerializedDataField(field) || field.IsDefined(typeof(SerializeReference), true))
                    throw new ArgumentException($"Config field {child} must be serialized by value.");
                CoCoDataValue.For(field.FieldType, child);
                ValidateStoredType(field.FieldType, child);
            }
        }

        private static void ValidateStoredValue(Type type, object value, string path)
        {
            if (value == null)
                throw new ArgumentException($"Config field {path} cannot preserve null as a raw Unity field. Use FieldConfig.");
            if (IsAllowedScalar(type)) return;
            if (CoCoDataValue.Element(type) is Type element)
            {
                if (value.GetType() != type)
                    throw new ArgumentException($"Config field {path} requires the declared collection type.");
                var items = (IList)value;
                for (int index = 0; index < items.Count; index++)
                    ValidateStoredValue(element, items[index], path + "[" + index + "]");
                return;
            }

            foreach (var field in GetSerializableFields(type))
                ValidateStoredValue(field.FieldType, field.GetValue(value), path + "." + field.Name);
        }

        private static IEnumerable<FieldInfo> GetSerializableFields(Type type)
        {
            var hierarchy = new Stack<Type>();
            for (Type current = type; current != null && current != typeof(object); current = current.BaseType)
            {
                hierarchy.Push(current);
            }

            while (hierarchy.Count > 0)
            {
                Type current = hierarchy.Pop();
                FieldInfo[] fields = current.GetFields(
                    BindingFlags.Instance |
                    BindingFlags.Public |
                    BindingFlags.NonPublic |
                    BindingFlags.DeclaredOnly);
                Array.Sort(fields, (left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
                foreach (FieldInfo field in fields)
                {
                    if (field.IsStatic)
                    {
                        continue;
                    }

                    yield return field;
                }
            }
        }

        private static bool IsSerializedDataField(FieldInfo field)
        {
            return !field.IsNotSerialized &&
                   !field.IsInitOnly &&
                   (field.IsPublic ||
                    field.IsDefined(typeof(SerializeField), true));
        }

        private static bool IsAllowedScalar(Type type)
        {
            return IsSupportedEnum(type) ||
                   type == typeof(bool) ||
                   type == typeof(byte) ||
                   type == typeof(sbyte) ||
                   type == typeof(short) ||
                   type == typeof(ushort) ||
                   type == typeof(int) ||
                   type == typeof(uint) ||
                   type == typeof(long) ||
                   type == typeof(ulong) ||
                   type == typeof(float) ||
                   type == typeof(double) ||
                   type == typeof(char) ||
                   type == typeof(string);
        }

        private static bool IsSupportedEnum(Type type)
        {
            if (!type.IsEnum)
            {
                return false;
            }

            Type underlyingType = Enum.GetUnderlyingType(type);
            return underlyingType != typeof(long) && underlyingType != typeof(ulong);
        }

        private static bool IsList(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

        private static bool IsUnityType(Type type)
        {
            string assemblyName = type.Assembly.GetName().Name;
            return assemblyName.StartsWith("Unity.", StringComparison.Ordinal) ||
                   assemblyName.StartsWith("UnityEngine", StringComparison.Ordinal) ||
                   assemblyName.StartsWith("UnityEditor", StringComparison.Ordinal);
        }

        private static bool IsTopologyId(Type type) =>
            type == typeof(GraphId) ||
            type == typeof(LayerId) ||
            type == typeof(StateId) ||
            type == typeof(TransitionId);

        private static GraphDiagnostic Error(
            GraphDiagnosticLocation location,
            string message) =>
            new GraphDiagnostic(AuthoringError(message), location);

        private static CoCoDiagnostic AuthoringError(string message) =>
            CoCoDiagnostic.Error(
                CoCoDiagnosticDomain.State,
                CoCoDiagnosticCode.InvalidAuthoringDependency,
                message);

        /// <summary>在计算配置对象图时按对象身份辨别共享引用。</summary>
        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            internal static readonly ReferenceComparer Instance = new ReferenceComparer();

            public new bool Equals(object left, object right) => ReferenceEquals(left, right);
            public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
        }

        /// <summary>按确定顺序把可编辑配置的字段和值纳入内容指纹。</summary>
        private sealed class AuthoringFingerprintBuilder
        {
            private const ulong Offset = 14695981039346656037UL;
            private const ulong Prime = 1099511628211UL;

            private readonly Dictionary<object, int> referenceOrdinals =
                new Dictionary<object, int>(ReferenceComparer.Instance);
            private ulong hash = Offset;

            internal ulong Fingerprint => hash == 0UL ? Offset : hash;

            internal void AddValue(Type declaredType, object value)
            {
                Add(0xA0UL);
                AddType(declaredType);
                if (value == null)
                {
                    Add(0xA1UL);
                    return;
                }

                Type valueType = value.GetType();
                AddType(valueType);
                if (IsAllowedScalar(valueType))
                {
                    Add(0xA2UL);
                    AddScalar(valueType, value);
                    return;
                }

                if (!valueType.IsValueType)
                {
                    if (referenceOrdinals.TryGetValue(value, out int ordinal))
                    {
                        Add(0xA3UL);
                        Add(ordinal);
                        return;
                    }

                    referenceOrdinals.Add(value, referenceOrdinals.Count);
                }

                if (valueType.IsArray)
                {
                    AddArray(valueType, (Array)value);
                    return;
                }

                if (IsList(valueType))
                {
                    AddList(valueType, (IList)value);
                    return;
                }

                if (IsForbiddenValueType(valueType))
                {

                    Add(0xAFUL);
                    return;
                }

                Add(0xA4UL);
                FieldInfo[] fields;
                try
                {
                    fields = ToArray(GetSerializableFields(valueType));
                }
                catch (Exception exception)
                {
                    Add(0xAEUL);
                    AddType(exception.GetType());
                    return;
                }

                Add(fields.Length);
                foreach (FieldInfo field in fields)
                {
                    AddType(field.DeclaringType);
                    Add(field.Name);
                    AddType(field.FieldType);
                    try
                    {
                        AddValue(field.FieldType, field.GetValue(value));
                    }
                    catch (Exception exception)
                    {
                        Add(0xADUL);
                        AddType(exception.GetType());
                    }
                }
            }

            private void AddArray(Type arrayType, Array array)
            {
                Add(0xA5UL);
                Add(array.Rank);
                for (int dimension = 0; dimension < array.Rank; dimension++)
                {
                    Add(array.GetLength(dimension));
                }

                Type elementType = arrayType.GetElementType();
                foreach (object item in array)
                {
                    AddValue(elementType, item);
                }
            }

            private void AddList(Type listType, IList list)
            {
                Add(0xA6UL);
                Add(list.Count);
                Type elementType = listType.GetGenericArguments()[0];
                foreach (object item in list)
                {
                    AddValue(elementType, item);
                }
            }

            private void AddScalar(Type type, object value)
            {
                if (type.IsEnum)
                {
                    Type underlyingType = Enum.GetUnderlyingType(type);
                    AddType(underlyingType);
                    switch (Type.GetTypeCode(underlyingType))
                    {
                        case TypeCode.SByte:
                        case TypeCode.Int16:
                        case TypeCode.Int32:
                        case TypeCode.Int64:
                            Add(unchecked((ulong)Convert.ToInt64(value)));
                            return;
                        default:
                            Add(Convert.ToUInt64(value));
                            return;
                    }
                }

                switch (value)
                {
                    case bool boolValue:
                        Add(boolValue ? 1UL : 0UL);
                        break;
                    case byte byteValue:
                        Add(byteValue);
                        break;
                    case sbyte sbyteValue:
                        Add(unchecked((ulong)sbyteValue));
                        break;
                    case short shortValue:
                        Add(unchecked((ulong)shortValue));
                        break;
                    case ushort ushortValue:
                        Add(ushortValue);
                        break;
                    case int intValue:
                        Add(unchecked((ulong)intValue));
                        break;
                    case uint uintValue:
                        Add(uintValue);
                        break;
                    case long longValue:
                        Add(unchecked((ulong)longValue));
                        break;
                    case ulong ulongValue:
                        Add(ulongValue);
                        break;
                    case float floatValue:
                        Add(unchecked((ulong)BitConverter.ToInt32(
                            BitConverter.GetBytes(floatValue),
                            0)));
                        break;
                    case double doubleValue:
                        Add(unchecked((ulong)BitConverter.DoubleToInt64Bits(doubleValue)));
                        break;
                    case char charValue:
                        Add(charValue);
                        break;
                    case string stringValue:
                        Add(stringValue);
                        break;
                }
            }

            private static bool IsForbiddenValueType(Type type)
            {
                return typeof(UnityEngine.Object).IsAssignableFrom(type) ||
                       IsUnityType(type) ||
                       typeof(Delegate).IsAssignableFrom(type) ||
                       typeof(IDictionary).IsAssignableFrom(type) ||
                       IsTopologyId(type) ||
                       (type.Namespace != null &&
                        type.Namespace.StartsWith("System", StringComparison.Ordinal)) ||
                       !type.IsSerializable;
            }

            private static FieldInfo[] ToArray(IEnumerable<FieldInfo> fields)
            {
                var result = new List<FieldInfo>();
                foreach (FieldInfo field in fields)
                {
                    result.Add(field);
                }

                return result.ToArray();
            }

            private void AddType(Type type)
            {
                if (type == null)
                {
                    Add(0UL);
                    return;
                }

                Add(GraphTypeIdentity.AssemblyName(type));
                Add(GraphTypeIdentity.FullName(type));
            }

            private void Add(string value)
            {
                if (value == null)
                {
                    Add(-1);
                    return;
                }

                Add(value.Length);
                foreach (char character in value)
                {
                    Add(character);
                }
            }

            private void Add(int value) => Add(unchecked((ulong)value));

            private void Add(ulong value)
            {
                for (int byteIndex = 0; byteIndex < sizeof(ulong); byteIndex++)
                {
                    hash ^= (byte)(value >> (byteIndex * 8));
                    hash *= Prime;
                }
            }
        }
        #endregion
    }
}
