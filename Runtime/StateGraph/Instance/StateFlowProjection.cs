using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;

// 按回溯或存档的投影规则编解码 Context 帧，并校验恢复来源。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal readonly struct ProjectionRestoreSource
    {
        public ProjectionRestoreSource(
            GraphInstanceId graphInstanceId,
            TimelineId timelineId,
            ClockDomainId clockDomainId,
            ExecutionSequence executionSequence,
            TimelineEpoch timelineEpoch,
            TimelineTick tick,
            ContextRevision revision)
        {
            GraphInstanceId = graphInstanceId;
            TimelineId = timelineId;
            ClockDomainId = clockDomainId;
            ExecutionSequence = executionSequence;
            TimelineEpoch = timelineEpoch;
            Tick = tick;
            Revision = revision;
        }

        public GraphInstanceId GraphInstanceId { get; }
        public TimelineId TimelineId { get; }
        public ClockDomainId ClockDomainId { get; }
        public ExecutionSequence ExecutionSequence { get; }
        public TimelineEpoch TimelineEpoch { get; }
        public TimelineTick Tick { get; }
        public ContextRevision Revision { get; }
        public bool IsValid => GraphInstanceId.IsValid && TimelineId.IsValid &&
                               ClockDomainId.IsValid && Revision.IsValid;
    }

    internal sealed class ContextProjectionCodec
    {
        private const uint Magic = 0x43434650U;
        private const uint FormatVersion = 2U;
        private const int HeaderSize = 108;
        private const int EntryHeaderSize = 48;

        private readonly ContextFrameLayout _layout;
        private readonly ContextCodecRegistry _registry;
        private readonly ProjectionSlotBinding[] _bindings;

        private ContextProjectionCodec(
            ContextFrameLayout layout,
            ContextCodecRegistry registry,
            ContextProjection projection,
            ProjectionSlotBinding[] bindings,
            int maxEncodedSize)
        {
            _layout = layout;
            _registry = registry;
            Projection = projection;
            _bindings = bindings;
            MaxEncodedSize = maxEncodedSize;
        }

        public ContextFrameLayout Layout => _layout;
        public ContextProjection Projection { get; }
        public int MaxEncodedSize { get; }

        public static bool TryCreate(
            ContextFrameLayout layout,
            ContextCodecRegistry registry,
            ContextProjection projection,
            out ContextProjectionCodec codec,
            out CoCoDiagnosticCode diagnosticCode)
        {
            if (layout == null ||
                (projection != ContextProjection.Temporal &&
                 projection != ContextProjection.Durable))
            {
                codec = null;
                diagnosticCode = CoCoDiagnosticCode.InvalidFrameLayout;
                return false;
            }

            if (registry == null || !registry.IsFrozen)
            {
                codec = null;
                diagnosticCode = CoCoDiagnosticCode.RegistryNotFrozen;
                return false;
            }

            if (!layout.HasProjectionDependencyClosure(projection))
            {
                codec = null;
                diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                return false;
            }

            var bindings = new List<ProjectionSlotBinding>();
            long maxEncodedSize = HeaderSize;
            for (int index = 0; index < layout.Slots.Count; index++)
            {
                StateSlotDescriptor slot = layout.Slots[index];
                if ((slot.Projection & projection) == 0 ||
                    slot.RestorePolicy != ContextRestorePolicy.Stored)
                {
                    continue;
                }

                IContextValueCodecAdapter adapter = null;
                int maxValueSize = slot.ByteSize;
                if (slot.Codec.UsesCustomCodec)
                {
                    if (!registry.TryResolve(
                            slot.Codec,
                            slot.ValueType,
                            out adapter,
                            out diagnosticCode))
                    {
                        codec = null;
                        return false;
                    }

                    maxValueSize = adapter.MaxEncodedSize;
                }

                maxEncodedSize += EntryHeaderSize + (long)maxValueSize;
                if (maxEncodedSize > int.MaxValue)
                {
                    codec = null;
                    diagnosticCode = CoCoDiagnosticCode.InvalidFrameLayout;
                    return false;
                }

                bindings.Add(new ProjectionSlotBinding(slot, adapter, maxValueSize));
            }

            codec = new ContextProjectionCodec(
                layout,
                registry,
                projection,
                bindings.ToArray(),
                (int)maxEncodedSize);
            diagnosticCode = CoCoDiagnosticCode.None;
            return true;
        }

        internal int RequiredSize(ContextBuffer buffer)
        {
            int size = MaxEncodedSize;
            if (buffer.Variable)
                foreach (var binding in _bindings)
                    if (binding.Variable) size = checked(size + buffer.Payload(binding.Slot.ByteOffset).Length);
            return size;
        }

        public bool TryEncode(
            ContextFrame frame,
            Span<byte> destination,
            out int bytesWritten,
            out CoCoDiagnosticCode diagnosticCode)
        {
            bytesWritten = 0;
            if (!frame.IsAlive || !_layout.IsSameInstance(frame.Layout) ||
                !frame.Header.HasExactLayoutIdentity ||
                !_layout.HasExactIdentity(
                    frame.Header.LayoutId,
                    frame.Header.LayoutVersion,
                    frame.Header.LayoutSchemaHash))
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidFrameHandle;
                return false;
            }

            return TryEncodeCore(
                frame.Header,
                frame.Revision,
                frame.Buffer,
                destination,
                out bytesWritten,
                out diagnosticCode);
        }

        internal bool TryEncodeFinalized(
            StateFlowFrameHeader header,
            ContextRevision revision,
            ContextBuffer buffer,
            Span<byte> destination,
            out int bytesWritten,
            out CoCoDiagnosticCode diagnosticCode)
        {
            bytesWritten = 0;
            if (buffer == null ||
                buffer.Length != _layout.ByteSize ||
                !header.IsValid ||
                header.Identity.Kind != StateFlowFrameKind.Context ||
                !header.HasExactLayoutIdentity ||
                !_layout.HasExactIdentity(
                    header.LayoutId,
                    header.LayoutVersion,
                    header.LayoutSchemaHash) ||
                !revision.IsValid)
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidFrameHandle;
                return false;
            }

            return TryEncodeCore(
                header,
                revision,
                buffer,
                destination,
                out bytesWritten,
                out diagnosticCode);
        }

        private bool TryEncodeCore(
            StateFlowFrameHeader header,
            ContextRevision revision,
            ContextBuffer buffer,
            Span<byte> destination,
            out int bytesWritten,
            out CoCoDiagnosticCode diagnosticCode)
        {
            bytesWritten = 0;
            if (destination.Length < RequiredSize(buffer))
            {
                diagnosticCode = CoCoDiagnosticCode.CommitPreparationFailed;
                return false;
            }

            int cursor = 0;
            StateFlowBinary.WriteUInt32(destination, ref cursor, Magic);
            StateFlowBinary.WriteUInt32(destination, ref cursor, FormatVersion);
            StateFlowBinary.WriteUInt32(destination, ref cursor, (uint)Projection);
            StateFlowBinary.WriteUInt64(destination, ref cursor, _layout.LayoutId.High);
            StateFlowBinary.WriteUInt64(destination, ref cursor, _layout.LayoutId.Low);
            StateFlowBinary.WriteUInt32(destination, ref cursor, _layout.Version);
            StateFlowBinary.WriteUInt64(destination, ref cursor, _layout.SchemaHash);
            StateFlowBinary.WriteUInt64(
                destination,
                ref cursor,
                header.Identity.GraphInstanceId.Value);
            StateFlowBinary.WriteUInt64(
                destination,
                ref cursor,
                header.TickFrame.TimelineId.High);
            StateFlowBinary.WriteUInt64(
                destination,
                ref cursor,
                header.TickFrame.TimelineId.Low);
            StateFlowBinary.WriteUInt64(
                destination,
                ref cursor,
                header.TickFrame.ClockDomainId.Value);
            StateFlowBinary.WriteUInt64(
                destination,
                ref cursor,
                header.TickFrame.ExecutionSequence.Value);
            StateFlowBinary.WriteUInt64(
                destination,
                ref cursor,
                header.Identity.TimelineEpoch.Value);
            StateFlowBinary.WriteUInt64(destination, ref cursor, header.Identity.Tick.Value);
            StateFlowBinary.WriteUInt64(destination, ref cursor, revision.Value);
            StateFlowBinary.WriteUInt32(destination, ref cursor, (uint)_bindings.Length);

            for (int index = 0; index < _bindings.Length; index++)
            {
                ProjectionSlotBinding binding = _bindings[index];
                StateSlotDescriptor slot = binding.Slot;
                StateFlowBinary.WriteUInt64(destination, ref cursor, slot.SlotId.High);
                StateFlowBinary.WriteUInt64(destination, ref cursor, slot.SlotId.Low);
                StateFlowBinary.WriteUInt64(destination, ref cursor, slot.Codec.CodecId.High);
                StateFlowBinary.WriteUInt64(destination, ref cursor, slot.Codec.CodecId.Low);
                StateFlowBinary.WriteUInt32(destination, ref cursor, slot.Codec.Version);
                StateFlowBinary.WriteUInt64(destination, ref cursor, binding.ValueTypeHash);
                int lengthOffset = cursor;
                StateFlowBinary.WriteUInt32(destination, ref cursor, 0U);

                int payloadLength;
                if (binding.Variable)
                {
                    var data = buffer.Payload(slot.ByteOffset);
                    data.AsSpan().CopyTo(destination.Slice(cursor));
                    payloadLength = data.Length;
                }
                else if (binding.Adapter == null)
                {
                    payloadLength = slot.ByteSize;
                    new ReadOnlySpan<byte>(buffer.Bytes, slot.ByteOffset, slot.ByteSize)
                        .CopyTo(destination.Slice(cursor, slot.ByteSize));
                }
                else if (!binding.Adapter.TryEncode(
                             buffer,
                             slot.ByteOffset,
                             destination.Slice(cursor, binding.MaxValueSize),
                             out payloadLength) ||
                         payloadLength <= 0 ||
                         payloadLength > binding.MaxValueSize)
                {
                    diagnosticCode = CoCoDiagnosticCode.UnknownCodec;
                    return false;
                }

                int patchCursor = lengthOffset;
                StateFlowBinary.WriteUInt32(destination, ref patchCursor, (uint)payloadLength);
                cursor += payloadLength;
            }

            bytesWritten = cursor;
            diagnosticCode = CoCoDiagnosticCode.None;
            return true;
        }

        public bool TryDecodeAndPrepareRestore(
            ReadOnlySpan<byte> source,
            ContextFrameArena arena,
            TickFrame resumedTickFrame,
            out FinalizedContextCommit finalized,
            out int bytesRead,
            out ContextCommitStatus commitStatus,
            out CoCoDiagnosticCode diagnosticCode)
        {
            finalized = default;
            bytesRead = 0;
            commitStatus = ContextCommitStatus.RestoreFailed;
            if (arena == null || !_layout.IsSameInstance(arena.Layout))
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidFrameLayout;
                return false;
            }

            if (!TryValidateSource(
                    source,
                    out ProjectionRestoreSource restoreSource,
                    out int encodedLength,
                    out diagnosticCode))
            {
                return false;
            }

            if (!arena.TryPrepareProjectionRestore(
                    this,
                    restoreSource,
                    source.Slice(0, encodedLength),
                    resumedTickFrame,
                    out finalized,
                    out commitStatus,
                    out CoCoDiagnosticCode restoreDiagnostic))
            {
                diagnosticCode = restoreDiagnostic;
                return false;
            }

            bytesRead = encodedLength;
            diagnosticCode = CoCoDiagnosticCode.None;
            return true;
        }

        internal bool TryDecodeAndPrepareImport(
            ReadOnlySpan<byte> source,
            ContextFrameArena arena,
            TickFrame importedTickFrame,
            out FinalizedContextCommit finalized,
            out ProjectionRestoreSource restoreSource,
            out int bytesRead,
            out ContextCommitStatus commitStatus,
            out CoCoDiagnosticCode diagnosticCode)
        {
            finalized = default;
            restoreSource = default;
            bytesRead = 0;
            commitStatus = ContextCommitStatus.RestoreFailed;
            if (arena == null || !_layout.IsSameInstance(arena.Layout))
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidFrameLayout;
                return false;
            }

            if (!TryValidateSource(
                    source,
                    out restoreSource,
                    out int encodedLength,
                    out diagnosticCode))
            {
                return false;
            }

            if (!arena.TryPrepareProjectionImport(
                    this,
                    restoreSource,
                    source.Slice(0, encodedLength),
                    importedTickFrame,
                    out finalized,
                    out commitStatus,
                    out CoCoDiagnosticCode restoreDiagnostic))
            {
                diagnosticCode = restoreDiagnostic;
                return false;
            }

            bytesRead = encodedLength;
            diagnosticCode = CoCoDiagnosticCode.None;
            return true;
        }

        internal bool TryDecodePayload(
            ReadOnlySpan<byte> source,
            ContextBuffer destination,
            out CoCoDiagnosticCode diagnosticCode,
            IReadOnlyList<StateSlotDescriptor> retainedSlots = null,
            ContextBuffer authority = null)
        {
            if (destination == null || destination.Length != _layout.ByteSize)
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidFrameLayout;
                return false;
            }

            _layout.CopyDefaultsTo(destination);
            int cursor = HeaderSize;
            for (int index = 0; index < _bindings.Length; index++)
            {
                ProjectionSlotBinding binding = _bindings[index];
                cursor += EntryHeaderSize - sizeof(uint);
                if (!StateFlowBinary.TryReadUInt32(source, ref cursor, out uint payloadLengthValue))
                {
                    diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                    return false;
                }

                int payloadLength = (int)payloadLengthValue;
                ReadOnlySpan<byte> payload = source.Slice(cursor, payloadLength);
                if (binding.Variable)
                {
                    var bytes = payload.ToArray();
                    try { CoCoDataValue.For(binding.Slot.ValueType).Decode(bytes); }
                    catch (Exception)
                    {
                        diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                        return false;
                    }
                    destination.Set(binding.Slot.ByteOffset, bytes);
                }
                else if (binding.Adapter == null)
                {
                    payload.CopyTo(new Span<byte>(
                        destination.Bytes,
                        binding.Slot.ByteOffset,
                        binding.Slot.ByteSize));
                }
                else if (!binding.Adapter.TryDecode(
                             payload,
                             destination,
                             binding.Slot.ByteOffset,
                             out int bytesRead) ||
                         bytesRead != payloadLength)
                {
                    diagnosticCode = CoCoDiagnosticCode.UnknownCodec;
                    return false;
                }

                cursor += payloadLength;
            }

            _layout.CopyRetainedSlots(retainedSlots, authority, destination);
            if (!_layout.TryRebuildDerived(destination))
            {
                diagnosticCode = CoCoDiagnosticCode.CommitPreparationFailed;
                return false;
            }

            diagnosticCode = CoCoDiagnosticCode.None;
            return true;
        }

        internal bool TryValidateSource(
            ReadOnlySpan<byte> source,
            out ProjectionRestoreSource restoreSource,
            out int encodedLength,
            out CoCoDiagnosticCode diagnosticCode)
        {
            restoreSource = default;
            encodedLength = 0;
            int cursor = 0;
            if (source.Length < HeaderSize ||
                !StateFlowBinary.TryReadUInt32(source, ref cursor, out uint magic) ||
                !StateFlowBinary.TryReadUInt32(source, ref cursor, out uint formatVersion) ||
                !StateFlowBinary.TryReadUInt32(source, ref cursor, out uint projection) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong layoutHigh) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong layoutLow) ||
                !StateFlowBinary.TryReadUInt32(source, ref cursor, out uint layoutVersion) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong layoutSchemaHash) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong graphInstanceValue) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong timelineHigh) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong timelineLow) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong clockDomainValue) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong executionSequenceValue) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong timelineEpochValue) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong tickValue) ||
                !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong revisionValue) ||
                !StateFlowBinary.TryReadUInt32(source, ref cursor, out uint slotCount))
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                return false;
            }

            if (magic != Magic || formatVersion != FormatVersion || projection != (uint)Projection)
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                return false;
            }

            if (!FrameLayoutId.TryCreate(layoutHigh, layoutLow, out FrameLayoutId layoutId) ||
                !_layout.HasExactIdentity(layoutId, layoutVersion, layoutSchemaHash))
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidFrameLayout;
                return false;
            }

            if (slotCount != (uint)_bindings.Length ||
                !GraphInstanceId.TryCreate(graphInstanceValue, out GraphInstanceId graphInstanceId) ||
                !TimelineId.TryCreate(timelineHigh, timelineLow, out TimelineId timelineId) ||
                !ClockDomainId.TryCreate(clockDomainValue, out ClockDomainId clockDomainId))
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                return false;
            }

            var revision = new ContextRevision(revisionValue);
            restoreSource = new ProjectionRestoreSource(
                graphInstanceId,
                timelineId,
                clockDomainId,
                new ExecutionSequence(executionSequenceValue),
                new TimelineEpoch(timelineEpochValue),
                new TimelineTick(tickValue),
                revision);
            if (!restoreSource.IsValid)
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                return false;
            }

            for (int index = 0; index < _bindings.Length; index++)
            {
                ProjectionSlotBinding binding = _bindings[index];
                if (!StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong slotHigh) ||
                    !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong slotLow) ||
                    !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong codecHigh) ||
                    !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong codecLow) ||
                    !StateFlowBinary.TryReadUInt32(source, ref cursor, out uint codecVersion) ||
                    !StateFlowBinary.TryReadUInt64(source, ref cursor, out ulong valueTypeHash) ||
                    !StateFlowBinary.TryReadUInt32(source, ref cursor, out uint payloadLengthValue))
                {
                    diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                    return false;
                }

                if (slotHigh != binding.Slot.SlotId.High || slotLow != binding.Slot.SlotId.Low)
                {
                    diagnosticCode = CoCoDiagnosticCode.InvalidStateSlot;
                    return false;
                }

                if (!TryValidateEncodedCodec(
                        binding,
                        codecHigh,
                        codecLow,
                        codecVersion,
                        valueTypeHash,
                        out diagnosticCode))
                {
                    return false;
                }

                if (payloadLengthValue > int.MaxValue)
                {
                    diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                    return false;
                }

                int payloadLength = (int)payloadLengthValue;
                if (payloadLength <= 0 || (!binding.Variable && payloadLength > binding.MaxValueSize) ||
                    (!binding.Variable && binding.Adapter == null && payloadLength != binding.Slot.ByteSize) ||
                    payloadLength > source.Length - cursor)
                {
                    diagnosticCode = CoCoDiagnosticCode.InvalidRestoreMetadata;
                    return false;
                }

                cursor += payloadLength;
            }

            encodedLength = cursor;
            diagnosticCode = CoCoDiagnosticCode.None;
            return true;
        }

        private bool TryValidateEncodedCodec(
            ProjectionSlotBinding binding,
            ulong codecHigh,
            ulong codecLow,
            uint codecVersion,
            ulong valueTypeHash,
            out CoCoDiagnosticCode diagnosticCode)
        {
            if (valueTypeHash != binding.ValueTypeHash)
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidStateSlot;
                return false;
            }

            CodecDescriptor expected = binding.Slot.Codec;
            if (codecHigh == expected.CodecId.High &&
                codecLow == expected.CodecId.Low &&
                codecVersion == expected.Version)
            {
                diagnosticCode = CoCoDiagnosticCode.None;
                return true;
            }

            if (!CodecId.TryCreate(codecHigh, codecLow, out CodecId codecId))
            {
                diagnosticCode = expected.UsesCustomCodec
                    ? CoCoDiagnosticCode.UnknownCodec
                    : CoCoDiagnosticCode.InvalidRestoreMetadata;
                return false;
            }

            diagnosticCode = _registry.Classify(
                new CodecDescriptor(codecId, codecVersion),
                binding.Slot.ValueType);
            if (diagnosticCode == CoCoDiagnosticCode.None)
            {
                diagnosticCode = CoCoDiagnosticCode.InvalidStateSlot;
            }

            return false;
        }

        private sealed class ProjectionSlotBinding
        {
            public ProjectionSlotBinding(
                StateSlotDescriptor slot,
                IContextValueCodecAdapter adapter,
                int maxValueSize)
            {
                Slot = slot;
                Adapter = adapter;
                MaxValueSize = maxValueSize;
                ValueTypeHash = StateFlowSchemaHash.HashType(slot.ValueType);
            }

            public StateSlotDescriptor Slot { get; }
            public IContextValueCodecAdapter Adapter { get; }
            public int MaxValueSize { get; }
            public bool Variable => Adapter == null && Slot.DefaultBytes.Variable;
            public ulong ValueTypeHash { get; }
        }
    }

    #endregion
}
