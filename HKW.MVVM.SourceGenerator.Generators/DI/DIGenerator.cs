using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HKW.MVVM.SourceGenerator;

[Generator]
public sealed class DIGenerator : IIncrementalGenerator
{
    private static readonly GeneratorContext GeneratorContext =
        GeneratorContext.ForType<DIGenerator>();

    private const string RegistrationsTypeName = "HKW.MVVM.SourceGenerator.DIConfigurationBase";
    private const string DICustomRegistrarAttributeName =
        "HKW.MVVM.SourceGenerator.DICustomServiceRegistrarAttribute";
    private const string DIConstructorAttributeName =
        "HKW.MVVM.SourceGenerator.DIConstructorAttribute";
    private const string DIPropertyAttributeName = "HKW.MVVM.SourceGenerator.DIPropertyAttribute";
    private const string DIMethodAttributeName = "HKW.MVVM.SourceGenerator.DIMethodAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var configurations = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax,
                static (syntaxContext, ct) => GetConfiguration(syntaxContext, ct)
            )
            .Where(static configuration => configuration is not null)
            .Select(static (configuration, _) => configuration!)
            .WithTrackingName("DIConfigurationModels")
            .Collect();

        var registrationScans = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => IsCandidateRegistrationInvocation(node),
                static (syntaxContext, ct) => GetRegistrations(syntaxContext, ct)
            )
            .Where(static scan => scan.IsEmpty is false)
            .WithTrackingName("DIRegistrationScans")
            .Collect();

        var scanDiagnostics = registrationScans
            .SelectMany(static (scans, _) => scans.SelectMany(static scan => scan.Diagnostics))
            .Collect()
            .SelectMany(static (diagnostics, _) => diagnostics.Distinct())
            .WithTrackingName("DIRegistrationScanDiagnostics");

        context.RegisterSourceOutput(scanDiagnostics, static (productionContext, diagnostic) =>
            diagnostic.ReportTo(productionContext)
        );

        var outputs = configurations
            .Combine(registrationScans)
            .SelectMany(static (input, _) => BuildConfigurationOutputs(input.Left, input.Right))
            .WithTrackingName("DIConfigurations");

        context.RegisterSourceOutput(outputs, static (productionContext, output) =>
            EmitConfiguration(productionContext, output)
        );
    }

    private static bool IsCandidateRegistrationInvocation(SyntaxNode node)
    {
        if (node is not InvocationExpressionSyntax invocation)
            return false;

        // 仅筛选泛型调用表达式 (Register<...>() 或自定义泛型注册方法), 过滤绝大多数无关普通调用
        var hasGenericName = invocation.Expression switch
        {
            GenericNameSyntax => true,
            MemberAccessExpressionSyntax { Name: GenericNameSyntax } => true,
            _ => false,
        };
        if (hasGenericName is false)
            return false;

        // 沿父节点确认是否位于 Configure 方法体内
        for (var current = invocation.Parent; current is not null; current = current.Parent)
        {
            if (current is MethodDeclarationSyntax methodDecl)
                return methodDecl.Identifier.ValueText == "Configure";
            if (current is TypeDeclarationSyntax)
                return false;
        }
        return false;
    }

    private static DIConfigurationModel? GetConfiguration(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken
    )
    {
        var syntax = (ClassDeclarationSyntax)context.Node;
        if (
            context.SemanticModel.GetDeclaredSymbol(syntax, cancellationToken)
                is not INamedTypeSymbol symbol
            || symbol.BaseType?.IsName(RegistrationsTypeName) is not true
        )
            return null;

        // 对分部配置类仅在首个声明处生成一次, 避免重复输出
        var firstSyntaxRef = symbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (
            firstSyntaxRef is not null
            && ReferenceEquals(firstSyntaxRef.GetSyntax(cancellationToken), syntax) is false
        )
            return null;

        var allPartial = symbol
            .DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken))
            .OfType<ClassDeclarationSyntax>()
            .All(static d => d.Modifiers.Any(SyntaxKind.PartialKeyword));
        var isValid = IsValidConfiguration(symbol, allPartial);
        DiagnosticInfo? invalidDiagnostic = isValid
            ? null
            : DiagnosticInfo.Create(
                DIDescriptors.InvalidConfigurationType,
                syntax.Identifier.GetLocation(),
                symbol.ToDisplayString()
            );

        var namespaceName = symbol.ContainingNamespace.IsGlobalNamespace
            ? null
            : symbol.ContainingNamespace.ToDisplayString();
        var accessibility =
            symbol.DeclaredAccessibility is Accessibility.Public ? "public" : "internal";

        return new DIConfigurationModel(
            SymbolKey: symbol.GetGlobalFullName(includeNullability: false),
            HintName: symbol.GetSafeHintName(".DI.g.cs"),
            Namespace: namespaceName,
            Name: symbol.Name,
            Accessibility: accessibility,
            IsValid: isValid,
            InvalidDiagnostic: invalidDiagnostic
        );
    }

    private static DIRegistrationScanModel GetRegistrations(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken
    )
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (
            context.SemanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol
                is not IMethodSymbol method
            || context.SemanticModel.GetEnclosingSymbol(invocation.SpanStart, cancellationToken)
                is not IMethodSymbol enclosingMethod
            || IsConfigureMethod(enclosingMethod) is false
        )
            return DIRegistrationScanModel.Empty;

        var compilation = context.SemanticModel.Compilation;
        var containingTypeKey = enclosingMethod.ContainingType.GetGlobalFullName(
            includeNullability: false
        );
        var invocationLocation = invocation.GetLocation();

        if (
            method.ContainingType.IsName(RegistrationsTypeName)
            && method.Parameters.Length == 0
            && method.TypeArguments.Length is >= 1 and <= 2
        )
        {
            var serviceType = method.TypeArguments[0];
            var implementationType =
                method.TypeArguments.Length == 1
                    ? method.TypeArguments[0]
                    : method.TypeArguments[1];
            var registration = CreateRegistrationModel(
                compilation,
                containingTypeKey,
                serviceType,
                implementationType,
                method.Name,
                method.TypeArguments.Length == 2,
                invocationLocation
            );
            return new DIRegistrationScanModel(
                new EquatableArray<DIRegistrationModel>(new[] { registration }),
                EquatableArray<DiagnosticInfo>.Empty
            );
        }

        var attributeInfo = method.GetFirstAttribute(DICustomRegistrarAttributeName).GetInfo();
        if (attributeInfo is null)
            return DIRegistrationScanModel.Empty;

        var attributeLocation = attributeInfo
            .Data.ApplicationSyntaxReference?.GetSyntax(cancellationToken)
            .GetLocation()
            ?? invocationLocation;
        var genericNameValues = attributeInfo.GetParams<string>("GenericNames")
            ?? Array.Empty<string>();
        var registrationValues = attributeInfo.GetParams<DIServiceRegistration>("Registrations");
        if (registrationValues is not null && registrationValues.Length != genericNameValues.Length)
        {
            return new DIRegistrationScanModel(
                EquatableArray<DIRegistrationModel>.Empty,
                new EquatableArray<DiagnosticInfo>(
                    new[]
                    {
                        DiagnosticInfo.Create(
                            DIDescriptors.CustomServiceRegistrarRegistrationCountMismatch,
                            attributeLocation,
                            method.Name,
                            genericNameValues.Length.ToString(),
                            registrationValues.Length.ToString()
                        ),
                    }
                )
            );
        }

        var registrations = new List<DIRegistrationModel>();
        var diagnostics = new List<DiagnosticInfo>();
        for (var index = 0; index < genericNameValues.Length; index++)
        {
            var genericName = genericNameValues[index];
            var genericParam = method.TypeParameters.FirstOrDefault(parameter =>
                parameter.Name == genericName
            );
            if (genericParam is null)
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        DIDescriptors.InvalidCustomServiceRegistrarGenericName,
                        attributeLocation,
                        genericName,
                        method.Name
                    )
                );
                continue;
            }
            var methodName = "Register";
            if (registrationValues is not null)
            {
                var registrationMode = registrationValues[index];
                methodName = registrationMode.ToCode();
                if (string.IsNullOrWhiteSpace(methodName))
                    continue;
            }
            var serviceType = method.TypeArguments[method.TypeParameters.IndexOf(genericParam)];
            registrations.Add(
                CreateRegistrationModel(
                    compilation,
                    containingTypeKey,
                    serviceType,
                    serviceType,
                    methodName,
                    isServiceMapping: false,
                    invocationLocation
                )
            );
        }

        return new DIRegistrationScanModel(
            new EquatableArray<DIRegistrationModel>(registrations),
            new EquatableArray<DiagnosticInfo>(diagnostics)
        );
    }

    private static DIRegistrationModel CreateRegistrationModel(
        Compilation compilation,
        string containingTypeKey,
        ITypeSymbol serviceType,
        ITypeSymbol implementationType,
        string methodName,
        bool isServiceMapping,
        Location location
    )
    {
        var lifetime = GetLifetime(methodName);
        var locationAnchor = DiagnosticInfo.CreateLocationAnchor(
            DIDescriptors.DuplicateRegistration,
            location,
            DIDescriptors.DuplicateRegistration.Id,
            DIDescriptors.CircularDependency.Id,
            DIDescriptors.CaptiveScopedDependency.Id
        );
        var isConstructible = IsRegistrationConstructible(compilation, implementationType);
        var dependencies = Array.Empty<DIDependencyModel>();
        if (isConstructible)
        {
            var namedImplementation = (INamedTypeSymbol)implementationType;
            var constructor = SelectConstructor(compilation, namedImplementation)!;
            dependencies = GetRegistrationDependencies(
                compilation,
                namedImplementation,
                constructor
            );
        }

        var factorySuccess = TryCreateFactory(
            compilation,
            serviceType,
            implementationType,
            location,
            out var factoryExpression,
            out var methodInvocations,
            out var factoryDiagnostic
        );

        return new DIRegistrationModel(
            ContainingTypeKey: containingTypeKey,
            ServiceTypeKey: serviceType.GetGlobalFullName(includeNullability: false),
            ServiceTypeName: serviceType.GetName(),
            ServiceTypeFullName: serviceType.GetFullName(),
            ServiceTypeGlobalFullName: serviceType.GetGlobalFullName(includeNullability: false),
            ImplementationTypeKey: implementationType.GetGlobalFullName(includeNullability: false),
            ImplementationTypeName: implementationType.GetName(),
            ImplementationTypeGlobalFullName: implementationType.GetGlobalFullName(
                includeNullability: false
            ),
            MethodName: methodName,
            IsServiceMapping: isServiceMapping,
            Lifetime: lifetime,
            SourceFilePath: location.SourceTree?.FilePath ?? string.Empty,
            SourceSpanStart: location.SourceSpan.Start,
            LocationAnchor: locationAnchor,
            IsConstructible: isConstructible,
            FactoryExpression: factorySuccess ? factoryExpression : null,
            MethodInvocations: factorySuccess
                ? new EquatableArray<string>(methodInvocations)
                : EquatableArray<string>.Empty,
            Dependencies: new EquatableArray<DIDependencyModel>(dependencies),
            FactoryDiagnostic: factoryDiagnostic
        );
    }

    private static ImmutableArray<DIConfigurationOutputModel> BuildConfigurationOutputs(
        ImmutableArray<DIConfigurationModel> configurations,
        ImmutableArray<DIRegistrationScanModel> registrationScans
    )
    {
        if (configurations.IsEmpty)
            return ImmutableArray<DIConfigurationOutputModel>.Empty;

        var allRegistrations = registrationScans
            .SelectMany(static scan => scan.Registrations)
            .ToArray();
        var generatedConfigurations = new HashSet<string>(StringComparer.Ordinal);
        var results = ImmutableArray.CreateBuilder<DIConfigurationOutputModel>();

        foreach (var configuration in configurations)
        {
            if (generatedConfigurations.Add(configuration.SymbolKey) is false)
                continue;

            var diagnostics = new List<DiagnosticInfo>();
            if (configuration.IsValid is false)
            {
                if (configuration.InvalidDiagnostic is not null)
                    diagnostics.Add(configuration.InvalidDiagnostic.Value);
                results.Add(
                    new DIConfigurationOutputModel(
                        configuration,
                        EquatableArray<DIRegistrationModel>.Empty,
                        new EquatableArray<DiagnosticInfo>(diagnostics)
                    )
                );
                continue;
            }

            var configurationRegistrations = allRegistrations
                .Where(registration =>
                    string.Equals(
                        registration.ContainingTypeKey,
                        configuration.SymbolKey,
                        StringComparison.Ordinal
                    )
                )
                .OrderBy(static registration => registration.SourceFilePath, StringComparer.Ordinal)
                .ThenBy(static registration => registration.SourceSpanStart)
                .ToArray();

            var uniqueRegistrations = FilterDuplicateRegistrations(
                configurationRegistrations,
                diagnostics
            );
            AnalyzeDependencyGraph(uniqueRegistrations, diagnostics);
            foreach (var registration in uniqueRegistrations)
            {
                if (registration.FactoryDiagnostic is not null)
                    diagnostics.Add(registration.FactoryDiagnostic.Value);
            }

            results.Add(
                new DIConfigurationOutputModel(
                    configuration,
                    new EquatableArray<DIRegistrationModel>(uniqueRegistrations),
                    new EquatableArray<DiagnosticInfo>(diagnostics)
                )
            );
        }

        return results.ToImmutable();
    }

    private static List<DIRegistrationModel> FilterDuplicateRegistrations(
        DIRegistrationModel[] registrations,
        List<DiagnosticInfo> diagnostics
    )
    {
        var uniqueRegistrations = new List<DIRegistrationModel>();
        foreach (var registration in registrations)
        {
            if (uniqueRegistrations.Any(existing => IsSameRegistration(existing, registration)))
            {
                diagnostics.Add(
                    registration.CreateDiagnosticAtLocation(
                        DIDescriptors.DuplicateRegistration,
                        registration.ServiceTypeName,
                        registration.ImplementationTypeName,
                        registration.MethodName
                    )
                );
                continue;
            }
            uniqueRegistrations.Add(registration);
        }
        return uniqueRegistrations;
    }

    private static void AnalyzeDependencyGraph(
        List<DIRegistrationModel> registrations,
        List<DiagnosticInfo> diagnostics
    )
    {
        var nodes = registrations.Where(static r => r.IsConstructible).ToList();
        var nodesByServiceType = new Dictionary<string, List<DIRegistrationModel>>(
            StringComparer.Ordinal
        );
        foreach (var node in nodes)
        {
            if (nodesByServiceType.TryGetValue(node.ServiceTypeKey, out var list) is false)
            {
                list = new List<DIRegistrationModel>();
                nodesByServiceType.Add(node.ServiceTypeKey, list);
            }
            list.Add(node);
        }

        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            AnalyzeDependencyNode(
                diagnostics,
                nodesByServiceType,
                node,
                new List<DIRegistrationModel>(),
                null,
                reported
            );
        }
    }

    private static void AnalyzeDependencyNode(
        List<DiagnosticInfo> diagnostics,
        Dictionary<string, List<DIRegistrationModel>> nodesByServiceType,
        DIRegistrationModel node,
        List<DIRegistrationModel> path,
        DIRegistrationModel? singleton,
        HashSet<string> reported
    )
    {
        var cycleIndex = path.IndexOf(node);
        if (cycleIndex >= 0)
        {
            var cycleNodes = path.Skip(cycleIndex).ToArray();
            var chain = string.Join(
                " -> ",
                cycleNodes
                    .Select(static item => item.ServiceTypeName)
                    .Concat(new[] { node.ServiceTypeName })
            );
            var cycleKey = string.Join(
                "|",
                cycleNodes
                    .Select(static item => item.ServiceTypeFullName)
                    .OrderBy(static name => name, StringComparer.Ordinal)
            );
            if (reported.Add($"cycle:{cycleKey}"))
            {
                diagnostics.Add(
                    node.CreateDiagnosticAtLocation(DIDescriptors.CircularDependency, chain)
                );
            }
            return;
        }

        if (singleton is not null && node.Lifetime == DIGraphLifetime.Scoped)
        {
            var chain = string.Join(
                " -> ",
                path.Select(static item => item.ServiceTypeName)
                    .Concat(new[] { node.ServiceTypeName })
            );
            var key = $"scope:{singleton.ServiceTypeFullName}:{node.ServiceTypeFullName}";
            if (reported.Add(key))
            {
                diagnostics.Add(
                    singleton.CreateDiagnosticAtLocation(
                        DIDescriptors.CaptiveScopedDependency,
                        singleton.ServiceTypeName,
                        node.ServiceTypeName,
                        chain
                    )
                );
            }
            return;
        }

        singleton ??= node.Lifetime == DIGraphLifetime.Singleton ? node : null;
        path.Add(node);
        foreach (var dependency in node.Dependencies)
        {
            if (dependency.IsBuiltIn)
                continue;
            if (
                nodesByServiceType.TryGetValue(dependency.TypeKey, out var candidates) is false
                || candidates.Count == 0
            )
                continue;

            if (dependency.IsEnumerable)
            {
                foreach (var candidate in candidates)
                {
                    AnalyzeDependencyNode(
                        diagnostics,
                        nodesByServiceType,
                        candidate,
                        path,
                        singleton,
                        reported
                    );
                }
            }
            else
            {
                AnalyzeDependencyNode(
                    diagnostics,
                    nodesByServiceType,
                    candidates[candidates.Count - 1],
                    path,
                    singleton,
                    reported
                );
            }
        }
        path.RemoveAt(path.Count - 1);
    }

    private static void EmitConfiguration(
        SourceProductionContext context,
        DIConfigurationOutputModel output
    )
    {
        foreach (var diagnostic in output.Diagnostics)
            diagnostic.ReportTo(context);

        if (output.Configuration.IsValid is false)
            return;

        AddConfigurationSource(context, output.Configuration, output.Registrations);
    }

    private static void AddConfigurationSource(
        SourceProductionContext context,
        DIConfigurationModel configuration,
        EquatableArray<DIRegistrationModel> registrations
    )
    {
        using var stringStream = new StringWriter();
        using var writer = new IndentedTextWriter(stringStream);

        writer.WriteLine("// <auto-generated/>");
        writer.WriteLine("#nullable enable");
        if (configuration.Namespace is not null)
        {
            writer.WriteLine($"namespace {configuration.Namespace}");
            writer.WriteLine("{");
            writer.Indent++;
        }
        writer.WriteLine($"{configuration.Accessibility} partial class {configuration.Name}");
        writer.WriteLine("{");
        writer.Indent++;
        writer.WriteLine("/// <inheritdoc/>");
        writer.WriteLine(GeneratorContext.GeneratedCodeAttributeName);
        writer.WriteLine(
            "public override global::Microsoft.Extensions.DependencyInjection.IServiceCollection Build("
        );
        writer.Indent++;
        writer.WriteLine(
            "global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)"
        );
        writer.Indent--;
        writer.WriteLine("{");
        writer.Indent++;
        writer.WriteLine("if (services is null)");
        writer.Indent++;
        writer.WriteLine("throw new global::System.ArgumentNullException(nameof(services));");
        writer.Indent--;
        writer.WriteLine("Configure(services);");
        foreach (var registration in registrations)
            AppendRegistration(writer, registration);
        writer.WriteLine("return services;");
        writer.Indent--;
        writer.WriteLine("}");
        writer.WriteLine();
        AppendGeneratedServiceProvider(writer, registrations);
        writer.Indent--;
        writer.WriteLine("}");
        if (configuration.Namespace is not null)
        {
            writer.Indent--;
            writer.WriteLine("}");
        }

        context.AddSource(configuration.HintName, stringStream.ToString());
    }

    private static void AppendRegistration(
        IndentedTextWriter writer,
        DIRegistrationModel registration
    )
    {
        if (registration.FactoryExpression is null)
            return;

        writer.Write(registration.MethodName);
        writer.Write('<');
        writer.Write(registration.ServiceTypeGlobalFullName);
        if (registration.IsServiceMapping)
        {
            writer.Write(", ");
            writer.Write(registration.ImplementationTypeGlobalFullName);
        }
        writer.WriteLine(">(services, serviceProvider =>");
        writer.WriteLine("{");
        writer.Indent++;
        if (registration.MethodInvocations.IsEmpty)
        {
            writer.Write("return ");
            writer.Write(registration.FactoryExpression);
            writer.WriteLine(";");
        }
        else
        {
            writer.Write("var instance = ");
            writer.Write(registration.FactoryExpression);
            writer.WriteLine(";");
            foreach (var invocation in registration.MethodInvocations)
            {
                writer.Write(invocation);
                writer.WriteLine(";");
            }
            writer.WriteLine("return instance;");
        }
        writer.Indent--;
        writer.WriteLine("});");
    }

    private static void AppendGeneratedServiceProvider(
        IndentedTextWriter writer,
        EquatableArray<DIRegistrationModel> registrations
    )
    {
        writer.WriteLine("/// <inheritdoc/>");
        writer.WriteLine(GeneratorContext.GeneratedCodeAttributeName);
        writer.WriteLine(
            "public override global::HKW.MVVM.SourceGenerator.DIServiceProvider BuildServiceProvider()"
        );
        writer.WriteLine(
            "    => BuildServiceProvider(new global::HKW.MVVM.SourceGenerator.ServiceProviderOptions());"
        );
        writer.WriteLine();
        writer.WriteLine("/// <inheritdoc/>");
        writer.WriteLine(GeneratorContext.GeneratedCodeAttributeName);
        writer.WriteLine(
            "public override global::HKW.MVVM.SourceGenerator.DIServiceProvider BuildServiceProvider("
        );
        writer.Indent++;
        writer.WriteLine("global::HKW.MVVM.SourceGenerator.ServiceProviderOptions options)");
        writer.Indent--;
        writer.WriteLine("{");
        writer.Indent++;
        writer.WriteLine("if (options is null)");
        writer.Indent++;
        writer.WriteLine("throw new global::System.ArgumentNullException(nameof(options));");
        writer.Indent--;
        writer.WriteLine(
            "var services = Build(new global::Microsoft.Extensions.DependencyInjection.ServiceCollection());"
        );
        writer.WriteLine(
            "var metadata = new global::HKW.MVVM.SourceGenerator.DIServiceRegistrationMetadata[]"
        );
        writer.WriteLine("{");
        writer.Indent++;
        foreach (var registration in registrations)
            AppendRegistrationMetadata(writer, registration);
        writer.Indent--;
        writer.WriteLine("};");
        writer.WriteLine(
            "return new global::HKW.MVVM.SourceGenerator.DIServiceProvider(services, options, metadata);"
        );
        writer.Indent--;
        writer.WriteLine("}");
    }

    private static void AppendRegistrationMetadata(
        IndentedTextWriter writer,
        DIRegistrationModel registration
    )
    {
        if (registration.IsConstructible is false)
            return;

        var lifetime = registration.Lifetime switch
        {
            DIGraphLifetime.Scoped => "Scoped",
            DIGraphLifetime.Singleton => "Singleton",
            _ => "Transient",
        };
        writer.WriteLine("new global::HKW.MVVM.SourceGenerator.DIServiceRegistrationMetadata(");
        writer.Indent++;
        writer.WriteLine($"typeof({registration.ServiceTypeGlobalFullName}),");
        writer.WriteLine(
            $"global::Microsoft.Extensions.DependencyInjection.ServiceLifetime.{lifetime},"
        );
        writer.WriteLine("new global::HKW.MVVM.SourceGenerator.DIServiceDependencyMetadata[]");
        writer.WriteLine("{");
        writer.Indent++;
        foreach (var dependency in registration.Dependencies)
        {
            writer.WriteLine(
                $"new global::HKW.MVVM.SourceGenerator.DIServiceDependencyMetadata(typeof({dependency.TypeGlobalFullName}), {dependency.IsEnumerable.ToString().ToLowerInvariant()}),"
            );
        }
        writer.Indent--;
        writer.WriteLine("},");
        writer.WriteLine("false");
        writer.Indent--;
        writer.WriteLine("),");
    }

    private static bool IsConfigureMethod(IMethodSymbol method) =>
        method.Name == "Configure"
        && method.IsOverride
        && method.OverriddenMethod?.ContainingType.IsName(RegistrationsTypeName) is true;

    private static DIGraphLifetime GetLifetime(string methodName) =>
        methodName switch
        {
            "RegisterScoped" => DIGraphLifetime.Scoped,
            "RegisterSingleton" or "RegisterLazySingleton" => DIGraphLifetime.Singleton,
            _ => DIGraphLifetime.Transient,
        };

    private static bool IsBuiltInDependency(ITypeSymbol type)
    {
        var name = type.GetFullName();
        return name == "System.IServiceProvider"
            || name == "Microsoft.Extensions.DependencyInjection.IServiceScopeFactory"
            || name == "Microsoft.Extensions.DependencyInjection.IServiceProviderIsService";
    }

    private static bool IsSameRegistration(DIRegistrationModel left, DIRegistrationModel right) =>
        left.Lifetime == right.Lifetime
        && left.IsServiceMapping == right.IsServiceMapping
        && string.Equals(left.ServiceTypeKey, right.ServiceTypeKey, StringComparison.Ordinal)
        && string.Equals(
            left.ImplementationTypeKey,
            right.ImplementationTypeKey,
            StringComparison.Ordinal
        );

    private static bool IsValidConfiguration(INamedTypeSymbol symbol, bool isPartial) =>
        symbol.IsStatic is false
        && symbol.IsAbstract is false
        && symbol.Arity == 0
        && symbol.ContainingType is null
        && symbol.BaseType?.GetFullName() == RegistrationsTypeName
        && symbol.InstanceConstructors.Any(constructor =>
            constructor.Parameters.Length == 0
            && constructor.DeclaredAccessibility >= Accessibility.Internal
        )
        && isPartial;

    private static ImmutableArray<IMethodSymbol> GetCandidateConstructors(
        Compilation compilation,
        INamedTypeSymbol implementationType
    )
    {
        var constructors = implementationType.InstanceConstructors;
        // 外部程序集类型无法标注 [DIConstructor], 仅保留对当前程序集可见的构造函数
        if (implementationType.ContainingAssembly.SymbolEquals(compilation.Assembly) is false)
        {
            return constructors
                .Where(c => compilation.IsSymbolAccessibleWithin(c, compilation.Assembly))
                .ToImmutableArray();
        }
        return constructors;
    }

    private static IMethodSymbol? SelectConstructor(
        Compilation compilation,
        INamedTypeSymbol implementationType
    )
    {
        var constructors = GetCandidateConstructors(compilation, implementationType);
        var markedConstructors = constructors
            .Where(static constructor => constructor.HasAttribute(DIConstructorAttributeName))
            .ToImmutableArray();
        if (constructors.Length == 1 && markedConstructors.Length <= 1)
            return constructors[0];
        return markedConstructors.Length == 1 ? markedConstructors[0] : null;
    }

    private static DIDependencyModel GetDependencyModel(ITypeSymbol type)
    {
        if (
            type is INamedTypeSymbol namedType
            && namedType.IsGenericType
            && namedType.TypeArguments.Length == 1
        )
        {
            var definition = namedType.OriginalDefinition.ToDisplayString();
            if (definition == "System.Lazy<T>")
            {
                var target = namedType.TypeArguments[0];
                var targetGlobal = target.GetGlobalFullName(includeNullability: false);
                return new DIDependencyModel(
                    targetGlobal,
                    targetGlobal,
                    IsEnumerable: false,
                    IsBuiltIn: IsBuiltInDependency(target)
                );
            }
            if (definition == "System.Collections.Generic.IEnumerable<T>")
            {
                var target = namedType.TypeArguments[0];
                var targetGlobal = target.GetGlobalFullName(includeNullability: false);
                return new DIDependencyModel(
                    targetGlobal,
                    targetGlobal,
                    IsEnumerable: true,
                    IsBuiltIn: IsBuiltInDependency(target)
                );
            }
        }
        var typeGlobal = type.GetGlobalFullName(includeNullability: false);
        return new DIDependencyModel(
            typeGlobal,
            typeGlobal,
            IsEnumerable: false,
            IsBuiltIn: IsBuiltInDependency(type)
        );
    }

    private static bool TryCreateFactory(
        Compilation compilation,
        ITypeSymbol serviceType,
        ITypeSymbol rawImplementationType,
        Location registrationLocation,
        out string factoryExpression,
        out string[] methodInvocations,
        out DiagnosticInfo? diagnostic
    )
    {
        factoryExpression = string.Empty;
        methodInvocations = Array.Empty<string>();
        diagnostic = null;
        if (
            rawImplementationType is not INamedTypeSymbol implementationType
            || implementationType.TypeKind != TypeKind.Class
            || implementationType.IsAbstract
            || implementationType.IsUnboundGenericType
        )
        {
            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.InvalidImplementationType,
                registrationLocation,
                rawImplementationType.GetName()
            );
            return false;
        }

        if (
            compilation.ClassifyCommonConversion(implementationType, serviceType).IsImplicit
            is false
        )
        {
            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.IncompatibleServiceType,
                registrationLocation,
                implementationType.GetName(),
                serviceType.GetName()
            );
            return false;
        }

        var constructors = GetCandidateConstructors(compilation, implementationType);
        if (constructors.Length == 0)
        {
            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.InaccessibleConstructor,
                registrationLocation,
                implementationType.GetName()
            );
            return false;
        }
        var markedConstructors = constructors
            .Where(static constructor => constructor.HasAttribute(DIConstructorAttributeName))
            .ToImmutableArray();
        IMethodSymbol constructor;
        if (constructors.Length == 1 && markedConstructors.Length <= 1)
            constructor = constructors[0];
        else if (markedConstructors.Length == 1)
            constructor = markedConstructors[0];
        else
        {
            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.AmbiguousConstructor,
                registrationLocation,
                implementationType.GetName()
            );
            return false;
        }

        if (
            constructor.DeclaredAccessibility < Accessibility.Internal
            || compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly) is false
        )
        {
            var ctorLocation = constructor.Locations.FirstOrDefault();
            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.InaccessibleConstructor,
                ctorLocation is not null && ctorLocation.IsInSource
                    ? ctorLocation
                    : registrationLocation,
                implementationType.GetName()
            );
            return false;
        }

        var arguments = string.Join(
            ", ",
            constructor.Parameters.Select(parameter => Resolve(parameter.Type))
        );
        var properties = GetInjectedProperties(compilation, implementationType);
        foreach (var property in properties)
        {
            if (
                property.IsStatic
                || property.IsIndexer
                || property.SetMethod is null
                || property.SetMethod.DeclaredAccessibility < Accessibility.Internal
                || compilation.IsSymbolAccessibleWithin(property.SetMethod, compilation.Assembly)
                    is false
            )
            {
                diagnostic = DiagnosticInfo.Create(
                    DIDescriptors.InvalidInjectedProperty,
                    property.Locations.FirstOrDefault() ?? registrationLocation,
                    property.Name,
                    implementationType.GetName()
                );
                return false;
            }
        }

        var methods = GetInjectedMethods(compilation, implementationType);
        foreach (var method in methods)
        {
            if (IsValidInjectedMethod(compilation, method))
                continue;

            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.InvalidInjectedMethod,
                method.Locations.FirstOrDefault() ?? registrationLocation,
                method.Name,
                implementationType.GetName()
            );
            return false;
        }

        var builder = new StringBuilder()
            .Append("new ")
            .Append(implementationType.GetGlobalFullName(includeNullability: false))
            .Append('(')
            .Append(arguments)
            .Append(')');
        if (properties.Count > 0)
        {
            builder.Append(" { ");
            foreach (var property in properties)
            {
                builder
                    .Append(property.Name)
                    .Append(" = ")
                    .Append(Resolve(property.Type))
                    .Append(", ");
            }
            builder.Append('}');
        }
        factoryExpression = builder.ToString();
        methodInvocations = methods
            .Select(method => CreateMethodInvocation(implementationType, method))
            .ToArray();
        return true;
    }

    /// <summary>
    /// 创建对象构建后调用注入方法的语句
    /// </summary>
    private static string CreateMethodInvocation(
        INamedTypeSymbol implementationType,
        IMethodSymbol method
    )
    {
        var arguments = string.Join(
            ", ",
            method.Parameters.Select(parameter => Resolve(parameter.Type))
        );
        if (SymbolEqualityComparer.Default.Equals(method.ContainingType, implementationType))
            return $"instance.{method.Name}({arguments})";

        // 基类成员通过显式转换调用, 保证虚方法与隐藏方法均只执行一次
        return $"(({method.ContainingType!.GetGlobalFullName(includeNullability: false)})instance).{method.Name}({arguments})";
    }

    /// <summary>
    /// 判断注册是否可参与静态依赖分析
    /// </summary>
    private static bool IsRegistrationConstructible(
        Compilation compilation,
        ITypeSymbol rawImplementationType
    )
    {
        if (
            rawImplementationType is not INamedTypeSymbol implementationType
            || implementationType.TypeKind != TypeKind.Class
            || implementationType.IsAbstract
            || implementationType.IsUnboundGenericType
            || SelectConstructor(compilation, implementationType) is not { } constructor
            || constructor.DeclaredAccessibility < Accessibility.Internal
            || compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly) is false
        )
            return false;

        return GetInjectedMethods(compilation, implementationType)
            .All(method => IsValidInjectedMethod(compilation, method));
    }

    /// <summary>
    /// 获取注册的构造, 属性与方法的全部依赖
    /// </summary>
    private static DIDependencyModel[] GetRegistrationDependencies(
        Compilation compilation,
        INamedTypeSymbol implementationType,
        IMethodSymbol constructor
    )
    {
        return constructor
            .Parameters.Select(parameter => parameter.Type)
            .Concat(
                GetInjectedProperties(compilation, implementationType)
                    .Select(property => property.Type)
            )
            .Concat(
                GetInjectedMethods(compilation, implementationType)
                    .SelectMany(method => method.Parameters)
                    .Select(parameter => parameter.Type)
            )
            .Select(GetDependencyModel)
            .ToArray();
    }

    /// <summary>
    /// 获取需要方法注入的成员, 按基类到派生类扫描并按执行顺序排序
    /// </summary>
    private static List<IMethodSymbol> GetInjectedMethods(
        Compilation compilation,
        INamedTypeSymbol implementationType
    )
    {
        var typeChain = new List<INamedTypeSymbol>();
        for (var type = implementationType; type is not null; type = type.BaseType)
        {
            if (type.ContainingAssembly.SymbolEquals(compilation.Assembly) is false)
                break;
            typeChain.Add(type);
        }
        typeChain.Reverse();

        var entries = new List<InjectedMethodEntry>();
        var entryIndexBySlot = new Dictionary<IMethodSymbol, int>(SymbolEqualityComparer.Default);
        for (var typeIndex = 0; typeIndex < typeChain.Count; typeIndex++)
        {
            var methods = typeChain[typeIndex]
                .GetMembers()
                .OfType<IMethodSymbol>()
                .Where(static method => method.MethodKind is MethodKind.Ordinary)
                .OrderBy(static method =>
                    method.Locations.FirstOrDefault()?.SourceSpan.Start ?? int.MaxValue
                )
                .ToArray();
            for (var methodIndex = 0; methodIndex < methods.Length; methodIndex++)
            {
                var method = methods[methodIndex];
                var attribute = method.GetFirstAttribute(DIMethodAttributeName)?.GetInfo();
                if (attribute is null)
                    continue;

                var order = attribute.GetParam<int>("Order");
                var slot = GetInjectedMethodSlot(method);
                // 重写方法沿用基类槽位, 避免虚方法被重复调用
                if (entryIndexBySlot.TryGetValue(slot, out var entryIndex))
                {
                    entries[entryIndex].Order = order;
                    continue;
                }
                entryIndexBySlot.Add(slot, entries.Count);
                entries.Add(new InjectedMethodEntry(method, order, typeIndex, methodIndex));
            }
        }

        return entries
            .OrderBy(static entry => entry.Order)
            .ThenBy(static entry => entry.TypeIndex)
            .ThenBy(static entry => entry.DeclarationIndex)
            .Select(static entry => entry.Method)
            .ToList();
    }

    private static IMethodSymbol GetInjectedMethodSlot(IMethodSymbol method)
    {
        var slot = method;
        while (slot.IsOverride && slot.OverriddenMethod is not null)
            slot = slot.OverriddenMethod;
        return slot.OriginalDefinition;
    }

    private static bool IsValidInjectedMethod(Compilation compilation, IMethodSymbol method) =>
        method.IsStatic is false
        && method.ReturnsVoid
        && method.IsGenericMethod is false
        && method.MethodKind is MethodKind.Ordinary
        && method.DeclaredAccessibility >= Accessibility.Internal
        && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly)
        && method.Parameters.All(static parameter => parameter.RefKind is RefKind.None);

    private static List<IPropertySymbol> GetInjectedProperties(
        Compilation compilation,
        INamedTypeSymbol implementationType
    )
    {
        var properties = new List<IPropertySymbol>();
        for (var type = implementationType; type is not null; type = type.BaseType)
        {
            if (type.ContainingAssembly.SymbolEquals(compilation.Assembly) is false)
                break;
            properties.AddRange(
                type.GetMembers()
                    .OfType<IPropertySymbol>()
                    .Where(static property => property.HasAttribute(DIPropertyAttributeName))
            );
        }
        return properties;
    }

    private static string Resolve(ITypeSymbol type)
    {
        if (
            type is INamedTypeSymbol namedType
            && namedType.IsGenericType
            && namedType.TypeArguments.Length == 1
        )
        {
            var definition = namedType.OriginalDefinition.ToDisplayString();
            var argument = namedType.TypeArguments[0].GetGlobalFullName(includeNullability: false);
            if (definition == "System.Lazy<T>")
            {
                return $"new global::System.Lazy<{argument}>(() => global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<{argument}>(serviceProvider))";
            }
            if (definition == "System.Collections.Generic.IEnumerable<T>")
            {
                return $"global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetServices<{argument}>(serviceProvider)";
            }
        }
        var globalTypeName = type.GetGlobalFullName(includeNullability: false);
        return $"global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<{globalTypeName}>(serviceProvider)";
    }

    private sealed class InjectedMethodEntry(
        IMethodSymbol method,
        int order,
        int typeIndex,
        int declarationIndex
    )
    {
        public IMethodSymbol Method { get; } = method;
        public int Order { get; set; } = order;
        public int TypeIndex { get; } = typeIndex;
        public int DeclarationIndex { get; } = declarationIndex;
    }
}
