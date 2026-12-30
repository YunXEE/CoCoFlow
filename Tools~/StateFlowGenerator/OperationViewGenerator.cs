using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// 项目声明 Operation 接口，随包 Roslyn 生成器为模块产生类型化视图。
namespace CoCoFlow.Generators
{
    /// <summary>为项目 Operation 合同生成 Player 可用的视图及程序集元数据。</summary>
    [Generator]
    public sealed class OperationViewGenerator : ISourceGenerator
    {

        #region Public API

        /// <summary>安装语法接收器，收集本次编译的 Operation 接口。</summary>
        public void Initialize(GeneratorInitializationContext context) =>
            context.RegisterForSyntaxNotifications(() => new OperationDeclarations());

        /// <summary>校验操作接口与属性模式，为可生成合同输出类型化视图，并为状态读取的载荷生成程序集标记。</summary>
        public void Execute(GeneratorExecutionContext context)
        {
            if (!(context.SyntaxReceiver is OperationDeclarations sections)) return;
            var attribute = context.Compilation.GetTypeByMetadataName("CoCoFlow.StateGraph.OperationAttribute");
            if (attribute == null) return;
            var generated = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var operation = context.Compilation.GetTypeByMetadataName("CoCoFlow.StateGraph.IOperation`1");
            var marker = context.Compilation.GetTypeByMetadataName("CoCoFlow.StateGraph.IOperation");
            var continuous = context.Compilation.GetTypeByMetadataName("CoCoFlow.StateGraph.Continuous");
            var discrete = context.Compilation.GetTypeByMetadataName("CoCoFlow.StateGraph.Discrete");
            foreach (var declaration in sections.Declarations)
            {
                var section = context.Compilation.GetSemanticModel(declaration.SyntaxTree)
                    .GetDeclaredSymbol(declaration, context.CancellationToken) as INamedTypeSymbol;
                if (section == null || !section.AllInterfaces.Contains(marker, SymbolEqualityComparer.Default) ||
                    SymbolEqualityComparer.Default.Equals(section, operation) || !generated.Add(section) ||
                    !context.Compilation.IsSymbolAccessibleWithin(section, context.Compilation.Assembly)) continue;
                var parent = section.Interfaces.FirstOrDefault();
                if (section.Interfaces.Length != 1 || !SymbolEqualityComparer.Default.Equals(parent.OriginalDefinition, operation) ||
                    !SymbolEqualityComparer.Default.Equals(parent.TypeArguments[0], continuous) &&
                    !SymbolEqualityComparer.Default.Equals(parent.TypeArguments[0], discrete))
                {
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDeclaration, declaration.Identifier.GetLocation(),
                        "An Operation interface must directly inherit IOperation<Continuous> or IOperation<Discrete>."));
                    continue;
                }
                if (section.IsGenericType ||
                    !context.Compilation.IsSymbolAccessibleWithin(section, context.Compilation.Assembly)) continue;
                var members = section.GetMembers().Where(member => member.IsAbstract && !member.IsStatic).ToArray();
                if (members.Any(member => !(member is IPropertySymbol) &&
                        (!(member is IMethodSymbol method) || method.AssociatedSymbol == null))) continue;
                var properties = members.OfType<IPropertySymbol>().OrderBy(property => property.Name, StringComparer.Ordinal).ToArray();
                if (properties.Any(property => property.IsIndexer || property.GetMethod == null ||
                        property.ReturnsByRef || property.ReturnsByRefReadonly)) continue;

                string prefix = context.Compilation.AssemblyName == "CoCoFlow.Core" ? "CoreOperationView_" : "OperationView_";
                string name = prefix + generated.Count;
                string type = section.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                context.AddSource(name + ".g.cs", Emit(name, type, properties,
                    context.Compilation.GetTypeByMetadataName("UnityEngine.Scripting.PreserveAttribute") != null));
            }

        }

        #endregion

        #region Internal Logic

        private const string StateGraph = "global::CoCoFlow.StateGraph.";
        private const string GeneratedNamespace = "CoCoFlowGeneratedStateFlow";

        private static readonly DiagnosticDescriptor InvalidDeclaration = new DiagnosticDescriptor(
            "COCOOP001", "Invalid Operation declaration", "{0}", "CoCoFlow", DiagnosticSeverity.Error, true);

        private static string Emit(string name, string type, IPropertySymbol[] properties, bool canPreserve)
        {
            var code = new StringBuilder();
            code.AppendLine($"[assembly: {StateGraph}OperationViewFactoryAttribute(typeof({type}), typeof({GeneratedNamespace}.{name}))]");
            code.AppendLine($"namespace {GeneratedNamespace} {{");
            code.AppendLine($"internal sealed class {name} : {type} {{");
            const string transfer = "global::System.Buffers.SpanAction<byte, int>";
            const string marshal = "global::System.Runtime.InteropServices.MemoryMarshal";
            code.AppendLine($"private readonly {transfer} _read, _write; private readonly global::System.Func<int,object> _get; private readonly global::System.Action<int,object> _set;");
            if (canPreserve) code.AppendLine("[global::UnityEngine.Scripting.Preserve]");
            code.AppendLine($"public {name}({transfer} read, {transfer} write, global::System.Func<int,object> get, global::System.Action<int,object> set) {{ _read = read; _write = write; _get = get; _set = set; }}");
            for (int index = 0; index < properties.Length; index++)
            {
                var property = properties[index];
                string value = property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                code.AppendLine($"public {value} @{property.Name} {{");
                if (!property.Type.IsUnmanagedType || property.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                {
                    if (property.Type.IsValueType && property.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                        code.AppendLine($"get {{ var data = _get({index}); return data == null ? default : ({value})data; }}");
                    else
                        code.AppendLine($"get => ({value})_get({index});");
                    if (property.SetMethod != null) code.AppendLine($"set => _set({index}, value);");
                    code.AppendLine("}");
                    continue;
                }
                code.AppendLine($"get {{ {value} result = default; _read({marshal}.AsBytes({marshal}.CreateSpan(ref result, 1)), {index}); return result; }}");
                if (property.SetMethod != null)
                    code.AppendLine($"set {{ _write({marshal}.AsBytes({marshal}.CreateSpan(ref value, 1)), {index}); }}");
                code.AppendLine("}");
            }
            code.AppendLine("} }");
            return code.ToString();
        }

        private sealed class OperationDeclarations : ISyntaxReceiver
        {
            internal readonly List<InterfaceDeclarationSyntax> Declarations = new List<InterfaceDeclarationSyntax>();

            public void OnVisitSyntaxNode(SyntaxNode syntaxNode)
            {
                if (syntaxNode is InterfaceDeclarationSyntax section && section.BaseList != null)
                    Declarations.Add(section);
            }
        }

        #endregion
    }
}
