using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var repo = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
if (args.Length > 2 && args[2] == "format")
{
    using var catalog = JsonDocument.Parse(File.ReadAllText(output));
    foreach (var relative in catalog.RootElement.GetProperty("cases").EnumerateArray().Where(c => c.GetProperty("framework").GetString() == "xunit").Select(c => c.GetProperty("file").GetString()!).Distinct())
    {
        var file = Path.Combine(repo, relative);
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot();
        var caseMethodsToFormat = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => m.AttributeLists.SelectMany(a => a.Attributes).Any(a => a.Name.ToString() == "Trait" && a.ToString().Contains("SafetyScope"))).ToArray();
        root = root.ReplaceNodes(caseMethodsToFormat, (original, rewritten) => {
            if (rewritten.Body is not null && rewritten.ParameterList.Parameters.Any(p => p.Identifier.Text == "testCaseId") && !rewritten.Body.ToString().Contains("_ = testCaseId"))
                rewritten = rewritten.WithBody(rewritten.Body.WithStatements(rewritten.Body.Statements.Insert(0, SyntaxFactory.ParseStatement("_ = testCaseId;"))));
            return (MethodDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(rewritten.WithoutTrivia().NormalizeWhitespace(eol: "\r\n").ToFullString().Replace("\r\n", "\r\n    "))!
                .WithLeadingTrivia(original.GetLeadingTrivia()).WithTrailingTrivia(original.GetTrailingTrivia());
        });
        File.WriteAllText(file, root.ToFullString());
    }
    Console.WriteLine("Formatted registered methods and used case correlation metadata; behavioral assertions unchanged.");
    return;
}
if (args.Length > 2 && args[2] == "stamp")
{
    using var catalog = JsonDocument.Parse(File.ReadAllText(output));
    var cases = catalog.RootElement.GetProperty("cases").EnumerateArray().Where(c => c.GetProperty("framework").GetString() == "xunit").ToArray();
    foreach (var fileGroup in cases.GroupBy(c => c.GetProperty("file").GetString()!))
    {
        var file = Path.Combine(repo, fileGroup.Key);
        var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file));
        var root = tree.GetRoot();
        var groups = fileGroup.GroupBy(c => c.GetProperty("method").GetString()!).ToDictionary(g => g.Key, g => g.ToArray());
        var targets = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => groups.ContainsKey(m.Identifier.Text)).ToArray();
        root = root.ReplaceNodes(targets, (original, rewritten) => {
            var rows = groups[original.Identifier.Text];
            var inlineIndex = 0;
            var lists = new List<AttributeListSyntax>();
            foreach (var list in rewritten.AttributeLists)
            {
                var attrs = new List<AttributeSyntax>();
                foreach (var attr in list.Attributes)
                {
                    if (attr.Name.ToString() == "Trait" && attr.ArgumentList?.Arguments.FirstOrDefault()?.Expression.ToString() is "\"TestCaseId\"" or "\"TestLevel\"" or "\"SafetyScope\"") continue;
                    var updated = attr;
                    if (attr.Name.ToString() == "InlineData")
                    {
                        var id = rows[inlineIndex++].GetProperty("id").GetString()!;
                        updated = attr.WithArgumentList(attr.ArgumentList!.WithArguments(attr.ArgumentList.Arguments.Insert(0,
                            SyntaxFactory.AttributeArgument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(id))))));
                    }
                    else if (attr.Name.ToString().EndsWith("Fact"))
                    {
                        var display = rows[0].GetProperty("id").GetString()! + " | " + original.Identifier.Text;
                        var argument = SyntaxFactory.AttributeArgument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(display)))
                            .WithNameEquals(SyntaxFactory.NameEquals("DisplayName"));
                        var existing = (attr.ArgumentList ?? SyntaxFactory.AttributeArgumentList());
                        existing = existing.WithArguments(SyntaxFactory.SeparatedList(existing.Arguments.Where(a => a.NameEquals?.Name.Identifier.Text != "DisplayName")));
                        updated = attr.WithArgumentList(existing.AddArguments(argument));
                    }
                    attrs.Add(updated);
                }
                if (attrs.Count != 0) lists.Add(list.WithAttributes(SyntaxFactory.SeparatedList(attrs)));
            }
            AttributeListSyntax Trait(string key, string value) => SyntaxFactory.ParseCompilationUnit($"[Trait(\"{key}\", \"{value}\")] class T {{ }}").DescendantNodes().OfType<AttributeListSyntax>().First()
                .WithTrailingTrivia(SyntaxFactory.EndOfLine(Environment.NewLine), SyntaxFactory.Whitespace("    "));
            lists.Add(Trait("SafetyScope", "true"));
            lists.Add(Trait("TestLevel", rows[0].GetProperty("level").GetString()!));
            if (inlineIndex == 0) lists.Add(Trait("TestCaseId", rows[0].GetProperty("id").GetString()!));
            rewritten = rewritten.WithAttributeLists(SyntaxFactory.List(lists));
            if (inlineIndex > 0)
            {
                var parameters = new[] { SyntaxFactory.Parameter(SyntaxFactory.Identifier("testCaseId")).WithType(SyntaxFactory.ParseTypeName("string ")) }.Concat(rewritten.ParameterList.Parameters);
                rewritten = rewritten.WithParameterList(rewritten.ParameterList.WithParameters(SyntaxFactory.SeparatedList(parameters)));
            }
            return rewritten;
        });
        var errors = CSharpSyntaxTree.ParseText(root.ToFullString()).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
        File.WriteAllText(file, root.ToFullString());
    }
    Console.WriteLine($"Stamped {cases.Length} independent xUnit rows.");
    return;
}
var files = Directory.EnumerateFiles(Path.Combine(repo, "backend/tests"), "*.cs", SearchOption.AllDirectories)
    .Where(p => !p.Contains("/obj/") && !p.Contains("\\obj\\") && !p.Contains("\\bin\\") && !p.Contains("Safety.TestCatalog"))
    .Where(p => p.Contains("SafetyMonitoring") || p.Contains("SafetyAlertsAuthorization") || p.Contains("SafetyThresholdSynchronization")
        || (p.Contains("ManageEquipments") && Path.GetFileName(p).Contains("Camera"))
        || p.Contains("GetIncidentStatisticsHandlerTests"))
    .Order().ToArray();
var methods = new List<object>();
var supports = new List<object>();
foreach (var file in files)
{
    var source = File.ReadAllText(file);
    var tree = CSharpSyntaxTree.ParseText(source);
    var root = tree.GetRoot();
    var path = Path.GetRelativePath(repo, file).Replace('\\', '/');
    foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
    {
        var attributes = method.AttributeLists.SelectMany(a => a.Attributes).ToArray();
        var isTest = attributes.Any(a => a.Name.ToString().EndsWith("Fact") || a.Name.ToString().EndsWith("Theory"));
        var cls = method.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.Text;
        var ns = root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
        var row = new {
            file = path, @class = cls, ns, name = method.Identifier.Text,
            start = method.SpanStart, length = method.Span.Length,
            line = tree.GetLineSpan(method.Span).StartLinePosition.Line + 1,
            parameters = method.ParameterList.Parameters.Select(p => new { name = p.Identifier.Text, type = p.Type?.ToString() }),
            parameterStart = method.ParameterList.OpenParenToken.Span.End,
            bodyStart = method.Body?.OpenBraceToken.Span.End,
            code = method.ToString(), body = method.Body?.ToString() ?? method.ExpressionBody?.ToString(),
            attributes = attributes.Select(a => new { name = a.Name.ToString(), args = a.ArgumentList?.Arguments.Select(x => x.Expression.ToString()).ToArray(), start = a.SpanStart, length = a.Span.Length }),
            statements = method.Body?.Statements.Select(s => new { start = s.SpanStart, length = s.Span.Length, code = s.ToString(), kind = s.Kind().ToString() }),
            assertions = method.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.Expression.ToString().StartsWith("Assert.")
                || System.Text.RegularExpressions.Regex.IsMatch(i.Expression.ToString(), @"\.Verify(All|NoOtherCalls)?$")).Select(i => i.ToString()).ToArray(),
            assertion_details = method.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.Expression.ToString().StartsWith("Assert.")
                || System.Text.RegularExpressions.Regex.IsMatch(i.Expression.ToString(), @"\.Verify(All|NoOtherCalls)?$"))
                .Select(i => new { code = i.ToString(), guards = i.Ancestors().OfType<IfStatementSyntax>()
                    .Select(branch => branch.Statement.Span.Contains(i.Span) ? branch.Condition.ToString() : "!(" + branch.Condition + ")").Reverse().ToArray() }).ToArray(),
            inputs = method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(v => v.Initializer != null
                && !v.Identifier.Text.StartsWith("expected", StringComparison.OrdinalIgnoreCase)
                && !v.Initializer!.Value.ToString().Contains("Assert.")
                && !v.Initializer.Value.ToString().Contains("await ")
                && !v.Initializer.Value.ToString().Contains(".Setup"))
                .Select(v => new { name = v.Identifier.Text, value = v.Initializer!.Value.ToString() }).ToArray(),
            requests = method.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => System.Text.RegularExpressions.Regex.IsMatch(i.Expression.ToString(), @"\.(Get|Post|Patch|Put|Delete)(AsJson|FromJson)?Async$")).Select(i => i.ToString()).ToArray(),
            calls = method.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(i => i.Expression.ToString()).Distinct().ToArray()
            , operations = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(i => !i.Expression.ToString().StartsWith("Assert.") && !i.Expression.ToString().StartsWith("It.")
                    && !System.Text.RegularExpressions.Regex.IsMatch(i.Expression.ToString(), @"\.(Verify(All|NoOtherCalls)?|Setup(Get)?)$"))
                .Select(i => i.ToString()).Distinct().ToArray()
        };
        if (isTest) methods.Add(row); else supports.Add(row);
    }
    foreach (var member in root.DescendantNodes().Where(n => n is FieldDeclarationSyntax or ConstructorDeclarationSyntax or PropertyDeclarationSyntax))
        supports.Add(new { file = path, code = member.ToString(), kind = member.Kind().ToString() });
}
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, JsonSerializer.Serialize(new { files = files.Select(p => Path.GetRelativePath(repo, p).Replace('\\', '/')), methods, supports }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Scanned {files.Length} files; {methods.Count} test methods; evidence {output}");
