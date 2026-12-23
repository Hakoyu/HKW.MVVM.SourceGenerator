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
    public void Diagnostics_CircularDependency_ReportsHKWDI0010()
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
        result.AssertHasDiagnostic("HKWDI0010", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_CaptiveScopedDependency_ReportsHKWDI0011()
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
        result.AssertHasDiagnostic("HKWDI0011", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_InvalidConfiguration_ReportsHKWDI0006()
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
        result.AssertHasDiagnostic("HKWDI0006", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void Diagnostics_PragmaWarningDisableSuppressesHKWDI0009()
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
            #pragma warning disable HKWDI0009
                    Register<DupDep>();
            #pragma warning restore HKWDI0009
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        result.AssertNoDiagnostic("HKWDI0009");
    }

    [TestMethod]
    public void Diagnostics_DuplicateRegistrationWithoutPragma_ReportsHKWDI0009()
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
        result.AssertHasDiagnostic("HKWDI0009", DiagnosticSeverity.Warning);
    }

    [TestMethod]
    public void Diagnostics_SingletonAndLazySingletonDuplicate_ReportsHKWDI0009()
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
        result.AssertHasDiagnostic("HKWDI0009", DiagnosticSeverity.Warning);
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
        result.AssertHasDiagnostic("HKWDI0001", messageContains: "[DIConstructor]");
        foreach (
            var id in new[]
            {
                "HKWDI0002",
                "HKWDI0003",
                "HKWDI0004",
                "HKWDI0007",
                "HKWDI0008",
                "HKWDI0012",
            }
        )
            result.AssertHasDiagnostic(id);
    }

    [TestMethod]
    public void Diagnostics_CrossAssemblyInternalConstructor_ReportsHKWDI0003()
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
        result.AssertHasDiagnostic("HKWDI0003", DiagnosticSeverity.Error);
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
    public void InvalidInjectedProperty_ExcludesServiceFromRegistrationMetadata_AndHiddenInitBasePropertyReportsHKWDI0002()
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
        result.AssertHasDiagnostic("HKWDI0002", DiagnosticSeverity.Error);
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
        hiddenInitResult.AssertHasDiagnostic("HKWDI0002", DiagnosticSeverity.Error);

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
        invalidOverrideResult.AssertHasDiagnostic("HKWDI0002", DiagnosticSeverity.Error);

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
        invalidProtectedOverrideResult.AssertHasDiagnostic("HKWDI0002", DiagnosticSeverity.Error);
    }

    [TestMethod]
    public void SameAssemblyTypeWithPublicAndPrivateConstructors_AutoSelectsAccessibleConstructor()
    {
        const string source = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class Dep;

            public class ServiceWithHelperPrivateAndProtectedCtors
            {
                public ServiceWithHelperPrivateAndProtectedCtors(Dep dep)
                {
                    Dep = dep;
                }

                private ServiceWithHelperPrivateAndProtectedCtors()
                {
                    Dep = null!;
                }

                protected ServiceWithHelperPrivateAndProtectedCtors(int flag)
                {
                    Dep = null!;
                }

                public Dep Dep { get; }
            }

            public sealed partial class AutoCtorServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    Register<Dep>();
                    Register<ServiceWithHelperPrivateAndProtectedCtors>();
                }
            }
            """;

        var result = TestHelper.RunGenerator<DIGenerator>([source], AdditionalReferences);
        result.ThrowIfErrors();
        var generated = result.GetGeneratedSources().Single().Value;
        StringAssert.Contains(
            generated,
            "new global::SampleApp.ServiceWithHelperPrivateAndProtectedCtors("
        );
    }

    [TestMethod]
    public void StrictValidation_ReportsHKWDI0013ForMissingDependencies_AndHonorsManualAndEnumerableAndBuiltIns()
    {
        const string missingDepSource = """
            using System;
            using System.Collections.Generic;
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class MissingDep;
            public sealed class ManualDep;
            public interface IOptionalPlugin;

            public sealed class ConsumerService(
                MissingDep missing,
                ManualDep manual,
                IEnumerable<IOptionalPlugin> plugins,
                IServiceProvider serviceProvider
            );

            [DIConfiguration(StrictValidation = true)]
            public sealed partial class StrictServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    services.AddSingleton(_ => new ManualDep());
                    Register<ConsumerService>();
                }
            }
            """;

        var missingResult = TestHelper.RunGenerator<DIGenerator>(
            [missingDepSource],
            AdditionalReferences
        );
        var diagnostics = missingResult.GetDiagnostics("HKWDI0013");
        Assert.HasCount(1, diagnostics);
        StringAssert.Contains(diagnostics[0].GetMessage(), "MissingDep");

        const string satisfiedStrictSource = """
            using System;
            using System.Collections.Generic;
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class ManualDep;
            public sealed class InstanceDep;
            public sealed class DescriptorDep;
            public interface IOptionalPlugin;

            public sealed class ConsumerService(
                ManualDep manual,
                InstanceDep instanceDep,
                DescriptorDep descriptorDep,
                Lazy<ManualDep> lazyManual,
                IEnumerable<IOptionalPlugin> plugins,
                IServiceScopeFactory scopeFactory
            );

            [DIConfiguration(StrictValidation = true)]
            public sealed partial class ValidStrictServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    services.AddSingleton(_ => new ManualDep());
                    services.AddSingleton(new InstanceDep());
                    services.Add(ServiceDescriptor.Singleton(typeof(DescriptorDep), new DescriptorDep()));
                    Register<ConsumerService>();
                }
            }
            """;

        var validResult = TestHelper.RunGenerator<DIGenerator>(
            [satisfiedStrictSource],
            AdditionalReferences
        );
        validResult.ThrowIfErrors();
        validResult.AssertNoDiagnostic("HKWDI0013");

        const string keyedDoesNotSatisfyUnkeyedStrictSource = """
            using HKW.MVVM.SourceGenerator;
            using Microsoft.Extensions.DependencyInjection;

            namespace SampleApp;

            public sealed class KeyedOnlyDep;
            public sealed class UnkeyedConsumer(KeyedOnlyDep dep);

            [DIConfiguration(StrictValidation = true)]
            public sealed partial class KeyedStrictServices : DIConfigurationBase
            {
                protected override void Configure(IServiceCollection services)
                {
                    services.AddKeyedSingleton<KeyedOnlyDep>("my-key");
                    Register<UnkeyedConsumer>();
                }
            }
            """;

        var keyedResult = TestHelper.RunGenerator<DIGenerator>(
            [keyedDoesNotSatisfyUnkeyedStrictSource],
            AdditionalReferences
        );
        keyedResult.AssertHasDiagnostic("HKWDI0013", DiagnosticSeverity.Error);
    }
}
