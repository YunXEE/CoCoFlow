using System.Runtime.CompilerServices;

// CoCoFlow.Runtime 向 CoCoFlow.Editor 和下列包测试程序集开放内部成员。
[assembly: InternalsVisibleTo("CoCoFlow.Editor")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Editor.Content")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Editor.Map")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Editor.Map.Pooling")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Editor.Persistence")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Editor.Pooling")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Editor.StateGraph")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Runtime.Input")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Runtime.Map")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Runtime.Persistence")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Runtime.Pooling")]
[assembly: InternalsVisibleTo("CoCoFlow.Tests.Runtime.StateGraphHost")]
