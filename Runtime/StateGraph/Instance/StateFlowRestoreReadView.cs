// 恢复时按槽策略读取已提交帧，或凭令牌读取已定稿的候选帧和历史预览。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal interface IContextMaterializedReadSource
    {
        bool TryGetMaterializedRead(
            ulong token,
            out ContextFrameLayout layout,
            out ContextBuffer buffer,
            out StateFlowFrameHeader header,
            out ContextRevision revision,
            out ContextFrameOrigin origin);
    }

    internal readonly struct ContextRestoreReadView
    {
        private readonly ContextFrame _source;
        private readonly ContextFrameLayout _layout;
        private readonly IContextMaterializedReadSource _materializedSource;
        private readonly ulong _materializedToken;

        internal ContextRestoreReadView(
            ContextFrame source,
            ContextFrameLayout layout)
        {
            _source = source;
            _layout = source.IsAlive &&
                      layout != null &&
                      layout.IsSameInstance(source.Layout)
                ? layout
                : null;
            _materializedSource = null;
            _materializedToken = 0UL;
        }

        internal ContextRestoreReadView(
            IContextMaterializedReadSource materializedSource,
            ulong token)
        {
            _source = default;
            _layout = null;
            _materializedSource = materializedSource;
            _materializedToken = token;
        }

        internal bool IsValid =>
            TryResolve(
                out _,
                out _,
                out _,
                out _,
                out _);

        internal StateFlowFrameHeader Header =>
            TryResolve(out _, out _, out StateFlowFrameHeader header, out _, out _)
                ? header
                : default;

        internal ContextRevision Revision =>
            TryResolve(out _, out _, out _, out ContextRevision revision, out _)
                ? revision
                : default;

        internal ContextFrameOrigin Origin =>
            TryResolve(out _, out _, out _, out _, out ContextFrameOrigin origin)
                ? origin
                : default;

        internal ContextFrameLayout Layout =>
            TryResolve(out ContextFrameLayout layout, out _, out _, out _, out _)
                ? layout
                : null;

        internal bool TryRead<TValue>(
            StateSlot<TValue> slot,
            out TValue value)
        {
            value = default;
            if (!TryResolve(
                    out ContextFrameLayout layout,
                    out ContextBuffer buffer,
                    out _,
                    out _,
                    out _) ||
                !slot.IsValid ||
                !slot.IsFor(layout) ||
                slot.DenseIndex < 0 ||
                slot.DenseIndex >= layout.Slots.Count)
            {
                return false;
            }

            StateSlotDescriptor descriptor = layout.Slots[slot.DenseIndex];
            if (descriptor.SlotId != slot.SlotId ||
                descriptor.DenseIndex != slot.DenseIndex ||
                descriptor.ValueType != typeof(TValue) ||
                descriptor.ByteOffset != slot.ByteOffset ||
                descriptor.ByteSize != slot.ByteSize ||
                descriptor.ByteSize != StateFlowTypeRules.SizeOf<TValue>())
            {
                return false;
            }

            if (_materializedSource != null)
            {
                value = StateFlowTypeRules.Read<TValue>(buffer, slot.ByteOffset);
                return true;
            }

            if (descriptor.RestorePolicy == ContextRestorePolicy.Stored)
            {
                value = _source.Read(slot);
                return true;
            }

            if (descriptor.RestorePolicy == ContextRestorePolicy.ResetToDefault)
            {
                value = layout.ReadDefault(slot);
                return true;
            }

            return false;
        }

        internal bool TryRead<TValue>(
            StateSlotId slotId,
            out TValue value)
        {
            value = default;
            ContextFrameLayout layout = Layout;
            return layout != null &&
                   layout.TryResolveSlot(slotId, out StateSlot<TValue> slot) &&
                   TryRead(slot, out value);
        }

        private bool TryResolve(
            out ContextFrameLayout layout,
            out ContextBuffer buffer,
            out StateFlowFrameHeader header,
            out ContextRevision revision,
            out ContextFrameOrigin origin)
        {
            if (_materializedSource != null)
            {
                return _materializedSource.TryGetMaterializedRead(
                    _materializedToken,
                    out layout,
                    out buffer,
                    out header,
                    out revision,
                    out origin);
            }

            if (_layout != null &&
                _source.IsAlive &&
                _layout.IsSameInstance(_source.Layout))
            {
                layout = _layout;
                buffer = _source.Buffer;
                header = _source.Header;
                revision = _source.Revision;
                origin = _source.Origin;
                return true;
            }

            layout = null;
            buffer = null;
            header = default;
            revision = default;
            origin = default;
            return false;
        }
    }

    #endregion
}
