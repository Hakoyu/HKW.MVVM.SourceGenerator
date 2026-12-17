using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HKW.MVVM.SourceGenerator;

[Generator]
public sealed class MVVMGenerator : IIncrementalGenerator
{
    public const string ObservablePropertyAttribute =
        "global::CommunityToolkit.Mvvm.ComponentModel.ObservablePropertyAttribute";
    public const string RelayCommandAttribute =
        "global::CommunityToolkit.Mvvm.Input.RelayCommandAttribute";

    public const string NotifyPropertyChangedForAttribute =
        "global::CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedForAttribute";
    public const string NotifyCanExecuteChangedForAttribute =
        "global::CommunityToolkit.Mvvm.ComponentModel.NotifyCanExecuteChangedForAttribute";
    public const string ObservableObject =
        "global::CommunityToolkit.Mvvm.ComponentModel.ObservableObject";

    public const string NotifyPropertyChangeFromAttribute =
        "global::HKW.MVVM.SourceGenerator.NotifyPropertyChangeFromAttribute";

    public const string ObservableAsPropertyAttribute =
        "global::HKW.MVVM.SourceGenerator.ObservableAsPropertyAttribute";

    internal static GeneratorContext GeneratorContext { get; } =
        GeneratorContext.ForType<MVVMGenerator>();

    public static string PropertyChangingEventArgs { get; } =
        typeof(PropertyChangingEventArgs).GetGlobalFullName();
    public static string PropertyChangedEventArgs { get; } =
        typeof(PropertyChangedEventArgs).GetGlobalFullName();

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var assemblyName = context
            .CompilationProvider.Select(
                static (compilation, _) =>
                    ChangeArgsCache.SanitizeAssemblyName(compilation.AssemblyName)
            )
            .WithTrackingName("MVVMAssemblyName");

        var classModels = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax,
                static (syntaxContext, ct) => ExtractClassModel(syntaxContext, ct)
            )
            .Where(static model => model is not null)
            .Select(static (model, _) => model!)
            .WithTrackingName("MVVMClasses");

        context.RegisterSourceOutput(classModels, static (spc, model) =>
            ClassSourceWriter.Execute(spc, model)
        );

        var changeArgsCache = assemblyName
            .Combine(classModels.Collect())
            .Select(static (input, _) => BuildChangeArgsCacheModel(input.Left, input.Right))
            .WithTrackingName("MVVMChangeArgsCache");

        context.RegisterSourceOutput(changeArgsCache, static (spc, model) =>
        {
            if (model is not null)
                ChangeArgsCache.WriteTo(spc, model);
        });
    }

    private static MVVMClassModel? ExtractClassModel(
        GeneratorSyntaxContext syntaxContext,
        CancellationToken cancellationToken
    )
    {
        var declaredClass = (ClassDeclarationSyntax)syntaxContext.Node;
        if (
            syntaxContext.SemanticModel.GetDeclaredSymbol(declaredClass, cancellationToken)
            is not INamedTypeSymbol classSymbol
        )
            return null;

        // 如果没有继承 ObservableObject, 则跳过
        if (classSymbol.InheritedFrom(ObservableObject) is false)
            return null;

        // 对分部类只在首个声明语法节点上生成一次, 避免重复 HintName
        var firstSyntaxRef = classSymbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (
            firstSyntaxRef is not null
            && ReferenceEquals(firstSyntaxRef.GetSyntax(cancellationToken), declaredClass) is false
        )
            return null;

        // 检查目标类及所有外层嵌套类型是否均为 partial
        var nonPartialLocation = FindNonPartialLocation(classSymbol, cancellationToken);
        if (nonPartialLocation is not null)
        {
            return new MVVMClassModel(
                HintName: classSymbol.GetSafeHintName(),
                Namespace: classSymbol.ContainingNamespace.IsGlobalNamespace
                    ? null
                    : classSymbol.ContainingNamespace.ToDisplayString(),
                ContainingTypes: EquatableArray<MVVMContainingTypeModel>.Empty,
                TypeName: $"{classSymbol.Name}{declaredClass.TypeParameterList}",
                FullTypeName: classSymbol.GetGlobalFullName(includeNullability: false),
                Accessibility: classSymbol.DeclaredAccessibility,
                IsAbstract: classSymbol.IsAbstract,
                HasSameNameBaseType: false,
                Usings: string.Empty,
                ConstraintClauses: string.Empty,
                HelperObjectName: string.Empty,
                ShouldEmitSource: false,
                Members: EquatableArray<MVVMGeneratedMemberModel>.Empty,
                HelperMembers: EquatableArray<MVVMGeneratedMemberModel>.Empty,
                InitializeMembers: EquatableArray<string>.Empty,
                ChangingArgNames: EquatableArray<string>.Empty,
                ChangedArgNames: EquatableArray<string>.Empty,
                Diagnostics: new EquatableArray<DiagnosticInfo>(
                    new[]
                    {
                        DiagnosticInfo.Create(MVVMDescriptors.NotPartialClass, nonPartialLocation),
                    }
                )
            );
        }

        var assemblyName = ChangeArgsCache.SanitizeAssemblyName(
            syntaxContext.SemanticModel.Compilation.AssemblyName
        );
        var classInfo = new ClassInfo(assemblyName, declaredClass, classSymbol);

        // 两阶段执行: 先分析并收集所有依赖与回调边, 再统一生成方法体
        var notifyPropertyChangeFromGenerator = new NotifyPropertyChangeFromGenerator(classInfo);
        var notifyInfos = notifyPropertyChangeFromGenerator.Analyze();
        RelayCommandGenerator.Generate(classInfo);
        notifyPropertyChangeFromGenerator.Emit(notifyInfos);
        ObservablePropertyGenerator.Generate(classInfo);
        ObservableAsPropertyGenerator.Generate(classInfo);
        NotifyCanExecuteChangedForGenerator.Generate(classInfo);

        return classInfo.ToModel();
    }

    private static Location? FindNonPartialLocation(
        INamedTypeSymbol classSymbol,
        CancellationToken cancellationToken
    )
    {
        for (var current = classSymbol; current is not null; current = current.ContainingType)
        {
            var nonPartialDecl = current
                .DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken))
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(d => d.Modifiers.Any(SyntaxKind.PartialKeyword) is false);
            if (nonPartialDecl is not null)
                return nonPartialDecl.Identifier.GetLocation();
        }
        return null;
    }

    private static ChangeArgsCacheModel? BuildChangeArgsCacheModel(
        string assemblyName,
        ImmutableArray<MVVMClassModel> classModels
    )
    {
        var changingArgs = new HashSet<string>(StringComparer.Ordinal);
        var changedArgs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var model in classModels)
        {
            foreach (var name in model.ChangingArgNames)
                changingArgs.Add(name);
            foreach (var name in model.ChangedArgNames)
                changedArgs.Add(name);
        }

        if (changingArgs.Count == 0 && changedArgs.Count == 0)
            return null;

        return new ChangeArgsCacheModel(
            assemblyName,
            new EquatableArray<string>(changingArgs.OrderBy(static x => x, StringComparer.Ordinal)),
            new EquatableArray<string>(changedArgs.OrderBy(static x => x, StringComparer.Ordinal))
        );
    }
}
