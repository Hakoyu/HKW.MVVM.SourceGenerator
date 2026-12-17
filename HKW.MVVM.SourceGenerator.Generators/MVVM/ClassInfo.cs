using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HKW.MVVM.SourceGenerator;

internal sealed class ClassInfo
{
    public const string SourceName = "_source";
    public const string SourceParamName = "source";

    public ClassInfo(
        string assemblyName,
        ClassDeclarationSyntax declarationSyntax,
        INamedTypeSymbol classSymbol
    )
    {
        AssemblyName = assemblyName;
        DeclarationSyntax = declarationSyntax;
        ClassSymbol = classSymbol;
        Name = classSymbol.Name;
        Namespace = classSymbol.ContainingNamespace.IsGlobalNamespace
            ? null
            : classSymbol.ContainingNamespace.ToDisplayString();
        var usings = new List<string>();
        var seenUsings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var syntaxRef in classSymbol.DeclaringSyntaxReferences)
        {
            if (
                syntaxRef.SyntaxTree.GetRoot(CancellationToken.None) is not CompilationUnitSyntax cu
            )
                continue;
            foreach (var usingDirective in cu.Usings)
            {
                var text = usingDirective.ToString();
                if (seenUsings.Add(text))
                    usings.Add(text);
            }
        }
        Usings = string.Join(Environment.NewLine, usings);

        // 分析所有成员
        foreach (var member in classSymbol.GetMembers())
        {
            if (member is IMethodSymbol methodSymbol)
            {
                Methods.Add(methodSymbol);
            }
            else if (member is IPropertySymbol propertySymbol)
            {
                PropertyByName.Add(propertySymbol.Name, propertySymbol);
            }
        }

        HelperPropertyName = Name + "ObservableHelper";
        HelperObjectName = Name + "ObservableObjectHelper";
        var observableHelperFieldName = "_" + HelperPropertyName.FirstLetterToLower();
        Members.Add(
            MVVMGeneratedMemberModel.CreateField(
                HelperObjectName,
                observableHelperFieldName,
                defaultValue: "default!"
            )
        );
        Members.Add(
            MVVMGeneratedMemberModel.CreateProperty(
                HelperObjectName,
                HelperPropertyName,
                $"=> {observableHelperFieldName} ?? ({observableHelperFieldName} = new(this));",
                accessibility: classSymbol.IsSealed
                    ? Accessibility.Private
                    : Accessibility.Protected
            )
        );
    }

    public string AssemblyName { get; }
    public string? Namespace { get; }
    public string Name { get; }
    public string TypeName => $"{Name}{DeclarationSyntax.TypeParameterList}";
    public string FullTypeName => Namespace is null ? TypeName : $"{Namespace}.{TypeName}";
    public List<IMethodSymbol> Methods { get; } = [];
    public Dictionary<string, IPropertySymbol> PropertyByName { get; } = [];
    public string Usings { get; }
    public ClassDeclarationSyntax DeclarationSyntax { get; }
    public INamedTypeSymbol ClassSymbol { get; }

    public string HelperPropertyName { get; }
    public string HelperObjectName { get; }

    public List<MVVMGeneratedMemberModel> Members { get; } = [];
    public List<MVVMGeneratedMemberModel> HelperMembers { get; } = [];
    public List<DiagnosticInfo> Diagnostics { get; } = [];

    /// <summary>
    /// 所有初始化成员
    /// </summary>
    public List<string> InitializeMembers { get; } = [];

    /// <summary>
    /// (Property, Actions)
    /// </summary>
    public Dictionary<string, List<string>> PropertyChangedMemberByName { get; } = [];

    /// <summary>
    /// (Property, Actions)
    /// </summary>
    public Dictionary<string, List<string>> PropertyChangingMemberByName { get; } = [];

    public HashSet<string> ChangingArgNames { get; } = new(StringComparer.Ordinal);
    public HashSet<string> ChangedArgNames { get; } = new(StringComparer.Ordinal);

    public string GetChangingArgs(string propertyName)
    {
        ChangingArgNames.Add(propertyName);
        return ChangeArgsCache.GetChangingArgsReference(AssemblyName, propertyName);
    }

    public string GetChangedArgs(string propertyName)
    {
        ChangedArgNames.Add(propertyName);
        return ChangeArgsCache.GetChangedArgsReference(AssemblyName, propertyName);
    }

    public void ReportDiagnostic(
        DiagnosticDescriptor descriptor,
        Location? location,
        params string[] messageArgs
    )
    {
        Diagnostics.Add(DiagnosticInfo.Create(descriptor, location, messageArgs));
    }

    /// <summary>
    /// 构建不含 Roslyn 符号的不可变值模型
    /// </summary>
    public MVVMClassModel ToModel()
    {
        var changingArgs = ChangingArgNames
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();
        var changedArgs = ChangedArgNames.OrderBy(static x => x, StringComparer.Ordinal).ToArray();
        var constraintClauses = new List<string>();
        foreach (var syntaxRef in ClassSymbol.DeclaringSyntaxReferences)
        {
            if (
                syntaxRef.GetSyntax(CancellationToken.None) is ClassDeclarationSyntax partialDecl
                && partialDecl.ConstraintClauses.Count > 0
            )
            {
                constraintClauses.Add(partialDecl.ConstraintClauses.ToString());
            }
        }
        return new MVVMClassModel(
            HintName: ClassSymbol.GetSafeHintName(),
            Namespace: Namespace,
            TypeName: TypeName,
            FullTypeName: FullTypeName,
            Accessibility: ClassSymbol.DeclaredAccessibility,
            IsAbstract: ClassSymbol.IsAbstract,
            Usings: Usings,
            ConstraintClauses: string.Join(" ", constraintClauses),
            HelperObjectName: HelperObjectName,
            ShouldEmitSource: true,
            Members: new EquatableArray<MVVMGeneratedMemberModel>(Members),
            HelperMembers: new EquatableArray<MVVMGeneratedMemberModel>(HelperMembers),
            InitializeMembers: new EquatableArray<string>(InitializeMembers),
            ChangingArgNames: new EquatableArray<string>(changingArgs),
            ChangedArgNames: new EquatableArray<string>(changedArgs),
            Diagnostics: new EquatableArray<DiagnosticInfo>(Diagnostics)
        );
    }
}
