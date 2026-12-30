using System.Linq;
using Fody;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace HKW.MVVM.SourceGenerator.Fody;

internal class NotifyPropertyChangeFromWeaver
{
    public static void Weave(ClassInfo classInfo)
    {
        classInfo.Context.Logger.LogInfo(nameof(NotifyPropertyChangeFromWeaver));
        var w = new NotifyPropertyChangeFromWeaver(classInfo);
        w.Weave();
    }

    public static bool IsCacheEnabled(WeaverContext context, PropertyDefinition property)
    {
        var attribute = property.CustomAttributes.FirstOrDefault(x =>
            x.AttributeType.FullName == context.NotifyPropertyChangeFromAttribute.FullName
        );
        if (attribute is null)
            return false;

        var attributeParameters = attribute.GetParams();
        return attributeParameters.TryGetValue("CacheMode", out var cacheModeParameter)
            && cacheModeParameter.Value is not 0;
    }

    private readonly ClassInfo _classInfo;
    private readonly WeaverContext _context;

    public NotifyPropertyChangeFromWeaver(ClassInfo classInfo)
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
        if (property.IsDefined(_context.NotifyPropertyChangeFromAttribute) is false)
            return;

        if (ModuleWeaver.IsStaticProperty(property))
            return;

        if (IsCacheEnabled(_context, property) is false)
            return;

        // 如果启用了缓存, 则会生成一个新字段来缓存值
        var fieldName = $"_{property.Name.FirstLetterToLower()}Cache";
        var field = _classInfo.HelperType.Fields.FirstOrDefault(x => x.Name == fieldName)
            ?? throw new WeavingException($"Field {fieldName} not exist");

        var boundField = _context.ModuleDefinition.ImportReference(
            _classInfo.BindHelperField(field)
        );

        property.GetMethod.Body = new MethodBody(property.GetMethod);
        property.GetMethod.Body.Emit(il =>
        {
            // this
            il.Emit(OpCodes.Ldarg_0);
            // Helper
            il.Emit(OpCodes.Call, _classInfo.HelperPropertyGetMethod);
            // this.Helper._cache
            il.Emit(OpCodes.Ldfld, boundField);
            // Return
            il.Emit(OpCodes.Ret);
        });
    }
}
