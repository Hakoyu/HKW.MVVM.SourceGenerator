using System;
using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal sealed class NotifyCanExecuteChangedForGenerator
{
    public static void Generate(ClassInfo classInfo)
    {
        foreach (var property in classInfo.PropertyByName.Values)
        {
            var attributes = property.GetAttributes(
                MVVMGenerator.NotifyCanExecuteChangedForAttribute
            );
            var isPropertyObservable = RelayCommandGenerator.IsObservableProperty(
                classInfo,
                property
            );
            var isTargetReadOnlyComputed =
                property.SetMethod is null
                && (
                    classInfo.NotifiedPropertyNames.Contains(property.Name)
                    || property.HasAttribute(MVVMGenerator.NotifyPropertyChangeFromAttribute)
                );

            foreach (var att in attributes)
            {
                var location = att.GetSafeLocation(property.GetSafeLocation());
                var info = att.GetInfo(StringComparer.OrdinalIgnoreCase);
                if (info is null)
                    continue;

                var commandNames = ExtractCommandNames(info);
                if (commandNames.Count == 0)
                    continue;

                // [ObservableAsProperty] 通过 OAPH 内部直接触发 OnPropertyChanged, 无生成器拦截方法, 仅可写 [ObservableProperty] 或计算属性可挂接命令回调
                if (
                    isPropertyObservable is false
                    || (
                        property.HasAttribute(MVVMGenerator.ObservablePropertyAttribute) is false
                        && isTargetReadOnlyComputed is false
                    )
                )
                {
                    foreach (var commandName in commandNames)
                    {
                        classInfo.ReportDiagnostic(
                            MVVMDescriptors.NotifyCanExecuteChangedForWarning,
                            location,
                            commandName,
                            property.Name
                        );
                    }
                    continue;
                }

                foreach (var commandName in commandNames)
                {
                    if (
                        classInfo.CommandFieldByPropertyName.TryGetValue(
                            commandName,
                            out var fieldName
                        )
                    )
                    {
                        classInfo.AddPropertyChangedAction(
                            property.Name,
                            $"global::System.Threading.Volatile.Read(ref {fieldName})?.NotifyCanExecuteChanged();"
                        );
                    }
                    else
                    {
                        classInfo.ReportDiagnostic(
                            MVVMDescriptors.NotifyCanExecuteChangedForWarning,
                            location,
                            commandName,
                            property.Name
                        );
                    }
                }
            }
        }
    }

    private static List<string> ExtractCommandNames(AttributeInfo info)
    {
        var names = new List<string>();
        if (
            info.TryGetParam<string>("commandName", out var first)
            && string.IsNullOrEmpty(first) is false
        )
        {
            names.Add(first);
        }

        var others = info.GetParams<string>("otherCommandNames");
        if (others is not null)
        {
            foreach (var other in others)
            {
                if (string.IsNullOrEmpty(other) is false)
                    names.Add(other);
            }
        }
        return names;
    }
}
