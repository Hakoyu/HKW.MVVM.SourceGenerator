using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Fody;
using Mono.Cecil;
using Mono.Cecil.Rocks;

namespace HKW.MVVM.SourceGenerator.Fody;

internal sealed class ClassInfo
{
    public ClassInfo(WeaverContext context, TypeDefinition type)
    {
        Context = context;
        Type = type;
        TypeName = type.Name.GetRealName();

        var helperPropertyName = TypeName + "ObservableHelper";
        var helperObjectName = TypeName + "ObservableObjectHelper";
        IsGeneric = Type.HasGenericParameters;

        HelperType = type.NestedTypes.SingleOrDefault(x => x.Name == helperObjectName)
            ?? throw new WeavingException($"Class {type.Name} has no {helperObjectName}");
        var helperProperty = type.Properties.SingleOrDefault(x => x.Name == helperPropertyName)
            ?? throw new WeavingException($"Class {type.Name} has no {helperPropertyName}");

        if (IsGeneric)
        {
            GenericType = Type.MakeGenericInstanceType([.. Type.GenericParameters]);
            // 在外层类的方法体中引用嵌套 Helper 类型时, 泛型实参必须使用外层类自身的 GenericParameters
            if (HelperType.HasGenericParameters)
            {
                if (HelperType.GenericParameters.Count != Type.GenericParameters.Count)
                {
                    throw new WeavingException(
                        $"Generic parameter count mismatch between '{Type.FullName}' ({Type.GenericParameters.Count}) and '{HelperType.FullName}' ({HelperType.GenericParameters.Count})."
                    );
                }
                HelperGenericType = HelperType.MakeGenericInstanceType([.. Type.GenericParameters]);
            }
            HelperPropertyGetMethod = helperProperty.GetMethod.Bind(GenericType);
        }
        else
        {
            HelperPropertyGetMethod = helperProperty.GetMethod;
        }
    }

    public WeaverContext Context { get; }
    public TypeDefinition Type { get; }
    public string TypeName { get; }
    public TypeDefinition HelperType { get; }
    public GenericInstanceType? HelperGenericType { get; }
    public MethodReference HelperPropertyGetMethod { get; }
    public bool IsGeneric { get; }
    public GenericInstanceType? GenericType { get; }

    /// <summary>
    /// 在外层类上下文中绑定 Helper 类型的字段引用
    /// </summary>
    public FieldReference BindHelperField(FieldDefinition field)
    {
        if (HelperGenericType is not null)
            return new FieldReference(field.Name, field.FieldType, HelperGenericType);
        return field;
    }

    /// <summary>
    /// 在外层类上下文中绑定 Helper 类型的方法引用
    /// </summary>
    public MethodReference BindHelperMethod(MethodDefinition method)
    {
        if (HelperGenericType is not null)
            return method.Bind(HelperGenericType);
        return method;
    }
}
