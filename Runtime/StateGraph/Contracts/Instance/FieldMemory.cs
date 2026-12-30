using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using CoCoFlow.Runtime.Core;

// 标准绑定把带 Memory 标记的字段映射为激活值，实例负责在候选、提交与恢复之间转移字段。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal interface IFieldMemory
    {
        void Load(StateLogic logic);
        void Store(StateLogic logic);
    }

    internal delegate void FieldMemoryTransfer<TState>(StateLogic logic, ref TState state, bool load);

    internal sealed class FieldMemory<TLogic, TState> : StateActivationMemory, IFieldMemory
        where TLogic : StateLogic, new()
        where TState : struct
    {
        internal static readonly FieldInfo[] Fields = StateFields.Fields(typeof(TLogic), typeof(StateMemoryAttribute));
        internal static readonly TState Initial = (TState)PackValue(new TLogic(), typeof(TState), 0);
        private static readonly ulong FieldPrefix = ComputeFieldPrefix();
        internal static FieldMemoryTransfer<TState> Transfer;
        internal TState Value = Initial;

        internal static object PackValue(TLogic logic, Type type, int index) =>
            index == Fields.Length ? (object)(byte)0 :
            Activator.CreateInstance(type, Fields[index].GetValue(logic),
                PackValue(logic, type.GetField("Item2").FieldType, index + 1));

        public void Load(StateLogic logic) => Transfer(logic, ref Value, true);
        public void Store(StateLogic logic) => Transfer(logic, ref Value, false);

        private static ulong ComputeFieldPrefix()
        {
            ulong hash = FrozenConfigHash.OffsetBasis;
            foreach (var field in Fields)
                FrozenConfigHash.AddScalar(ref hash, typeof(string), field.Name);
            return hash;
        }

        internal static ulong Fingerprint(FieldMemory<TLogic, TState> memory)
        {
            ulong hash = FieldPrefix;
            if (StateFlowTypeRules.ContainsReferences<TState>())
            {
                FrozenConfigHash.AddScalar(ref hash, typeof(TState), memory.Value);
                return FrozenConfigHash.Complete(hash);
            }
            foreach (byte value in MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref memory.Value, 1)))
                FrozenConfigHash.AddWidenedByte(ref hash, value);
            return FrozenConfigHash.Complete(hash);
        }

        internal sealed class Binding : IActivationMemoryStateBinding<FieldMemory<TLogic, TState>, TState>
        {
            public ulong SemanticFingerprint => Fingerprint(new FieldMemory<TLogic, TState>());
            public bool TryCapture(FieldMemory<TLogic, TState> memory, out TState state, out CoCoDiagnostic diagnostic)
            {
                state = memory.Value;
                diagnostic = CoCoDiagnostic.None;
                return true;
            }

            public bool TryPrepareRestore(in TState state, FieldMemory<TLogic, TState> memory, out CoCoDiagnostic diagnostic)
            {
                memory.Value = state;
                diagnostic = CoCoDiagnostic.None;
                return true;
            }
        }
    }

    #endregion
}
