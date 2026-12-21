// Copyright (c) 2023 .NET Foundation and Contributors. All rights reserved.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Diagnostics;
using Fody;
using Mono.Cecil;
using Mono.Cecil.Rocks;

namespace HKW.MVVM.SourceGenerator.Fody;

/// <summary>
/// ObservableObject module weaver.
/// </summary>
/// <seealso cref="BaseModuleWeaver" />
public class ModuleWeaver : BaseModuleWeaver
{
    /// <inheritdoc/>
    public override void Execute()
    {
        var logger = new ModuleWeaverLogger(this, false);
        var context = WeaverContext.TryCreate(ModuleDefinition, logger, FindTypeDefinition);
        if (context is null)
            return;

        // 筛选所有 ObservableObject 的子类, 并仅对实际包含待编织属性的类型执行编织
        var classArray = ModuleDefinition
            .GetAllTypes()
            .Where(x =>
                x.BaseType is not null
                && context.ObservableObject.IsAssignableFrom(x.BaseType)
                && NeedsWeaving(context, x)
            )
            .ToArray();
        foreach (var classType in classArray)
        {
            var classInfo = new ClassInfo(context, classType);
            ObservablePropertyWeaver.Weave(classInfo);
            NotifyPropertyChangeFromWeaver.Weave(classInfo);
            ObservableAsPropertyWeaver.Weave(classInfo);
        }
    }

    private static bool NeedsWeaving(WeaverContext context, TypeDefinition type)
    {
        foreach (var property in type.Properties)
        {
            if (property.IsDefined(context.ObservablePropertyAttribute))
                return true;
            if (
                context.HKWMVVM is not null
                && context.ObservableAsPropertyHelper is not null
                && property.IsDefined(context.ObservableAsPropertyAttribute)
            )
                return true;
            if (
                property.IsDefined(context.NotifyPropertyChangeFromAttribute)
                && NotifyPropertyChangeFromWeaver.IsCacheEnabled(context, property)
            )
                return true;
        }
        return false;
    }

    /// <inheritdoc/>
    public override IEnumerable<string> GetAssembliesForScanning()
    {
        return
        [
            "mscorlib",
            "netstandard",
            "System",
            "System.Runtime",
            "System.Diagnostics.Debug",
            "System.Diagnostics.Tools",
            "CommunityToolkit.Mvvm",
            "HKW.MVVM",
            "HKW.MVVM.SourceGenerator",
        ];
    }
}
