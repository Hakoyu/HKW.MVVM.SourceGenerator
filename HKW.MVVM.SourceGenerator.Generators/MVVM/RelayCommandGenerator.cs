// Source from https://github.com/SparkyTD/RelayCommand.SourceGenerator

using System.Text;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal sealed class RelayCommandGenerator
{
    public static void Generate(ClassInfo classInfo)
    {
        var g = new RelayCommandGenerator(classInfo);
        g.Execute();
    }

    private readonly ClassInfo _classInfo;

    public RelayCommandGenerator(ClassInfo classInfo)
    {
        _classInfo = classInfo;
    }

    private void Execute()
    {
        for (var i = 0; i < _classInfo.Methods.Count; i++)
        {
            var methodSymbol = _classInfo.Methods[i];
            AnalyzeMethod(methodSymbol);
        }
    }

    private void AnalyzeMethod(IMethodSymbol methodSymbol)
    {
        // 获取特性数据
        if (
            methodSymbol.TryGetFirstAttribute(
                MVVMGenerator.RelayCommandAttribute,
                out var attributeData
            )
            is false
        )
            return;
        // 参数太多, 提示异常
        if (methodSymbol.Parameters.Length > 1)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.RelayCommandParametersGreaterThan1,
                methodSymbol.GetSafeLocation()
            );
            return;
        }
        // 获取特性的参数
        var attributeInfo = attributeData.GetInfo()!;

        // 校验返回类型: 仅支持 void 或非泛型 System.Threading.Tasks.Task
        var isReturnTypeVoid = methodSymbol.ReturnType.IsSpecialType(SpecialType.System_Void);
        var isNonGenericTask =
            methodSymbol.ReturnType is INamedTypeSymbol { IsGenericType: false } namedReturnType
            && namedReturnType.IsName(GeneratorHelper.TaskTypeFullName);
        if (isReturnTypeVoid is false && isNonGenericTask is false)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.RelayCommandInvalidReturnType,
                methodSymbol.GetSafeLocation(),
                methodSymbol.Name,
                methodSymbol.ReturnType.ToDisplayString()
            );
            return;
        }

        GeneratorCommand(
            new(
                methodSymbol,
                isReturnTypeVoid ? null : methodSymbol.ReturnType,
                methodSymbol.Parameters.SingleOrDefault()?.Type,
                isNonGenericTask,
                attributeInfo
            )
        );
    }

    private void GeneratorCommand(RelayCommandInfo commandInfo)
    {
        var baseCommandName = GetCommandBaseName(commandInfo.MethodName);
        var fieldName = $"_{baseCommandName.FirstLetterToLower()}Command";
        var propertyName = $"{baseCommandName}Command";

        if (
            _classInfo.PropertyByName.ContainsKey(propertyName)
            || _classInfo.GeneratedCommandPropertyNames.Contains(propertyName)
        )
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.RelayCommandDuplicateName,
                commandInfo.MethodSymbol.GetSafeLocation(),
                commandInfo.MethodName,
                propertyName
            );
            return;
        }

        // 先校验 CanExecute, 避免诊断失败时提前占用命令名称或生成引用不存在属性的无效代码
        string? validatedCanExecuteProperty = null;
        if (commandInfo.AttributeInfo.TryGetParam<string>("CanExecute", out var canExecuteProperty))
        {
            var attributeLocation = commandInfo.AttributeInfo.Data.GetSafeLocation();
            if (
                _classInfo.AllPropertyByName.TryGetValue(canExecuteProperty, out var property)
                is false
            )
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.RelayCommandCanExecutePropertyNotExist,
                    attributeLocation,
                    canExecuteProperty
                );
                return;
            }
            // 如果指定的 CanExecute 属性不是可观察属性 (自身特性或作为 [NotifyPropertyChangedFor] 目标), 则诊断
            var isObservable =
                _classInfo.NotifiedPropertyNames.Contains(property.Name)
                || property
                    .GetAttributes()
                    .Any(static x =>
                        x.AttributeClass is not null
                        && (
                            x.AttributeClass.IsName(MVVMGenerator.ObservablePropertyAttribute)
                            || x.AttributeClass.IsName(
                                MVVMGenerator.NotifyPropertyChangeFromAttribute
                            )
                            || x.AttributeClass.IsName(
                                MVVMGenerator.NotifyPropertyChangedForAttribute
                            )
                            || x.AttributeClass.IsName(MVVMGenerator.ObservableAsPropertyAttribute)
                        )
                    );
            if (isObservable is false)
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.RelayCommandCanExecutePropertyNotObservable,
                    attributeLocation,
                    property.Name
                );
                return;
            }
            validatedCanExecuteProperty = canExecuteProperty;
        }

        _classInfo.GeneratedCommandPropertyNames.Add(propertyName);

        var (commandType, commandCTOR) = GeneratorCommandType(
            commandInfo,
            validatedCanExecuteProperty
        );

        _classInfo.HelperMembers.Add(
            MVVMGeneratedMemberModel.CreateField(
                commandType,
                fieldName,
                defaultValue: "default!",
                accessibility: Accessibility.Public
            )
        );
        _classInfo.Members.Add(
            MVVMGeneratedMemberModel.CreateProperty(
                commandType,
                propertyName,
                $"=> global::System.Threading.LazyInitializer.EnsureInitialized(ref {_classInfo.HelperPropertyName}.{fieldName}!, () => {commandCTOR}",
                accessibility: Accessibility.Public,
                comment: $"/// <inheritdoc cref=\"{commandInfo.MethodName}({(commandInfo.ArgumentType is null ? string.Empty : commandInfo.ArgumentType?.GetFullName().ReplaceBraces())})\"/>"
            )
        );

        if (validatedCanExecuteProperty is not null)
        {
            // 命令字段为懒加载, 通过原子读取避免在命令从未访问时触发 NullReferenceException 或并发可见性问题
            _classInfo.AddPropertyChangedAction(
                validatedCanExecuteProperty,
                $"global::System.Threading.Volatile.Read(ref {fieldName})?.NotifyCanExecuteChanged();"
            );
        }
    }

    private static string GetCommandBaseName(string methodName)
    {
        const string asyncSuffix = "Async";
        if (
            methodName.Length > asyncSuffix.Length
            && methodName.EndsWith(asyncSuffix, StringComparison.Ordinal)
        )
        {
            return methodName.Substring(0, methodName.Length - asyncSuffix.Length);
        }
        return methodName;
    }

    private static (string commandType, string commandCTOR) GeneratorCommandType(
        RelayCommandInfo commandInfo,
        string? canExecuteProperty
    )
    {
        var commandTypeName = string.Empty;
        var inputType = commandInfo.ArgumentType?.GetGlobalFullName(includeNullability: true)
            ?? string.Empty;
        if (commandInfo.IsTask)
        {
            commandTypeName = commandInfo.ArgumentType is null
                ? $"global::CommunityToolkit.Mvvm.Input.AsyncRelayCommand"
                : $"global::CommunityToolkit.Mvvm.Input.AsyncRelayCommand<{inputType}>";
        }
        else
        {
            commandTypeName = commandInfo.ArgumentType is null
                ? $"global::CommunityToolkit.Mvvm.Input.RelayCommand"
                : $"global::CommunityToolkit.Mvvm.Input.RelayCommand<{inputType}>";
        }

        var sb = new StringBuilder();
        sb.Append($"new(");
        // 检测异步和参数
        if (commandInfo.ArgumentType is null)
        {
            sb.Append(commandInfo.MethodName);
        }
        else
        {
            var invokeArg =
                commandInfo.ArgumentType.IsReferenceType
                && commandInfo.ArgumentType.NullableAnnotation != NullableAnnotation.Annotated
                    ? "x!"
                    : "x";
            sb.Append($"x => {commandInfo.MethodName}({invokeArg})");
        }

        // 如果有 CanExecute 则按是否有命令参数生成对应委托签名 (无参为 Func<bool>, 带参为 Predicate<T?>)
        if (canExecuteProperty is not null)
        {
            if (commandInfo.ArgumentType is null)
                sb.Append($", () => {canExecuteProperty}");
            else
                sb.Append($", _ => {canExecuteProperty}");
        }
        sb.Append("));");
        return (commandTypeName, sb.ToString());
    }
}
