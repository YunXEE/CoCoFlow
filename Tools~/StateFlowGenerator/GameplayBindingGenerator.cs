using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// 在组件自己的程序集中补全成员，允许 Sample、Execute、State 和 Restore 保持私有。
namespace CoCoFlow.Generators
{
    [Generator]
    public sealed class GameplayBindingGenerator : ISourceGenerator
    {
        #region Public API
        public void Initialize(GeneratorInitializationContext context) =>
            context.RegisterForSyntaxNotifications(() => new Components());

        public void Execute(GeneratorExecutionContext context)
        {
            var input = context.Compilation.GetTypeByMetadataName(SG + "IIntentContract");
            var output = context.Compilation.GetTypeByMetadataName(SG + "IOperation");
            if (input == null || output == null) return;
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var node in ((Components)context.SyntaxReceiver).Items)
            {
                var type = context.Compilation.GetSemanticModel(node.SyntaxTree).GetDeclaredSymbol(node);
                if (type == null || type.ContainingType != null || type.IsGenericType || !seen.Add(type)) continue;
                var intent = type.Interfaces.FirstOrDefault(i => i.Interfaces.Contains(input, SymbolEqualityComparer.Default));
                var operations = type.Interfaces.Where(i => i.AllInterfaces.Contains(output, SymbolEqualityComparer.Default)).ToArray();
                if (intent == null && operations.Length == 0) continue;
                var code = new StringBuilder("using CoCoFlow.StateGraph;\nusing CoCoFlow.Core;\n");
                if (intent == null) code.AppendLine("using CoCoFlow.Runtime.StateGraph;");
                bool scoped = !type.ContainingNamespace.IsGlobalNamespace;
                if (scoped) code.AppendLine($"namespace {type.ContainingNamespace} {{");
                code.AppendLine($"partial class @{type.Name} : " + (intent == null ? "IOperator" : $"IIntentFrameSource<{Name(intent)}>") + " {");
                if (intent != null) EmitInput(code, type, intent);
                else EmitOperator(code, type, operations);
                context.AddSource("Binding" + seen.Count + ".g.cs", code.Append(scoped ? "}}" : "}").ToString());
            }
        }
        #endregion

        #region Internal Logic
        private const string SG = "CoCoFlow.StateGraph.";
        private static string Name(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        private sealed class Components : ISyntaxReceiver
        {
            internal readonly List<ClassDeclarationSyntax> Items = new List<ClassDeclarationSyntax>();
            public void OnVisitSyntaxNode(SyntaxNode node)
            {
                if (node is ClassDeclarationSyntax c && c.BaseList != null && c.Modifiers.Any(SyntaxKind.PartialKeyword))
                    Items.Add(c);
            }
        }

        private static void EmitInput(StringBuilder code, INamedTypeSymbol type, INamedTypeSymbol intent)
        {
            string name = Name(intent);
            var properties = intent.GetMembers().OfType<IPropertySymbol>().ToArray();
            foreach (var p in properties)
                if (type.GetMembers(p.Name).Length == 0) code.AppendLine($"public {Name(p.Type)} @{p.Name} {{ get; private set; }}");
            code.AppendLine($"bool IIntentFrameSource<{name}>.TrySample(in TickFrame tick, out {name} value) {{");
            foreach (var p in properties)
                if (type.GetMembers(p.Name).Length == 0) code.AppendLine($"this.@{p.Name} = default;");
            bool maySkip = type.GetMembers("Sample").OfType<IMethodSymbol>().Any(m =>
                m.Parameters.Length == 0 && m.ReturnType.SpecialType == SpecialType.System_Boolean);
            code.AppendLine(maySkip ? "if (!Sample()) { value = null; return false; }" : "Sample();");
            code.AppendLine("value = new Sampled(this, null); return true; }");
            code.AppendLine($"private sealed class Sampled : {name}, IIntentSnapshot<{name}> {{");
            foreach (var p in properties) code.AppendLine($"public {Name(p.Type)} @{p.Name} {{ get; }}");
            code.AppendLine($"public Sampled({name} source, {name} next) {{");
            foreach (var p in properties)
            {
                bool optional = p.Type.IsReferenceType || p.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
                string fallback = optional ? $" ?? next?.@{p.Name}" : "";
                code.AppendLine($"this.@{p.Name} = IntentValue.Copy(source.@{p.Name}{fallback});");
            }
            code.AppendLine($"}} {name} IIntentSnapshot<{name}>.Snapshot({name} next) => new Sampled(this, next); }}");
        }

        private static string RequireArguments(INamedTypeSymbol operation)
        {
            if (operation.ContainingAssembly.Name != "CoCoFlow.Core") return "";
            const string camera = "CoCoFlow.Camera";
            const string locomotion = "CoCoFlow.Locomotion";
            if (Name(operation) == "global::" + camera + ".CameraOperation")
                return $"global::{camera}.CamContractIds.OperationId, global::{camera}.CamContractIds.Fingerprint";
            if (Name(operation) == "global::" + locomotion + ".ILocomotionOperation")
                return $"global::{locomotion}.LocoContractIds.OperationId, global::{locomotion}.LocoContractIds.OperationSemanticFingerprint";
            return "";
        }

        private static void EmitOperator(StringBuilder code, INamedTypeSymbol type, INamedTypeSymbol[] operations)
        {
            bool state = type.GetTypeMembers("State").Length != 0;
            var properties = operations.SelectMany(o => o.GetMembers()).OfType<IPropertySymbol>().ToArray();
            var sharedNames = new HashSet<string>(properties.GroupBy(p => p.Name)
                .Where(group => group.Count() > 1).Select(group => group.Key));
            foreach (var p in properties)
            {
                if (sharedNames.Contains(p.Name))
                {
                    if (type.FindImplementationForInterfaceMember(p) == null)
                        code.AppendLine($"{Name(p.Type)} {Name(p.ContainingType)}.@{p.Name} {{ get; set; }}");
                }
                else if (type.GetMembers(p.Name).Length == 0)
                    code.AppendLine($"public {Name(p.Type)} @{p.Name} {{ get; set; }}");
            }
            code.AppendLine("[OperatorDefinition] private static HostOperatorDefinition GeneratedBinding { get; }");
            code.AppendLine("OperatorDescriptor IOperator.Descriptor => GeneratedBinding.Descriptor;");
            if (state) code.AppendLine("private static readonly StateSlotId GeneratedSlot;");
            code.AppendLine($"static @{type.Name}() {{ var builder = new HostOperatorBuilder();");
            foreach (var op in operations) code.AppendLine($"builder.Require<{Name(op)}>({RequireArguments(op)});");
            if (state) code.AppendLine($"GeneratedSlot = builder.OwnState<{Name(type)}, State>();");
            code.AppendLine($"GeneratedBinding = builder.Freeze<{Name(type)}>(); }}");
            code.AppendLine("bool IOperator.TryExecute(in OperatorExecutionContext ctx, out OperatorOutcome result) { result = OperatorOutcome.NoOp;");
            for (int i = 0; i < operations.Length; i++)
            {
                code.AppendLine($"if (!ctx.TryGet(GeneratedBinding.Descriptor.Requires[{i}], out OperationEntry<{Name(operations[i])}> e{i})) return false;");
                foreach (var p in operations[i].GetMembers().OfType<IPropertySymbol>())
                {
                    string receiver = sharedNames.Contains(p.Name) ? $"(({Name(operations[i])})this)" : "this";
                    code.AppendLine($"{receiver}.@{p.Name} = e{i}.Header.Enabled ? e{i}.View.@{p.Name} : default;");
                }
            }
            code.AppendLine("if (!(" + string.Join(" || ", operations.Select((o, i) => $"e{i}.Header.Enabled")) + ")) return true;");
            if (state)
            {
                code.AppendLine("if (!ctx.PreviousContext.Layout.TryResolveSlot(GeneratedSlot, out StateSlot<State> slot)) return false;");
                code.AppendLine("var state = ctx.PreviousContext.Read(slot); Execute((float)ctx.TickFrame.DeltaTime, ref state);");
                code.AppendLine("if (!ctx.TryWriteOutcome(GeneratedSlot, state)) return false;");
            }
            else code.AppendLine("Execute((float)ctx.TickFrame.DeltaTime);");
            code.AppendLine("result = OperatorOutcome.Success; return true; }");
            foreach (var contract in type.AllInterfaces.Where(i => i.ToDisplayString() == SG + "IHostTemporalRestoreOperator" ||
                                                                   i.ToDisplayString() == SG + "IHostPersistenceRestoreOperator"))
                code.AppendLine($"bool {Name(contract)}.TryRestore(in HostRestoreContext ctx, out CoCoDiagnostic error) {{ error = CoCoDiagnostic.None; if (!ctx.Reader.TryRead(GeneratedSlot, out State state)) return false; Restore(in state); return true; }}");
        }
        #endregion
    }
}
