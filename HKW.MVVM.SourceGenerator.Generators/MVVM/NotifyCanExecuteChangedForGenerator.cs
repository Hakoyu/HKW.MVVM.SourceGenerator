using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal sealed class NotifyCanExecuteChangedForGenerator
{
    public static void Generate(ClassInfo classInfo)
    {
        foreach (var property in classInfo.PropertyByName.Values)
        {
            foreach (
                var att in property.GetAttributes(MVVMGenerator.NotifyCanExecuteChangedForAttribute)
            )
            {
                classInfo.ReportDiagnostic(
                    MVVMDescriptors.NotifyCanExecuteChangedForWarning,
                    att.GetSafeLocation(),
                    property.Name
                );
            }
        }
    }
}
