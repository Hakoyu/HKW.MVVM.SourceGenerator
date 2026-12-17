using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace HKW.MVVM.SourceGenerator.Fody;

/// <summary>
/// Weaver that converts observables as property helper.
/// </summary>
internal class ObservableAsPropertyWeaver
{
    public static void Weave(ClassInfo classInfo)
    {
        if (
            classInfo.Context.HKWMVVM is null
            || classInfo.Context.ObservableAsPropertyHelper is null
            || classInfo.Context.ObservableAsPropertyHelperGetValue is null
        )
            return;

        classInfo.Context.Logger.LogInfo(nameof(ObservableAsPropertyWeaver));
        var w = new ObservableAsPropertyWeaver(classInfo);
        w.Weave();
    }

    private readonly ClassInfo _classInfo;
    private readonly WeaverContext _context;

    public ObservableAsPropertyWeaver(ClassInfo classInfo)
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

    /// <summary>
    /// Executes this property weaver.
    /// </summary>
    public void WeaveProperty(PropertyDefinition property)
    {
        if (property.IsDefined(_context.ObservableAsPropertyAttribute) is false)
            return;

        var genericObservableAsPropertyHelper =
            _context.ObservableAsPropertyHelper!.MakeGenericInstanceType(property.PropertyType);
        var genericObservableAsPropertyHelperGetValue = _context.ModuleDefinition.ImportReference(
            _context.ObservableAsPropertyHelperGetValue!.Bind(genericObservableAsPropertyHelper)
        );

        var fieldName = "_" + property.Name.FirstLetterToLower() + "OAPH";
        var field = _classInfo.HelperType.Fields.FirstOrDefault(x => x.Name == fieldName)
            ?? throw new WeaverException($"Field {fieldName} not exist");

        var boundField = _context.ModuleDefinition.ImportReference(
            _classInfo.BindHelperField(field)
        );

        property.GetMethod.Body = new MethodBody(property.GetMethod);
        property.GetMethod.Body.Emit(il =>
        {
            // this
            il.Emit(OpCodes.Ldarg_0);
            // this.Helper
            il.Emit(OpCodes.Call, _classInfo.HelperPropertyGetMethod);
            // this.Helper._OAPH
            il.Emit(OpCodes.Ldfld, boundField);
            // this.Helper._OAPH.Value
            il.Emit(OpCodes.Callvirt, genericObservableAsPropertyHelperGetValue);
            // Return
            il.Emit(OpCodes.Ret);
        });
    }
}
