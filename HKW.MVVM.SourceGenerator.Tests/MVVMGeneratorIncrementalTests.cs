using CommunityToolkit.Mvvm.ComponentModel;
using HKW.MVVM;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator.Tests;

[TestClass]
public sealed class MVVMGeneratorIncrementalTests
{
    private static readonly MetadataReference[] AdditionalReferences =
    [
        MetadataReference.CreateFromFile(typeof(ObservableObject).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(ObservableAsPropertyHelper<>).Assembly.Location),
        MetadataReference.CreateFromFile(
            typeof(NotifyPropertyChangeFromAttribute).Assembly.Location
        ),
    ];

    private const string ValidSource = """
        using CommunityToolkit.Mvvm.ComponentModel;
        using CommunityToolkit.Mvvm.Input;
        using HKW.MVVM;
        using HKW.MVVM.SourceGenerator;

        namespace SampleApp;

        public partial class SampleViewModel : ObservableObject
        {
            [ObservableProperty]
            public string Name { get; set; } = string.Empty;

            [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Name))]
            public bool IsValid => string.IsNullOrWhiteSpace(Name) is false;

            [RelayCommand(CanExecute = nameof(IsValid))]
            private void Submit() { }
        }
        """;

    [TestMethod]
    public void IncrementalCaching_ReusesOutputsWithoutRoslynTypeLeaks()
    {
        TestHelper.VerifyIncrementalCaching<MVVMGenerator>(
            [ValidSource],
            trackedStepNames: ["MVVMAssemblyName", "MVVMClasses", "MVVMChangeArgsCache"],
            additionalReferences: AdditionalReferences,
            requireCachedOutputs: true
        );
    }

    [TestMethod]
    public void GeneratedSource_UsesSafeHintNameWithHashSuffix()
    {
        var result = TestHelper.RunGenerator<MVVMGenerator>([ValidSource], AdditionalReferences);
        result.ThrowIfErrors();

        var sources = result.GetGeneratedSources();
        Assert.HasCount(2, sources);
        Assert.IsTrue(sources.ContainsKey("ChangeArgsCache.g.cs"));

        var classHintName = sources.Keys.Single(static key => key != "ChangeArgsCache.g.cs");
        StringAssert.StartsWith(classHintName, "SampleApp_SampleViewModel_");
        StringAssert.EndsWith(classHintName, ".g.cs");
        StringAssert.Contains(
            sources[classHintName],
            "public void SetPropertyName(ref string backingField, string newValue)"
        );
    }

    [TestMethod]
    public void PartialClassSplitAcrossFiles_GeneratesSingleOutput()
    {
        const string partA = """
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public partial class SplitViewModel : ObservableObject
            {
                [ObservableProperty]
                public string First { get; set; } = string.Empty;
            }
            """;
        const string partB = """
                using CommunityToolkit.Mvvm.ComponentModel;

                namespace SampleApp;

                public partial class SplitViewModel
                {
                [ObservableProperty]
                public string Second { get; set; } = string.Empty;
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([partA, partB], AdditionalReferences);
        result.ThrowIfErrors();

        var sources = result.GetGeneratedSources();
        Assert.HasCount(2, sources);
        var classSource = sources.Single(static kv => kv.Key != "ChangeArgsCache.g.cs").Value;
        StringAssert.Contains(classSource, "SetPropertyFirst");
        StringAssert.Contains(classSource, "SetPropertySecond");
    }

    [TestMethod]
    public void PartialClassSplitAcrossFiles_MergesUsingsAndUsesSymbolAccessibility()
    {
        const string partA = """
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            partial class SplitWithUsingsViewModel : ObservableObject
            {
                [ObservableProperty]
                public string First { get; set; } = string.Empty;
            }
            """;
        const string partB = """
            using System.Collections.Generic;
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public partial class SplitWithUsingsViewModel
            {
                [ObservableProperty]
                public List<int> Items { get; set; } = new();
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([partA, partB], AdditionalReferences);
        result.ThrowIfErrors();

        var sources = result.GetGeneratedSources();
        var classSource = sources.Single(static kv => kv.Key != "ChangeArgsCache.g.cs").Value;
        StringAssert.Contains(classSource, "using System.Collections.Generic;");
        StringAssert.Contains(classSource, "public partial class SplitWithUsingsViewModel");
    }

    [TestMethod]
    public void IncrementalCaching_NoObservableMembersDoesNotBreakCacheCheck()
    {
        const string emptyVm = """
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public partial class EmptyViewModel : ObservableObject
            {
                public string Plain { get; set; } = string.Empty;
            }
            """;

        TestHelper.VerifyIncrementalCaching<MVVMGenerator>(
            [emptyVm],
            trackedStepNames: ["MVVMAssemblyName", "MVVMClasses", "MVVMChangeArgsCache"],
            additionalReferences: AdditionalReferences,
            requireCachedOutputs: true
        );
    }

    [TestMethod]
    public void Diagnostics_NotPartialClass_ReportsMVVM0001()
    {
        const string source = """
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public class NonPartialViewModel : ObservableObject
            {
                [ObservableProperty]
                public string Name { get; set; } = string.Empty;
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "MVVM0001");
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void Diagnostics_RelayCommandMissingCanExecuteProperty_ReportsMVVM0005WithoutNullRef()
    {
        const string source = """
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;

            namespace SampleApp;

            public partial class MissingCanExecuteViewModel : ObservableObject
            {
                [RelayCommand(CanExecute = "DoesNotExist")]
                private void Save() { }
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "MVVM0005");
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
        StringAssert.Contains(diagnostic.GetMessage(), "DoesNotExist");
    }

    [TestMethod]
    public void Diagnostics_ObservableAsPropertyStructuralError_ReportsUniqueMVVM0011()
    {
        const string source = """
            using CommunityToolkit.Mvvm.ComponentModel;
            using HKW.MVVM.SourceGenerator;

            namespace SampleApp;

            public partial class InvalidOaphViewModel : ObservableObject
            {
                [ObservableAsProperty]
                public string BadProperty => "not-a-to-property-chain";
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "MVVM0011");
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void Diagnostics_AllRemainingMvvmRulesReportExpectedDiagnostics()
    {
        const string source = """
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;
            using HKW.MVVM.SourceGenerator;

            namespace SampleApp;

            public partial class DiagnosticViewModel : ObservableObject
            {
                private string _backing = string.Empty;

                [ObservableProperty]
                public string NoSetter => string.Empty;

                [ObservableProperty]
                public string CustomBacking
                {
                    get => _backing;
                    set => _backing = value;
                }

                [ObservableProperty]
                [NotifyPropertyChangedFor(nameof(WritableTarget))]
                [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
                public string Name { get; set; } = string.Empty;

                public string WritableTarget { get; set; } = string.Empty;

                [NotifyPropertyChangeFrom(nameof(Name))]
                public string FromWithSetter { get; set; } = string.Empty;

                [NotifyPropertyChangeFrom(nameof(Name), nameof(Name))]
                public string DuplicateFrom => Name;

                [NotifyPropertyChangeFrom("MissingProp")]
                public string MissingFrom => Name;

                public bool NotObservableFlag => true;

                [RelayCommand]
                private void TooManyArgs(int a, int b) { }

                [RelayCommand(CanExecute = nameof(NotObservableFlag))]
                private void Save() { }

                [NotifyPropertyChangeFrom(nameof(CycleB))]
                public int CycleA => CycleB + 1;

                [NotifyPropertyChangeFrom(nameof(CycleA))]
                public int CycleB => CycleA + 1;
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        var ids = result.Diagnostics.Select(static d => d.Id).ToHashSet();

        CollectionAssert.IsSubsetOf(
            new[]
            {
                "MVVM0002",
                "MVVM0003",
                "MVVM0004",
                "MVVM0006",
                "MVVM0007",
                "MVVM0008",
                "MVVM0009",
                "MVVM0010",
                "MVVM0012",
                "MVVM0013",
            },
            ids.ToArray()
        );
    }

    [TestMethod]
    public void Diagnostics_ManualOnPropertyChangedOverrideWithBaseObserver_ReportsMVVM0014()
    {
        const string source = """
            using System.ComponentModel;
            using CommunityToolkit.Mvvm.ComponentModel;
            using HKW.MVVM.SourceGenerator;

            namespace SampleApp;

            public partial class BaseVm : ObservableObject
            {
                [ObservableProperty]
                public string Title { get; set; } = string.Empty;
            }

            public partial class ConflictDerivedVm : BaseVm
            {
                [NotifyPropertyChangeFrom(nameof(Title))]
                public bool HasTitle => string.IsNullOrEmpty(Title) is false;

                protected override void OnPropertyChanged(PropertyChangedEventArgs e)
                {
                    base.OnPropertyChanged(e);
                }
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "MVVM0014");
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void ChangeArgsCache_SanitizesHyphenAndLeadingDigitAssemblyName()
    {
        var syntaxTree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(ValidSource);
        var baseRefs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path));
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "123-My.App-UI",
            [syntaxTree],
            baseRefs.Concat(AdditionalReferences),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary
            )
        );
        var driver = Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver.Create(
            new MVVMGenerator()
        );
        driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var diagnostics
        );

        Assert.IsFalse(diagnostics.Any(static d => d.Severity == DiagnosticSeverity.Error));
        var compileErrors = outputCompilation
            .GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(static d => d.ToString()))
        );

        var cacheTree = outputCompilation.SyntaxTrees.Single(static t =>
            t.FilePath.EndsWith("ChangeArgsCache.g.cs", StringComparison.Ordinal)
        );
        StringAssert.Contains(
            cacheTree.ToString(),
            "internal static class _123_My_App_UI_PropertyChangedArgsCache"
        );
    }
}
