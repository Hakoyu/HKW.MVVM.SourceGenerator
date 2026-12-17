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
        Usings = string.Join("\n", usings);

        // 分析当前类声明的所有成员
        foreach (var member in classSymbol.GetMembers())
        {
            if (member is IMethodSymbol methodSymbol)
            {
                Methods.Add(methodSymbol);
            }
            else if (member is IPropertySymbol propertySymbol)
            {
                PropertyByName[propertySymbol.Name] = propertySymbol;
                AllPropertyByName[propertySymbol.Name] = propertySymbol;
            }
        }

        // 分析基类声明的可见实例属性, 供 NotifyPropertyChangeFrom 与 RelayCommand.CanExecute 解析
        var hasSameNameBaseType = false;
        for (
            var baseType = classSymbol.BaseType;
            baseType is not null;
            baseType = baseType.BaseType
        )
        {
            if (baseType.Name == classSymbol.Name)
                hasSameNameBaseType = true;

            foreach (var member in baseType.GetMembers())
            {
                if (
                    member is IPropertySymbol baseProperty
                    && baseProperty.IsStatic is false
                    && baseProperty.DeclaredAccessibility != Accessibility.Private
                    && AllPropertyByName.ContainsKey(baseProperty.Name) is false
                )
                {
                    AllPropertyByName.Add(baseProperty.Name, baseProperty);
                }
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
                    : Accessibility.Protected,
                isNew: hasSameNameBaseType
            )
        );
        HasSameNameBaseType = hasSameNameBaseType;
    }

    public string AssemblyName { get; }
    public string? Namespace { get; }
    public string Name { get; }
    public string TypeName => $"{Name}{DeclarationSyntax.TypeParameterList}";
    public string FullTypeName => ClassSymbol.GetGlobalFullName(includeNullability: false);
    public bool HasSameNameBaseType { get; }
    public List<IMethodSymbol> Methods { get; } = [];
    public Dictionary<string, IPropertySymbol> PropertyByName { get; } = [];
    public Dictionary<string, IPropertySymbol> AllPropertyByName { get; } = [];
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

    /// <summary>
    /// 基类属性变更时需额外触发的当前类回调 (Property, Actions)
    /// </summary>
    public Dictionary<string, List<string>> BasePropertyChangingMemberByName { get; } = [];

    /// <summary>
    /// 基类属性变更后需额外触发的当前类回调 (Property, Actions)
    /// </summary>
    public Dictionary<string, List<string>> BasePropertyChangedMemberByName { get; } = [];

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

    public void AddPropertyChangingAction(string sourcePropertyName, string action)
    {
        var target = PropertyByName.ContainsKey(sourcePropertyName)
            ? PropertyChangingMemberByName
            : BasePropertyChangingMemberByName;
        if (target.TryGetValue(sourcePropertyName, out var actions) is false)
            actions = target[sourcePropertyName] = [];
        if (actions.Contains(action) is false)
            actions.Add(action);
    }

    public void AddPropertyChangedAction(string sourcePropertyName, string action)
    {
        var target = PropertyByName.ContainsKey(sourcePropertyName)
            ? PropertyChangedMemberByName
            : BasePropertyChangedMemberByName;
        if (target.TryGetValue(sourcePropertyName, out var actions) is false)
            actions = target[sourcePropertyName] = [];
        if (actions.Contains(action) is false)
            actions.Add(action);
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
        EmitBasePropertyOverrides();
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
            ContainingTypes: BuildContainingTypes(ClassSymbol),
            TypeName: TypeName,
            FullTypeName: FullTypeName,
            Accessibility: ClassSymbol.DeclaredAccessibility,
            IsAbstract: ClassSymbol.IsAbstract,
            HasSameNameBaseType: HasSameNameBaseType,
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

    private void EmitBasePropertyOverrides()
    {
        if (BasePropertyChangingMemberByName.Count > 0)
        {
            var contents = new List<string>
            {
                "base.OnPropertyChanging(e);",
                "switch (e.PropertyName)",
                "{",
            };
            foreach (
                var pair in BasePropertyChangingMemberByName.OrderBy(
                    static p => p.Key,
                    StringComparer.Ordinal
                )
            )
            {
                contents.Add($"    case \"{pair.Key}\":");
                foreach (var action in pair.Value)
                    contents.Add($"        {HelperPropertyName}.{action}");
                contents.Add("        break;");
            }
            contents.Add("}");
            Members.Add(
                MVVMGeneratedMemberModel.CreateMethod(
                    GeneratorHelper.VoidName,
                    "OnPropertyChanging",
                    new EquatableArray<string>(contents),
                    accessibility: Accessibility.Protected,
                    generateType: MethodGenerateType.Override,
                    parameters: new EquatableArray<MVVMParameterModel>(
                        new[]
                        {
                            new MVVMParameterModel(MVVMGenerator.PropertyChangingEventArgs, "e"),
                        }
                    )
                )
            );
        }

        if (BasePropertyChangedMemberByName.Count > 0)
        {
            var contents = new List<string>
            {
                "base.OnPropertyChanged(e);",
                "switch (e.PropertyName)",
                "{",
            };
            foreach (
                var pair in BasePropertyChangedMemberByName.OrderBy(
                    static p => p.Key,
                    StringComparer.Ordinal
                )
            )
            {
                contents.Add($"    case \"{pair.Key}\":");
                foreach (var action in pair.Value)
                    contents.Add($"        {HelperPropertyName}.{action}");
                contents.Add("        break;");
            }
            contents.Add("}");
            Members.Add(
                MVVMGeneratedMemberModel.CreateMethod(
                    GeneratorHelper.VoidName,
                    "OnPropertyChanged",
                    new EquatableArray<string>(contents),
                    accessibility: Accessibility.Protected,
                    generateType: MethodGenerateType.Override,
                    parameters: new EquatableArray<MVVMParameterModel>(
                        new[]
                        {
                            new MVVMParameterModel(MVVMGenerator.PropertyChangedEventArgs, "e"),
                        }
                    )
                )
            );
        }
    }

    internal static EquatableArray<MVVMContainingTypeModel> BuildContainingTypes(
        INamedTypeSymbol classSymbol
    )
    {
        if (classSymbol.ContainingType is null)
            return EquatableArray<MVVMContainingTypeModel>.Empty;

        var list = new List<MVVMContainingTypeModel>();
        for (
            var containing = classSymbol.ContainingType;
            containing is not null;
            containing = containing.ContainingType
        )
        {
            var firstDecl = containing
                .DeclaringSyntaxReferences.Select(static r => r.GetSyntax(CancellationToken.None))
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault();
            var keyword = containing.TypeKind switch
            {
                TypeKind.Struct => containing.IsRecord ? "record struct" : "struct",
                TypeKind.Interface => "interface",
                _ => containing.IsRecord ? "record class" : "class",
            };
            var accessibility = containing.DeclaredAccessibility.ToCode();
            var modifiers = string.IsNullOrEmpty(accessibility)
                ? string.Empty
                : accessibility + " ";
            if (containing.IsStatic)
                modifiers += "static ";
            else if (containing.IsAbstract && containing.TypeKind == TypeKind.Class)
                modifiers += "abstract ";
            var typeParams = firstDecl?.TypeParameterList?.ToString() ?? string.Empty;
            var header = $"{modifiers}partial {keyword} {containing.Name}{typeParams}";

            var constraints = new List<string>();
            foreach (var syntaxRef in containing.DeclaringSyntaxReferences)
            {
                if (
                    syntaxRef.GetSyntax(CancellationToken.None) is TypeDeclarationSyntax decl
                    && decl.ConstraintClauses.Count > 0
                )
                {
                    constraints.Add(decl.ConstraintClauses.ToString());
                }
            }
            list.Add(new MVVMContainingTypeModel(header, string.Join(" ", constraints)));
        }
        list.Reverse();
        return new EquatableArray<MVVMContainingTypeModel>(list);
    }
}
