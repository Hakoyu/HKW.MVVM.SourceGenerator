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
                methodSymbol.Locations.FirstOrDefault()
            );
            return;
        }
        // 获取特性的参数
        var attributeInfo = attributeData.GetInfo()!;

        // 是否为异步方法
        bool isTask = methodSymbol.ReturnType.InheritedFrom(GeneratorHelper.TaskTypeFullName);
        // 是否为空返回值
        var isReturnTypeVoid = methodSymbol.ReturnType.IsSpecialType(SpecialType.System_Void);

        GeneratorCommand(
            new(
                methodSymbol.Name,
                isReturnTypeVoid ? null : methodSymbol.ReturnType,
                methodSymbol.Parameters.SingleOrDefault()?.Type,
                isTask,
                attributeInfo
            )
        );
    }

    private void GeneratorCommand(RelayCommandInfo commandInfo)
    {
        var fieldName = $"_{commandInfo.MethodName.FirstLetterToLower()}Command";
        var propertyName = $"{commandInfo.MethodName}Command";

        // 先校验 CanExecute, 避免诊断失败时仍生成引用不存在属性的无效代码
        string? validatedCanExecuteProperty = null;
        if (commandInfo.AttributeInfo.TryGetParam<string>("CanExecute", out var canExecuteProperty))
        {
            var attributeLocation =
                commandInfo.AttributeInfo.Data.ApplicationSyntaxReference?.SyntaxTree.GetLocation(
                    commandInfo.AttributeInfo.Data.ApplicationSyntaxReference.Span
                );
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
                $"=> {_classInfo.HelperPropertyName}.{fieldName} ?? ({_classInfo.HelperPropertyName}.{fieldName} = {commandCTOR}",
                accessibility: Accessibility.Public,
                comment: $"/// <inheritdoc cref=\"{commandInfo.MethodName}({(commandInfo.ArgumentType is null ? string.Empty : commandInfo.ArgumentType?.GetFullName().ReplaceBraces())})\"/>"
            )
        );

        if (validatedCanExecuteProperty is not null)
        {
            // 命令字段为懒加载, 首次访问前可能为 null, 必须使用空条件调用防止 NullReferenceException
            _classInfo.AddPropertyChangedAction(
                validatedCanExecuteProperty,
                $"{fieldName}?.NotifyCanExecuteChanged();"
            );
        }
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
