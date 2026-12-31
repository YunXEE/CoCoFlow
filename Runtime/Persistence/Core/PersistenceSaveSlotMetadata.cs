using System;

// 槽位元数据在创建时记录显示名、时间和 Unity 版本，Touch 只维护时间字段。
namespace CoCoFlow.Persistence
{
    #region Public API
    [Serializable]
    public sealed class PersistenceSaveSlotMetadata
    {
        public int slotIndex;
        public string displayName = string.Empty;
        public string createdUtc = string.Empty;
        public string updatedUtc = string.Empty;
        public string unityVersion = string.Empty;

        public static PersistenceSaveSlotMetadata Create(int slotIndex)
        {
            string now = DateTime.UtcNow.ToString("O");
            return new PersistenceSaveSlotMetadata
            {
                slotIndex = slotIndex,
                displayName = $"Slot {slotIndex}",
                createdUtc = now,
                updatedUtc = now,
                unityVersion = UnityEngine.Application.unityVersion
            };
        }

        public void Touch()
        {
            if (string.IsNullOrEmpty(createdUtc))
            {
                createdUtc = DateTime.UtcNow.ToString("O");
            }

            updatedUtc = DateTime.UtcNow.ToString("O");
        }
    }
    #endregion
}
