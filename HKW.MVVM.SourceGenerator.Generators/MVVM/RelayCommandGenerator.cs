using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HKW.MVVM.SourceGenerator;

internal sealed class RelayCommandGenerator
{
    private const string CancellationTokenFullName = "System.Threading.CancellationToken";

    public static void Generate(ClassInfo classInfo)
    {
        var g = new RelayCommandGenerator(classInfo);
        g.Execute();
    }

    private readonly ClassInfo _classInfo;

    private bool SupportsStaticLambda =>
        _classInfo.Compilation is CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp9 };

    private bool CanUseStaticLambdaForMethod(IMethodSymbol methodSymbol)
    {
        if (SupportsStaticLambda is false || methodSymbol.IsStatic is false)
            return false;

        if (_classInfo.AllMethodsByName.TryGetValue(methodSymbol.Name, out var overloads) is false)
            return true;

        return overloads.All(static m => m.IsStatic);
    }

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

        // 解析参数签名: 同步方法最多 1 个参数; 异步方法支持 (), (CancellationToken), (T), (T, CancellationToken)
        if (
            TryResolveParameters(
                methodSymbol,
                isNonGenericTask,
                out var argumentType,
                out var hasCancellationToken
            )
            is false
        )
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.RelayCommandParametersGreaterThan1,
                methodSymbol.GetSafeLocation(),
                methodSymbol.Name
            );
            return;
        }

        // 获取特性的参数
        var attributeInfo = attributeData.GetInfo(StringComparer.OrdinalIgnoreCase)!;

        // 校验仅适用于异步命令的特性参数
        var allowConcurrent = attributeInfo.GetParam<bool>("AllowConcurrentExecutions");
        var flowExceptions = attributeInfo.GetParam<bool>("FlowExceptionsToTaskScheduler");
        var includeCancelCommand = attributeInfo.GetParam<bool>("IncludeCancelCommand");
        if (isNonGenericTask is false)
        {
            var attrLocation = attributeData.GetSafeLocation(methodSymbol.GetSafeLocation());
            if (allowConcurrent)
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.RelayCommandAsyncOptionOnSyncMethod,
                    attrLocation,
                    "AllowConcurrentExecutions",
                    methodSymbol.Name
                );
                return;
            }
            if (flowExceptions)
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.RelayCommandAsyncOptionOnSyncMethod,
                    attrLocation,
                    "FlowExceptionsToTaskScheduler",
                    methodSymbol.Name
                );
                return;
            }
            if (includeCancelCommand)
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.RelayCommandAsyncOptionOnSyncMethod,
                    attrLocation,
                    "IncludeCancelCommand",
                    methodSymbol.Name
                );
                return;
            }
        }

        // 若 IncludeCancelCommand = true 但方法没有 CancellationToken 参数, 则取消命令无效, 报告诊断
        if (includeCancelCommand && hasCancellationToken is false)
        {
            var attrLocation = attributeData.GetSafeLocation(methodSymbol.GetSafeLocation());
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.RelayCommandCancelWithoutToken,
                attrLocation,
                methodSymbol.Name
            );
            return;
        }

        GeneratorCommand(
            new(
                methodSymbol,
                isReturnTypeVoid ? null : methodSymbol.ReturnType,
                argumentType,
                isNonGenericTask,
                hasCancellationToken,
                attributeInfo
            ),
            allowConcurrent,
            flowExceptions,
            includeCancelCommand
        );
    }

    private static bool TryResolveParameters(
        IMethodSymbol methodSymbol,
        bool isTask,
        out ITypeSymbol? argumentType,
        out bool hasCancellationToken
    )
    {
        argumentType = null;
        hasCancellationToken = false;
        var parameters = methodSymbol.Parameters;
        if (parameters.Any(static p => p.RefKind is not RefKind.None))
            return false;

        if (parameters.Length == 0)
            return true;

        if (isTask is false)
        {
            if (parameters.Length > 1)
                return false;
            argumentType = parameters[0].Type;
            return true;
        }

        if (parameters.Length == 1)
        {
            if (IsCancellationToken(parameters[0].Type))
                hasCancellationToken = true;
            else
                argumentType = parameters[0].Type;
            return true;
        }

        if (parameters.Length == 2 && IsCancellationToken(parameters[1].Type))
        {
            argumentType = parameters[0].Type;
            hasCancellationToken = true;
            return true;
        }

        return false;
    }

    private static bool IsCancellationToken(ITypeSymbol type) =>
        type.GetFullName() == CancellationTokenFullName;

    private void GeneratorCommand(
        RelayCommandInfo commandInfo,
        bool allowConcurrentExecutions,
        bool flowExceptionsToTaskScheduler,
        bool includeCancelCommand
    )
    {
        var baseCommandName = GetCommandBaseName(commandInfo.MethodName);
        var fieldName = $"_{baseCommandName.FirstLetterToLower()}Command";
        var propertyName = $"{baseCommandName}Command";
        var cancelFieldName = $"_{baseCommandName.FirstLetterToLower()}CancelCommand";
        var cancelPropertyName = $"{baseCommandName}CancelCommand";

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

        var shouldEmitCancelCommand = includeCancelCommand && commandInfo.HasCancellationToken;
        if (
            shouldEmitCancelCommand
            && (
                _classInfo.PropertyByName.ContainsKey(cancelPropertyName)
                || _classInfo.GeneratedCommandPropertyNames.Contains(cancelPropertyName)
            )
        )
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.RelayCommandDuplicateName,
                commandInfo.MethodSymbol.GetSafeLocation(),
                commandInfo.MethodName,
                cancelPropertyName
            );
            return;
        }

        // 先校验 CanExecute (支持可观察属性或返回 bool 的方法), 避免诊断失败时提前占用命令名称
        string? canExecuteExpression = null;
        string? subscribedCanExecuteProperty = null;
        var isCanExecuteSafeForStaticLambda = true;
        if (commandInfo.AttributeInfo.TryGetParam<string>("CanExecute", out var canExecuteMember))
        {
            if (
                TryResolveCanExecute(
                    commandInfo,
                    canExecuteMember,
                    out canExecuteExpression,
                    out subscribedCanExecuteProperty,
                    out isCanExecuteSafeForStaticLambda
                )
                is false
            )
            {
                return;
            }
        }

        _classInfo.GeneratedCommandPropertyNames.Add(propertyName);
        _classInfo.CommandFieldByPropertyName[propertyName] = fieldName;
        if (shouldEmitCancelCommand)
            _classInfo.GeneratedCommandPropertyNames.Add(cancelPropertyName);

        var isCommandSafeForStaticLambda = CanUseStaticLambdaForMethod(commandInfo.MethodSymbol);
        var (commandType, commandCTOR) = GeneratorCommandType(
            commandInfo,
            canExecuteExpression,
            allowConcurrentExecutions,
            flowExceptionsToTaskScheduler,
            isCommandSafeForStaticLambda
        );

        var factoryPrefix =
            isCommandSafeForStaticLambda && isCanExecuteSafeForStaticLambda
                ? "static () => "
                : "() => ";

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
                $"=> global::System.Threading.LazyInitializer.EnsureInitialized(ref {_classInfo.HelperPropertyName}.{fieldName}!, {factoryPrefix}{commandCTOR}",
                accessibility: Accessibility.Public,
                comment: BuildInheritDocComment(commandInfo.MethodSymbol)
            )
        );

        if (shouldEmitCancelCommand)
        {
            const string cancelCommandType = "global::System.Windows.Input.ICommand";
            _classInfo.HelperMembers.Add(
                MVVMGeneratedMemberModel.CreateField(
                    cancelCommandType,
                    cancelFieldName,
                    defaultValue: "default!",
                    accessibility: Accessibility.Public
                )
            );
            _classInfo.Members.Add(
                MVVMGeneratedMemberModel.CreateProperty(
                    cancelCommandType,
                    cancelPropertyName,
                    $"=> global::System.Threading.LazyInitializer.EnsureInitialized(ref {_classInfo.HelperPropertyName}.{cancelFieldName}!, () => global::CommunityToolkit.Mvvm.Input.IAsyncRelayCommandExtensions.CreateCancelCommand({propertyName}));",
                    accessibility: Accessibility.Public
                )
            );
        }

        if (subscribedCanExecuteProperty is not null)
        {
            // 命令字段为懒加载, 通过原子读取避免在命令从未访问时触发 NullReferenceException 或并发可见性问题
            _classInfo.AddPropertyChangedAction(
                subscribedCanExecuteProperty,
                $"global::System.Threading.Volatile.Read(ref {fieldName})?.NotifyCanExecuteChanged();"
            );
        }
    }

    private bool TryResolveCanExecute(
        RelayCommandInfo commandInfo,
        string canExecuteMember,
        out string? canExecuteExpression,
        out string? subscribedCanExecuteProperty,
        out bool isCanExecuteSafeForStaticLambda
    )
    {
        canExecuteExpression = null;
        subscribedCanExecuteProperty = null;
        isCanExecuteSafeForStaticLambda = false;
        var attributeLocation = commandInfo.AttributeInfo.Data.GetSafeLocation(
            commandInfo.MethodSymbol.GetSafeLocation()
        );

        if (_classInfo.AllPropertyByName.TryGetValue(canExecuteMember, out var property))
        {
            if (IsObservableProperty(_classInfo, property) is false)
            {
                _classInfo.ReportDiagnostic(
                    MVVMDescriptors.RelayCommandCanExecutePropertyNotObservable,
                    attributeLocation,
                    property.Name
                );
                return false;
            }

            subscribedCanExecuteProperty = property.Name;
            canExecuteExpression = commandInfo.ArgumentType is null
                ? $"() => {property.Name}"
                : $"_ => {property.Name}";
            return true;
        }

        if (_classInfo.AllMethodsByName.TryGetValue(canExecuteMember, out var candidateMethods))
        {
            IMethodSymbol? matchedExactOneArg = null;
            IMethodSymbol? matchedImplicitOneArg = null;
            IMethodSymbol? matchedZeroArg = null;

            foreach (var candidate in candidateMethods)
            {
                if (
                    candidate.IsGenericMethod
                    || candidate.ReturnType.IsSpecialType(SpecialType.System_Boolean) is false
                    || candidate.Parameters.Any(static p => p.RefKind is not RefKind.None)
                )
                {
                    continue;
                }

                if (candidate.Parameters.Length == 0)
                {
                    matchedZeroArg ??= candidate;
                }
                else if (commandInfo.ArgumentType is not null && candidate.Parameters.Length == 1)
                {
                    var candidateParamType = candidate.Parameters[0].Type;
                    if (
                        SymbolEqualityComparer.Default.Equals(
                            commandInfo.ArgumentType,
                            candidateParamType
                        )
                    )
                    {
                        matchedExactOneArg ??= candidate;
                    }
                    else if (
                        _classInfo
                            .Compilation.ClassifyCommonConversion(
                                commandInfo.ArgumentType,
                                candidateParamType
                            )
                            .IsImplicit
                    )
                    {
                        matchedImplicitOneArg ??= candidate;
                    }
                }
            }

            var matchedOneArg = matchedExactOneArg ?? matchedImplicitOneArg;
            var allCandidatesStatic = candidateMethods.All(static m => m.IsStatic);

            if (matchedOneArg is not null)
            {
                isCanExecuteSafeForStaticLambda =
                    SupportsStaticLambda && matchedOneArg.IsStatic && allCandidatesStatic;
                var staticPrefix = isCanExecuteSafeForStaticLambda ? "static " : string.Empty;
                var argParamType = matchedOneArg.Parameters[0].Type;
                var invokeArg =
                    argParamType.IsReferenceType
                    && argParamType.NullableAnnotation != NullableAnnotation.Annotated
                        ? "x!"
                        : "x";
                canExecuteExpression = $"{staticPrefix}x => {matchedOneArg.Name}({invokeArg})";
                return true;
            }

            if (matchedZeroArg is not null)
            {
                isCanExecuteSafeForStaticLambda =
                    SupportsStaticLambda && matchedZeroArg.IsStatic && allCandidatesStatic;
                if (commandInfo.ArgumentType is null)
                {
                    canExecuteExpression = matchedZeroArg.Name;
                }
                else
                {
                    var staticPrefix = isCanExecuteSafeForStaticLambda ? "static " : string.Empty;
                    canExecuteExpression = $"{staticPrefix}_ => {matchedZeroArg.Name}()";
                }
                return true;
            }

            _classInfo.ReportDiagnostic(
                MVVMDescriptors.RelayCommandInvalidCanExecuteMethod,
                attributeLocation,
                canExecuteMember,
                commandInfo.MethodName
            );
            return false;
        }

        _classInfo.ReportDiagnostic(
            MVVMDescriptors.RelayCommandCanExecutePropertyNotExist,
            attributeLocation,
            canExecuteMember
        );
        return false;
    }

    internal static bool IsObservableProperty(ClassInfo classInfo, IPropertySymbol property)
    {
        if (property.IsStatic)
            return false;

        return classInfo.NotifiedPropertyNames.Contains(property.Name)
            || property
                .GetAttributes()
                .Any(static x =>
                    x.AttributeClass is not null
                    && (
                        x.AttributeClass.IsName(MVVMGenerator.ObservablePropertyAttribute)
                        || x.AttributeClass.IsName(MVVMGenerator.NotifyPropertyChangeFromAttribute)
                        || x.AttributeClass.IsName(MVVMGenerator.NotifyPropertyChangedForAttribute)
                        || x.AttributeClass.IsName(MVVMGenerator.ObservableAsPropertyAttribute)
                    )
                );
    }

    private static string BuildInheritDocComment(IMethodSymbol methodSymbol)
    {
        var paramTypes = string.Join(
            ", ",
            methodSymbol.Parameters.Select(static p => p.Type.GetFullName().ReplaceBraces())
        );
        return $"/// <inheritdoc cref=\"{methodSymbol.Name}({paramTypes})\"/>";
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
        string? canExecuteExpression,
        bool allowConcurrentExecutions,
        bool flowExceptionsToTaskScheduler,
        bool isCommandSafeForStaticLambda
    )
    {
        var inputType = commandInfo.ArgumentType?.GetGlobalFullName(includeNullability: true)
            ?? string.Empty;
        string commandTypeName;
        if (commandInfo.IsTask)
        {
            commandTypeName = commandInfo.ArgumentType is null
                ? "global::CommunityToolkit.Mvvm.Input.AsyncRelayCommand"
                : $"global::CommunityToolkit.Mvvm.Input.AsyncRelayCommand<{inputType}>";
        }
        else
        {
            commandTypeName = commandInfo.ArgumentType is null
                ? "global::CommunityToolkit.Mvvm.Input.RelayCommand"
                : $"global::CommunityToolkit.Mvvm.Input.RelayCommand<{inputType}>";
        }

        var sb = new StringBuilder();
        sb.Append("new(");
        if (commandInfo.ArgumentType is null)
        {
            sb.Append(commandInfo.MethodName);
        }
        else
        {
            var innerStaticPrefix = isCommandSafeForStaticLambda ? "static " : string.Empty;
            var invokeArg =
                commandInfo.ArgumentType.IsReferenceType
                && commandInfo.ArgumentType.NullableAnnotation != NullableAnnotation.Annotated
                    ? "x!"
                    : "x";
            if (commandInfo.HasCancellationToken)
                sb.Append(
                    $"{innerStaticPrefix}(x, ct) => {commandInfo.MethodName}({invokeArg}, ct)"
                );
            else
                sb.Append($"{innerStaticPrefix}x => {commandInfo.MethodName}({invokeArg})");
        }

        if (canExecuteExpression is not null)
            sb.Append($", {canExecuteExpression}");

        if (commandInfo.IsTask)
        {
            var optionFlags = new List<string>(2);
            if (allowConcurrentExecutions)
            {
                optionFlags.Add(
                    "global::CommunityToolkit.Mvvm.Input.AsyncRelayCommandOptions.AllowConcurrentExecutions"
                );
            }
            if (flowExceptionsToTaskScheduler)
            {
                optionFlags.Add(
                    "global::CommunityToolkit.Mvvm.Input.AsyncRelayCommandOptions.FlowExceptionsToTaskScheduler"
                );
            }
            if (optionFlags.Count > 0)
                sb.Append($", {string.Join(" | ", optionFlags)}");
        }

        sb.Append("));");
        return (commandTypeName, sb.ToString());
    }
}
