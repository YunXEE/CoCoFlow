using System;

// 本地化文本控件用诊断码和消息向调用方说明翻译缺失或加载失败的原因。
namespace CoCoFlow.Localization
{
    #region Public API
    public enum LocalizationDiagnosticCode
    {
        None = 0,
        MissingTextTarget = 1,
        MissingLocalizedString = 2,
        InvalidTableOrEntry = 3,
        LoadFailed = 4,
        EmptyResult = 5
    }

    public readonly struct LocalizationDiagnostic :
        IEquatable<LocalizationDiagnostic>
    {
        private readonly string _message;

        public LocalizationDiagnostic(
            LocalizationDiagnosticCode code,
            string message)
        {
            Code = code;
            _message = message ?? string.Empty;
        }

        public LocalizationDiagnosticCode Code { get; }
        public string Message => _message ?? string.Empty;
        public bool IsNone => Code == LocalizationDiagnosticCode.None;
        public bool IsError => !IsNone;

        public bool Equals(LocalizationDiagnostic other) =>
            Code == other.Code &&
            string.Equals(Message, other.Message, StringComparison.Ordinal);

        public override bool Equals(object obj) =>
            obj is LocalizationDiagnostic other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((int)Code * 397) ^ Message.GetHashCode();
            }
        }

        public override string ToString() =>
            IsNone ? "None" : $"{Code}: {Message}";

        public static bool operator ==(
            LocalizationDiagnostic left,
            LocalizationDiagnostic right) => left.Equals(right);

        public static bool operator !=(
            LocalizationDiagnostic left,
            LocalizationDiagnostic right) => !left.Equals(right);

        public static LocalizationDiagnostic None => default;
    }
    #endregion
}
