using System.Text;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal sealed class NotifyPropertyChangeFromGenerator
{
    public NotifyPropertyChangeFromGenerator(ClassInfo classInfo)
    {
        _classInfo = classInfo;
    }

    private readonly ClassInfo _classInfo;

    /// <summary>
    /// 阶段 A: 收集所有 NotifyPropertyChangeFrom / NotifyPropertyChangedFor 依赖关系, 检测环路并登记回调边
    /// </summary>
    public Dictionary<IPropertySymbol, NotifyPropertyChangeFromInfo> Analyze()
    {
        var infoByProperty = new Dictionary<IPropertySymbol, NotifyPropertyChangeFromInfo>(
            SymbolEqualityComparer.Default
        );
        foreach (var property in _classInfo.PropertyByName.Values)
        {
            var info = AnalyzeProperty(property);
            if (info is not null)
                infoByProperty.Add(property, info);
        }
        AnalyzeForPropertyNames(infoByProperty);
        DetectCircularNotifications(infoByProperty);
        RegisterNotificationEdges(infoByProperty);
        return infoByProperty;
    }

    /// <summary>
    /// 阶段 B: 在所有依赖和 RelayCommand CanExecute 回调均已登记完成后, 生成通知方法与缓存成员
    /// </summary>
    public void Emit(Dictionary<IPropertySymbol, NotifyPropertyChangeFromInfo> infoByProperty)
    {
        foreach (var info in infoByProperty.Values.Where(x => x.PropertyNames.Count > 0))
        {
            GenerateFromInfo(info);
        }
    }

    private void AnalyzeForPropertyNames(
        Dictionary<IPropertySymbol, NotifyPropertyChangeFromInfo> infoByProperty
    )
    {
        var pairs = infoByProperty.ToArray();
        foreach (var pair in pairs.Where(x => x.Value.ForPropertyNames?.Count > 0))
        {
            foreach (var propertyName in pair.Value.ForPropertyNames)
            {
                var property = _classInfo.PropertyByName[propertyName];

                if (infoByProperty.TryGetValue(property, out var newInfo) is false)
                    newInfo = infoByProperty[property] = new(property, "", []);
                newInfo.PropertyNames.Add(pair.Key.Name);
            }
            pair.Value.ForPropertyNames.Clear();
            pair.Value.ForPropertyNames = null!;
        }
    }

    private void DetectCircularNotifications(
        Dictionary<IPropertySymbol, NotifyPropertyChangeFromInfo> infoByProperty
    )
    {
        // 构建 source -> targets 邻接表
        var dependentsBySource = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var info in infoByProperty.Values)
        {
            foreach (var source in info.PropertyNames)
            {
                if (dependentsBySource.TryGetValue(source, out var targets) is false)
                    targets = dependentsBySource[source] = [];
                if (targets.Contains(info.Property.Name) is false)
                    targets.Add(info.Property.Name);
            }
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var inStack = new HashSet<string>(StringComparer.Ordinal);
        var path = new List<string>();
        var cycleEdges = new HashSet<(string Source, string Target)>();
        var reportedCycles = new HashSet<string>(StringComparer.Ordinal);

        void Dfs(string current)
        {
            visited.Add(current);
            inStack.Add(current);
            path.Add(current);

            if (dependentsBySource.TryGetValue(current, out var targets))
            {
                foreach (var target in targets)
                {
                    if (inStack.Contains(target))
                    {
                        var startIndex = path.IndexOf(target);
                        var cycleNodes = path.Skip(startIndex).ToArray();
                        var chain = string.Join(" -> ", cycleNodes.Concat(new[] { target }));
                        var cycleKey = string.Join(
                            "|",
                            cycleNodes.OrderBy(static n => n, StringComparer.Ordinal)
                        );
                        cycleEdges.Add((current, target));
                        if (reportedCycles.Add(cycleKey))
                        {
                            var location = _classInfo.PropertyByName.TryGetValue(
                                target,
                                out var prop
                            )
                                ? prop.Locations.FirstOrDefault()
                                : _classInfo.DeclarationSyntax.Identifier.GetLocation();
                            _classInfo.ReportDiagnostic(
                                MVVMDescriptors.NotifyPropertyChangeFromCircularDependency,
                                location,
                                chain
                            );
                        }
                    }
                    else if (visited.Contains(target) is false)
                    {
                        Dfs(target);
                    }
                }
            }

            path.RemoveAt(path.Count - 1);
            inStack.Remove(current);
        }

        foreach (var source in dependentsBySource.Keys)
        {
            if (visited.Contains(source) is false)
                Dfs(source);
        }

        // 移除造成回环的边, 防止生成无限递归调用代码
        foreach (var (source, target) in cycleEdges)
        {
            if (
                _classInfo.PropertyByName.TryGetValue(target, out var targetProp)
                && infoByProperty.TryGetValue(targetProp, out var targetInfo)
            )
            {
                targetInfo.PropertyNames.Remove(source);
            }
        }
    }

    private void RegisterNotificationEdges(
        Dictionary<IPropertySymbol, NotifyPropertyChangeFromInfo> infoByProperty
    )
    {
        foreach (var info in infoByProperty.Values)
        {
            if (info.PropertyNames.Count == 0)
                continue;

            _classInfo.NotifiedPropertyNames.Add(info.Property.Name);
            foreach (var param in info.PropertyNames)
            {
                _classInfo.AddPropertyChangingAction(param, info.ChangingMethodName + "();");
                _classInfo.AddPropertyChangedAction(param, info.ChangedMethodName + "();");
            }
        }
    }

    private NotifyPropertyChangeFromInfo? AnalyzeProperty(IPropertySymbol property)
    {
        var info = AnalyzeNotifyPropertyChangeFrom(property);
        info = AnalyzeNotifyPropertyChangeFor(property, info);
        return info;
    }

    private NotifyPropertyChangeFromInfo? AnalyzeNotifyPropertyChangeFrom(IPropertySymbol property)
    {
        // 获取特性数据
        if (
            property.TryGetFirstAttribute(
                MVVMGenerator.NotifyPropertyChangeFromAttribute,
                out var attributeData
            )
            is false
        )
            return null;
        var attributeLocation = attributeData.ApplicationSyntaxReference?.SyntaxTree.GetLocation(
            attributeData.ApplicationSyntaxReference.Span
        );
        // 如果有 Set 方法则诊断
        if (property.SetMethod is not null)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.AttributePropertyHasSetMethod,
                attributeLocation,
                nameof(MVVMGenerator.NotifyPropertyChangeFromAttribute)
            );
            return null;
        }
        // 获取特性的参数
        var attributeInfo = attributeData.GetInfo()!;
        var propertyNames = attributeInfo.GetParams<string>("propertyNames");
        {
            if (attributeInfo.TryGetParam<string>("propertyName", out var propertyName))
                propertyNames = [propertyName, .. propertyNames ?? Array.Empty<string>()];
            if (propertyNames is null || propertyNames.Length == 0)
                return null;
        }

        var validPropertyNames = new HashSet<string>();
        foreach (var name in propertyNames)
        {
            if (_classInfo.AllPropertyByName.ContainsKey(name) is false)
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.NotifyPropertyChangeFromPropertyNotExist,
                    attributeLocation,
                    name
                );
                continue;
            }
            if (validPropertyNames.Add(name) is false)
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.NotifyPropertyChangeFromDuplicateProperty,
                    attributeLocation,
                    name
                );
            }
        }

        if (property.TryGetGetMethodContent(out var getMethod) is false)
            return null;
        var info = new NotifyPropertyChangeFromInfo(property, getMethod, validPropertyNames);
        if (
            attributeInfo.TryGetParam<NotifyPropertyChangeFromCacheMode>(
                "CacheMode",
                out var cacheMode
            )
        )
        {
            info.CacheMode = cacheMode;
        }

        return info;
    }

    private NotifyPropertyChangeFromInfo? AnalyzeNotifyPropertyChangeFor(
        IPropertySymbol property,
        NotifyPropertyChangeFromInfo? info
    )
    {
        // 支持同一属性上声明多个 [NotifyPropertyChangedFor] 特性
        var attributes = property
            .GetAttributes()
            .Where(static x =>
                x.AttributeClass is not null
                && x.AttributeClass.IsName(MVVMGenerator.NotifyPropertyChangedForAttribute)
            )
            .ToArray();
        if (attributes.Length == 0)
            return info;

        var validPropertyNames = new HashSet<string>();
        foreach (var attributeData in attributes)
        {
            var attributeLocation =
                attributeData.ApplicationSyntaxReference?.SyntaxTree.GetLocation(
                    attributeData.ApplicationSyntaxReference.Span
                );

            var attributeInfo = attributeData.GetInfo()!;
            var propertyNames = attributeInfo.GetParams<string>("propertyNames");
            if (attributeInfo.TryGetParam<string>("propertyName", out var propertyName))
                propertyNames = [propertyName, .. propertyNames ?? Array.Empty<string>()];
            if (propertyNames is null || propertyNames.Length == 0)
                continue;

            foreach (var name in propertyNames)
            {
                if (_classInfo.PropertyByName.TryGetValue(name, out var targetProperty) is false)
                {
                    _classInfo.ReportDiagnostic(
                        MVVMDescriptors.NotifyPropertyChangeFromPropertyNotExist,
                        attributeLocation,
                        name
                    );
                    continue;
                }
                // 如果目标属性有 Set 方法则诊断
                if (targetProperty.SetMethod is not null)
                {
                    _classInfo.ReportDiagnostic(
                        MVVMDescriptors.NotifyPropertyChangeForTargetHasSetMethod,
                        attributeLocation,
                        name
                    );
                    continue;
                }
                if (validPropertyNames.Add(name) is false)
                {
                    _classInfo.ReportDiagnostic(
                        MVVMDescriptors.NotifyPropertyChangeFromDuplicateProperty,
                        attributeLocation,
                        name
                    );
                }
            }
        }

        if (validPropertyNames.Count == 0)
            return info;

        if (info is null)
            info = new NotifyPropertyChangeFromInfo(property, "", []);
        info.ForPropertyNames = validPropertyNames;
        return info;
    }

    private void GenerateFromInfo(NotifyPropertyChangeFromInfo info)
    {
        var changingContents = GenerateChangingMethodContexts(info);
        var changedContents = GenerateChangedMethodContexts(info);
        if (info.CacheMode != NotifyPropertyChangeFromCacheMode.Disable)
        {
            // 缓存字段
            var fieldName = $"_{info.Property.Name.FirstLetterToLower()}Cache";
            var propertyTypeName = info.Property.Type.GetGlobalFullName(includeNullability: true);
            var getMethodName = $"Get{info.Property.Name}";
            var ass = $"{fieldName} = {ClassInfo.SourceName}.{getMethodName}();";
            // 如果启用则初始化
            if (info.CacheMode is NotifyPropertyChangeFromCacheMode.Enable)
                _classInfo.InitializeMembers.Add(ass);
            _classInfo.HelperMembers.Add(
                MVVMGeneratedMemberModel.CreateField(
                    propertyTypeName,
                    fieldName,
                    defaultValue: "default!",
                    accessibility: Accessibility.Public
                )
            );
            _classInfo.Members.Add(
                MVVMGeneratedMemberModel.CreateMethod(
                    propertyTypeName,
                    getMethodName,
                    string.IsNullOrWhiteSpace(info.GetMethod)
                        ? EquatableArray<string>.Empty
                        : new EquatableArray<string>(new[] { info.GetMethod })
                )
            );
            changedContents.Insert(0, ass);
        }
        // 基类属性变更通知会从外层类调用 Helper.NotifyXxxChanging/Changed, 因此使用 internal 可访问性
        var helperMethodAccessibility = info.PropertyNames.Any(name =>
            _classInfo.PropertyByName.ContainsKey(name) is false
        )
            ? Accessibility.Internal
            : Accessibility.NotApplicable;
        _classInfo.HelperMembers.Add(
            MVVMGeneratedMemberModel.CreateMethod(
                GeneratorHelper.VoidName,
                info.ChangingMethodName,
                new EquatableArray<string>(changingContents),
                accessibility: helperMethodAccessibility
            )
        );
        _classInfo.HelperMembers.Add(
            MVVMGeneratedMemberModel.CreateMethod(
                GeneratorHelper.VoidName,
                info.ChangedMethodName,
                new EquatableArray<string>(changedContents),
                accessibility: helperMethodAccessibility
            )
        );
    }

    public List<string> GenerateChangingMethodContexts(NotifyPropertyChangeFromInfo info)
    {
        var contents = new List<string>();
        contents.Add(
            $"{ClassInfo.SourceName}.OnPropertyChanging({_classInfo.GetChangingArgs(info.Property.Name)});"
        );
        if (
            _classInfo.PropertyChangingMemberByName.TryGetValue(
                info.Property.Name,
                out var changingActions
            )
        )
        {
            contents.Add("");
            foreach (var action in changingActions)
                contents.Add(action);
        }
        return contents;
    }

    public List<string> GenerateChangedMethodContexts(NotifyPropertyChangeFromInfo info)
    {
        var contents = new List<string>();
        contents.Add(
            $"{ClassInfo.SourceName}.OnPropertyChanged({_classInfo.GetChangedArgs(info.Property.Name)});"
        );

        if (
            _classInfo.PropertyChangedMemberByName.TryGetValue(
                info.Property.Name,
                out var changedActions
            )
        )
        {
            contents.Add("");
            foreach (var action in changedActions)
                contents.Add(action);
        }
        return contents;
    }
}
