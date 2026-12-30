using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

internal sealed class ApiOverloads
{
    private readonly DiagnosticAnalyzer analyzer;
    private readonly Dictionary<string, string> rules;

    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }
        public Assembly LoadFromPath(string fullPath) => AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
    }

    private static AnalyzerFileReference Load(string path)
    {
        var reference = new AnalyzerFileReference(path, new Loader());
        reference.AnalyzerLoadFailed += (_, e) => throw new InvalidDataException($"{path}: {e.Message}", e.Exception);
        return reference;
    }

    private sealed class Input(string path) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken token = default) =>
            SourceText.From(File.ReadAllText(Path), Encoding.UTF8);
    }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private ApiOverloads(string dll, JsonElement tool)
    {
        if (Hash(File.ReadAllBytes(dll)) != tool.GetProperty("dllSha256").GetString())
            throw new InvalidDataException("Unexpected PublicApiAnalyzers binary");
        var candidates = Load(dll).GetAnalyzers(LanguageNames.CSharp);
        var name = tool.GetProperty("analyzer").GetString();
        analyzer = candidates.SingleOrDefault(a => a.GetType().FullName == name)
            ?? throw new InvalidDataException($"Missing {name}, found {string.Join(", ", candidates.Select(a => a.GetType()))}");
        rules = tool.GetProperty("rules").Deserialize<Dictionary<string, string>>()!;
        if (!rules.Keys.Order().SequenceEqual(["RS0026", "RS0027"]) || rules.Values.Any(v => v != "Warning"))
            throw new InvalidDataException("Unexpected overload rule configuration");
        foreach (var id in rules.Keys)
        {
            var descriptor = analyzer.SupportedDiagnostics.Single(d => d.Id == id);
            Console.WriteLine($"{id}: {descriptor.Title.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private static void CheckErrors(IEnumerable<Diagnostic> diagnostics)
    {
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error ||
            d.Id is "CS8784" or "CS8785" or "CS8032").ToArray();
        if (errors.Length != 0)
            throw new InvalidDataException(string.Join(Environment.NewLine, errors.Select(d => d.ToString())));
    }

    internal async Task<(Diagnostic[] Hits, int Actions)> Analyze(CSharpCompilation compilation)
    {
        var options = compilation.Options.SpecificDiagnosticOptions.ToBuilder();
        foreach (var rule in analyzer.SupportedDiagnostics)
            options[rule.Id] = rules.ContainsKey(rule.Id) ? ReportDiagnostic.Warn : ReportDiagnostic.Suppress;
        compilation = compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(options.ToImmutable()));
        foreach (var rule in analyzer.SupportedDiagnostics.Where(d => rules.ContainsKey(d.Id)))
            if (rule.GetEffectiveSeverity(compilation.Options) != ReportDiagnostic.Warn)
                throw new InvalidDataException($"{compilation.AssemblyName}: disabled {rule.Id}");
        CheckErrors(compilation.GetDiagnostics());
        var settings = new CompilationWithAnalyzersOptions(new AnalyzerOptions([]), null,
            concurrentAnalysis: true, logAnalyzerExecutionTime: true, reportSuppressedDiagnostics: true);
        var analysis = await compilation.WithAnalyzers([analyzer], settings).GetAnalysisResultAsync(default);
        var telemetry = analysis.AnalyzerTelemetryInfo[analyzer];
        int actions = telemetry.SymbolActionsCount;
        if (actions == 0 || telemetry.ExecutionTime <= TimeSpan.Zero)
            throw new InvalidDataException($"{compilation.AssemblyName}: no analyzer activity");
        var hits = analysis.GetAllDiagnostics().ToArray();
        foreach (var hit in hits)
            if (!rules.ContainsKey(hit.Id) || hit.IsSuppressed || hit.Severity != DiagnosticSeverity.Warning)
                throw new InvalidDataException($"Unexpected analyzer diagnostic: {hit}");
        return (hits, actions);
    }

    internal static string Member(Compilation compilation, Diagnostic hit)
    {
        var tree = hit.Location.SourceTree ?? throw new InvalidDataException(hit.ToString());
        var model = compilation.GetSemanticModel(tree);
        var declaration = tree.GetRoot().FindToken(hit.Location.SourceSpan.Start).Parent!.AncestorsAndSelf()
            .Select(node => model.GetDeclaredSymbol(node)).OfType<IMethodSymbol>().First();
        return declaration.ToDisplayString();
    }

    private async Task<object> Inspect(string host, string package, string name, string response)
    {
        var compiler = BeeCompiler.Parse(host, response);
        CheckErrors(compiler.Errors);
        if (compiler.OutputFileName != name + ".dll" || compiler.SourceFiles.IsEmpty)
            throw new InvalidDataException($"{name}: empty or mismatched Bee response");
        string Relative(string path) => Path.GetRelativePath(package, path).Replace('\\', '/');
        var sources = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var trees = compiler.SourceFiles.Select(file =>
        {
            var bytes = File.ReadAllBytes(file.Path);
            var normalized = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n");
            sources.Add(Relative(file.Path), Hash(Encoding.UTF8.GetBytes(normalized)));
            return CSharpSyntaxTree.ParseText(SourceText.From(bytes, bytes.Length, Encoding.UTF8),
                compiler.ParseOptions, file.Path);
        }).ToArray();
        var compilation = CSharpCompilation.Create(name, trees, BeeCompiler.References(host, compiler),
            compiler.CompilationOptions);
        var generators = compiler.AnalyzerReferences.SelectMany(file =>
            Load(Path.GetFullPath(file.FilePath, host)).GetGenerators(LanguageNames.CSharp)).ToArray();
        var additional = compiler.AdditionalFiles.Select(file => new Input(file.Path));
        var driver = CSharpGeneratorDriver.Create(generators, additional, compiler.ParseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);
        CheckErrors(diagnostics);
        var (hits, actions) = await Analyze((CSharpCompilation)generated);
        var inputs = new[] { response, response + "2", Path.ChangeExtension(response, ".dll") }
            .ToDictionary(path => Path.GetFileName(path), path => Hash(File.ReadAllBytes(path)));
        Console.WriteLine($"{name}: {sources.Count} files, {generators.Length} generators, {actions} actions, {hits.Length} hits");
        return new
        {
            inputs, sources, analyzer = analyzer.GetType().FullName, executed = true, actions, rules,
            diagnostics = hits.Select(hit =>
            {
                var tree = hit.Location.SourceTree ?? throw new InvalidDataException(hit.ToString());
                return new
                {
                    rule = hit.Id, file = Relative(tree.FilePath),
                    line = hit.Location.GetLineSpan().StartLinePosition.Line + 1,
                    member = Member(generated, hit), message = hit.GetMessage(CultureInfo.InvariantCulture)
                };
            }).ToArray()
        };
    }

    public static async Task Run(string request, string output)
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(request));
        var root = json.RootElement;
        string Arg(string key) => root.GetProperty(key).GetString()!;
        var checker = new ApiOverloads(Arg("dll"), root.GetProperty("tool"));
        var selfTests = await ApiOverloadTests.Run(checker);
        var assemblies = new Dictionary<string, object>();
        foreach (var response in root.GetProperty("responses").EnumerateObject())
            assemblies.Add(response.Name, await checker.Inspect(Arg("host"), Arg("package"),
                response.Name, response.Value.GetString()!));
        File.WriteAllText(output, JsonSerializer.Serialize(new { selfTests, assemblies }));
    }
}
