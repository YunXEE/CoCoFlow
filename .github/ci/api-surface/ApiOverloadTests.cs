using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class ApiOverloadTests
{
    public static async Task<Dictionary<string, string[]>> Run(ApiOverloads checker)
    {
        var results = new Dictionary<string, string[]>();
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        CheckDocumentationInheritance(references, options);

        async Task Probe(string name, string source, string? expected, bool checkCaller)
        {
            var tree = CSharpSyntaxTree.ParseText(source, path: name + ".cs");
            var library = CSharpCompilation.Create("Library", [tree], references, options);
            var (hits, _) = await checker.Analyze(library);
            var ids = hits.Select(hit => hit.Id).Distinct().ToList();
            if (expected == null ? ids.Count != 0 : !ids.SequenceEqual([expected]))
                throw new InvalidDataException($"{name}: expected {expected}, got {string.Join(", ", hits.AsEnumerable())}");
            foreach (var hit in hits)
            {
                var member = ApiOverloads.Member(library, hit);
                var expectedMember = expected == "RS0026" ? "PoolScope.PrepareAsync(" : "Resource.Load(";
                if (!member.StartsWith(expectedMember, StringComparison.Ordinal))
                    throw new InvalidDataException($"Unexpected diagnostic location: {hit}");
                Console.WriteLine($"Self-test {name}: {hit.Id} {member}");
            }
            if (checkCaller)
            {
                const string call = """
                    class External {
                        async System.Threading.Tasks.Task Use(PoolScope scope, PoolProfile profile) {
                            await scope.PrepareAsync(profile);
                        }
                    }
                    """;
                var caller = CSharpSyntaxTree.ParseText(call, path: "External.cs");
                var consumer = CSharpCompilation.Create("Consumer", [caller],
                    [.. references, library.ToMetadataReference()], options);
                var errors = consumer.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
                if (expected == "RS0026")
                {
                    var error = errors.Single();
                    if (error.Id != "CS0121" || error.Location.SourceTree != caller ||
                        caller.GetText().ToString(error.Location.SourceSpan) != "PrepareAsync")
                        throw new InvalidDataException($"Unexpected consumer error: {error}");
                    Console.WriteLine($"Self-test {name}: {error.Id} at {error.Location.GetLineSpan()}");
                    ids.Add(error.Id);
                }
                else if (errors.Length != 0)
                    throw new InvalidDataException(errors[0].ToString());
            }
            results.Add(name, ids.ToArray());
            Console.WriteLine($"Self-test {name} passed");
        }

        const string original = """
            using System.Threading;
            using System.Threading.Tasks;
            public sealed class PoolProfile {}
            public sealed class PoolScope : System.IDisposable {
                public void Dispose() {}
                public Task PrepareAsync(PoolProfile profile, CancellationToken cancellationToken = default)
                    => Task.CompletedTask;
            """;
        const string extra = "public Task PrepareAsync(PoolProfile profile, bool prewarm = true) => Task.CompletedTask;";
        await Probe("original", original + "}", null, true);
        await Probe("ambiguous", original + extra + "}", "RS0026", true);
        await Probe("renamed", original + extra.Replace("PrepareAsync", "PrewarmAsync") + "}", null, true);
        await Probe("noInterface", original.Replace(" : System.IDisposable", "") + "}", null, true);
        const string load = "public class Resource { public void Load(int id, bool cache = true) {}";
        await Probe("shorter", load + "public void Load(int id, bool cache, int priority) {} }", "RS0027", false);
        await Probe("longest", load + "public void Load(int id) {} }", null, false);
        return results;
    }

    private static void CheckDocumentationInheritance(MetadataReference[] references, CSharpCompilationOptions options)
    {
        const string source = """
            public interface IFirst { int Value { get; } }
            public interface ISecond { int Value { get; } }
            public class Single : IFirst { public int Value => 0; }
            public class Both : ISecond, IFirst { public int Value => 0; }
            public interface IValue<T> { T Value { get; } }
            public class Generic : IValue<int> { public int Value => 0; }
            public abstract class Base<T> { public abstract T Value { get; } }
            public class Derived : Base<int> { public override int Value => 0; }
            public interface IStore<T> { void Save(T value); }
            public interface IChild : IStore<int> {}
            public class Store : IStore<int> { public void Save(int value) {} }
            public class Mixed : Base<int>, IFirst { public override int Value => 0; }
            """;
        var compilation = CSharpCompilation.Create("Properties", [CSharpSyntaxTree.ParseText(source)], references, options);
        void Check(string type, string expected)
        {
            var property = compilation.GetTypeByMetadataName(type)!.GetMembers("Value").Single();
            var actual = Entry.InheritedIds(property, needsDocs: false);
            if (actual != expected)
                throw new InvalidDataException($"{type}.Value: expected '{expected}', got '{actual}'");
        }

        Check("Single", "P:IFirst.Value");
        Check("Both", "P:IFirst.Value\nP:ISecond.Value");
        Check("Generic", "P:IValue`1.Value");
        Check("Derived", "P:Base`1.Value");
        var store = compilation.GetTypeByMetadataName("Store")!;
        var method = Entry.InheritedIds(store.GetMembers("Save").Single(), needsDocs: true);
        if (method != "M:IStore`1.Save(`0)")
            throw new InvalidDataException($"Store.Save: expected generic declaration, got '{method}'");
        foreach (var (name, expected) in new[] {
            ("Derived", "T:Base`1"), ("Single", "T:IFirst"), ("IChild", "T:IStore`1"),
            ("Store", "T:IStore`1"), ("Both", "T:IFirst\nT:ISecond"), ("Mixed", "T:Base`1\nT:IFirst"),
            ("IFirst", "")
        })
        {
            var actual = Entry.InheritedIds(compilation.GetTypeByMetadataName(name)!, needsDocs: false);
            if (actual != expected)
                throw new InvalidDataException($"{name}: expected '{expected}', got '{actual}'");
        }
        Console.WriteLine("Self-test documentation inheritance passed");
    }
}
