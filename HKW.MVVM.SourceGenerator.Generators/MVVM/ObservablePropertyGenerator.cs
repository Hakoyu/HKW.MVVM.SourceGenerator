using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal sealed class ObservablePropertyGenerator
{
    public static void Generate(ClassInfo classInfo)
    {
        var analyzer = new ObservablePropertyGenerator(classInfo);
        analyzer.Execute();
    }

    private readonly ClassInfo _classInfo;

    public ObservablePropertyGenerator(ClassInfo classInfo)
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
        if (propertySymbol.GetFirstAttribute(MVVMGenerator.ObservablePropertyAttribute) is null)
            return;
        if (propertySymbol.IsStatic)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.StaticPropertyNotSupported,
                propertySymbol.GetSafeLocation(),
                nameof(MVVMGenerator.ObservablePropertyAttribute),
                propertySymbol.Name
            );
            return;
        }
        // 如果没有 Set 方法则报告诊断
        if (propertySymbol.SetMethod is null)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.AttributePropertyNotHaveSetMethod,
                propertySymbol.GetSafeLocation(),
                nameof(MVVMGenerator.ObservablePropertyAttribute)
            );
            return;
        }
        if (
            propertySymbol.SetMethod.IsInitOnly
            || propertySymbol.IsAutoProperty() is false
            || HasSyntaxGetAndSetAccessors(propertySymbol) is false
        )
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.ObservablePropertyNotAutoProperty,
                propertySymbol.GetSafeLocation(),
                propertySymbol.Name
            );
            return;
        }

        var typeName = propertySymbol.Type.GetGlobalFullName(includeNullability: true);

        GeneratePartialMethod(propertySymbol, typeName);
        var contents = GenerateSetMethodContexts(propertySymbol, typeName);

        _classInfo.HelperMembers.Add(
            MVVMGeneratedMemberModel.CreateMethod(
                GeneratorHelper.VoidName,
                $"SetProperty{propertySymbol.Name}",
                new EquatableArray<string>(contents),
                accessibility: Accessibility.Public,
                parameters: new EquatableArray<MVVMParameterModel>(
                    new[]
                    {
                        new MVVMParameterModel(typeName, "backingField", ParameterGenerateType.Ref),
                        new MVVMParameterModel(typeName, "newValue"),
                    }
                )
            )
        );
    }

    private static bool HasSyntaxGetAndSetAccessors(IPropertySymbol propertySymbol)
    {
        foreach (var syntaxRef in propertySymbol.DeclaringSyntaxReferences)
        {
            if (
                syntaxRef.GetSyntax()
                is Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax
                {
                    AccessorList.Accessors.Count: >= 2
                }
            )
                return true;
        }
        return false;
    }

    public List<string> GenerateSetMethodContexts(IPropertySymbol property, string typeName)
    {
        var contents = new List<string>();
        contents.Add(
            $"if (global::System.Collections.Generic.EqualityComparer<{typeName}>.Default.Equals(backingField, newValue))"
        );
        contents.Add("    return;");
        contents.Add("var oldValue = backingField;");
        contents.Add("var cancel = false;");
        contents.Add(
            $"{ClassInfo.SourceName}.On{property.Name}Changing(oldValue, newValue, ref cancel);"
        );
        contents.Add("if (cancel)");
        contents.Add("{");
        contents.Add(
            $"    {ClassInfo.SourceName}.OnPropertyChanged({_classInfo.GetChangedArgs(property.Name)});"
        );
        contents.Add("    return;");
        contents.Add("}");
        contents.Add(
            $"{ClassInfo.SourceName}.OnPropertyChanging({_classInfo.GetChangingArgs(property.Name)});"
        );
        if (
            _classInfo.PropertyChangingMemberByName.TryGetValue(
                property.Name,
                out var changingActions
            )
        )
        {
            contents.Add("");
            foreach (var action in changingActions)
                contents.Add(action);
        }

        contents.Add("");
        contents.Add("backingField = newValue;");
        contents.Add("");

        contents.Add($"{ClassInfo.SourceName}.On{property.Name}Changed(oldValue, newValue);");
        contents.Add(
            $"{ClassInfo.SourceName}.OnPropertyChanged({_classInfo.GetChangedArgs(property.Name)});"
        );
        if (
            _classInfo.PropertyChangedMemberByName.TryGetValue(
                property.Name,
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

    public void GeneratePartialMethod(IPropertySymbol property, string typeName)
    {
        _classInfo.Members.Add(
            MVVMGeneratedMemberModel.CreateMethod(
                GeneratorHelper.VoidName,
                $"On{property.Name}Changing",
                EquatableArray<string>.Empty,
                generateType: MethodGenerateType.Partial,
                parameters: new EquatableArray<MVVMParameterModel>(
                    new[]
                    {
                        new MVVMParameterModel(typeName, "oldValue"),
                        new MVVMParameterModel(typeName, "newValue"),
                        new MVVMParameterModel("bool", "cancel", ParameterGenerateType.Ref),
                    }
                )
            )
        );
        _classInfo.Members.Add(
            MVVMGeneratedMemberModel.CreateMethod(
                GeneratorHelper.VoidName,
                $"On{property.Name}Changed",
                EquatableArray<string>.Empty,
                generateType: MethodGenerateType.Partial,
                parameters: new EquatableArray<MVVMParameterModel>(
                    new[]
                    {
                        new MVVMParameterModel(typeName, "oldValue"),
                        new MVVMParameterModel(typeName, "newValue"),
                    }
                )
            )
        );
    }
}
