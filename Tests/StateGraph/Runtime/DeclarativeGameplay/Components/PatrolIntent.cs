using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using UnityEngine;

namespace CoCoFlow.Tests.GameplayBinding
{
    public sealed partial class PatrolIntent : MonoBehaviour, SampleIntentContract
    {
        public List<int> Targets = new List<int> { 9, 7 };
        public float? Amount = 0;
        public float? Height;
        public string Actor;
        private void Sample()
        {
            TargetIds = Targets;
            MoveAmount = Amount;
            AimHeight = Height;
            ActorName = Actor;
        }
    }
}
