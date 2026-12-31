using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// 容器数据表用类型标识、行 ID 和 JSON 对象保存一行数据，解码时按这些信息还原。
namespace CoCoFlow.Persistence
{
    #region Public API
    [Serializable]
    public sealed class PersistenceContainerRecord
    {
        [JsonProperty("typeId")] public string TypeId { get; set; } = string.Empty;
        [JsonProperty("id")] public string Id { get; set; } = string.Empty;
        [JsonProperty("data")] public JObject Data { get; set; } = new JObject();
    }
    #endregion
}
