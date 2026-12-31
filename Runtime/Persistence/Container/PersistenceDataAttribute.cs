using System;

// 业务结构体用此特性声明可参与容器存档，供类型注册表发现并交给校验器检查。
namespace CoCoFlow.Persistence
{
    #region Public API
    /// <summary>Marks a business struct as eligible for Container persistence.</summary>
    [AttributeUsage(AttributeTargets.Struct, Inherited = false)]
    public sealed class PersistenceDataAttribute : Attribute { }
    #endregion
}
