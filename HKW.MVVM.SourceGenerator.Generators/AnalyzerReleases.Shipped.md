; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.2.5

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MVVM0001 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.NotPartialClass
MVVM0002 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.AttributePropertyNotHaveSetMethod
MVVM0003 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.AttributePropertyHasSetMethod
MVVM0004 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.RelayCommandParametersGreaterThan1
MVVM0005 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.RelayCommandCanExecutePropertyNotExist
MVVM0006 | HKW.MVVM.SourceGenerator | Warning | MVVMDescriptors.NotifyPropertyChangeFromDuplicateProperty
MVVM0007 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.NotifyPropertyChangeFromPropertyNotExist
MVVM0008 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.NotifyPropertyChangeForTargetHasSetMethod
MVVM0009 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.RelayCommandCanExecutePropertyNotObservable
MVVM0010 | HKW.MVVM.SourceGenerator | Warning | MVVMDescriptors.NotifyCanExecuteChangedForWarning
MVVM0011 | HKW.MVVM.SourceGenerator | Error | MVVMDescriptors.ObservableAsPropertyStructuralError
DI001 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.AmbiguousConstructor
DI002 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.InvalidInjectedProperty
DI003 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.InaccessibleConstructor
DI004 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.InvalidImplementationType
DI005 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.IncompatibleServiceType
DI006 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.InvalidConfigurationType
DI007 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.InvalidCustomServiceRegistrarGenericName
DI008 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.CustomServiceRegistrarRegistrationCountMismatch
DI009 | HKW.MVVM.SourceGenerator.DependencyInjection | Warning | DIDescriptors.DuplicateRegistration
DI010 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.CircularDependency
DI011 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.CaptiveScopedDependency
DI012 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | DIDescriptors.InvalidInjectedMethod

