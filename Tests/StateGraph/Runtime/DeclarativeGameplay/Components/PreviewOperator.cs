using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using UnityEngine;

namespace CoCoFlow.Tests.GameplayBinding
{
    public sealed partial class PreviewOperator : MonoBehaviour, SampleOperation
    {
        public int Calls { get; private set; }
        public bool Mutate;
        private void Execute(float deltaTime)
        {
            Calls++;
            if (Mutate && Events?.Count > 0) Events[0].Tags.Clear();
        }
    }
}
