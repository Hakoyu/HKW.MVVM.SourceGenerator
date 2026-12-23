using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace HKW.MVVM.SourceGenerator.Fody;

internal class ObservablePropertyWeaver
{
    public static void Weave(ClassInfo classInfo)
    {
        classInfo.Context.Logger.LogInfo(nameof(ObservablePropertyWeaver));
        var w = new ObservablePropertyWeaver(classInfo);
        w.Weave();
    }

    private readonly ClassInfo _classInfo;
    private readonly WeaverContext _context;

    public ObservablePropertyWeaver(ClassInfo classInfo)
    {
        _classInfo = classInfo;
        _context = classInfo.Context;
    }

    public void Weave()
    {
        foreach (var property in _classInfo.Type.Properties)
        {
            WeaveProperty(property);
        }
    }

    public void WeaveProperty(PropertyDefinition property)
    {
        if (property.IsDefined(_context.ObservablePropertyAttribute) is false)
            return;

        // 如果没有 SetMethod 或为 init 访问器
        if (property.SetMethod is null || IsInitOnlySetter(property.SetMethod))
        {
            _context.Logger.LogError(
                $"Property {property.DeclaringType.FullName}.{property.Name} has no mutable setter (missing or init-only), therefore it should not be marked with [ObservableProperty]"
            );
            return;
        }

        if (property.GetMethod is null || property.GetMethod.HasBody is false)
        {
            _context.Logger.LogError(
                $"Property {property.DeclaringType.FullName}.{property.Name} has no getter body and cannot be woven."
            );
            return;
        }

        var setPropertyMethodDefinition = _classInfo
            .HelperType.Resolve()
            .Methods.SingleOrDefault(x => x.Name == $"SetProperty{property.Name}")
            ?? throw new WeaverException(
                $"{_classInfo.HelperType.FullName} does not contain method SetProperty{property.Name}; please check if the class is declared as partial and the property is auto-implemented."
            );

        var setPropertyMethod = _context.ModuleDefinition.ImportReference(
            _classInfo.BindHelperMethod(setPropertyMethodDefinition)
        );

        // 定位编译器生成的自动属性后备字段 (<PropertyName>k__BackingField), 避免误删用户手写字段
        var expectedBackingFieldName = $"<{property.Name}>k__BackingField";
        var oldField = property
            .GetMethod.Body.Instructions.Select(static x => x.Operand)
            .OfType<FieldReference>()
            .FirstOrDefault(x => x.Name == expectedBackingFieldName);
        if (oldField is null)
        {
            _context.Logger.LogError(
                $"Property {property.DeclaringType.FullName}.{property.Name} is not an auto-implemented property (missing backing field '{expectedBackingFieldName}')."
            );
            return;
        }

        var oldFieldDefinition = oldField.Resolve();
        if (
            oldFieldDefinition is null
            || oldFieldDefinition.DeclaringType.FullName != _classInfo.Type.FullName
        )
        {
            _context.Logger.LogError(
                $"Backing field '{oldField.FullName}' for property {property.DeclaringType.FullName}.{property.Name} could not be resolved on declaring type."
            );
            return;
        }

        // 生成一个新字段, 命名为 $PropertyName, 并保留旧后备字段上的序列化等元数据标志及用户自定义 [field: ...] 特性
        var fieldAttributes = FieldAttributes.Private;
        if ((oldFieldDefinition.Attributes & FieldAttributes.NotSerialized) != 0)
            fieldAttributes |= FieldAttributes.NotSerialized;

        var field = new FieldDefinition(
            "$" + property.Name,
            fieldAttributes,
            property.PropertyType
        );
        MigrateCustomFieldAttributes(oldFieldDefinition, field);
        _context.AddGeneratedCodeAttribute(field);

        _classInfo.Type.Fields.Add(field);
        _classInfo.Type.Fields.Remove(oldFieldDefinition);

        var boundNewField = field.BindDefinition(_classInfo.Type);

        // 替换构造函数中对旧后备字段的全部引用指令, 并保留原指令 OpCode (如 stfld / ldfld / ldflda)
        var constructors = _classInfo.Type.Methods.Where(static x => x.IsConstructor && x.HasBody);
        foreach (var constructor in constructors)
        {
            var matchingInstructions = constructor
                .Body.Instructions.Where(x =>
                    x.Operand is FieldReference fieldRef
                    && (
                        Equals(fieldRef, oldFieldDefinition)
                        || Equals(fieldRef.FullName, oldField.FullName)
                    )
                )
                .ToArray();
            if (matchingInstructions.Length == 0)
                continue;

            var processor = constructor.Body.GetILProcessor();
            foreach (var instruction in matchingInstructions)
            {
                processor.Replace(
                    instruction,
                    Instruction.Create(instruction.OpCode, boundNewField)
                );
            }
        }

        // 创建 getter
        property.GetMethod.Body = new MethodBody(property.GetMethod);
        property.GetMethod.Body.Emit(il =>
        {
            // this
            il.Emit(OpCodes.Ldarg_0);
            // this.$PropertyName
            il.Emit(OpCodes.Ldfld, boundNewField);
            // Return
            il.Emit(OpCodes.Ret);
        });

        // 创建 setter
        property.SetMethod.Body = new MethodBody(property.SetMethod);
        property.SetMethod.Body.Emit(il =>
        {
            // this
            il.Emit(OpCodes.Ldarg_0);
            // this.Helper
            il.Emit(OpCodes.Call, _classInfo.HelperPropertyGetMethod);
            // ref this
            il.Emit(OpCodes.Ldarg_0);
            // ref this.field
            il.Emit(OpCodes.Ldflda, boundNewField);
            // value
            il.Emit(OpCodes.Ldarg_1);
            // this.Helper.SetProperty(ref this.field, value)
            il.Emit(OpCodes.Callvirt, setPropertyMethod);
            // Return
            il.Emit(OpCodes.Ret);
        });
    }

    private static bool IsInitOnlySetter(MethodDefinition setMethod) =>
        setMethod.ReturnType is RequiredModifierType requiredModifier
        && requiredModifier.ModifierType.FullName
            == "System.Runtime.CompilerServices.IsExternalInit";

    private void MigrateCustomFieldAttributes(
        FieldDefinition sourceField,
        FieldDefinition targetField
    )
    {
        if (sourceField.HasCustomAttributes is false)
            return;

        foreach (var attribute in sourceField.CustomAttributes)
        {
            var fullName = attribute.AttributeType.FullName;
            if (
                fullName
                is "System.Runtime.CompilerServices.CompilerGeneratedAttribute"
                    or "System.Diagnostics.DebuggerBrowsableAttribute"
                    or "System.CodeDom.Compiler.GeneratedCodeAttribute"
            )
            {
                continue;
            }

            var cloned = new CustomAttribute(
                _context.ModuleDefinition.ImportReference(attribute.Constructor)
            );
            if (attribute.HasConstructorArguments)
            {
                foreach (var arg in attribute.ConstructorArguments)
                    cloned.ConstructorArguments.Add(CloneAttributeArgument(arg));
            }
            if (attribute.HasFields)
            {
                foreach (var namedField in attribute.Fields)
                {
                    cloned.Fields.Add(
                        new CustomAttributeNamedArgument(
                            namedField.Name,
                            CloneAttributeArgument(namedField.Argument)
                        )
                    );
                }
            }
            if (attribute.HasProperties)
            {
                foreach (var namedProp in attribute.Properties)
                {
                    cloned.Properties.Add(
                        new CustomAttributeNamedArgument(
                            namedProp.Name,
                            CloneAttributeArgument(namedProp.Argument)
                        )
                    );
                }
            }
            targetField.CustomAttributes.Add(cloned);
        }
    }

    private CustomAttributeArgument CloneAttributeArgument(CustomAttributeArgument argument)
    {
        var importedType = _context.ModuleDefinition.ImportReference(argument.Type);
        if (argument.Value is TypeReference typeValue)
        {
            return new CustomAttributeArgument(
                importedType,
                _context.ModuleDefinition.ImportReference(typeValue)
            );
        }
        if (argument.Value is CustomAttributeArgument[] nestedArgs)
        {
            return new CustomAttributeArgument(
                importedType,
                nestedArgs.Select(CloneAttributeArgument).ToArray()
            );
        }
        return new CustomAttributeArgument(importedType, argument.Value);
    }
}
