
// 会话把实体与容器数据合成存档文档，加载后保留待应用文档和令牌供当前及后续注册者使用。
namespace CoCoFlow.Persistence
{
    public static class PersistenceSession
    {
        private static PersistenceSaveDocument _pendingDocument;
        private static object _pendingDocumentApplyToken;

        public static PersistenceSaveDocument PendingDocument => _pendingDocument;
        public static bool HasPendingDocument => _pendingDocument != null;
        internal static object PendingDocumentApplyToken => _pendingDocumentApplyToken;

        #region Public API

        public static PersistenceSaveDocument Capture(int slotIndex)
        {
            var contextSection = PersistenceContextRegistry.CaptureSection();
            var containerSection = PersistenceContainerHost.CaptureActiveSection();
            return PersistenceSaveDocument.Create(slotIndex, contextSection, containerSection);
        }

        public static void SetPendingDocument(PersistenceSaveDocument document)
        {
            _pendingDocument = document;
            _pendingDocumentApplyToken = document == null ? null : new object();
        }

        public static void ApplyPendingDocument()
        {
            if (_pendingDocument == null) return;

            PersistenceContainerHost.ApplyActiveSection(_pendingDocument.containerSection);
            PersistenceContextRegistry.ApplySection(
                _pendingDocument.contextSection,
                _pendingDocumentApplyToken);
        }

        public static void ClearPendingDocument()
        {
            _pendingDocument = null;
            _pendingDocumentApplyToken = null;
        }

        #endregion
    }
}
