using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("CoCoFlow.Runtime.StateGraph.Contracts")]

// 集合按值传递。字段顺序、可空标记和实际长度同时用于快照与读档校验。
namespace CoCoFlow.Runtime.Core
{
    internal sealed class CoCoDataValue
    {
        private static readonly ConcurrentDictionary<Type, CoCoDataValue> Cache = new ConcurrentDictionary<Type, CoCoDataValue>();
        private readonly Type _type;
        private readonly FieldInfo[] _fields;
        private readonly CoCoDataValue[] _members;
        private readonly CoCoDataValue _element;
        private readonly bool _optional;
        internal readonly bool Variable;
        internal readonly string Schema;

        internal static Type Element(Type type) =>
            type.IsArray && type.IsSZArray ? type.GetElementType() :
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

        internal static CoCoDataValue For(Type type, string path = null)
        {
            if (Cache.TryGetValue(type, out var value)) return value;
            return Cache.GetOrAdd(type, new CoCoDataValue(type, path ?? type.Name, new HashSet<Type>()));
        }

        internal static bool Supports(Type type)
        {
            if (type == null) return false;
            try { For(type); return true; }
            catch (ArgumentException) { return false; }
        }

        private CoCoDataValue(Type type, string path, HashSet<Type> stack)
        {
            _type = Nullable.GetUnderlyingType(type) ?? type;
            _optional = _type != type || !type.IsValueType;
            Schema = type.Assembly.GetName().Name + "/" + type.FullName;
            if (!stack.Add(type) || type.IsPointer || type.IsByRef || type.IsByRefLike ||
                type.ContainsGenericParameters || _type == typeof(IntPtr) || _type == typeof(UIntPtr) || type == typeof(void))
                throw Invalid();
            if (Element(type) is Type element)
            {
                if (Element(element) != null) throw Invalid();
                _element = new CoCoDataValue(element, path + "[]", stack);
                Schema += "[" + _element.Schema + "]";
                Variable = true;
            }
            else if (_type == typeof(string)) Variable = true;
            else if (!_type.IsValueType) throw Invalid();
            else if (!_type.IsPrimitive && !_type.IsEnum && _type != typeof(decimal))
            {
                _fields = _type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
                _members = new CoCoDataValue[_fields.Length];
                for (int i = 0; i < _fields.Length; i++)
                {
                    var field = _fields[i];
                    var member = new CoCoDataValue(field.FieldType, path + "." + field.Name, stack);
                    _members[i] = member;
                    Variable |= member.Variable;
                    Schema += "|" + field.Name + ":" + member.Schema;
                }
            }
            stack.Remove(type);
            ArgumentException Invalid() => new ArgumentException($"Unsupported data field {path} ({type}).");
        }

        internal static T Copy<T>(T value)
        {
            if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>() || typeof(T) == typeof(string)) return value;
            var shape = For(typeof(T));
            return (T)shape.Decode(shape.Encode(value));
        }

        internal byte[] Encode(object value)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            Write(writer, value);
            return stream.ToArray();
        }

        internal object Decode(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, false);
            using var reader = new BinaryReader(stream);
            object value = Read(reader);
            if (stream.Position != stream.Length) throw new InvalidDataException(Schema);
            return value;
        }

        private void Write(BinaryWriter w, object value)
        {
            if (_optional)
            {
                w.Write(value != null);
                if (value == null) return;
            }
            if (_element != null)
            {
                var list = (IList)value;
                w.Write(list.Count);
                foreach (var item in list) _element.Write(w, item);
            }
            else if (_fields != null)
            {
                if (_fields.Length == 0) w.Write((byte)0);
                for (int i = 0; i < _fields.Length; i++) _members[i].Write(w, _fields[i].GetValue(value));
            }
            else if (value is string text)
            {
                w.Write(text.Length);
                foreach (char c in text) w.Write((ushort)c);
            }
            else
            {
                if (_type.IsEnum) value = Convert.ChangeType(value, Enum.GetUnderlyingType(_type));
                switch (value)
                {
                    case bool v: w.Write(v); break;
                    case byte v: w.Write(v); break;
                    case sbyte v: w.Write(v); break;
                    case char v: w.Write((ushort)v); break;
                    case short v: w.Write(v); break;
                    case ushort v: w.Write(v); break;
                    case int v: w.Write(v); break;
                    case uint v: w.Write(v); break;
                    case long v: w.Write(v); break;
                    case ulong v: w.Write(v); break;
                    case float v: w.Write(v); break;
                    case double v: w.Write(v); break;
                    case decimal v: w.Write(v); break;
                    default: throw new InvalidDataException(Schema);
                }
            }
        }

        private object Read(BinaryReader r)
        {
            bool Flag() => r.ReadByte() switch { 0 => false, 1 => true, _ => throw new InvalidDataException() };
            if (_optional && !Flag()) return null;
            if (_element != null || _type == typeof(string))
            {
                int count = r.ReadInt32();
                if (count < 0 || count > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException();
                if (_element == null)
                {
                    var chars = new char[count];
                    for (int i = 0; i < count; i++) chars[i] = (char)r.ReadUInt16();
                    return new string(chars);
                }
                var items = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(Element(_type)));
                for (int i = 0; i < count; i++) items.Add(_element.Read(r));
                if (!_type.IsArray) return items;
                Array array = Array.CreateInstance(Element(_type), count);
                items.CopyTo(array, 0);
                return array;
            }
            if (_fields != null)
            {
                object result = Activator.CreateInstance(_type);
                if (_fields.Length == 0 && r.ReadByte() != 0) throw new InvalidDataException();
                for (int i = 0; i < _fields.Length; i++) _fields[i].SetValue(result, _members[i].Read(r));
                return result;
            }
            object scalar = Type.GetTypeCode(_type) switch
            {
                TypeCode.Boolean => Flag(), TypeCode.Byte => r.ReadByte(), TypeCode.SByte => r.ReadSByte(),
                TypeCode.Char => (char)r.ReadUInt16(), TypeCode.Int16 => r.ReadInt16(), TypeCode.UInt16 => r.ReadUInt16(),
                TypeCode.Int32 => r.ReadInt32(), TypeCode.UInt32 => r.ReadUInt32(), TypeCode.Int64 => r.ReadInt64(),
                TypeCode.UInt64 => r.ReadUInt64(), TypeCode.Single => r.ReadSingle(), TypeCode.Double => r.ReadDouble(),
                TypeCode.Decimal => r.ReadDecimal(), _ => throw new InvalidDataException()
            };
            return _type.IsEnum ? Enum.ToObject(_type, scalar) : scalar;
        }
    }
}
