; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.3.1

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
HKWMVVM0020 | HKW.MVVMGenerator | Error | Static property is not supported by MVVM attribute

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
HKWMVVM0017 | HKW.MVVMGenerator | Error | Invalid relay command CanExecute method signature
HKWMVVM0018 | HKW.MVVMGenerator | Error | Async relay command option is not valid on synchronous method
HKWMVVM0019 | HKW.MVVMGenerator | Error | IncludeCancelCommand requires a CancellationToken parameter
HKWDI0001 | HKW.DIGenerator | Error | Dependency injection constructor is ambiguous
HKWDI0002 | HKW.DIGenerator | Error | Dependency injection property is not writable
HKWDI0003 | HKW.DIGenerator | Error | Dependency injection constructor is inaccessible
HKWDI0004 | HKW.DIGenerator | Error | Dependency injection implementation is invalid
HKWDI0005 | HKW.DIGenerator | Error | Dependency injection service and implementation are incompatible
HKWDI0006 | HKW.DIGenerator | Error | Dependency injection configuration type is invalid
HKWDI0007 | HKW.DIGenerator | Error | Dependency injection custom service registrar generic name is invalid
HKWDI0008 | HKW.DIGenerator | Error | Dependency injection custom service registrar registration count is invalid
HKWDI0009 | HKW.DIGenerator | Warning | Dependency injection registration is duplicated
HKWDI0010 | HKW.DIGenerator | Error | Dependency injection graph contains a cycle
HKWDI0011 | HKW.DIGenerator | Error | Singleton captures a scoped service
HKWDI0012 | HKW.DIGenerator | Error | Dependency injection method is invalid
HKWDI0013 | HKW.DIGenerator | Error | Unregistered dependency in strict DI configuration
