using System;
using System.Collections.Generic;
using Newtonsoft.Json;

// 存档文档在此集中保存各数据表的记录，由容器宿主统一捕获和应用。
namespace CoCoFlow.Persistence
{
    #region Public API
    [Serializable, JsonConverter(typeof(PersistenceContainerSectionJsonConverter))]
    public sealed class PersistenceContainerSection
    {
        public const int CurrentFormatVersion = 1;
        public int FormatVersion { get; set; } = CurrentFormatVersion;
        public List<PersistenceContainerRecord> Records { get; set; } = new List<PersistenceContainerRecord>();
    }
    #endregion
}
