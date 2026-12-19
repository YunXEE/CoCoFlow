namespace CoCoFlow.Runtime.Camera.Contracts
{
    /// <summary>CameraIntent 从 Brain 的输出相机采样的世界位置（Unity 单位）和世界欧拉角（度）。</summary>
    public struct CameraIntentContract
    {
        public float PositionX, PositionY, PositionZ;
        public float RotationX, RotationY, RotationZ;
    }
}
