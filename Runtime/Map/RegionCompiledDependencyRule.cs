using System;

// 依赖编译器把触发能力、目标区域和覆盖范围写入规则，切换时按当前能力判断规则是否生效。
namespace CoCoFlow.Map
{
    #region Public API
    /// <summary>
    /// Immutable cross-Region dependency data produced by
    /// <see cref="RegionBindingCompiler"/>.
    /// </summary>
    public sealed class RegionCompiledDependencyRule
    {
        internal RegionCompiledDependencyRule(
            RegionCapabilityId sourceCapability,
            RegionId targetRegionId,
            RegionCapabilitySet targetCapabilities,
            RegionCoverage targetCoverage,
            string fingerprint)
        {
            SourceCapability = sourceCapability;
            TargetRegionId = targetRegionId;
            TargetCapabilities =
                targetCapabilities ?? RegionCapabilitySet.Empty;
            TargetCoverage = targetCoverage;
            Fingerprint = fingerprint ?? string.Empty;
        }

        public RegionCapabilityId SourceCapability { get; }
        public RegionId TargetRegionId { get; }
        public RegionCapabilitySet TargetCapabilities { get; }
        public RegionCoverage TargetCoverage { get; }
        public string Fingerprint { get; }

        public bool IsActiveFor(RegionCapabilitySet sourceCapabilities) =>
            sourceCapabilities != null &&
            sourceCapabilities.Contains(SourceCapability);

        public bool EqualsDefinition(RegionCompiledDependencyRule other) =>
            other != null &&
            SourceCapability == other.SourceCapability &&
            TargetRegionId == other.TargetRegionId &&
            TargetCapabilities.Equals(other.TargetCapabilities) &&
            TargetCoverage == other.TargetCoverage &&
            string.Equals(
                Fingerprint,
                other.Fingerprint,
                StringComparison.Ordinal);
    }
    #endregion
}
