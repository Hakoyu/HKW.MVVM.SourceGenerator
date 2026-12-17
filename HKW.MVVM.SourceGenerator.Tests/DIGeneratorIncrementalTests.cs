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
}
