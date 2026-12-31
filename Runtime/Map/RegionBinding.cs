using System;
using System.Collections.Generic;
using CoCoFlow.Content;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

// 区域绑定资产把 RegionProfile 中的参与者槽位关联到具体区块、场景和片段，同时声明跨区域依赖。
namespace CoCoFlow.Map
{
    #region Public API
    [Serializable]
    public sealed class RegionParticipantSlotBinding
    {
        [SerializeField] private RegionParticipantSlotId slotId;
        [SerializeField] private string fragmentId = string.Empty;

        public RegionParticipantSlotId SlotId => slotId;
        public string FragmentId => fragmentId ?? string.Empty;
    }

    [Serializable]
    public sealed class RegionChunkBinding
    {
        [SerializeField] private RegionChunkId chunkId;
        [SerializeField] private ContentReference sceneSource;
        [SerializeField] private RegionParticipantSlotId owningContentSlotId;
        [SerializeField] private List<RegionParticipantSlotBinding> participants =
            new List<RegionParticipantSlotBinding>();

        public RegionChunkId ChunkId => chunkId;
        public ContentReference SceneSource => sceneSource;
        public RegionParticipantSlotId OwningContentSlotId =>
            owningContentSlotId;
        public IReadOnlyList<RegionParticipantSlotBinding> Participants =>
            participants ??
            (IReadOnlyList<RegionParticipantSlotBinding>)
            Array.Empty<RegionParticipantSlotBinding>();
    }

    [CreateAssetMenu(
        fileName = "RegionBinding",
        menuName = "CoCoFlow/Map/Region Binding")]
    [MovedFrom(true, sourceClassName: "CoCoRegionBinding")]
    public sealed class RegionBinding : ScriptableObject
    {
        [SerializeField] private RegionId regionId;
        [SerializeField] private RegionProfile profile;
        [SerializeField] private List<RegionParticipantSlotBinding>
            regionParticipants = new List<RegionParticipantSlotBinding>();
        [SerializeField] private List<RegionChunkBinding> chunks =
            new List<RegionChunkBinding>();
        [SerializeField] private List<RegionDependencyRule> dependencyRules =
            new List<RegionDependencyRule>();

        public RegionId RegionId => regionId;
        public RegionProfile Profile => profile;
        public IReadOnlyList<RegionParticipantSlotBinding> RegionParticipants =>
            regionParticipants ??
            (IReadOnlyList<RegionParticipantSlotBinding>)
            Array.Empty<RegionParticipantSlotBinding>();
        public IReadOnlyList<RegionChunkBinding> Chunks =>
            chunks ??
            (IReadOnlyList<RegionChunkBinding>)Array.Empty<RegionChunkBinding>();
        public IReadOnlyList<RegionDependencyRule> DependencyRules =>
            dependencyRules ??
            (IReadOnlyList<RegionDependencyRule>)
            Array.Empty<RegionDependencyRule>();
    }
    #endregion
}
