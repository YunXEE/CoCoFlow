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
}
