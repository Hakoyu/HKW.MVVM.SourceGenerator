using System.ComponentModel;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
        // 如果没有 Set 方法则报告诊断
        if (propertySymbol.SetMethod is null)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.AttributePropertyNotHaveSetMethod,
                propertySymbol.Locations.FirstOrDefault(),
                nameof(MVVMGenerator.ObservablePropertyAttribute)
            );
            return;
        }
        if (IsAutoImplementedProperty(propertySymbol) is false)
        {
            _classInfo.ReportDiagnostic(
                MVVMDescriptors.ObservablePropertyNotAutoProperty,
                propertySymbol.Locations.FirstOrDefault(),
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

    private static bool IsAutoImplementedProperty(IPropertySymbol propertySymbol)
    {
        if (propertySymbol.GetMethod is null || propertySymbol.SetMethod is null)
            return false;

        foreach (var syntaxRef in propertySymbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not PropertyDeclarationSyntax propertySyntax)
                continue;
            if (propertySyntax.AccessorList is null)
                return false;

            var accessors = propertySyntax.AccessorList.Accessors;
            var hasAutoGet = false;
            var hasAutoSet = false;
            foreach (var accessor in accessors)
            {
                if (accessor.Body is not null || accessor.ExpressionBody is not null)
                    return false;
                if (accessor.IsKind(SyntaxKind.GetAccessorDeclaration))
                    hasAutoGet = true;
                else if (
                    accessor.IsKind(SyntaxKind.SetAccessorDeclaration)
                    || accessor.IsKind(SyntaxKind.InitAccessorDeclaration)
                )
                    hasAutoSet = true;
            }
            return hasAutoGet && hasAutoSet;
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
