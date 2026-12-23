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
    public void Diagnostics_CircularDependency_ReportsHKWDI010()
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
        result.AssertHasDiagnostic("HKWDI010", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_CaptiveScopedDependency_ReportsHKWDI011()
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
        result.AssertHasDiagnostic("HKWDI011", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_InvalidConfiguration_ReportsHKWDI006()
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
        result.AssertHasDiagnostic("HKWDI006", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_PragmaWarningDisableSuppressesHKWDI009()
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
            #pragma warning disable HKWDI009
                    Register<DupDep>();
            #pragma warning restore HKWDI009
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        result.AssertNoDiagnostic("HKWDI009");
    }

    [TestMethod]
    public void Diagnostics_DuplicateRegistrationWithoutPragma_ReportsHKWDI009()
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
        result.AssertHasDiagnostic("HKWDI009", DiagnosticSeverity.Warning);
    }

    [TestMethod]
    public void Diagnostics_SingletonAndLazySingletonDuplicate_ReportsHKWDI009()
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
        result.AssertHasDiagnostic("HKWDI009", DiagnosticSeverity.Warning);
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
        result.AssertHasDiagnostic("HKWDI001", messageContains: "[DIConstructor]");
        foreach (
            var id in new[]
            {
                "HKWDI002",
                "HKWDI003",
                "HKWDI004",
                "HKWDI007",
                "HKWDI008",
                "HKWDI012",
            }
        )
            result.AssertHasDiagnostic(id);
    }

    [TestMethod]
    public void Diagnostics_CrossAssemblyInternalConstructor_ReportsHKWDI003()
    {
        var externalCompilation = TestHelper.CreateCompilation(
            "ExternalLib",
            """
            namespace ExternalLib;
            public sealed class ExternalInternalCtor
            {
                internal ExternalInternalCtor() { }
            }
            """,
            fixedAssemblyName: true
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
        result.AssertHasDiagnostic("HKWDI003", DiagnosticSeverity.Error);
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

    [TestMethod]
    public void InvalidInjectedProperty_ExcludesServiceFromRegistrationMetadata_AndHiddenInitBasePropertyReportsHKWDI002()
    {
        const string invalidPropSource = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class ValidDep;

            public sealed class InvalidPropService
            {
                [DIProperty]
                public ValidDep ReadOnlyDep { get; } = null!;
            }

            public sealed partial class InvalidPropServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<ValidDep>();
                    Register<InvalidPropService>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>(
            [invalidPropSource],
            AdditionalReferences
        );
        result.AssertHasDiagnostic("HKWDI002", DiagnosticSeverity.Error);
        var generated = result.GetGeneratedSources().Single().Value;
        Assert.IsFalse(
            generated.Contains("typeof(global::SampleApp.InvalidPropService)"),
            "Invalid property service should not be emitted into DIServiceRegistrationMetadata."
        );

        const string hiddenInitSource = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class DepA;
            public sealed class DepB;

            public class BaseWithInitProp
            {
                [DIProperty]
                public DepA Prop { get; init; } = null!;
            }

            public sealed class DerivedHidingInitProp : BaseWithInitProp
            {
                [DIProperty]
                public new DepB Prop { get; set; } = null!;
            }

            public sealed partial class HiddenInitServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<DepA>();
                    Register<DepB>();
                    Register<DerivedHidingInitProp>();
                }
            }
            """;

        var hiddenInitResult = TestHelper.RunGenerator<DIGenerator>(
            [hiddenInitSource],
            AdditionalReferences
        );
        hiddenInitResult.AssertHasDiagnostic("HKWDI002", DiagnosticSeverity.Error);

        const string invalidBaseOverriddenByValidDerivedSource = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class Dep;

            public class BaseWithPrivateSetterVirtualProp
            {
                [DIProperty]
                public virtual Dep Prop { get; private set; } = null!;
            }

            public sealed class DerivedOverridingGetterOnly : BaseWithPrivateSetterVirtualProp
            {
                [DIProperty]
                public override Dep Prop
                {
                    get => base.Prop;
                }
            }

            public sealed partial class InvalidOverrideServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<Dep>();
                    Register<DerivedOverridingGetterOnly>();
                }
            }
            """;

        var invalidOverrideResult = TestHelper.RunGenerator<DIGenerator>(
            [invalidBaseOverriddenByValidDerivedSource],
            AdditionalReferences
        );
        invalidOverrideResult.AssertHasDiagnostic("HKWDI002", DiagnosticSeverity.Error);

        const string invalidBaseProtectedInternalVirtualOverriddenInDerivedSource = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class Dep;

            public class BaseWithProtectedVirtualProp
            {
                [DIProperty]
                public virtual Dep Prop { get; protected set; } = null!;
            }

            public sealed class DerivedKeepingProtectedSetter : BaseWithProtectedVirtualProp
            {
                [DIProperty]
                public override Dep Prop
                {
                    get => base.Prop;
                    protected set => base.Prop = value;
                }
            }

            public sealed partial class InvalidProtectedOverrideServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<Dep>();
                    Register<DerivedKeepingProtectedSetter>();
                }
            }
            """;

        var invalidProtectedOverrideResult = TestHelper.RunGenerator<DIGenerator>(
            [invalidBaseProtectedInternalVirtualOverriddenInDerivedSource],
            AdditionalReferences
        );
        invalidProtectedOverrideResult.AssertHasDiagnostic("HKWDI002", DiagnosticSeverity.Error);
    }
}
