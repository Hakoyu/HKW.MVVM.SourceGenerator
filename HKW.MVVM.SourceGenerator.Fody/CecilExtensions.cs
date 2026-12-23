using Mono.Cecil;
using Mono.Cecil.Cil;

namespace HKW.MVVM.SourceGenerator.Fody;

/// <summary>
/// Mono.Cecil 扩展方法
/// </summary>
public static class CecilExtensions
{
    /// <summary>
    /// 向方法体写入 IL 指令
    /// </summary>
    /// <param name="body">目标方法体</param>
    /// <param name="il">IL 指令编写委托</param>
    public static void Emit(this MethodBody body, Action<ILProcessor> il)
    {
        if (body is null)
            throw new ArgumentNullException(nameof(body));

        if (il is null)
            throw new ArgumentNullException(nameof(il));

        il(body.GetILProcessor());
    }

    /// <summary>
    /// 判断指定类型是否继承或实现了目标基类型
    /// </summary>
    /// <param name="baseType">目标基类型</param>
    /// <param name="type">待检查的类型</param>
    /// <param name="logger">可选日志回调</param>
    /// <returns>若可赋值则返回 <see langword="true"/>, 否则返回 <see langword="false"/></returns>
    public static bool IsAssignableFrom(
        this TypeReference baseType,
        TypeReference type,
        Action<string>? logger = null
    )
    {
        if (baseType is null)
            throw new ArgumentNullException(nameof(baseType));

        if (type is null)
            throw new ArgumentNullException(nameof(type));

        var resolvedBase = baseType.Resolve();
        var resolvedType = type.Resolve();
        if (resolvedBase is null || resolvedType is null)
            return false;

        return resolvedBase.IsAssignableFrom(resolvedType, logger);
    }

    /// <summary>
    /// 判断指定类型定义是否继承或实现了目标基类型定义
    /// </summary>
    /// <param name="baseType">目标基类型定义</param>
    /// <param name="type">待检查的类型定义</param>
    /// <param name="logger">可选日志回调</param>
    /// <returns>若可赋值则返回 <see langword="true"/>, 否则返回 <see langword="false"/></returns>
    public static bool IsAssignableFrom(
        this TypeDefinition baseType,
        TypeDefinition type,
        Action<string>? logger = null
    )
    {
        if (baseType is null)
            throw new ArgumentNullException(nameof(baseType));

        if (type is null)
            return false;

        // 目标不是接口时仅沿单继承基类链向上回溯, 避免展开无关接口图及触发未引用程序集解析失败
        if (baseType.IsInterface is false)
        {
            for (var current = type; current is not null; current = current.BaseType?.Resolve())
            {
                logger?.Invoke(current.FullName);
                if (baseType.FullName == current.FullName)
                    return true;
            }
            return false;
        }

        var queue = new Queue<TypeDefinition>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        queue.Enqueue(type);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (visited.Add(current.FullName) is false)
                continue;

            logger?.Invoke(current.FullName);

            if (baseType.FullName == current.FullName)
                return true;

            if (current.BaseType?.Resolve() is { } resolvedBase)
                queue.Enqueue(resolvedBase);

            foreach (var @interface in current.Interfaces)
            {
                if (@interface.InterfaceType.Resolve() is { } resolvedInterface)
                    queue.Enqueue(resolvedInterface);
            }
        }

        return false;
    }

    /// <summary>
    /// 判断成员是否标注了指定特性类型
    /// </summary>
    /// <param name="member">目标成员</param>
    /// <param name="attributeType">特性类型</param>
    /// <returns>若存在指定特性则返回 <see langword="true"/>, 否则返回 <see langword="false"/></returns>
    public static bool IsDefined(this IMemberDefinition member, TypeReference attributeType)
    {
        if (member is null)
            throw new ArgumentNullException(nameof(member));

        return member.HasCustomAttributes
            && member.CustomAttributes.Any(x => x.AttributeType.FullName == attributeType.FullName);
    }

    /// <summary>
    /// 将方法引用绑定到指定的闭合泛型实例类型
    /// </summary>
    /// <param name="method">目标方法引用</param>
    /// <param name="genericType">泛型实例类型</param>
    /// <returns>绑定泛型宿主后的方法引用</returns>
    public static MethodReference Bind(this MethodReference method, GenericInstanceType genericType)
    {
        if (method is null)
            throw new ArgumentNullException(nameof(method));

        var reference = new MethodReference(method.Name, method.ReturnType, genericType)
        {
            HasThis = method.HasThis,
            ExplicitThis = method.ExplicitThis,
            CallingConvention = method.CallingConvention,
        };

        foreach (var parameter in method.Parameters)
            reference.Parameters.Add(new ParameterDefinition(parameter.ParameterType));

        return reference;
    }

    /// <summary>
    /// 将字段引用绑定到泛型类型定义自身的泛型形参实例
    /// </summary>
    /// <param name="field">目标字段引用</param>
    /// <param name="genericTypeDefinition">泛型类型定义</param>
    /// <returns>绑定泛型声明类型后的字段引用</returns>
    public static FieldReference BindDefinition(
        this FieldReference field,
        TypeReference genericTypeDefinition
    )
    {
        if (field is null)
            throw new ArgumentNullException(nameof(field));

        if (genericTypeDefinition is null)
            throw new ArgumentNullException(nameof(genericTypeDefinition));

        if (genericTypeDefinition.HasGenericParameters is false)
            return field;

        var genericDeclaration = new GenericInstanceType(genericTypeDefinition);
        foreach (var parameter in genericTypeDefinition.GenericParameters)
            genericDeclaration.GenericArguments.Add(parameter);

        return new(field.Name, field.FieldType, genericDeclaration);
    }
}
