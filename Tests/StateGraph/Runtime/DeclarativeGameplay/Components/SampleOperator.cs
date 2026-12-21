using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using UnityEngine;

namespace CoCoFlow.Tests.GameplayBinding
{
    [RequireComponent(typeof(CharacterController))]
    public sealed partial class SampleOperator : MonoBehaviour, SampleOperation,
        IHostTemporalRestoreOperator, IHostPersistenceRestoreOperator
    {
        private CharacterController cc;
        private struct State
        {
            public Vector3 Position;
            public float Speed;
            public SampleEvent? LastHit;
        }

        public SampleEvent? Restored { get; private set; }
        private void Awake() => cc = GetComponent<CharacterController>();

        private void Execute(float deltaTime, ref State state)
        {
            if (Events is { } events)
                foreach (var damage in events)
                {
                    state.LastHit = damage;
                    CoCoEventBus.Publish(damage);
                }

            if (Message is string message)
                Debug.Log(message);

            float dy = TargetY is float y ? y - transform.position.y : 0f;
            cc.Move(new Vector3(state.Speed * deltaTime, dy, 0f));
            state.Position = transform.position;

            if (Speed is int nextSpeed)
                state.Speed = nextSpeed / 100f;
        }

        private void Restore(in State state)
        {
            Restored = state.LastHit;
            transform.position = state.Position;
            Physics.SyncTransforms();
        }
    }
}
