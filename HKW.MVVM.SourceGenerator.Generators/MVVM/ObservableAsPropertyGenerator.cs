using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HKW.MVVM.SourceGenerator;

internal sealed class ObservableAsPropertyGenerator
{
    public static void Generate(ClassInfo classInfo)
    {
        var analyzer = new ObservableAsPropertyGenerator(classInfo);
        analyzer.Execute();
    }

    private readonly ClassInfo _classInfo;

    public ObservableAsPropertyGenerator(ClassInfo classInfo)
    {
        _classInfo = classInfo;
    }

    private void Execute()
    {
        foreach (var property in _classInfo.PropertyByName.Values)
            AnalyzeProperty(property);
    }

    private void AnalyzeProperty(IPropertySymbol propertySymbol)
    {
        if (
            propertySymbol.GetFirstAttribute(MVVMGenerator.ObservableAsPropertyAttribute)
            is not AttributeData att
        )
            return;

        if (propertySymbol.IsStatic)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.StaticPropertyNotSupported,
                att.GetSafeLocation(propertySymbol.GetSafeLocation()),
                nameof(MVVMGenerator.ObservableAsPropertyAttribute),
                propertySymbol.Name
            );
            return;
        }

        // 如果有 Set 方法则报告诊断
        if (propertySymbol.SetMethod is not null)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.AttributePropertyHasSetMethod,
                propertySymbol.GetSafeLocation(),
                nameof(MVVMGenerator.ObservableAsPropertyAttribute)
            );
            return;
        }

        if (TryExtractToPropertyExpression(propertySymbol, out var toPropertyExpression) is false)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.ObservableAsPropertyStructuralError,
                att.GetSafeLocation()
            );
            return;
        }

        var initializeBody = $"return {toPropertyExpression};";
        var propertyTypeName = propertySymbol.Type.GetGlobalFullName(includeNullability: true);
        var oaphType = $"global::HKW.MVVM.ObservableAsPropertyHelper<{propertyTypeName}>";
        var oaphInitializeMethodName = $"Initialize{propertySymbol.Name}OAPH";
        var field = "_" + propertySymbol.Name.FirstLetterToLower() + "OAPH";
        _classInfo.TrackExpressionProperty(propertySymbol);

        _classInfo.HelperMembers.Add(
            MVVMGeneratedMemberModel.CreateField(
                oaphType,
                field,
                defaultValue: "default!",
                accessibility: Accessibility.Public
            )
        );
        // 将初始化方法生成在外层类自身, 保留原生 this 与外层成员访问, 避免字符串替换误伤
        _classInfo.Members.Add(
            MVVMGeneratedMemberModel.CreateMethod(
                oaphType,
                oaphInitializeMethodName,
                new EquatableArray<string>(initializeBody.SplitLine()),
                attributes: new EquatableArray<string>(
                    new[] { MVVMGeneratedMemberModel.EditorBrowsableNeverAttributeName }
                )
            )
        );
        _classInfo.InitializeMembers.Add(
            $"{field} = {ClassInfo.SourceName}.{oaphInitializeMethodName}();"
        );
    }

    /// <summary>
    /// 基于 Roslyn 语法树解析属性返回值表达式, 提取 <c>.Value</c> 之前的 <c>ToProperty(...)</c> 表达式
    /// </summary>
    private static bool TryExtractToPropertyExpression(
        IPropertySymbol propertySymbol,
        out string toPropertyExpression
    )
    {
        toPropertyExpression = string.Empty;
        var getMethod = propertySymbol.GetMethod;
        if (getMethod is null)
            return false;

        var returnExpression = ExtractReturnExpression(getMethod)
            ?? (
                getMethod.PartialImplementationPart is not null
                    ? ExtractReturnExpression(getMethod.PartialImplementationPart)
                    : null
            );
        if (returnExpression is null)
            return false;

        var unwrapped = UnwrapParenthesesAndNullForgiving(returnExpression);
        if (
            unwrapped is not MemberAccessExpressionSyntax memberAccess
            || memberAccess.IsKind(SyntaxKind.SimpleMemberAccessExpression) is false
            || memberAccess.Name.Identifier.ValueText != "Value"
        )
        {
            return false;
        }

        // 仅保留直接输出 ObservableAsPropertyHelper 的末端调用链 (顶层方法名须为 ToProperty), 防止任何返回 .Value 的普通对象仅因内部子表达式碰巧含 ToProperty 而通过
        var targetExpression = memberAccess.Expression;
        if (IsDirectToPropertyInvocation(targetExpression) is false)
            return false;

        // 保留多行链式换行的原始结构, 仅裁剪首尾空白与注释
        toPropertyExpression = targetExpression.ToString().Trim();
        return toPropertyExpression.Length > 0;
    }

    private static ExpressionSyntax? ExtractReturnExpression(IMethodSymbol getMethod)
    {
        if (getMethod.DeclaringSyntaxReferences.IsDefaultOrEmpty)
            return null;

        foreach (var syntaxRef in getMethod.DeclaringSyntaxReferences)
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is AccessorDeclarationSyntax accessor)
            {
                if (accessor.ExpressionBody is not null)
                    return accessor.ExpressionBody.Expression;
                if (
                    accessor.Body is { Statements.Count: 1 } body
                    && body.Statements[0] is ReturnStatementSyntax { Expression: { } expr }
                )
                    return expr;
            }
            else if (syntax is ArrowExpressionClauseSyntax arrow)
            {
                return arrow.Expression;
            }
            else if (syntax is PropertyDeclarationSyntax { ExpressionBody: { } propArrow })
            {
                return propArrow.Expression;
            }
        }
        return null;
    }

    private static ExpressionSyntax UnwrapParenthesesAndNullForgiving(ExpressionSyntax expression)
    {
        var current = expression;
        while (true)
        {
            if (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
                continue;
            }
            if (
                current is PostfixUnaryExpressionSyntax postfix
                && postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression)
            )
            {
                current = postfix.Operand;
                continue;
            }
            return current;
        }
    }

    private static bool IsDirectToPropertyInvocation(ExpressionSyntax expression)
    {
        var current = UnwrapParenthesesAndNullForgiving(expression);
        if (current is not InvocationExpressionSyntax invocation)
            return false;

        var invokedName = invocation.Expression switch
        {
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name.Identifier.ValueText,
            _ => string.Empty,
        };
        return invokedName == "ToProperty";
    }
}
