using System.Runtime.CompilerServices;

// 允许图绑定、编辑器与包测试使用本程序集的框架入口，普通玩法程序集通过公开合同接入。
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
