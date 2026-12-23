using System.Diagnostics;
using Mono.Cecil;
using Mono.Cecil.Rocks;

namespace HKW.MVVM.SourceGenerator.Fody;

/// <summary>
/// 单次 Fody 编织执行的隔离上下文, 避免 MSBuild 节点复用或多目标并行构建时的全局静态状态污染
/// </summary>
internal sealed class WeaverContext
{
    private WeaverContext(
        ModuleDefinition moduleDefinition,
        ModuleWeaverLogger logger,
        AssemblyNameReference mvvmToolkit,
        AssemblyNameReference hkwMvvmSourceGenerator,
        AssemblyNameReference? hkwMvvm,
        TypeDefinition observableObject,
        TypeReference observablePropertyAttribute,
        TypeReference notifyPropertyChangeFromAttribute,
        TypeReference observableAsPropertyAttribute,
        TypeReference? observableAsPropertyHelper,
        MethodReference? observableAsPropertyHelperGetValue,
        MethodReference generatedCodeConstructor,
        MethodReference debuggerBrowsableConstructor
    )
    {
        ModuleDefinition = moduleDefinition;
        Logger = logger;
        MVVMToolkit = mvvmToolkit;
        HKWMVVMSourceGenerator = hkwMvvmSourceGenerator;
        HKWMVVM = hkwMvvm;
        ObservableObject = observableObject;
        ObservablePropertyAttribute = observablePropertyAttribute;
        NotifyPropertyChangeFromAttribute = notifyPropertyChangeFromAttribute;
        ObservableAsPropertyAttribute = observableAsPropertyAttribute;
        ObservableAsPropertyHelper = observableAsPropertyHelper;
        ObservableAsPropertyHelperGetValue = observableAsPropertyHelperGetValue;
        _generatedCodeConstructor = generatedCodeConstructor;
        _debuggerBrowsableConstructor = debuggerBrowsableConstructor;
    }

    private readonly MethodReference _generatedCodeConstructor;
    private readonly MethodReference _debuggerBrowsableConstructor;

    public ModuleDefinition ModuleDefinition { get; }
    public ModuleWeaverLogger Logger { get; }
    public AssemblyNameReference MVVMToolkit { get; }
    public AssemblyNameReference? HKWMVVM { get; }
    public AssemblyNameReference HKWMVVMSourceGenerator { get; }
    public TypeDefinition ObservableObject { get; }
    public TypeReference ObservablePropertyAttribute { get; }
    public TypeReference NotifyPropertyChangeFromAttribute { get; }
    public TypeReference ObservableAsPropertyAttribute { get; }
    public TypeReference? ObservableAsPropertyHelper { get; }
    public MethodReference? ObservableAsPropertyHelperGetValue { get; }

    public static WeaverContext? TryCreate(
        ModuleDefinition moduleDefinition,
        ModuleWeaverLogger logger,
        Func<string, TypeDefinition?> findTypeDefinition
    )
    {
        var observableObject = findTypeDefinition(
            "CommunityToolkit.Mvvm.ComponentModel.ObservableObject"
        );
        if (observableObject is null)
        {
            // 纯 DI 项目不引用 CommunityToolkit.Mvvm 时优雅跳过 MVVM 编织, 不中断构建
            logger.LogInfo(
                "CommunityToolkit.Mvvm.ComponentModel.ObservableObject was not found in the dependency graph; skipping MVVM weaving."
            );
            return null;
        }
        var mvvmToolkit = observableObject.Module.Assembly.Name;
        logger.LogInfo($"{mvvmToolkit.Name} {mvvmToolkit.Version}");

        AssemblyNameReference? hkwMvvmSourceGenerator;
        if (moduleDefinition.Assembly.Name.Name == "HKW.MVVM.SourceGenerator")
        {
            hkwMvvmSourceGenerator = moduleDefinition.Assembly.Name;
        }
        else
        {
            hkwMvvmSourceGenerator = moduleDefinition
                .AssemblyReferences.Where(static x => x.Name == "HKW.MVVM.SourceGenerator")
                .OrderByDescending(static x => x.Version)
                .FirstOrDefault();
            if (hkwMvvmSourceGenerator is null)
            {
                logger.LogInfo(
                    "Assembly HKW.MVVM.SourceGenerator is not referenced by the target module; skipping MVVM weaving."
                );
                return null;
            }
        }
        logger.LogInfo($"{hkwMvvmSourceGenerator.Name} {hkwMvvmSourceGenerator.Version}");

        var observablePropertyAttrDef = findTypeDefinition(
            "CommunityToolkit.Mvvm.ComponentModel.ObservablePropertyAttribute"
        );
        var notifyPropertyChangeFromAttrDef = findTypeDefinition(
            "HKW.MVVM.SourceGenerator.NotifyPropertyChangeFromAttribute"
        );
        var observableAsPropertyAttrDef = findTypeDefinition(
            "HKW.MVVM.SourceGenerator.ObservableAsPropertyAttribute"
        );
        if (
            observablePropertyAttrDef is null
            || notifyPropertyChangeFromAttrDef is null
            || observableAsPropertyAttrDef is null
        )
        {
            logger.LogInfo("Required MVVM attribute definitions were not found; skipping weaving.");
            return null;
        }

        var observablePropertyAttribute = moduleDefinition.ImportReference(
            observablePropertyAttrDef
        );
        var notifyPropertyChangeFromAttribute = moduleDefinition.ImportReference(
            notifyPropertyChangeFromAttrDef
        );
        var observableAsPropertyAttribute = moduleDefinition.ImportReference(
            observableAsPropertyAttrDef
        );

        var hkwMvvm = moduleDefinition
            .AssemblyReferences.Where(static x => x.Name == "HKW.MVVM")
            .OrderByDescending(static x => x.Version)
            .FirstOrDefault();

        TypeReference? observableAsPropertyHelper = null;
        MethodReference? observableAsPropertyHelperGetValue = null;
        if (hkwMvvm is not null)
        {
            var oaphDef = findTypeDefinition("HKW.MVVM.ObservableAsPropertyHelper`1");
            if (oaphDef is not null)
            {
                observableAsPropertyHelper = moduleDefinition.ImportReference(oaphDef);
                observableAsPropertyHelperGetValue = moduleDefinition.ImportReference(
                    oaphDef.Properties.Single(static x => x.Name == "Value").GetMethod
                );
            }
        }

        // 从目标框架解析特性类型, 避免通过构建宿主运行时反射导入导致跨框架解析失败
        var generatedCodeType = findTypeDefinition(
            "System.CodeDom.Compiler.GeneratedCodeAttribute"
        );
        var debuggerBrowsableType = findTypeDefinition(
            "System.Diagnostics.DebuggerBrowsableAttribute"
        );
        if (generatedCodeType is null || debuggerBrowsableType is null)
        {
            logger.LogError(
                "Could not resolve GeneratedCodeAttribute or DebuggerBrowsableAttribute in target framework."
            );
            return null;
        }

        var generatedCodeConstructor = moduleDefinition.ImportReference(
            generatedCodeType.Methods.Single(static x =>
                x.IsConstructor
                && x.IsStatic is false
                && x.Parameters.Count == 2
                && x.Parameters.All(static p => p.ParameterType.FullName == "System.String")
            )
        );
        var debuggerBrowsableConstructor = moduleDefinition.ImportReference(
            debuggerBrowsableType.Methods.Single(static x =>
                x.IsConstructor
                && x.IsStatic is false
                && x.Parameters.Count == 1
                && x.Parameters[0].ParameterType.FullName
                    == "System.Diagnostics.DebuggerBrowsableState"
            )
        );

        return new WeaverContext(
            moduleDefinition,
            logger,
            mvvmToolkit,
            hkwMvvmSourceGenerator,
            hkwMvvm,
            observableObject,
            observablePropertyAttribute,
            notifyPropertyChangeFromAttribute,
            observableAsPropertyAttribute,
            observableAsPropertyHelper,
            observableAsPropertyHelperGetValue,
            generatedCodeConstructor,
            debuggerBrowsableConstructor
        );
    }

    public void AddGeneratedCodeAttribute(FieldDefinition field)
    {
        // 移除编译器可能预先附加的同名特性, 避免重复添加 GeneratedCodeAttribute 或 DebuggerBrowsableAttribute
        for (var i = field.CustomAttributes.Count - 1; i >= 0; i--)
        {
            var fullName = field.CustomAttributes[i].AttributeType.FullName;
            if (
                fullName
                is "System.CodeDom.Compiler.GeneratedCodeAttribute"
                    or "System.Diagnostics.DebuggerBrowsableAttribute"
            )
            {
                field.CustomAttributes.RemoveAt(i);
            }
        }

        var generatedCodeAttribute = new CustomAttribute(_generatedCodeConstructor);
        generatedCodeAttribute.ConstructorArguments.Add(
            new CustomAttributeArgument(
                ModuleDefinition.TypeSystem.String,
                HKWMVVMSourceGenerator.Name
            )
        );
        generatedCodeAttribute.ConstructorArguments.Add(
            new CustomAttributeArgument(
                ModuleDefinition.TypeSystem.String,
                HKWMVVMSourceGenerator.Version?.ToString() ?? string.Empty
            )
        );

        var debuggerBrowsableAttribute = new CustomAttribute(_debuggerBrowsableConstructor);
        debuggerBrowsableAttribute.ConstructorArguments.Add(
            new CustomAttributeArgument(
                _debuggerBrowsableConstructor.Parameters[0].ParameterType,
                (int)DebuggerBrowsableState.Never
            )
        );

        field.CustomAttributes.Add(generatedCodeAttribute);
        field.CustomAttributes.Add(debuggerBrowsableAttribute);
    }
}
