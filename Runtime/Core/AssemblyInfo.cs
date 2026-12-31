using System.Runtime.CompilerServices;

// 这里声明 Runtime Core 的友元程序集。
// CoCoFlow.Core 仅向 CoCoFlow.Runtime、CoCoFlow.Editor 和下列测试程序集开放内部成员。
[assembly: InternalsVisibleTo("CoCoFlow.Editor")]
[assembly: InternalsVisibleTo("CoCoFlow.Runtime")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Editor.StateGraph")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Runtime.StateGraphHost")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Runtime.StateGraphHost.Fixtures")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.StateGraphAuthoringFixtures")]
