using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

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
        {
            AnalyzeProperty(property);
        }
    }

    private void AnalyzeProperty(IPropertySymbol propertySymbol)
    {
        if (
            propertySymbol.GetFirstAttribute(MVVMGenerator.ObservableAsPropertyAttribute)
            is not AttributeData att
        )
            return;
        // 如果有 Set 方法则报告诊断
        if (propertySymbol.SetMethod is not null)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.AttributePropertyHasSetMethod,
                propertySymbol.Locations.FirstOrDefault(),
                nameof(MVVMGenerator.ObservableAsPropertyAttribute)
            );
            return;
        }
        if (propertySymbol.TryGetGetMethodContent(out var getMethod) is false)
            return;
        // 如果不是 ToProperty 方法则取消
        if (getMethod.Contains(".ToProperty(") is false)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.ObservableAsPropertyStructuralError,
                att.ApplicationSyntaxReference?.SyntaxTree.GetLocation(
                    att.ApplicationSyntaxReference.Span
                )
            );
            return;
        }
        if (getMethod.EndsWith(".Value;", StringComparison.Ordinal))
        {
            getMethod = getMethod.Substring(0, getMethod.Length - 7) + ";";
        }
        else if (getMethod.EndsWith(".Value!;", StringComparison.Ordinal))
        {
            getMethod = getMethod.Substring(0, getMethod.Length - 8) + ";";
        }
        else
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.ObservableAsPropertyStructuralError,
                att.ApplicationSyntaxReference?.SyntaxTree.GetLocation(
                    att.ApplicationSyntaxReference.Span
                )
            );
            return;
        }
        var propertyTypeName = propertySymbol.Type.GetGlobalFullName(includeNullability: true);
        var oaphType = $"global::HKW.MVVM.ObservableAsPropertyHelper<{propertyTypeName}>";
        var oaphInitializeMethodName = $"Initialize{propertySymbol.Name}OAPH";
        var field = "_" + propertySymbol.Name.FirstLetterToLower() + "OAPH";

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
                new EquatableArray<string>(getMethod.SplitLine())
            )
        );
        _classInfo.InitializeMembers.Add(
            $"{field} = {ClassInfo.SourceName}.{oaphInitializeMethodName}();"
        );
    }
}
