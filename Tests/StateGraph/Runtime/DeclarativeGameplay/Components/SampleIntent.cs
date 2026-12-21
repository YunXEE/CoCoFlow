using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using UnityEngine;

namespace CoCoFlow.Tests.GameplayBinding
{
    public sealed partial class SampleIntent : MonoBehaviour, SampleIntentContract
    {
        public List<int> Targets = new List<int> { 7 };
        public float? Height = 5f;
        public float? Amount = .6f;
        public string Actor = "青禾";
        public SampleEvent? Damage;
        private void Sample()
        {
            Hit = Damage;
            TargetIds = Targets;
            ActorName = Actor;
            AimHeight = Height;
            MoveAmount = Amount;
        }
    }
}
