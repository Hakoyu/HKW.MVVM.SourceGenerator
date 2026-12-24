using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

/// <summary>
/// MVVM 源生成器单类不可变值模型 (不持有任何 Roslyn 编译对象, 支持增量缓存比较)
/// </summary>
internal sealed record MVVMClassModel(
    string HintName,
    string? Namespace,
    EquatableArray<ContainingTypeInfo> ContainingTypes,
    string TypeName,
    string FullTypeName,
    Accessibility Accessibility,
    bool IsAbstract,
    bool HasSameNameBaseType,
    string CompilationUnitUsings,
    string NamespaceUsings,
    string ConstraintClauses,
    string HelperFieldName,
    string HelperSyncRootName,
    string HelperObjectName,
    bool ShouldEmitSource,
    EquatableArray<MVVMGeneratedMemberModel> Members,
    EquatableArray<MVVMGeneratedMemberModel> HelperMembers,
    EquatableArray<string> InitializeMembers,
    EquatableArray<string> ChangingArgNames,
    EquatableArray<string> ChangedArgNames,
    EquatableArray<DiagnosticInfo> Diagnostics
);

/// <summary>
/// 生成成员种类
/// </summary>
internal enum MVVMGeneratedMemberKind
{
    Field,
    Property,
    Method,
}

/// <summary>
/// 不可变参数描述模型
/// </summary>
internal readonly record struct MVVMParameterModel(
    string TypeName,
    string Name,
    ParameterGenerateType GenerateType = ParameterGenerateType.None
);

/// <summary>
/// 不可变成员生成描述模型 (仅在输出阶段转换为可变的 *GenerateInfo)
/// </summary>
internal sealed record MVVMGeneratedMemberModel(
    MVVMGeneratedMemberKind Kind,
    string TypeName,
    string Name,
    Accessibility Accessibility,
    bool IsNew,
    string Comment,
    EquatableArray<string> Attributes,
    string DefaultValue,
    string PropertyGetContent,
    MethodGenerateType MethodGenerateType,
    EquatableArray<MVVMParameterModel> Parameters,
    EquatableArray<string> Contents
)
{
    public const string EditorBrowsableNeverAttributeName =
        "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]";

    public static MVVMGeneratedMemberModel CreateField(
        string typeName,
        string name,
        string defaultValue = "",
        Accessibility accessibility = Accessibility.NotApplicable,
        bool isNew = false,
        EquatableArray<string> attributes = default
    )
    {
        return new MVVMGeneratedMemberModel(
            MVVMGeneratedMemberKind.Field,
            typeName,
            name,
            accessibility,
            IsNew: isNew,
            Comment: string.Empty,
            Attributes: attributes.IsEmpty ? EquatableArray<string>.Empty : attributes,
            DefaultValue: defaultValue,
            PropertyGetContent: string.Empty,
            MethodGenerateType: MethodGenerateType.None,
            Parameters: EquatableArray<MVVMParameterModel>.Empty,
            Contents: EquatableArray<string>.Empty
        );
    }

    public static MVVMGeneratedMemberModel CreateProperty(
        string typeName,
        string name,
        string getContent,
        Accessibility accessibility = Accessibility.NotApplicable,
        string comment = "",
        bool isNew = false,
        EquatableArray<string> attributes = default
    )
    {
        return new MVVMGeneratedMemberModel(
            MVVMGeneratedMemberKind.Property,
            typeName,
            name,
            accessibility,
            IsNew: isNew,
            Comment: comment,
            Attributes: attributes.IsEmpty ? EquatableArray<string>.Empty : attributes,
            DefaultValue: string.Empty,
            PropertyGetContent: getContent,
            MethodGenerateType: MethodGenerateType.None,
            Parameters: EquatableArray<MVVMParameterModel>.Empty,
            Contents: EquatableArray<string>.Empty
        );
    }

    public static MVVMGeneratedMemberModel CreateMethod(
        string returnTypeName,
        string name,
        EquatableArray<string> contents,
        Accessibility accessibility = Accessibility.NotApplicable,
        MethodGenerateType generateType = MethodGenerateType.None,
        EquatableArray<MVVMParameterModel> parameters = default,
        bool isNew = false,
        EquatableArray<string> attributes = default
    )
    {
        return new MVVMGeneratedMemberModel(
            MVVMGeneratedMemberKind.Method,
            returnTypeName,
            name,
            accessibility,
            IsNew: isNew,
            Comment: string.Empty,
            Attributes: attributes.IsEmpty ? EquatableArray<string>.Empty : attributes,
            DefaultValue: string.Empty,
            PropertyGetContent: string.Empty,
            MethodGenerateType: generateType,
            Parameters: parameters.IsEmpty ? EquatableArray<MVVMParameterModel>.Empty : parameters,
            Contents: contents.IsEmpty ? EquatableArray<string>.Empty : contents
        );
    }

    /// <summary>
    /// 在输出阶段转换为对应成员构建器
    /// </summary>
    public IMemberGenerateInfo ToMemberGenerateInfo()
    {
        List<AttributeGenerateInfo>? attributes = null;
        if (Attributes.IsEmpty is false)
        {
            attributes = new List<AttributeGenerateInfo>(Attributes.Count);
            foreach (var rawAttribute in Attributes)
                attributes.Add(AttributeGenerateInfo.FromRaw(rawAttribute));
        }

        if (Kind == MVVMGeneratedMemberKind.Field)
        {
            return new FieldGenerateInfo(TypeName, Name)
            {
                Attributes = attributes,
                Accessibility = Accessibility,
                IsNew = IsNew,
                Default = DefaultValue,
            };
        }

        if (Kind == MVVMGeneratedMemberKind.Property)
        {
            return new PropertyGenerateInfo(TypeName, Name, new(PropertyGetContent))
            {
                Comment = Comment,
                Attributes = attributes,
                Accessibility = Accessibility,
                IsNew = IsNew,
            };
        }

        var method = new MethodGenerateInfo(TypeName, Name, Contents)
        {
            Attributes = attributes,
            Accessibility = Accessibility,
            IsNew = IsNew,
            GenerateType = MethodGenerateType,
        };
        if (Parameters.IsEmpty is false)
        {
            var list = new List<ParameterGenerateInfo>(Parameters.Count);
            foreach (var p in Parameters)
            {
                list.Add(
                    new ParameterGenerateInfo(p.TypeName, p.Name) { GenerateType = p.GenerateType }
                );
            }
            method.Params = list;
        }
        return method;
    }
}

/// <summary>
/// ChangeArgsCache 增量值模型
/// </summary>
internal sealed record ChangeArgsCacheModel(
    string AssemblyName,
    EquatableArray<string> ChangingArgs,
    EquatableArray<string> ChangedArgs
);
