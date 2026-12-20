using CoCoFlow.Runtime.StateGraph;

// State 通过 CameraIntentContract 读取 CameraIntent 采样的输出相机世界位置（Unity 单位）和世界欧拉角（度）。
namespace CoCoFlow.Runtime.Camera.Contracts
{
    public interface CameraIntentContract : IIntentContract
    {
        #region Public API
        float PositionX { get; }
        float PositionY { get; }
        float PositionZ { get; }
        float RotationX { get; }
        float RotationY { get; }
        float RotationZ { get; }
        #endregion
    }
}
