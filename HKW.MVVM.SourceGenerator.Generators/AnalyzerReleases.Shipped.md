; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.3.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
HKWMVVM0001 | HKW.MVVMGenerator | Error | Not partial class
HKWMVVM0002 | HKW.MVVMGenerator | Error | Property not have SetMethod
HKWMVVM0003 | HKW.MVVMGenerator | Error | Property has SetMethod
HKWMVVM0004 | HKW.MVVMGenerator | Error | Command parameters greater than 1
HKWMVVM0005 | HKW.MVVMGenerator | Error | Command can execute property not exist
HKWMVVM0006 | HKW.MVVMGenerator | Warning | Duplicate notify property change source property
HKWMVVM0007 | HKW.MVVMGenerator | Error | Notify property change source property not exist
HKWMVVM0008 | HKW.MVVMGenerator | Error | Property has SetMethod
HKWMVVM0009 | HKW.MVVMGenerator | Error | Command can execute property is not observable
HKWMVVM0010 | HKW.MVVMGenerator | Warning | Notify can execute changed for warning
HKWMVVM0011 | HKW.MVVMGenerator | Error | ObservableAsProperty getter structural error
HKWMVVM0012 | HKW.MVVMGenerator | Error | Circular property change notification
HKWMVVM0013 | HKW.MVVMGenerator | Error | ObservableProperty must be auto-implemented
HKWMVVM0014 | HKW.MVVMGenerator | Error | Manual property change override conflicts with generated base property observer
HKWMVVM0015 | HKW.MVVMGenerator | Error | Invalid relay command return type
HKWMVVM0016 | HKW.MVVMGenerator | Error | Duplicate generated relay command name
HKWDI001 | HKW.DIGenerator | Error | Dependency injection constructor is ambiguous
HKWDI002 | HKW.DIGenerator | Error | Dependency injection property is not writable
HKWDI003 | HKW.DIGenerator | Error | Dependency injection constructor is inaccessible
HKWDI004 | HKW.DIGenerator | Error | Dependency injection implementation is invalid
HKWDI005 | HKW.DIGenerator | Error | Dependency injection service and implementation are incompatible
HKWDI006 | HKW.DIGenerator | Error | Dependency injection configuration type is invalid
HKWDI007 | HKW.DIGenerator | Error | Dependency injection custom service registrar generic name is invalid
HKWDI008 | HKW.DIGenerator | Error | Dependency injection custom service registrar registration count is invalid
HKWDI009 | HKW.DIGenerator | Warning | Dependency injection registration is duplicated
HKWDI010 | HKW.DIGenerator | Error | Dependency injection graph contains a cycle
HKWDI011 | HKW.DIGenerator | Error | Singleton captures a scoped service
HKWDI012 | HKW.DIGenerator | Error | Dependency injection method is invalid

### Removed Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MVVM0001 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0001
MVVM0002 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0002
MVVM0003 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0003
MVVM0004 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0004
MVVM0005 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0005
MVVM0006 | HKW.MVVM.SourceGenerator | Warning | Renamed to HKWMVVM0006
MVVM0007 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0007
MVVM0008 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0008
MVVM0009 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0009
MVVM0010 | HKW.MVVM.SourceGenerator | Warning | Renamed to HKWMVVM0010
MVVM0011 | HKW.MVVM.SourceGenerator | Error | Renamed to HKWMVVM0011
DI001 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI001
DI002 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI002
DI003 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI003
DI004 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI004
DI005 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI005
DI006 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI006
DI007 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI007
DI008 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI008
DI009 | HKW.MVVM.SourceGenerator.DependencyInjection | Warning | Renamed to HKWDI009
DI010 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI010
DI011 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI011
DI012 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Renamed to HKWDI012

## Release 0.2.5

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MVVM0001 | HKW.MVVM.SourceGenerator | Error | Not partial class
MVVM0002 | HKW.MVVM.SourceGenerator | Error | Property not have SetMethod
MVVM0003 | HKW.MVVM.SourceGenerator | Error | Property has SetMethod
MVVM0004 | HKW.MVVM.SourceGenerator | Error | Command parameters greater than 1
MVVM0005 | HKW.MVVM.SourceGenerator | Error | Command can execute property not exist
MVVM0006 | HKW.MVVM.SourceGenerator | Warning | Duplicate notify property change source property
MVVM0007 | HKW.MVVM.SourceGenerator | Error | Notify property change source property not exist
MVVM0008 | HKW.MVVM.SourceGenerator | Error | Property has SetMethod
MVVM0009 | HKW.MVVM.SourceGenerator | Error | Command can execute property is not observable
MVVM0010 | HKW.MVVM.SourceGenerator | Warning | Notify can execute changed for warning
MVVM0011 | HKW.MVVM.SourceGenerator | Error | ObservableAsProperty getter structural error
DI001 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection constructor is ambiguous
DI002 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection property is not writable
DI003 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection constructor is inaccessible
DI004 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection implementation is invalid
DI005 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection service and implementation are incompatible
DI006 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection configuration type is invalid
DI007 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection custom service registrar generic name is invalid
DI008 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection custom service registrar registration count is invalid
DI009 | HKW.MVVM.SourceGenerator.DependencyInjection | Warning | Dependency injection registration is duplicated
DI010 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection graph contains a cycle
DI011 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Singleton captures a scoped service
DI012 | HKW.MVVM.SourceGenerator.DependencyInjection | Error | Dependency injection method is invalid
