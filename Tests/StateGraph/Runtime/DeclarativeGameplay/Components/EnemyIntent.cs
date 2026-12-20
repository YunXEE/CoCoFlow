using CoCoFlow.Runtime.StateGraph;
using UnityEngine;

namespace CoCoFlow.Tests.GameplayBinding
{
    public sealed partial class EnemyIntent : MonoBehaviour, EnemyIntentData
    {
        private void Sample() => Target = "Sentinel-42";
    }
}
