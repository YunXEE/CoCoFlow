using UnityEngine;

// 池实例销毁时，哨兵用实例序号通知所属条目，解除绑定后不再回调。
namespace CoCoFlow.Pooling
{
    #region Internal Logic
    [DisallowMultipleComponent]
    internal sealed class PoolInstanceSentinel : MonoBehaviour
    {
        private PoolEntry owner;
        private long instanceSequence;

        internal void Initialize(PoolEntry owner, long instanceSequence)
        {
            this.owner = owner;
            this.instanceSequence = instanceSequence;
        }

        internal void Detach()
        {
            owner = null;
            instanceSequence = 0;
        }

        private void OnDestroy()
        {
            PoolEntry callback = owner;
            long sequence = instanceSequence;
            owner = null;
            instanceSequence = 0;
            callback?.OnSentinelDestroyed(sequence);
        }
    }
    #endregion
}
