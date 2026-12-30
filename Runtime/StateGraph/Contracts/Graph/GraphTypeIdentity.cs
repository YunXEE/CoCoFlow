using System;

// 图指纹直接取合同所在程序集和当前类型名。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal static class GraphTypeIdentity
    {
        internal static string AssemblyName(Type type) => type.Assembly.GetName().Name;
        internal static string FullName(Type type) => type.FullName ?? type.Name;
    }

    #endregion
}
