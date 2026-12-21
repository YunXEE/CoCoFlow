using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: InternalsVisibleTo("CoCoFlow.Runtime.StateGraph.Contracts")]

// 集合按值传递。字段顺序、可空标记和实际长度同时用于快照与读档校验。
namespace CoCoFlow.Runtime.Core
{
    #region Internal Logic

    internal sealed class CoCoDataValue
    {
        private static readonly ConcurrentDictionary<Type, CoCoDataValue> Cache = new ConcurrentDictionary<Type, CoCoDataValue>();
        private readonly Type _type;
        private readonly (FieldInfo Field, CoCoDataValue Member)[] _members;
        private readonly CoCoDataValue _element;
        private readonly bool _optional;
        private readonly int _fixedBytes;
        private readonly int _elementBytes;
        internal readonly bool Variable;
        internal readonly string Schema;

        internal static Type Element(Type type) =>
            type.IsArray && type.IsSZArray ? type.GetElementType() :
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

        internal static CoCoDataValue For(Type type, string path = null) =>
            Cache.GetOrAdd(type, static (key, name) => new CoCoDataValue(key, name ?? key.Name, new HashSet<Type>()), path);

        internal static bool Supports(Type type)
        {
            if (type == null) return false;
            try { For(type); return true; }
            catch (ArgumentException) { return false; }
        }

        private CoCoDataValue(Type type, string path, HashSet<Type> stack, FixedBufferAttribute buffer = null)
        {
            _type = Nullable.GetUnderlyingType(type) ?? type;
            _optional = _type != type || !type.IsValueType;
            Schema = type.Assembly.GetName().Name + "/" + type.FullName;
            if (!stack.Add(type) || type.IsPointer || type.IsByRef || type.IsByRefLike ||
                type.ContainsGenericParameters || _type == typeof(IntPtr) || _type == typeof(UIntPtr) || type == typeof(void))
                throw Invalid();
            if (buffer != null)
            {
                // fixed 的生成类型只公开第一个元素。按声明长度核对布局后复制整个缓冲区。
                var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (!type.IsValueType || !type.IsDefined(typeof(UnsafeValueTypeAttribute), false) ||
                    fields.Length != 1 || fields[0].FieldType != buffer.ElementType ||
                    !buffer.ElementType.IsPrimitive || buffer.Length <= 0) throw Invalid();
                _elementBytes = Buffer.ByteLength(Array.CreateInstance(buffer.ElementType, 1));
                _fixedBytes = type.StructLayoutAttribute.Size;
                if (_fixedBytes != (long)buffer.Length * _elementBytes) throw Invalid();
                Schema += "|" + buffer.ElementType.FullName + "[" + buffer.Length + "]";
            }
            else if (Element(type) is Type element)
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
                _members = _type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .OrderBy(f => f.Name, StringComparer.Ordinal)
                    .Select(f => (f, new CoCoDataValue(f.FieldType, path + "." + f.Name, stack,
                        f.GetCustomAttribute<FixedBufferAttribute>()))).ToArray();
                foreach (var (field, member) in _members)
                {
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

        private void CopyFixedBuffer(object value, byte[] bytes, bool decode)
        {
            if (bytes.Length != _fixedBytes) throw new InvalidDataException(Schema);
            var pin = GCHandle.Alloc(value, GCHandleType.Pinned);
            try
            {
                if (!decode) Marshal.Copy(pin.AddrOfPinnedObject(), bytes, 0, _fixedBytes);
                if (!BitConverter.IsLittleEndian && _elementBytes > 1)
                    for (int offset = 0; offset < _fixedBytes; offset += _elementBytes)
                        Array.Reverse(bytes, offset, _elementBytes);
                if (decode) Marshal.Copy(bytes, 0, pin.AddrOfPinnedObject(), _fixedBytes);
            }
            finally { pin.Free(); }
        }

        private void Write(BinaryWriter w, object value)
        {
            if (_optional)
            {
                w.Write(value != null);
                if (value == null) return;
            }
            if (_fixedBytes != 0)
            {
                var bytes = new byte[_fixedBytes];
                CopyFixedBuffer(value, bytes, false);
                w.Write(bytes);
            }
            else if (_element != null)
            {
                var list = (IList)value;
                w.Write(list.Count);
                foreach (var item in list) _element.Write(w, item);
            }
            else if (_members != null)
            {
                if (_members.Length == 0) w.Write((byte)0);
                foreach (var (field, member) in _members) member.Write(w, field.GetValue(value));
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
            if (_fixedBytes != 0)
            {
                object buffer = Activator.CreateInstance(_type);
                CopyFixedBuffer(buffer, r.ReadBytes(_fixedBytes), true);
                return buffer;
            }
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
            if (_members != null)
            {
                object result = Activator.CreateInstance(_type);
                if (_members.Length == 0 && r.ReadByte() != 0) throw new InvalidDataException();
                foreach (var (field, member) in _members) field.SetValue(result, member.Read(r));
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

    #endregion
}
