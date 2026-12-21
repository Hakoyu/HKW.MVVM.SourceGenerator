using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace HKW.MVVM.SourceGenerator.Tests;

[TestClass]
public sealed class DIGeneratorIncrementalTests
{
    private static readonly MetadataReference[] AdditionalReferences =
    [
        MetadataReference.CreateFromFile(typeof(DIConfigurationBase).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(IServiceCollection).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(ServiceCollection).Assembly.Location),
    ];

    private const string ValidSource = """
        using HKW.MVVM.SourceGenerator;
        using Microsoft.Extensions.DependencyInjection;

        namespace SampleApp;

        public sealed class FooService;

        public sealed class BarService(FooService foo)
        {
            public FooService Foo { get; } = foo;
        }

        public sealed partial class AppServices : DIConfigurationBase
        {
            protected override void Configure(IServiceCollection services)
            {
                RegisterSingleton<FooService>();
                Register<BarService>();
            }
        }
        """;

    [TestMethod]
    public void IncrementalCaching_ReusesOutputsWithoutRoslynTypeLeaks()
    {
        TestHelper.VerifyIncrementalCaching<DIGenerator>(
            [ValidSource],
            trackedStepNames: ["DIConfigurationModels", "DIRegistrationScans", "DIConfigurations"],
            additionalReferences: AdditionalReferences,
            requireCachedOutputs: true
        );
    }

    [TestMethod]
    public void GeneratedSource_UsesSafeHintNameWithDISuffix()
    {
        var result = TestHelper.RunGenerator<DIGenerator>([ValidSource], AdditionalReferences);
        result.ThrowIfErrors();

        var sources = result.GetGeneratedSources();
        Assert.HasCount(1, sources);
        var entry = sources.Single();
        StringAssert.StartsWith(entry.Key, "SampleApp_AppServices_");
        StringAssert.EndsWith(entry.Key, ".DI.g.cs");
        StringAssert.Contains(entry.Value, "RegisterSingleton<global::SampleApp.FooService>");
        StringAssert.Contains(entry.Value, "Register<global::SampleApp.BarService>");
    }

    [TestMethod]
    public void Diagnostics_CircularDependency_ReportsDI010()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class CycleA(CycleB b) { public CycleB B { get; } = b; }
            public sealed class CycleB(CycleA a) { public CycleA A { get; } = a; }

            public sealed partial class CycleServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<CycleA>();
                    Register<CycleB>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "DI010");
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void Diagnostics_CaptiveScopedDependency_ReportsDI011()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class ScopedDep;
            public sealed class SingletonHost(ScopedDep dep) { public ScopedDep Dep { get; } = dep; }

            public sealed partial class CaptiveServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    RegisterScoped<ScopedDep>();
                    RegisterSingleton<SingletonHost>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "DI011");
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void Diagnostics_InvalidConfiguration_ReportsDI006()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class NonPartialServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services) { }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "DI006");
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void Diagnostics_PragmaWarningDisableSuppressesDI009()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class DupDep;

            public sealed partial class DupServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<DupDep>();
            #pragma warning disable DI009
                    Register<DupDep>();
            #pragma warning restore DI009
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        Assert.IsFalse(result.Diagnostics.Any(static d => d.Id == "DI009"));
    }

    [TestMethod]
    public void Diagnostics_DuplicateRegistrationWithoutPragma_ReportsDI009()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class DupDep;

            public sealed partial class DupServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<DupDep>();
                    Register<DupDep>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "DI009");
        Assert.AreEqual(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [TestMethod]
    public void Diagnostics_SingletonAndLazySingletonDuplicate_ReportsDI009()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class DupSingleton;

            public sealed partial class DupSingletonServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    RegisterSingleton<DupSingleton>();
                    RegisterLazySingleton<DupSingleton>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        var diagnostic = result.Diagnostics.Single(static d => d.Id == "DI009");
        Assert.AreEqual(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [TestMethod]
    public void NullableDependencyParameters_StripTopLevelNullableForTypeofAndResolution()
    {
        const string source = """
            #nullable enable
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class Dep;

            public sealed class Consumer(Dep? dep)
            {
                public Dep? Dep { get; } = dep;

                [DIProperty]
                public Dep? PropDep { get; set; }

                [DIMethod]
                internal void Init(Dep? methodDep) { }
            }

            public sealed partial class NullableServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<Dep>();
                    Register<Consumer>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        result.ThrowIfErrors();

        var generated = result.GetGeneratedSources().Single().Value;
        Assert.IsFalse(generated.Contains("typeof(global::SampleApp.Dep?)"));
        StringAssert.Contains(
            generated,
            "GetRequiredService<global::SampleApp.Dep>(serviceProvider)"
        );
    }

    [TestMethod]
    public void Diagnostics_AllRemainingDiRulesReportExpectedDiagnostics()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class MultiCtor
            {
                public MultiCtor() { }
                public MultiCtor(int x) { }
            }

            public sealed class PrivateCtor
            {
                private PrivateCtor() { }
            }

            public abstract class AbstractImpl;

            public interface IServiceA;
            public sealed class UnrelatedImpl;

            public sealed class ReadOnlyPropService
            {
                [DIProperty]
                public string ReadOnly { get; } = string.Empty;
            }

            public sealed class BadMethodService
            {
                [DIMethod]
                private void PrivateMethod() { }
            }

            public sealed partial class AllDiagServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<MultiCtor>();
                    Register<PrivateCtor>();
                    Register<AbstractImpl>();
                    Register<ReadOnlyPropService>();
                    Register<BadMethodService>();
                    BadGenericName<MultiCtor>();
                    CountMismatch<MultiCtor>();
                }

                [DICustomServiceRegistrar("NonExistent")]
                private void BadGenericName<T>() where T : class { }

                [DICustomServiceRegistrar([nameof(T)], [DIServiceRegistration.Normal, DIServiceRegistration.Scoped])]
                private void CountMismatch<T>() where T : class { }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        var di001 = result.Diagnostics.Single(static d => d.Id == "DI001");
        StringAssert.Contains(di001.GetMessage(), "[DIConstructor]");

        var ids = result.Diagnostics.Select(static d => d.Id).ToHashSet();
        CollectionAssert.IsSubsetOf(
            new[] { "DI001", "DI002", "DI003", "DI004", "DI007", "DI008", "DI012" },
            ids.ToArray()
        );
    }

    [TestMethod]
    public void Diagnostics_CrossAssemblyInternalConstructor_ReportsDI003()
    {
        var externalTree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
            """
            namespace ExternalLib;
            public sealed class ExternalInternalCtor
            {
                internal ExternalInternalCtor() { }
            }
            """
        );
        var externalCompilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "ExternalLib",
            [externalTree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary
            )
        );
        using var peStream = new MemoryStream();
        var emitResult = externalCompilation.Emit(peStream);
        Assert.IsTrue(emitResult.Success);
        peStream.Position = 0;
        var externalRef = MetadataReference.CreateFromStream(peStream);

        const string source = """
            using ExternalLib;
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed partial class ExternalServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<ExternalInternalCtor>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>(
            [source],
            [.. AdditionalReferences, externalRef]
        );
        var di003 = result.Diagnostics.SingleOrDefault(static d => d.Id == "DI003");
        Assert.IsNotNull(
            di003,
            $"Expected DI003, actual diagnostics: [{string.Join(", ", result.Diagnostics.Select(static d => d.ToString()))}], compilation errors: [{string.Join(", ", result.OutputCompilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).Select(static d => d.ToString()))}]"
        );
        Assert.AreEqual(DiagnosticSeverity.Error, di003.Severity);
    }

    [TestMethod]
    public void CrossAssemblyTypeWithPublicAndProtectedConstructors_SelectsPublicConstructor()
    {
        var externalTree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
            """
            namespace ExternalLib;
            public class ExternalPublicAndProtectedCtor
            {
                public ExternalPublicAndProtectedCtor() { }
                protected ExternalPublicAndProtectedCtor(int internalOnly) { }
            }
            """
        );
        var externalCompilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "ExternalLib2",
            [externalTree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary
            )
        );
        using var peStream = new MemoryStream();
        var emitResult = externalCompilation.Emit(peStream);
        Assert.IsTrue(emitResult.Success);
        peStream.Position = 0;
        var externalRef = MetadataReference.CreateFromStream(peStream);

        const string source = """
            using ExternalLib;
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed partial class ExternalPublicServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<ExternalPublicAndProtectedCtor>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>(
            [source],
            [.. AdditionalReferences, externalRef]
        );
        result.ThrowIfErrors();
        var generated = result.GetGeneratedSources().Single().Value;
        StringAssert.Contains(
            generated,
            "new global::ExternalLib.ExternalPublicAndProtectedCtor()"
        );
    }
}
