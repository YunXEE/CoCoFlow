using System;
using CoCoFlow.Runtime.StateGraph;

namespace CoCoFlow.Tests.StateGraphPlayerMetadataFixtures
{
    public interface IPlayerMetadataGenericSection : IOperation<Continuous>
    {
        ValueTuple<PlayerMetadataNestedValue, int> Payload { get; }
    }
}
