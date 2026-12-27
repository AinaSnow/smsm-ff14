using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class ProductionPaths
{
    // Extract complete methods at execution time. Missing/ambiguous targets must fail the probe.
    public static void Run(string root, Action<bool, string> check)
    {
        try
        {
            SyntaxNode Read(string name) => CSharpSyntaxTree.ParseText(File.ReadAllText(
                Path.Combine(root, "src", "SMSM.Dalamud", name + ".cs"))).GetRoot();
            var plugin = Read("Plugin");
            var pipeline = Read("SsgiPipeline");
            var ui = Read("MainWindow");
            var hook = Read("Dx11ShaderHook");
            static MethodDeclarationSyntax Method(SyntaxNode node, string name) =>
                node.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.Text == name);
            var draw = Method(ui, "Draw");
            var save = draw.Body!.Statements.OfType<IfStatementSyntax>()
                .Single(i => i.Condition.ToString() == "visualChanged");
            var members = new List<string>();
            foreach (var name in new[] { "SaveConfigAndSync", "ApplyPresetShareCodeSmooth",
                                         "UpdatePresetCrossfade", "TryApplyEnvAutoPreset", "ResetEnvPresetLatch" })
                members.Add(Method(plugin, name).ToString());
            foreach (var name in new[] { "NotifyCameraPose", "ClearCameraPose", "UpdateSsgiConstantBuffers" })
                members.Add(Method(pipeline, name).ToString());
            foreach (var name in new[] { "TryRegisterOriginalShader", "RegisterGBufferTriggerPointer",
                                         "HandlePSSetShader", "OnBeforeDraw" })
                members.Add(Method(hook, name).ToString());
            members.AddRange(pipeline.DescendantNodes().OfType<StructDeclarationSyntax>()
                .Where(s => s.Identifier.Text is "SsgiParamsCb" or "BlurParamsCb").Select(s => s.ToString()));

            members.AddRange(ui.DescendantNodes().OfType<FieldDeclarationSyntax>()
                .Where(f => f.Declaration.Variables.Any(v => v.Identifier.Text is "StudioAnchorLabels" or "StudioRimDirLabels"))
                .Select(f => f.ToString()));
            // Run only the selected control, its tab's return/ref routing, and Draw's actual save branch.
            foreach (var property in new[] { "ShowLightGizmo", "StudioOnlyInGPose", "ComputeDofOnlyInGPose",
                "EnableZoneAutoPresets", "StudioAnchorMode", "StudioRimDirMode", "ComputeDofTrackTarget",
                "LoadPath", "ClearPath", "FogPreset" })
            {
                var button = property switch {
                    "LoadPath" => "加载 LUT", "ClearPath" => "卸载", "FogPreset" => "清晨薄雾", _ => null
                };
                var branch = button == null
                    ? ui.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                        .Single(a => a.Left.ToString() == "config." + property)
                        .Ancestors().OfType<IfStatementSyntax>().First()
                    : ui.DescendantNodes().OfType<IfStatementSyntax>()
                        .Single(i => i.Condition.ToString().Contains($"(\"{button}\")"));
                var tab = branch.Ancestors().OfType<MethodDeclarationSyntax>().First();
                var siblings = ((BlockSyntax)branch.Parent!).Statements;
                var local = button == null ? siblings[siblings.IndexOf(branch) - 1].ToString() : "";
                var call = draw.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Single(c => c.Expression.ToString() == tab.Identifier.Text)
                    .Ancestors().OfType<ExpressionStatementSyntax>().First();
                var flags = tab.Body!.Statements.OfType<LocalDeclarationStatementSyntax>()
                    .Where(x => x.Declaration.Variables.Any(v => v.Identifier.Text.EndsWith("changed", StringComparison.OrdinalIgnoreCase)));
                var result = tab.Body.Statements.Last();
                members.Add($$"""
                    void Toggle{{property}}() {
                        var config = Config;
                        bool visualChanged = false, prefChanged = false;
                        object hook = new();
                        var ssgi = this;
                        {{tab.ReturnType}} {{tab.Identifier}}{{tab.ParameterList.ToString().Replace("Dx11ShaderHook", "object")}} {
                            {{string.Join("\n", flags)}}
                            {{local}}
                            {{branch}}
                            {{result}}
                        }
                        {{call}}
                        {{save}}
                    }
                    """);
            }

            var template = File.ReadAllText(Path.Combine(root, "tests", "SMSM.Tests", "ProbeHost.cs.txt"));
            var source = template.Replace("// PRODUCTION_MEMBERS", string.Join("\n", members));
            var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Append(typeof(ProductionPaths).Assembly.Location).Distinct()
                .Select(path => MetadataReference.CreateFromFile(path));
            var compilation = CSharpCompilation.Create("R13Probe", [CSharpSyntaxTree.ParseText(source)], refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            if (!emit.Success)
                throw new InvalidOperationException(string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            var entry = Assembly.Load(stream.ToArray()).GetType("ProbeHost")!.GetMethod("Run")!;
            entry.CreateDelegate<Action<Action<bool, string>>>()(check);
        }
        catch (Exception ex)
        {
            check(false, $"Production path probe failed: {ex}");
        }
    }
}
