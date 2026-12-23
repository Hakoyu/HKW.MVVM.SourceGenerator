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
    private const string DIConfigurationAttributeName =
        "HKW.MVVM.SourceGenerator.DIConfigurationAttribute";
    private const string DICustomRegistrarAttributeName =
        "HKW.MVVM.SourceGenerator.DICustomServiceRegistrarAttribute";
    private const string DIConstructorAttributeName =
        "HKW.MVVM.SourceGenerator.DIConstructorAttribute";
    private const string DIPropertyAttributeName = "HKW.MVVM.SourceGenerator.DIPropertyAttribute";
    private const string DIMethodAttributeName = "HKW.MVVM.SourceGenerator.DIMethodAttribute";
    private const string ServiceCollectionTypeName =
        "Microsoft.Extensions.DependencyInjection.IServiceCollection";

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

        // 筛选泛型调用表达式 (Register<...>(), 自定义泛型注册方法或 services.Add*<...>()), 以及 services.Add(...) 调用
        var isCandidateShape = invocation.Expression switch
        {
            GenericNameSyntax => true,
            MemberAccessExpressionSyntax { Name: GenericNameSyntax } => true,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } => name.StartsWith(
                "Add",
                StringComparison.Ordinal
            ) || name.StartsWith("TryAdd", StringComparison.Ordinal),
            _ => false,
        };
        if (isCandidateShape is false)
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
        if (symbol.IsFirstDeclaration(syntax, cancellationToken) is false)
            return null;

        var allPartial = symbol.IsAllPartial(
            includeContainingTypes: false,
            cancellationToken: cancellationToken
        );
        var isValid = IsValidConfiguration(symbol, allPartial);
        DiagnosticInfo? invalidDiagnostic = isValid
            ? null
            : DiagnosticInfo.Create(
                DIDescriptors.InvalidConfigurationType,
                syntax.Identifier.GetLocation(),
                symbol.ToDisplayString()
            );

        var namespaceName = symbol.GetNamespaceOrNull();
        var accessibility =
            symbol.DeclaredAccessibility is Accessibility.Public ? "public" : "internal";
        var strictValidation = symbol
            .GetFirstAttribute(DIConfigurationAttributeName)
            .GetInfo(StringComparer.OrdinalIgnoreCase)
            ?.GetParam<bool>("StrictValidation")
            ?? false;

        return new DIConfigurationModel(
            SymbolKey: symbol.GetGlobalFullName(includeNullability: false),
            HintName: symbol.GetSafeHintName(".DI.g.cs"),
            Namespace: namespaceName,
            Name: symbol.Name,
            Accessibility: accessibility,
            IsValid: isValid,
            StrictValidation: strictValidation,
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
                EquatableArray<(string, string)>.Empty,
                EquatableArray<DiagnosticInfo>.Empty
            );
        }

        var attributeInfo = method
            .GetFirstAttribute(DICustomRegistrarAttributeName)
            .GetInfo(StringComparer.OrdinalIgnoreCase);
        if (attributeInfo is null)
        {
            if (
                TryExtractManualServiceKey(
                    context.SemanticModel,
                    invocation,
                    method,
                    cancellationToken,
                    out var manualServiceKey
                )
            )
            {
                return new DIRegistrationScanModel(
                    EquatableArray<DIRegistrationModel>.Empty,
                    new EquatableArray<(string, string)>(
                        new[] { (containingTypeKey, manualServiceKey) }
                    ),
                    EquatableArray<DiagnosticInfo>.Empty
                );
            }
            return DIRegistrationScanModel.Empty;
        }

        var attributeLocation = attributeInfo.Data.GetSafeLocation(invocationLocation);
        var genericNameValues = attributeInfo.GetParams<string>("GenericNames")
            ?? Array.Empty<string>();
        var registrationValues = attributeInfo.GetParams<DIServiceRegistration>("Registrations");
        if (registrationValues is not null && registrationValues.Length != genericNameValues.Length)
        {
            return new DIRegistrationScanModel(
                EquatableArray<DIRegistrationModel>.Empty,
                EquatableArray<(string, string)>.Empty,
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
            EquatableArray<(string, string)>.Empty,
            new EquatableArray<DiagnosticInfo>(diagnostics)
        );
    }

    /// <summary>
    /// 识别 <c>services.AddTransient&lt;T&gt;(...)</c> / <c>services.AddSingleton(typeof(T), ...)</c> 等手动服务集合注册的目标服务类型
    /// </summary>
    private static bool TryExtractManualServiceKey(
        SemanticModel semanticModel,
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        CancellationToken cancellationToken,
        out string serviceTypeKey
    )
    {
        serviceTypeKey = string.Empty;
        var reducedFrom = method.ReducedFrom;
        var receiverType = reducedFrom is not null
            ? reducedFrom.Parameters[0].Type
            : method.ContainingType;
        var isServiceCollectionReceiver =
            receiverType?.IsName(ServiceCollectionTypeName) is true
            || (
                invocation.Expression
                    is MemberAccessExpressionSyntax { Expression: var receiverExpr }
                && semanticModel.GetTypeInfo(receiverExpr, cancellationToken).Type
                    is { } syntaxReceiverType
                && (
                    syntaxReceiverType.IsName(ServiceCollectionTypeName)
                    || (
                        syntaxReceiverType is INamedTypeSymbol namedSyntaxReceiver
                        && namedSyntaxReceiver.AllInterfaces.Any(static i =>
                            i.IsName(ServiceCollectionTypeName)
                        )
                    )
                )
            );
        if (isServiceCollectionReceiver is false)
            return false;

        if (
            method.Name.StartsWith("Add", StringComparison.Ordinal) is false
            && method.Name.StartsWith("TryAdd", StringComparison.Ordinal) is false
        )
        {
            return false;
        }

        // Keyed 服务不能满足普通非 Keyed 构造函数/属性/方法注入依赖
        if (method.Name.Contains("Keyed"))
            return false;

        if (method.TypeArguments.Length >= 1)
        {
            // TryAddEnumerable<TService>(...) 注册的是集合元素 TService
            serviceTypeKey = method.TypeArguments[0].GetGlobalFullName(includeNullability: false);
            return true;
        }

        // 支持非泛型重载:
        // 1) services.AddSingleton(typeof(IFoo), ...)
        // 2) services.Add(ServiceDescriptor.Singleton<IFoo, Foo>(...)) / ServiceDescriptor.Describe(typeof(IFoo), ...)
        // 3) services.AddSingleton(new FooInstance()) (注意 ReducedFrom 参数含 this IServiceCollection, 实际参数数为 1 时 ReducedFrom.Parameters.Length == 2)
        var args = invocation.ArgumentList.Arguments;
        if (args.Count >= 1)
        {
            var firstArgExpr = args[0].Expression;
            if (firstArgExpr is TypeOfExpressionSyntax typeOfSyntax)
            {
                if (
                    semanticModel.GetTypeInfo(typeOfSyntax.Type, cancellationToken).Type is
                    { } typeofTarget
                )
                {
                    serviceTypeKey = typeofTarget.GetGlobalFullName(includeNullability: false);
                    return true;
                }
            }
            else if (
                TryExtractServiceDescriptorServiceKey(
                    semanticModel,
                    firstArgExpr,
                    cancellationToken,
                    out var descriptorServiceKey
                )
            )
            {
                serviceTypeKey = descriptorServiceKey;
                return true;
            }
            else if (
                args.Count == 1
                && semanticModel.GetTypeInfo(firstArgExpr, cancellationToken).Type is { } argType
                && argType.IsName("Microsoft.Extensions.DependencyInjection.ServiceDescriptor")
                    is false
                && argType
                    .GetFullName()
                    .StartsWith("System.Collections.Generic.IEnumerable", StringComparison.Ordinal)
                    is false
            )
            {
                serviceTypeKey = argType.GetGlobalFullName(includeNullability: false);
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractServiceDescriptorServiceKey(
        SemanticModel semanticModel,
        ExpressionSyntax expression,
        CancellationToken cancellationToken,
        out string serviceTypeKey
    )
    {
        serviceTypeKey = string.Empty;
        if (expression is InvocationExpressionSyntax descriptorInvocation)
        {
            if (
                semanticModel.GetSymbolInfo(descriptorInvocation, cancellationToken).Symbol
                    is IMethodSymbol descriptorMethod
                && descriptorMethod.ContainingType?.IsName(
                    "Microsoft.Extensions.DependencyInjection.ServiceDescriptor"
                )
                    is true
                && descriptorMethod.Name.Contains("Keyed") is false
            )
            {
                if (descriptorMethod.TypeArguments.Length >= 1)
                {
                    serviceTypeKey = descriptorMethod
                        .TypeArguments[0]
                        .GetGlobalFullName(includeNullability: false);
                    return true;
                }
                if (
                    descriptorInvocation.ArgumentList.Arguments.Count >= 1
                    && descriptorInvocation.ArgumentList.Arguments[0].Expression
                        is TypeOfExpressionSyntax descTypeOf
                    && semanticModel.GetTypeInfo(descTypeOf.Type, cancellationToken).Type
                        is { } descTarget
                )
                {
                    serviceTypeKey = descTarget.GetGlobalFullName(includeNullability: false);
                    return true;
                }
            }
        }
        else if (
            expression is ObjectCreationExpressionSyntax creation
            && semanticModel
                .GetTypeInfo(creation, cancellationToken)
                .Type?.IsName("Microsoft.Extensions.DependencyInjection.ServiceDescriptor")
                is true
            && creation.ArgumentList is { Arguments: { Count: >= 2 } creationArgs }
            && creationArgs[0].Expression is TypeOfExpressionSyntax ctorTypeOf
            && semanticModel.GetTypeInfo(ctorTypeOf.Type, cancellationToken).Type is { } ctorTarget
        )
        {
            // new ServiceDescriptor(typeof(TService), typeof(TImpl), lifetime) 或 (typeof(TService), instance) 或 (typeof(TService), factory, lifetime)
            // 排除 4 参数的 Keyed ServiceDescriptor 构造函数
            if (creationArgs.Count <= 3)
            {
                serviceTypeKey = ctorTarget.GetGlobalFullName(includeNullability: false);
                return true;
            }
        }

        return false;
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
        var locationAnchor = DiagnosticLocationInfo.Create(
            location,
            DIDescriptors.DuplicateRegistration.Id,
            DIDescriptors.CircularDependency.Id,
            DIDescriptors.CaptiveScopedDependency.Id,
            DIDescriptors.UnregisteredDependency.Id
        );

        var factorySuccess = TryCreateFactory(
            compilation,
            serviceType,
            implementationType,
            location,
            out var factoryExpression,
            out var methodInvocations,
            out var dependencies,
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
            IsConstructible: factorySuccess,
            FactoryExpression: factorySuccess ? factoryExpression : null,
            MethodInvocations: factorySuccess
                ? new EquatableArray<string>(methodInvocations)
                : EquatableArray<string>.Empty,
            Dependencies: factorySuccess
                ? new EquatableArray<DIDependencyModel>(dependencies)
                : EquatableArray<DIDependencyModel>.Empty,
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
        var allManualServiceKeys = registrationScans
            .SelectMany(static scan => scan.ManualServiceKeys)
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

            var manualServicesForConfig = new HashSet<string>(
                allManualServiceKeys
                    .Where(item =>
                        string.Equals(
                            item.ContainingTypeKey,
                            configuration.SymbolKey,
                            StringComparison.Ordinal
                        )
                    )
                    .Select(static item => item.ServiceTypeKey),
                StringComparer.Ordinal
            );

            var uniqueRegistrations = FilterDuplicateRegistrations(
                configurationRegistrations,
                diagnostics
            );
            AnalyzeDependencyGraph(
                configuration,
                uniqueRegistrations,
                manualServicesForConfig,
                diagnostics
            );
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
        DIConfigurationModel configuration,
        List<DIRegistrationModel> registrations,
        HashSet<string> manualServiceKeys,
        List<DiagnosticInfo> diagnostics
    )
    {
        var allDeclaredServiceKeys = new HashSet<string>(
            registrations.Select(static r => r.ServiceTypeKey),
            StringComparer.Ordinal
        );
        foreach (var manualKey in manualServiceKeys)
            allDeclaredServiceKeys.Add(manualKey);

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
        if (configuration.StrictValidation)
        {
            foreach (var node in nodes)
            {
                foreach (var dependency in node.Dependencies)
                {
                    if (dependency.IsBuiltIn || dependency.IsEnumerable)
                        continue;
                    if (allDeclaredServiceKeys.Contains(dependency.TypeKey))
                        continue;

                    var missingKey =
                        $"missing:{node.ServiceTypeKey}:{node.ImplementationTypeKey}:{dependency.TypeKey}";
                    if (reported.Add(missingKey))
                    {
                        diagnostics.Add(
                            node.CreateDiagnosticAtLocation(
                                DIDescriptors.UnregisteredDependency,
                                node.ServiceTypeName,
                                dependency.TypeDisplayName,
                                configuration.Name
                            )
                        );
                    }
                }
            }
        }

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

        writer.WriteAutoGeneratedHeader();
        using (writer.BeginNamespace(configuration.Namespace))
        using (
            writer.BeginBlock($"{configuration.Accessibility} partial class {configuration.Name}")
        )
        {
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
            using (writer.BeginBlock())
            {
                writer.WriteLine("if (services is null)");
                writer.Indent++;
                writer.WriteLine(
                    "throw new global::System.ArgumentNullException(nameof(services));"
                );
                writer.Indent--;
                writer.WriteLine("Configure(services);");
                foreach (var registration in registrations)
                    AppendRegistration(writer, registration);
                writer.WriteLine("return services;");
            }
            writer.WriteLine();
            AppendGeneratedServiceProvider(writer, registrations);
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

    private static bool IsInternalOrPublic(Accessibility accessibility) =>
        accessibility
            is Accessibility.Internal
                or Accessibility.ProtectedOrInternal
                or Accessibility.Public;

    private static bool IsValidConfiguration(INamedTypeSymbol symbol, bool isPartial) =>
        symbol.IsStatic is false
        && symbol.IsAbstract is false
        && symbol.Arity == 0
        && symbol.ContainingType is null
        && symbol.BaseType?.GetFullName() == RegistrationsTypeName
        && symbol.InstanceConstructors.Any(constructor =>
            constructor.Parameters.Length == 0
            && IsInternalOrPublic(constructor.DeclaredAccessibility)
        )
        && isPartial;

    private static ImmutableArray<IMethodSymbol> GetCandidateConstructors(
        Compilation compilation,
        INamedTypeSymbol implementationType
    )
    {
        var constructors = implementationType.InstanceConstructors;
        // 外部程序集类型无法通过当前编译控制 [DIConstructor], 仅保留对当前程序集可见的构造函数
        if (implementationType.ContainingAssembly.SymbolEquals(compilation.Assembly) is false)
        {
            return constructors
                .Where(c =>
                    IsInternalOrPublic(c.DeclaredAccessibility)
                    && c.IsAccessibleFromAssembly(compilation)
                )
                .ToImmutableArray();
        }

        // 同程序集类型: 若显式标注了 [DIConstructor] 则保留完整列表交由后续特性与可访问性检查处理;
        // 若未标注 [DIConstructor], 则自动过滤掉 private / protected 等不可访问辅助构造函数, 与跨程序集行为一致
        if (constructors.Any(static c => c.HasAttribute(DIConstructorAttributeName)))
            return constructors;

        return constructors
            .Where(c =>
                IsInternalOrPublic(c.DeclaredAccessibility)
                && c.IsAccessibleFromAssembly(compilation)
            )
            .ToImmutableArray();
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
                    target.GetName(),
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
                    target.GetName(),
                    targetGlobal,
                    IsEnumerable: true,
                    IsBuiltIn: IsBuiltInDependency(target)
                );
            }
        }
        var typeGlobal = type.GetGlobalFullName(includeNullability: false);
        return new DIDependencyModel(
            typeGlobal,
            type.GetName(),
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
        out DIDependencyModel[] dependencies,
        out DiagnosticInfo? diagnostic
    )
    {
        factoryExpression = string.Empty;
        methodInvocations = Array.Empty<string>();
        dependencies = Array.Empty<DIDependencyModel>();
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
            IsInternalOrPublic(constructor.DeclaredAccessibility) is false
            || constructor.IsAccessibleFromAssembly(compilation) is false
        )
        {
            var ctorLocation = constructor.GetSafeLocation(registrationLocation);
            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.InaccessibleConstructor,
                ctorLocation.IsInSource ? ctorLocation : registrationLocation,
                implementationType.GetName()
            );
            return false;
        }

        var arguments = string.Join(
            ", ",
            constructor.Parameters.Select(parameter => Resolve(parameter.Type))
        );
        var properties = GetInjectedProperties(compilation, implementationType);
        var initializerProperties = new List<IPropertySymbol>();
        var postConstructionProperties = new List<IPropertySymbol>();
        foreach (var entry in properties)
        {
            var property = entry.Property;
            if (
                IsValidInjectedProperty(compilation, property) is false
                || (entry.IsHiddenByDerivedMember && property.SetMethod!.IsInitOnly)
            )
            {
                diagnostic = DiagnosticInfo.Create(
                    DIDescriptors.InvalidInjectedProperty,
                    property.GetSafeLocation(registrationLocation),
                    property.Name,
                    implementationType.GetName()
                );
                return false;
            }

            if (entry.IsHiddenByDerivedMember)
                postConstructionProperties.Add(property);
            else
                initializerProperties.Add(property);
        }

        var methods = GetInjectedMethods(compilation, implementationType);
        foreach (var method in methods)
        {
            if (IsValidInjectedMethod(compilation, method))
                continue;

            diagnostic = DiagnosticInfo.Create(
                DIDescriptors.InvalidInjectedMethod,
                method.GetSafeLocation(registrationLocation),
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
        if (initializerProperties.Count > 0)
        {
            builder.Append(" { ");
            foreach (var property in initializerProperties)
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
        methodInvocations = postConstructionProperties
            .Select(CreateHiddenPropertyAssignment)
            .Concat(methods.Select(method => CreateMethodInvocation(implementationType, method)))
            .ToArray();
        dependencies = constructor
            .Parameters.Select(parameter => parameter.Type)
            .Concat(properties.Select(entry => entry.Property.Type))
            .Concat(
                methods.SelectMany(method => method.Parameters).Select(parameter => parameter.Type)
            )
            .Select(GetDependencyModel)
            .ToArray();
        return true;
    }

    private static string CreateHiddenPropertyAssignment(IPropertySymbol property)
    {
        return $"(({property.ContainingType!.GetGlobalFullName(includeNullability: false)})instance).{property.Name} = {Resolve(property.Type)}";
    }

    private static bool IsValidInjectedProperty(
        Compilation compilation,
        IPropertySymbol property
    ) =>
        property.IsStatic is false
        && property.IsIndexer is false
        && IsInternalOrPublic(property.DeclaredAccessibility)
        && property.IsAccessibleFromAssembly(compilation)
        && property.SetMethod is not null
        && IsInternalOrPublic(property.SetMethod.DeclaredAccessibility)
        && property.SetMethod.IsAccessibleFromAssembly(compilation);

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
                var attribute = method
                    .GetFirstAttribute(DIMethodAttributeName)
                    ?.GetInfo(StringComparer.OrdinalIgnoreCase);
                if (attribute is null)
                    continue;

                var order = attribute.GetParam<int>("Order");
                var slot = method.GetBaseDefinition();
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

    private static bool IsValidInjectedMethod(Compilation compilation, IMethodSymbol method) =>
        method.IsStatic is false
        && method.ReturnsVoid
        && method.IsGenericMethod is false
        && method.MethodKind is MethodKind.Ordinary
        && IsInternalOrPublic(method.DeclaredAccessibility)
        && method.IsAccessibleFromAssembly(compilation)
        && method.Parameters.All(static parameter => parameter.RefKind is RefKind.None);

    private static List<InjectedPropertyEntry> GetInjectedProperties(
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

        // 记录整条继承链中每一层声明的普通实例属性名称与虚槽位, 用于判断基类属性是否被派生类 new 隐藏
        var declaredSlotsByName = new Dictionary<string, List<(int TypeIndex, ISymbol BaseSlot)>>(
            StringComparer.Ordinal
        );
        for (var typeIndex = 0; typeIndex < typeChain.Count; typeIndex++)
        {
            foreach (var member in typeChain[typeIndex].GetMembers())
            {
                if (member is IPropertySymbol { IsIndexer: true })
                    continue;
                if (member is IPropertySymbol prop)
                {
                    if (declaredSlotsByName.TryGetValue(prop.Name, out var list) is false)
                        list = declaredSlotsByName[prop.Name] = [];
                    list.Add((typeIndex, GetPropertyBaseSlot(prop)));
                }
                else if (member is IFieldSymbol or IMethodSymbol or IEventSymbol)
                {
                    if (member.IsImplicitlyDeclared)
                        continue;
                    if (declaredSlotsByName.TryGetValue(member.Name, out var list) is false)
                        list = declaredSlotsByName[member.Name] = [];
                    list.Add((typeIndex, member));
                }
            }
        }

        var entries = new List<(IPropertySymbol Property, int TypeIndex, ISymbol Slot)>();
        var indexBySlot = new Dictionary<ISymbol, int>(SymbolEqualityComparer.Default);

        for (var typeIndex = 0; typeIndex < typeChain.Count; typeIndex++)
        {
            var markedProperties = typeChain[typeIndex]
                .GetMembers()
                .OfType<IPropertySymbol>()
                .Where(static property => property.HasAttribute(DIPropertyAttributeName))
                .OrderBy(static property =>
                    property.Locations.FirstOrDefault()?.SourceSpan.Start ?? int.MaxValue
                );

            foreach (var property in markedProperties)
            {
                var slot = GetPropertyBaseSlot(property);
                // 派生类 override 基类已标注的虚属性时合并为单一槽位, 避免在对象初始化器中重复赋值导致 CS1912
                if (indexBySlot.TryGetValue(slot, out var existingIndex))
                {
                    if (
                        IsValidInjectedProperty(compilation, entries[existingIndex].Property)
                        is false
                    )
                        continue;
                    entries[existingIndex] = (property, typeIndex, slot);
                    continue;
                }
                indexBySlot.Add(slot, entries.Count);
                entries.Add((property, typeIndex, slot));
            }
        }

        var results = new List<InjectedPropertyEntry>(entries.Count);
        foreach (var (property, typeIndex, slot) in entries)
        {
            var isHidden =
                declaredSlotsByName.TryGetValue(property.Name, out var declarations)
                && declarations.Any(decl =>
                    decl.TypeIndex > typeIndex
                    && SymbolEqualityComparer.Default.Equals(decl.BaseSlot, slot) is false
                );
            results.Add(new InjectedPropertyEntry(property, isHidden));
        }
        return results;
    }

    private static IPropertySymbol GetPropertyBaseSlot(IPropertySymbol property)
    {
        var current = property;
        while (current.OverriddenProperty is not null)
            current = current.OverriddenProperty;
        return current;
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

    private readonly record struct InjectedPropertyEntry(
        IPropertySymbol Property,
        bool IsHiddenByDerivedMember
    );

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
