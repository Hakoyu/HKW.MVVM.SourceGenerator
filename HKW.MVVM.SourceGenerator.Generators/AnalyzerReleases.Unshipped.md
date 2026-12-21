; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MVVM0012 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.NotifyPropertyChangeFromCircularDependency
MVVM0013 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.ObservablePropertyNotAutoProperty
MVVM0014 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.ManualPropertyChangeOverrideConflict