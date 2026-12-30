using System.Collections.Generic;
using System.Linq;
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
        Compilation compilation,
        ClassDeclarationSyntax declarationSyntax,
        INamedTypeSymbol classSymbol
    )
    {
        AssemblyName = assemblyName;
        Compilation = compilation;
        DeclarationSyntax = declarationSyntax;
        ClassSymbol = classSymbol;
        Name = classSymbol.Name;
        Namespace = classSymbol.GetNamespaceOrNull();

        // 分析当前类声明的所有成员
        foreach (var member in classSymbol.GetMembers())
        {
            if (member is IMethodSymbol methodSymbol)
            {
                Methods.Add(methodSymbol);
                if (methodSymbol.MethodKind is MethodKind.Ordinary)
                {
                    if (
                        AllMethodsByName.TryGetValue(methodSymbol.Name, out var methodList) is false
                    )
                        methodList = AllMethodsByName[methodSymbol.Name] = [];
                    methodList.Add(methodSymbol);
                }
            }
            else if (member is IPropertySymbol { IsIndexer: false } propertySymbol)
            {
                PropertyByName[propertySymbol.Name] = propertySymbol;
                AllPropertyByName[propertySymbol.Name] = propertySymbol;
            }
        }

        // 分析基类声明的可见成员, 供 NotifyPropertyChangeFrom 与 RelayCommand.CanExecute 解析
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
                    member is IPropertySymbol { IsIndexer: false } baseProperty
                    && baseProperty.IsStatic is false
                    && baseProperty.DeclaredAccessibility != Accessibility.Private
                    && AllPropertyByName.ContainsKey(baseProperty.Name) is false
                )
                {
                    AllPropertyByName.Add(baseProperty.Name, baseProperty);
                }
                else if (
                    member is IMethodSymbol { MethodKind: MethodKind.Ordinary } baseMethod
                    && baseMethod.DeclaredAccessibility != Accessibility.Private
                    && (
                        baseMethod.DeclaredAccessibility != Accessibility.Internal
                            && baseMethod.DeclaredAccessibility
                                != Accessibility.ProtectedAndInternal
                        || baseMethod.IsAccessibleFromAssembly(compilation)
                    )
                )
                {
                    if (AllMethodsByName.TryGetValue(baseMethod.Name, out var methodList) is false)
                        methodList = AllMethodsByName[baseMethod.Name] = [];
                    methodList.Add(baseMethod);
                }
            }
        }

        HelperPropertyName = Name + "ObservableHelper";
        HelperObjectName = Name + "ObservableObjectHelper";
        HelperFieldName = "_" + HelperPropertyName.FirstLetterToLower();
        HelperSyncRootName = HelperFieldName + "SyncRoot";
        HasSameNameBaseType = hasSameNameBaseType;
    }

    public string AssemblyName { get; }
    public Compilation Compilation { get; }
    public string? Namespace { get; }
    public string Name { get; }
    public string TypeName => $"{Name}{DeclarationSyntax.TypeParameterList}";
    public string FullTypeName => ClassSymbol.GetGlobalFullName(includeNullability: false);
    public bool HasSameNameBaseType { get; }
    public List<IMethodSymbol> Methods { get; } = [];
    public Dictionary<string, List<IMethodSymbol>> AllMethodsByName { get; } =
        new(StringComparer.Ordinal);
    public Dictionary<string, IPropertySymbol> PropertyByName { get; } = [];
    public Dictionary<string, IPropertySymbol> AllPropertyByName { get; } = [];
    public HashSet<string> NotifiedPropertyNames { get; } = new(StringComparer.Ordinal);
    public HashSet<string> GeneratedCommandPropertyNames { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> CommandFieldByPropertyName { get; } =
        new(StringComparer.Ordinal);
    public List<string> ComputedPropertyTopologicalOrder { get; private set; } = [];
    private readonly Dictionary<string, int> _computedMethodRankByAction = new(
        StringComparer.Ordinal
    );
    public List<SyntaxTree> ExpressionSourceTrees { get; } = [];
    public ClassDeclarationSyntax DeclarationSyntax { get; }
    public INamedTypeSymbol ClassSymbol { get; }

    public string HelperFieldName { get; }
    public string HelperSyncRootName { get; }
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

    public void SetComputedPropertyTopologicalOrder(List<string> orderedPropertyNames)
    {
        ComputedPropertyTopologicalOrder = orderedPropertyNames;
        _computedMethodRankByAction.Clear();
        for (var i = 0; i < orderedPropertyNames.Count; i++)
        {
            var name = orderedPropertyNames[i];
            _computedMethodRankByAction[$"Notify{name}Changing();"] = i;
            _computedMethodRankByAction[$"Notify{name}Changed();"] = i;
        }
    }

    public void TrackExpressionProperty(IPropertySymbol property)
    {
        foreach (var syntaxRef in property.DeclaringSyntaxReferences)
        {
            if (ExpressionSourceTrees.Contains(syntaxRef.SyntaxTree) is false)
                ExpressionSourceTrees.Add(syntaxRef.SyntaxTree);
        }
    }

    /// <summary>
    /// 构建不含 Roslyn 符号的不可变值模型
    /// </summary>
    public MVVMClassModel ToModel()
    {
        EmitBasePropertyOverrides();
        var shouldEmitSource =
            Members.Count > 0 || HelperMembers.Count > 0 || InitializeMembers.Count > 0;
        if (shouldEmitSource)
            EmitHelperAccessors();

        var (compilationUnitUsings, namespaceUsings) = shouldEmitSource
            ? CollectScopedUsings()
            : (string.Empty, string.Empty);
        var changingArgs = ChangingArgNames
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();
        var changedArgs = ChangedArgNames.OrderBy(static x => x, StringComparer.Ordinal).ToArray();
        return new MVVMClassModel(
            HintName: ClassSymbol.GetSafeHintName(),
            Namespace: Namespace,
            ContainingTypes: shouldEmitSource
                ? ContainingTypeInfo.FromSymbol(ClassSymbol)
                : EquatableArray<ContainingTypeInfo>.Empty,
            TypeName: TypeName,
            FullTypeName: FullTypeName,
            Accessibility: ClassSymbol.DeclaredAccessibility,
            IsAbstract: ClassSymbol.IsAbstract,
            HasSameNameBaseType: HasSameNameBaseType,
            CompilationUnitUsings: compilationUnitUsings,
            NamespaceUsings: namespaceUsings,
            ConstraintClauses: shouldEmitSource
                ? ClassSymbol.GetAllConstraintClauses()
                : string.Empty,
            HelperFieldName: HelperFieldName,
            HelperSyncRootName: HelperSyncRootName,
            HelperObjectName: HelperObjectName,
            ShouldEmitSource: shouldEmitSource,
            Members: new EquatableArray<MVVMGeneratedMemberModel>(Members),
            HelperMembers: new EquatableArray<MVVMGeneratedMemberModel>(HelperMembers),
            InitializeMembers: new EquatableArray<string>(InitializeMembers),
            ChangingArgNames: new EquatableArray<string>(changingArgs),
            ChangedArgNames: new EquatableArray<string>(changedArgs),
            Diagnostics: new EquatableArray<DiagnosticInfo>(Diagnostics)
        );
    }

    private void EmitHelperAccessors()
    {
        var helperGetExpression =
            InitializeMembers.Count == 0
                ? $"=> global::System.Threading.Volatile.Read(ref {HelperFieldName}) ?? global::System.Threading.LazyInitializer.EnsureInitialized(ref {HelperFieldName}!, ref {HelperSyncRootName}, () => new(this));"
                : $"=> global::System.Threading.Volatile.Read(ref {HelperFieldName}) ?? {HelperObjectName}.GetOrCreate(this);";

        var headerMembers = new List<MVVMGeneratedMemberModel>
        {
            MVVMGeneratedMemberModel.CreateField(
                HelperObjectName,
                HelperFieldName,
                defaultValue: "default!"
            ),
            MVVMGeneratedMemberModel.CreateField(
                "object?",
                HelperSyncRootName,
                defaultValue: "default"
            ),
        };
        if (InitializeMembers.Count > 0)
        {
            headerMembers.Add(
                MVVMGeneratedMemberModel.CreateField(
                    $"{HelperObjectName}?",
                    HelperFieldName + "Initializing",
                    defaultValue: "default"
                )
            );
        }
        headerMembers.Add(
            MVVMGeneratedMemberModel.CreateProperty(
                HelperObjectName,
                HelperPropertyName,
                helperGetExpression,
                accessibility: ClassSymbol.IsSealed
                    ? Accessibility.Private
                    : Accessibility.Protected,
                isNew: HasSameNameBaseType,
                attributes: new EquatableArray<string>(
                    new[] { MVVMGeneratedMemberModel.EditorBrowsableNeverAttributeName }
                )
            )
        );
        Members.InsertRange(0, headerMembers);
    }

    private (string CompilationUnitUsings, string NamespaceUsings) CollectScopedUsings()
    {
        if (ExpressionSourceTrees.Count == 0)
            return (string.Empty, string.Empty);

        var preferredTrees = new HashSet<SyntaxTree>(ExpressionSourceTrees);
        var orderedDeclarations = new List<ClassDeclarationSyntax>();
        var fallbackDeclarations = new List<ClassDeclarationSyntax>();

        foreach (var syntaxRef in ClassSymbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not ClassDeclarationSyntax classDecl)
                continue;
            if (preferredTrees.Contains(syntaxRef.SyntaxTree))
                orderedDeclarations.Add(classDecl);
            else
                fallbackDeclarations.Add(classDecl);
        }
        orderedDeclarations.AddRange(fallbackDeclarations);

        var topUsings = new List<string>();
        var seenTopUsings = new HashSet<string>(StringComparer.Ordinal);
        var topAliases = new Dictionary<string, string>(StringComparer.Ordinal);

        var nsUsings = new List<string>();
        var seenNsUsings = new HashSet<string>(StringComparer.Ordinal);
        var nsAliases = new Dictionary<string, string>(StringComparer.Ordinal);

        var visitedCompilationUnits = new HashSet<SyntaxNode>();
        var visitedNamespaces = new HashSet<SyntaxNode>();

        foreach (var classDecl in orderedDeclarations)
        {
            var nsChain = new List<BaseNamespaceDeclarationSyntax>();
            CompilationUnitSyntax? compilationUnit = null;
            for (var current = classDecl.Parent; current is not null; current = current.Parent)
            {
                if (current is BaseNamespaceDeclarationSyntax nsDecl)
                    nsChain.Add(nsDecl);
                else if (current is CompilationUnitSyntax cu)
                    compilationUnit = cu;
            }

            if (compilationUnit is not null && visitedCompilationUnits.Add(compilationUnit))
                AppendUsings(compilationUnit.Usings, topUsings, seenTopUsings, topAliases);

            nsChain.Reverse();
            foreach (var nsDecl in nsChain)
            {
                if (visitedNamespaces.Add(nsDecl))
                    AppendUsings(nsDecl.Usings, nsUsings, seenNsUsings, nsAliases);
            }
        }

        return (string.Join("\n", topUsings), string.Join("\n", nsUsings));
    }

    private static void AppendUsings(
        SyntaxList<UsingDirectiveSyntax> directives,
        List<string> target,
        HashSet<string> seenDirectives,
        Dictionary<string, string> seenAliases
    )
    {
        foreach (var directive in directives)
        {
            // global using 已在整个编译生效, 重复写入局部生成文件会导致 CS8915 编译错误
            if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                continue;

            var normalized = directive.WithoutTrivia().NormalizeWhitespace().ToFullString();
            if (directive.Alias is not null)
            {
                var aliasName = directive.Alias.Name.Identifier.ValueText;
                if (seenAliases.TryGetValue(aliasName, out var existing))
                {
                    if (string.Equals(existing, normalized, StringComparison.Ordinal))
                        continue;
                    // 优先保留表达式所在语法树的同名别名, 忽略其他分部文件中的冲突别名防止 CS0153
                    continue;
                }
                seenAliases.Add(aliasName, normalized);
            }

            if (seenDirectives.Add(normalized))
                target.Add(normalized);
        }
    }

    private void EmitBasePropertyOverrides()
    {
        if (BasePropertyChangingMemberByName.Count > 0)
        {
            var existingOverride = FindPropertyEventOverride(
                "OnPropertyChanging",
                "System.ComponentModel.PropertyChangingEventArgs"
            );
            if (existingOverride is not null)
            {
                ReportDiagnostic(
                    MVVMDescriptors.ManualPropertyChangeOverrideConflict,
                    existingOverride.GetSafeLocation(),
                    Name,
                    "OnPropertyChanging(PropertyChangingEventArgs)"
                );
            }
            else
            {
                var contents = BuildBasePropertySwitchBody(
                    "base.OnPropertyChanging(e);",
                    BasePropertyChangingMemberByName
                );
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
                                new MVVMParameterModel(
                                    MVVMGenerator.PropertyChangingEventArgs,
                                    "e"
                                ),
                            }
                        )
                    )
                );
            }
        }

        if (BasePropertyChangedMemberByName.Count > 0)
        {
            var existingOverride = FindPropertyEventOverride(
                "OnPropertyChanged",
                "System.ComponentModel.PropertyChangedEventArgs"
            );
            if (existingOverride is not null)
            {
                ReportDiagnostic(
                    MVVMDescriptors.ManualPropertyChangeOverrideConflict,
                    existingOverride.GetSafeLocation(),
                    Name,
                    "OnPropertyChanged(PropertyChangedEventArgs)"
                );
            }
            else
            {
                var contents = BuildBasePropertySwitchBody(
                    "base.OnPropertyChanged(e);",
                    BasePropertyChangedMemberByName
                );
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
    }

    private IMethodSymbol? FindPropertyEventOverride(string methodName, string eventArgsFullName)
    {
        foreach (var method in Methods)
        {
            if (
                method.Name == methodName
                && method.IsOverride
                && method.Parameters.Length == 1
                && method.Parameters[0].Type.GetFullName() == eventArgsFullName
            )
            {
                return method;
            }
        }
        return null;
    }

    private List<string> BuildBasePropertySwitchBody(
        string baseCall,
        Dictionary<string, List<string>> actionsByBaseProperty
    )
    {
        var contents = new List<string> { baseCall, "switch (e.PropertyName)", "{" };
        var allRawActions = new List<(string Action, int OrderIndex)>();
        var seenRawActions = new HashSet<string>(StringComparer.Ordinal);
        foreach (
            var pair in actionsByBaseProperty.OrderBy(static p => p.Key, StringComparer.Ordinal)
        )
        {
            contents.Add($"    case \"{pair.Key}\":");
            contents.Add("    {");
            foreach (var action in pair.Value)
            {
                var invocation = FormatHelperInvocation(action);
                contents.Add($"        {invocation}");
                if (seenRawActions.Add(action))
                    allRawActions.Add((action, allRawActions.Count));
            }
            contents.Add("        break;");
            contents.Add("    }");
        }

        // 遵循 WPF/MVVM 约定: PropertyName 为 null 或空字符串表示对象所有属性已变更, 计算属性按全局拓扑序执行
        var sortedBroadcastActions = allRawActions
            .OrderBy(item =>
                _computedMethodRankByAction.TryGetValue(item.Action, out var rank)
                    ? rank
                    : int.MaxValue
            )
            .ThenBy(item => item.OrderIndex)
            .Select(item => FormatHelperInvocation(item.Action));

        contents.Add("    case null:");
        contents.Add("    case \"\":");
        contents.Add("    {");
        foreach (var invocation in sortedBroadcastActions)
            contents.Add($"        {invocation}");
        contents.Add("        break;");
        contents.Add("    }");
        contents.Add("}");
        return contents;
    }

    private string FormatHelperInvocation(string action)
    {
        // 命令通知字段为懒加载, 通过原子读取后备字段避免在命令从未访问时提前实例化 Helper
        if (
            action.StartsWith(
                "global::System.Threading.Volatile.Read(ref _",
                StringComparison.Ordinal
            )
        )
        {
            var innerField = action.Substring("global::System.Threading.Volatile.Read(ref ".Length);
            var closeIndex = innerField.IndexOf(')');
            if (closeIndex > 0)
            {
                var fieldName = innerField.Substring(0, closeIndex);
                var tail = innerField.Substring(closeIndex + 1);
                return $"if (global::System.Threading.Volatile.Read(ref {HelperFieldName}) is {{ }} __helper_{fieldName}) global::System.Threading.Volatile.Read(ref __helper_{fieldName}.{fieldName}){tail}";
            }
        }
        return $"{HelperPropertyName}.{action}";
    }
}
