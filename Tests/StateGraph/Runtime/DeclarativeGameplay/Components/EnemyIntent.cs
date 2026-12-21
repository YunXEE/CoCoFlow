using CoCoFlow.Runtime.StateGraph;
using UnityEngine;

namespace CoCoFlow.Tests.GameplayBinding
{
    public sealed partial class EnemyIntent : MonoBehaviour, EnemyIntentData
    {
        public int? Axis;
        private void Sample()
        {
            Target = "Sentinel-42";
            Snapshot = Axis?.ToString();
            if (Axis.HasValue) value = Axis;
        }
    }
}
