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
    public void PartialClassSplitAcrossFiles_MergesUsingsWhenExpressionsMovedAndUsesSymbolAccessibility()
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
            using System.Linq;
            using CommunityToolkit.Mvvm.ComponentModel;
            using HKW.MVVM.SourceGenerator;

            namespace SampleApp;

            public partial class SplitWithUsingsViewModel
            {
                [ObservableProperty]
                public List<int> Items { get; set; } = new();

                [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Items))]
                public int NonZeroCount => Items.Where(static x => x != 0).Count();
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([partA, partB], AdditionalReferences);
        result.ThrowIfErrors();

        var sources = result.GetGeneratedSources();
        var classSource = sources.Single(static kv => kv.Key != "ChangeArgsCache.g.cs").Value;
        StringAssert.Contains(classSource, "using System.Linq;");
        StringAssert.Contains(classSource, "public partial class SplitWithUsingsViewModel");
    }

    [TestMethod]
    public void PartialClass_OmitsUsingsWhenNoExpressionMovedAndPreservesNamespaceScopedUsings()
    {
        const string plainVm = """
            using System.Collections.Generic;
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public partial class PlainObservableViewModel : ObservableObject
            {
                [ObservableProperty]
                public List<int> Items { get; set; } = new();
            }
            """;

        var plainResult = TestHelper.RunGenerator<MVVMGenerator>([plainVm], AdditionalReferences);
        plainResult.ThrowIfErrors();
        var plainSource = plainResult
            .GetGeneratedSources()
            .Single(static kv => kv.Key != "ChangeArgsCache.g.cs")
            .Value;
        Assert.IsFalse(plainSource.Contains("using System.Collections.Generic;"));

        const string nsScopedSource = """
            using CommunityToolkit.Mvvm.ComponentModel;
            using HKW.MVVM.SourceGenerator;

            namespace OuterNs.Helpers
            {
                public static class StringExt
                {
                    public static string Shout(this string value) => value + "!";
                }
            }

            namespace OuterNs.App
            {
                using Helpers;

                public partial class ScopedUsingViewModel : ObservableObject
                {
                    [ObservableProperty]
                    public string Title { get; set; } = "hi";

                    [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Title))]
                    public string LoudTitle => Title.Shout();
                }
            }
            """;

        var scopedResult = TestHelper.RunGenerator<MVVMGenerator>(
            [nsScopedSource],
            AdditionalReferences
        );
        scopedResult.ThrowIfErrors();
        var scopedGenerated = scopedResult
            .GetGeneratedSources()
            .Single(static kv => kv.Key != "ChangeArgsCache.g.cs")
            .Value;
        var nsIndex = scopedGenerated.IndexOf("namespace OuterNs.App", StringComparison.Ordinal);
        var usingIndex = scopedGenerated.IndexOf("using Helpers;", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, nsIndex);
        Assert.IsGreaterThan(nsIndex, usingIndex);
    }

    [TestMethod]
    public void PartialClass_ConflictingAliasesAndGlobalUsings_DoNotBreakGeneratedCompilation()
    {
        const string partGlobalAndAliasA = """
            global using System;
            using MyAlias = System.Text.StringBuilder;
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public partial class AliasConflictViewModel : ObservableObject
            {
                [ObservableProperty]
                public string Raw { get; set; } = "abc";
            }
            """;

        const string partAliasB = """
            using MyAlias = System.String;
            using CommunityToolkit.Mvvm.ComponentModel;
            using HKW.MVVM.SourceGenerator;

            namespace SampleApp;

            public partial class AliasConflictViewModel
            {
                [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Raw))]
                public string UpperRaw => MyAlias.Concat(Raw, "!");
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>(
            [partGlobalAndAliasA, partAliasB],
            AdditionalReferences
        );
        result.ThrowIfErrors();
        var classSource = result
            .GetGeneratedSources()
            .Single(static kv => kv.Key != "ChangeArgsCache.g.cs")
            .Value;
        Assert.IsFalse(classSource.Contains("global using"));
        StringAssert.Contains(classSource, "using MyAlias = System.String;");
        Assert.IsFalse(classSource.Contains("using MyAlias = System.Text.StringBuilder;"));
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
    public void Diagnostics_NotPartialClass_ReportsHKWMVVM0001()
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
        result.AssertHasDiagnostic("HKWMVVM0001", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_RelayCommandMissingCanExecuteProperty_ReportsHKWMVVM0005WithoutNullRef()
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
        result.AssertHasDiagnostic(
            "HKWMVVM0005",
            DiagnosticSeverity.Error,
            messageContains: "DoesNotExist"
        );
    }

    [TestMethod]
    public void Diagnostics_ObservableAsPropertyStructuralError_ReportsUniqueHKWMVVM0011()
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
        Assert.HasCount(1, result.GetDiagnostics("HKWMVVM0011"));
        result.AssertHasDiagnostic("HKWMVVM0011", DiagnosticSeverity.Error);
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
        foreach (
            var id in new[]
            {
                "HKWMVVM0002",
                "HKWMVVM0003",
                "HKWMVVM0004",
                "HKWMVVM0006",
                "HKWMVVM0007",
                "HKWMVVM0008",
                "HKWMVVM0009",
                "HKWMVVM0010",
                "HKWMVVM0012",
                "HKWMVVM0013",
            }
        )
        {
            result.AssertHasDiagnostic(id);
        }
    }

    [TestMethod]
    public void Diagnostics_ManualOnPropertyChangedOverrideWithBaseObserver_ReportsHKWMVVM0014()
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
        result.AssertHasDiagnostic("HKWMVVM0014", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void ChangeArgsCache_SanitizesHyphenAndLeadingDigitAssemblyName()
    {
        var compilation = TestHelper.CreateCompilation(
            "123-My.App-UI",
            ValidSource,
            additionalReferences: AdditionalReferences,
            fixedAssemblyName: true
        );
        var result = TestHelper.RunGeneratorFromCompilation<MVVMGenerator>(compilation);
        result.ThrowIfErrors();

        var cacheSource = result.GetGeneratedSources()["ChangeArgsCache.g.cs"];
        StringAssert.Contains(
            cacheSource,
            "internal static class _123_My_App_UI_PropertyChangedArgsCache"
        );
    }

    [TestMethod]
    public void FileLocalContainingOrTargetType_IsSkippedWithoutUnhandledException()
    {
        const string source = """
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            file partial class FileOuter
            {
                public partial class InnerVm : ObservableObject
                {
                    [ObservableProperty]
                    public string Name { get; set; } = string.Empty;
                }
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        result.ThrowIfErrors();
        Assert.IsEmpty(result.GetGeneratedSources());
    }

    [TestMethod]
    public void Diagnostics_InitOnlyObservableProperty_ReportsHKWMVVM0013()
    {
        const string source = """
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public partial class InitOnlyVm : ObservableObject
            {
                [ObservableProperty]
                public string Title { get; init; } = string.Empty;
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        result.AssertHasDiagnostic("HKWMVVM0013", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_RelayCommandInvalidReturnTypeAndDuplicateCommandName_ReportHKWMVVM0015AndHKWMVVM0016()
    {
        const string source = """
            using System.Threading.Tasks;
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;

            namespace SampleApp;

            public partial class InvalidCommandsVm : ObservableObject
            {
                [RelayCommand]
                private int ComputeNumber() => 42;

                [RelayCommand]
                private ValueTask UnsupportedValueTaskAsync() => default;

                [RelayCommand]
                private Task<int> UnsupportedGenericTaskAsync() => Task.FromResult(1);

                [RelayCommand]
                private void Refresh() { }

                [RelayCommand]
                private Task RefreshAsync() => Task.CompletedTask;
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        Assert.HasCount(3, result.GetDiagnostics("HKWMVVM0015"));
        Assert.HasCount(1, result.GetDiagnostics("HKWMVVM0016"));
    }

    [TestMethod]
    public void Diagnostics_RelayCommandCollidingWithExistingProperty_ReportsHKWMVVM0016_AndInvalidCanExecuteDoesNotPoisonName()
    {
        const string propertyCollisionSource = """
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;

            namespace SampleApp;

            public partial class PropertyCollisionVm : ObservableObject
            {
                public string SaveCommand { get; set; } = string.Empty;

                [RelayCommand]
                private void Save() { }
            }
            """;

        var collisionResult = TestHelper.RunGenerator<MVVMGenerator>(
            [propertyCollisionSource],
            AdditionalReferences
        );
        collisionResult.AssertHasDiagnostic("HKWMVVM0016", DiagnosticSeverity.Error);

        const string invalidFirstOverloadSource = """
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;

            namespace SampleApp;

            public partial class InvalidFirstOverloadVm : ObservableObject
            {
                [RelayCommand(CanExecute = "MissingProp")]
                private void Execute() { }

                [RelayCommand]
                private void Execute(int id) { }
            }
            """;

        var overloadResult = TestHelper.RunGenerator<MVVMGenerator>(
            [invalidFirstOverloadSource],
            AdditionalReferences
        );
        overloadResult.AssertHasDiagnostic("HKWMVVM0005", DiagnosticSeverity.Error);
        overloadResult.AssertNoDiagnostic("HKWMVVM0016");
    }

    [TestMethod]
    public void EmptyObservableObjectSubclass_EmitsZeroGeneratedSources()
    {
        const string emptyVm = """
            using CommunityToolkit.Mvvm.ComponentModel;

            namespace SampleApp;

            public partial class EmptyBaseViewModel : ObservableObject
            {
                public string RawName { get; set; } = string.Empty;
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([emptyVm], AdditionalReferences);
        result.ThrowIfErrors();
        Assert.IsEmpty(result.GetGeneratedSources());
    }

    [TestMethod]
    public void Diagnostics_RelayCommandMethodCanExecuteAndAsyncOptions_ReportHKWMVVM0017AndHKWMVVM0018()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;

            namespace SampleApp;

            public partial class AdvancedCommandDiagVm : ObservableObject
            {
                private int WrongReturnCanExecute() => 1;

                private bool WrongArgCanExecute(string text) => text.Length > 0;

                [RelayCommand(CanExecute = nameof(WrongReturnCanExecute))]
                private void RunA() { }

                [RelayCommand(CanExecute = nameof(WrongArgCanExecute))]
                private void RunB(int number) { }

                [RelayCommand(AllowConcurrentExecutions = true)]
                private void SyncWithConcurrent() { }

                [RelayCommand(FlowExceptionsToTaskScheduler = true)]
                private void SyncWithFlowExceptions() { }

                [RelayCommand(IncludeCancelCommand = true)]
                private void SyncWithCancelCommand() { }

                [RelayCommand]
                private Task BadAsyncSignature(int a, string b) => Task.CompletedTask;

                [RelayCommand(IncludeCancelCommand = true)]
                private Task AsyncCancelWithoutTokenAsync() => Task.CompletedTask;

                private bool InstanceCanExecute() => true;

                [RelayCommand(CanExecute = nameof(InstanceCanExecute))]
                private static void StaticCommandWithInstanceCanExecute() { }
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        Assert.HasCount(2, result.GetDiagnostics("HKWMVVM0017"));
        Assert.HasCount(3, result.GetDiagnostics("HKWMVVM0018"));
        Assert.HasCount(1, result.GetDiagnostics("HKWMVVM0019"));
        Assert.HasCount(1, result.GetDiagnostics("HKWMVVM0004"));
    }

    [TestMethod]
    public void RelayCommand_StaticMethods_EmitNonStaticPropertiesAndStaticLambdasWhenNoInstanceCapture()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;

            namespace SampleApp;

            public partial class StaticCommandCodegenVm : ObservableObject
            {
                [ObservableProperty]
                public bool IsReady { get; set; }

                private static bool CanPingStatic() => true;

                private static bool CanSendTextStatic(string text) => text.Length > 0;

                private bool CanExecuteInstance() => IsReady;

                // 混合静态宽类型重载与实例精确类型重载, 验证不会误生成 static lambda 触发 CS8820
                private static bool MixedCanApply(object? value) => value is not null;

                private bool MixedCanApply(string value) => IsReady && value.Length > 0;

                [RelayCommand]
                private static void Ping() { }

                [RelayCommand(CanExecute = nameof(CanSendTextStatic))]
                internal static void SendText(string text) { }

                [RelayCommand(CanExecute = nameof(CanPingStatic), IncludeCancelCommand = true)]
                protected static Task RunJobAsync(string tag, CancellationToken cancellationToken) =>
                    Task.CompletedTask;

                [RelayCommand(CanExecute = nameof(CanExecuteInstance))]
                public static void ExecuteWithInstanceGuard() { }

                [RelayCommand(CanExecute = nameof(MixedCanApply))]
                private static void ApplyMixed(string value) { }
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        result.ThrowIfErrors();

        var classSource = result
            .GetGeneratedSources()
            .Single(static kv => kv.Key != "ChangeArgsCache.g.cs")
            .Value;

        Assert.DoesNotContain("public static global::CommunityToolkit.Mvvm.Input.", classSource);
        Assert.Contains("static () => new(Ping));", classSource);
        Assert.Contains(
            "static () => new(static x => SendText(x!), static x => CanSendTextStatic(x!)));",
            classSource
        );
        Assert.Contains(
            "static () => new(static (x, ct) => RunJobAsync(x!, ct), static _ => CanPingStatic()));",
            classSource
        );
        Assert.Contains("() => new(ExecuteWithInstanceGuard, CanExecuteInstance));", classSource);
        Assert.Contains(
            "() => new(static x => ApplyMixed(x!), x => MixedCanApply(x!)));",
            classSource
        );
    }

    [TestMethod]
    public void Diagnostics_ObservableAsPropertyNonDirectToProperty_ReportsHKWMVVM0011()
    {
        const string source = """
            using System;
            using CommunityToolkit.Mvvm.ComponentModel;
            using HKW.MVVM;
            using HKW.MVVM.SourceGenerator;

            namespace SampleApp;

            public partial class FakeOaphWrapperVm : ObservableObject
            {
                [ObservableProperty]
                public string Name { get; set; } = string.Empty;

                private static Lazy<string> Wrap(ObservableAsPropertyHelper<string> helper) =>
                    new(() => helper.Value);

                [ObservableAsProperty]
                public string BadWrapped =>
                    Wrap(this.WhenAnyValue(x => x.Name).ToProperty(this, nameof(BadWrapped))).Value;
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        result.AssertHasDiagnostic("HKWMVVM0011", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_StaticPropertiesWithMvvmAttributesAndCanExecute_ReportHKWMVVM0020AndHKWMVVM0009()
    {
        const string source = """
            using CommunityToolkit.Mvvm.ComponentModel;
            using CommunityToolkit.Mvvm.Input;
            using HKW.MVVM;
            using HKW.MVVM.SourceGenerator;

            namespace SampleApp;

            public partial class StaticPropertyDiagVm : ObservableObject
            {
                [ObservableProperty]
                public string InstanceName { get; set; } = string.Empty;

                [ObservableProperty]
                public static bool StaticFlag { get; set; }

                [NotifyPropertyChangeFrom(nameof(InstanceName))]
                public static string StaticSummary => string.Empty;

                [ObservableProperty]
                [NotifyPropertyChangedFor(nameof(StaticTarget))]
                public string TriggerProp { get; set; } = string.Empty;

                public static int StaticTarget => 0;

                [NotifyPropertyChangeFrom(nameof(StaticFlag))]
                public string DependsOnStaticProp => string.Empty;

                [RelayCommand(CanExecute = nameof(StaticFlag))]
                private static void RunWithStaticPropCanExecute() { }
            }
            """;

        var result = TestHelper.RunGenerator<MVVMGenerator>([source], AdditionalReferences);
        Assert.HasCount(2, result.GetDiagnostics("HKWMVVM0020"));
        Assert.HasCount(2, result.GetDiagnostics("HKWMVVM0007"));
        Assert.HasCount(1, result.GetDiagnostics("HKWMVVM0009"));
    }
}
