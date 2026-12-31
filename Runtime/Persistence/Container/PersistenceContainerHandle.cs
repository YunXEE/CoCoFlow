using System;

// 业务脚本凭类型和 ID 从所属宿主取得对应行的引用，直接读写这行数据。
namespace CoCoFlow.Persistence
{
    #region Public API
    /// <summary>A fixed type/ID key; resolve Value again after loading a save.</summary>
    public readonly struct PersistenceContainerHandle<T> where T : struct
    {
        private readonly PersistenceContainerHost _host;
        public string Id { get; }
        public bool IsValid => _host != null && _host.Contains(typeof(T), Id);

        public ref T Value
        {
            get
            {
                if (!IsValid)
                    throw new InvalidOperationException($"Container handle '{typeof(T).FullName}:{Id}' is invalid.");
                return ref _host.GetValue<T>(Id);
            }
        }

        internal PersistenceContainerHandle(PersistenceContainerHost host, string id)
        {
            _host = host;
            Id = id;
        }
    }
    #endregion
}
