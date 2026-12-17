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
}
