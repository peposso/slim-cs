// Survey: which C# constructs of a project SlimCs does not support yet, counted with Roslyn, plus what SlimCs's own
// compiler says about each file (the first error). Usage: dotnet run --project tools/SlimCs.Survey -- <dir or .cs>...
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var files = args.SelectMany(a => Directory.Exists(a) ? Directory.EnumerateFiles(a, "*.cs", SearchOption.AllDirectories) : new[] { a })
    .Where(f => !f.Replace(Path.DirectorySeparatorChar, (char)47).Contains("/obj/")).ToList();
var counts = new Dictionary<string, (int N, string First)>();
int lines = 0;

void Hit(string what, SyntaxNode n)
{
    var p = n.GetLocation().GetLineSpan();
    var at = $"{Path.GetFileName(p.Path)}:{p.StartLinePosition.Line + 1}";
    counts[what] = counts.TryGetValue(what, out var c) ? (c.N + 1, c.First) : (1, at);
}

bool InScriptType(SyntaxNode n) => n.Ancestors().Any(a => a is TypeDeclarationSyntax);

foreach (var f in files)
{
    var text = File.ReadAllText(f);
    lines += text.Count(ch => ch == '\n');
    var tree = CSharpSyntaxTree.ParseText(text, path: f);
    foreach (var n in tree.GetRoot().DescendantNodes())
    {
        switch (n)
        {
            case BaseNamespaceDeclarationSyntax: Hit("namespace", n); break;
            case InterfaceDeclarationSyntax: Hit("interface declaration", n); break;
            case StructDeclarationSyntax: Hit("struct declaration", n); break;
            case RecordDeclarationSyntax: Hit("record", n); break;
            case EnumDeclarationSyntax: Hit("enum declaration", n); break;
            case DelegateDeclarationSyntax: Hit("delegate declaration", n); break;
            case EventFieldDeclarationSyntax or EventDeclarationSyntax: Hit("event", n); break;
            case OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax: Hit("operator overload", n); break;
            case IndexerDeclarationSyntax: Hit("indexer declaration", n); break;
            case DestructorDeclarationSyntax: Hit("finalizer", n); break;
            case YieldStatementSyntax: Hit("yield (iterator)", n); break;
            case AwaitExpressionSyntax: Hit("await", n); break;
            case LockStatementSyntax: Hit("lock", n); break;
            case GotoStatementSyntax: Hit("goto", n); break;
            case UnsafeStatementSyntax or FixedStatementSyntax or PointerTypeSyntax: Hit("unsafe / pointers", n); break;
            case CheckedExpressionSyntax or CheckedStatementSyntax: Hit("checked / unchecked", n); break;
            case ClassDeclarationSyntax cd:
                if (cd.Parent is TypeDeclarationSyntax) Hit("nested class", n);
                if (cd.TypeParameterList != null) Hit("generic class", n);
                if (cd.BaseList != null) Hit("class with base list (inheritance / interfaces)", n);
                if (cd.Modifiers.Any(SyntaxKind.StaticKeyword)) Hit("static class", n);
                if (cd.Modifiers.Any(SyntaxKind.AbstractKeyword)) Hit("abstract class", n);
                if (cd.Modifiers.Any(SyntaxKind.PartialKeyword)) Hit("partial class", n);
                if (cd.AttributeLists.Count > 0) Hit("attribute", n);
                break;
            case MethodDeclarationSyntax md:
                if (md.Modifiers.Any(SyntaxKind.StaticKeyword) && InScriptType(md)) Hit("static method", n);
                if (md.Modifiers.Any(SyntaxKind.VirtualKeyword) || md.Modifiers.Any(SyntaxKind.OverrideKeyword) || md.Modifiers.Any(SyntaxKind.AbstractKeyword)) Hit("virtual / override / abstract method", n);
                if (md.TypeParameterList != null) Hit("generic method", n);
                if (md.ParameterList.Parameters.Any(p => p.Modifiers.Any(SyntaxKind.ThisKeyword))) Hit("extension method", n);
                if (md.ParameterList.Parameters.Any(p => p.Modifiers.Any(SyntaxKind.ParamsKeyword))) Hit("params", n);
                if (md.ParameterList.Parameters.Any(p => p.Default != null)) Hit("optional parameter", n);
                break;
            case FieldDeclarationSyntax fd:
                if (fd.Modifiers.Any(SyntaxKind.ConstKeyword)) Hit("const member", n);
                else if (fd.Modifiers.Any(SyntaxKind.StaticKeyword)) Hit("static field", n);
                break;
            case PropertyDeclarationSyntax pd:
                if (pd.Modifiers.Any(SyntaxKind.StaticKeyword)) Hit("static property", n);
                break;
            case ConstructorDeclarationSyntax ctor:
                if (ctor.Modifiers.Any(SyntaxKind.StaticKeyword)) Hit("static constructor", n);
                if (ctor.Initializer != null) Hit("constructor initializer (this / base)", n);
                break;
            case BaseExpressionSyntax: Hit("base.", n); break;
            case UsingStatementSyntax: Hit("using statement", n); break;
            case LocalDeclarationStatementSyntax ld when ld.UsingKeyword != default: Hit("using declaration", n); break;
            case SwitchExpressionSyntax: Hit("switch expression", n); break;
            case IsPatternExpressionSyntax: Hit("is pattern", n); break;
            case CasePatternSwitchLabelSyntax: Hit("case pattern", n); break;
            case TupleExpressionSyntax or TupleTypeSyntax: Hit("tuple", n); break;
            case InterpolatedStringExpressionSyntax: Hit("string interpolation", n); break;
            case QueryExpressionSyntax: Hit("LINQ query", n); break;
            case AnonymousObjectCreationExpressionSyntax: Hit("anonymous type", n); break;
            case ObjectCreationExpressionSyntax { Initializer: not null }: Hit("object / collection initializer", n); break;
            case ThrowExpressionSyntax: Hit("throw expression", n); break;
            case ConditionalAccessExpressionSyntax: Hit("?.", n); break;
            case DefaultExpressionSyntax: Hit("default(T)", n); break;
            case TypeOfExpressionSyntax: Hit("typeof", n); break;
            case RefExpressionSyntax or RefTypeSyntax: Hit("ref local / return", n); break;
        }
    }
}

Console.WriteLine($"{files.Count} files, {lines} lines\n");
Console.WriteLine("construct (Roslyn)                                  count  first at");
foreach (var (k, (n, at)) in counts.OrderByDescending(kv => kv.Value.N))
    Console.WriteLine($"{k,-50} {n,6}  {at}");

Console.WriteLine("\nSlimCs compile (first error per file):");
foreach (var f in files)
{
    string r;
    try { SlimCs.SlimScript.Compile<object>(File.ReadAllText(f) + "\nnull"); r = "ok"; }
    catch (SlimCs.SlimCsException e) { r = e.Message.Split('\n')[0]; }
    catch (Exception e) { r = e.GetType().Name + ": " + e.Message; }
    Console.WriteLine($"  {Path.GetFileName(f)}: {r}");
}
