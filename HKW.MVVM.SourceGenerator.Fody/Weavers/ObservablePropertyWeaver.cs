using System.Linq;
using Fody;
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

        if (ModuleWeaver.IsStaticProperty(property))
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
            ?? throw new WeavingException(
                $"{_classInfo.HelperType.FullName} does not contain method SetProperty{property.Name}; please check if the class is declared as partial and the property is auto-implemented."
            );

        var setPropertyMethod = _context.ModuleDefinition.ImportReference(
            _classInfo.BindHelperMethod(setPropertyMethodDefinition)
        );

        // 直接复用编译器生成的自动属性后备字段 (<PropertyName>k__BackingField),
        // 保留原有的 [field: ...] 自定义特性, NotSerialized 标志及所有构造函数初始化指令, 免除字段删除与指令改写风险
        var expectedBackingFieldName = $"<{property.Name}>k__BackingField";
        var backingFieldRef = property
            .GetMethod.Body.Instructions.Select(static x => x.Operand)
            .OfType<FieldReference>()
            .FirstOrDefault(x => x.Name == expectedBackingFieldName);
        if (backingFieldRef is null)
        {
            _context.Logger.LogError(
                $"Property {property.DeclaringType.FullName}.{property.Name} is not an auto-implemented property (missing backing field '{expectedBackingFieldName}')."
            );
            return;
        }

        var backingFieldDefinition = backingFieldRef.Resolve();
        if (
            backingFieldDefinition is null
            || backingFieldDefinition.DeclaringType.FullName != _classInfo.Type.FullName
        )
        {
            _context.Logger.LogError(
                $"Backing field '{backingFieldRef.FullName}' for property {property.DeclaringType.FullName}.{property.Name} could not be resolved on declaring type."
            );
            return;
        }

        _context.AddGeneratedCodeAttribute(backingFieldDefinition);
        var boundBackingField = backingFieldDefinition.BindDefinition(_classInfo.Type);

        // 重写 getter, 读取原有后备字段
        property.GetMethod.Body = new MethodBody(property.GetMethod);
        property.GetMethod.Body.Emit(il =>
        {
            // this
            il.Emit(OpCodes.Ldarg_0);
            // this.<PropertyName>k__BackingField
            il.Emit(OpCodes.Ldfld, boundBackingField);
            // Return
            il.Emit(OpCodes.Ret);
        });

        // 重写 setter, 转发至 Helper.SetPropertyXxx(ref this.<PropertyName>k__BackingField, value)
        property.SetMethod.Body = new MethodBody(property.SetMethod);
        property.SetMethod.Body.Emit(il =>
        {
            // this
            il.Emit(OpCodes.Ldarg_0);
            // this.Helper
            il.Emit(OpCodes.Call, _classInfo.HelperPropertyGetMethod);
            // ref this
            il.Emit(OpCodes.Ldarg_0);
            // ref this.<PropertyName>k__BackingField
            il.Emit(OpCodes.Ldflda, boundBackingField);
            // value
            il.Emit(OpCodes.Ldarg_1);
            // this.Helper.SetProperty(ref this.<PropertyName>k__BackingField, value)
            il.Emit(OpCodes.Callvirt, setPropertyMethod);
            // Return
            il.Emit(OpCodes.Ret);
        });
    }

    private static bool IsInitOnlySetter(MethodDefinition setMethod) =>
        setMethod.ReturnType is RequiredModifierType requiredModifier
        && requiredModifier.ModifierType.FullName
            == "System.Runtime.CompilerServices.IsExternalInit";
}
