using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal static class MVVMDescriptors
{
    public const string Category = "HKW.MVVMGenerator";

    public static readonly DiagnosticDescriptor NotPartialClass = new(
        "HKWMVVM0001",
        "Not partial class",
        "This class inherits from ObservableObject and must be declared as a partial class (including any containing types). Please add the 'partial' keyword.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor AttributePropertyNotHaveSetMethod = new(
        "HKWMVVM0002",
        "Property not have SetMethod",
        "Attribute '{0}' is not valid for property without SetMethod",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor AttributePropertyHasSetMethod = new(
        "HKWMVVM0003",
        "Property has SetMethod",
        "Attribute '{0}' is not valid for property with SetMethod",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor RelayCommandParametersGreaterThan1 = new(
        "HKWMVVM0004",
        "Command parameters greater than 1",
        "Method '{0}' marked with [RelayCommand] has an unsupported parameter signature; synchronous commands accept at most 1 parameter, and asynchronous commands accept (), (CancellationToken), (T), or (T, CancellationToken)",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor RelayCommandCanExecutePropertyNotExist = new(
        "HKWMVVM0005",
        "Command can execute property not exist",
        "Relay command can execute member '{0}' does not exist",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor NotifyPropertyChangeFromDuplicateProperty = new(
        "HKWMVVM0006",
        "Duplicate notify property change source property",
        "Notify property change source property '{0}' is duplicated",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor NotifyPropertyChangeFromPropertyNotExist = new(
        "HKWMVVM0007",
        "Notify property change source property not exist",
        "Notify property change source property '{0}' does not exist",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor NotifyPropertyChangeForTargetHasSetMethod = new(
        "HKWMVVM0008",
        "Property has SetMethod",
        "Attribute 'NotifyPropertyChangeFor' is not valid for target property '{0}' with SetMethod",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor RelayCommandCanExecutePropertyNotObservable = new(
        "HKWMVVM0009",
        "Command can execute property is not observable",
        "Command can execute property '{0}' is not observable property, add 'ObservableProperty' or 'NotifyProperty..' attribute to it",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor NotifyCanExecuteChangedForWarning = new(
        "HKWMVVM0010",
        "Notify can execute changed for warning",
        "Target command '{0}' in [NotifyCanExecuteChangedFor] on property '{1}' is not a valid generated relay command, or property '{1}' is not observable",
        Category,
        DiagnosticSeverity.Warning,
        true
    );

    public static readonly DiagnosticDescriptor ObservableAsPropertyStructuralError = new(
        "HKWMVVM0011",
        "ObservableAsProperty getter structural error",
        "ObservableAsProperty getter structural error: expression must follow the pattern 'this.WhenAnyValue(...).ToProperty(...).Value'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor NotifyPropertyChangeFromCircularDependency = new(
        "HKWMVVM0012",
        "Circular property change notification",
        "Circular property change notification detected: {0}",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor ObservablePropertyNotAutoProperty = new(
        "HKWMVVM0013",
        "ObservableProperty must be auto-implemented",
        "Property '{0}' marked with [ObservableProperty] must be an auto-implemented property with both getter and non-init setter",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor ManualPropertyChangeOverrideConflict = new(
        "HKWMVVM0014",
        "Manual property change override conflicts with generated base property observer",
        "Class '{0}' already overrides '{1}', which conflicts with generated base property change forwarding",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor RelayCommandInvalidReturnType = new(
        "HKWMVVM0015",
        "Invalid relay command return type",
        "Method '{0}' marked with [RelayCommand] has invalid return type '{1}'; only 'void' and non-generic 'System.Threading.Tasks.Task' are supported",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor RelayCommandDuplicateName = new(
        "HKWMVVM0016",
        "Duplicate generated relay command name",
        "Method '{0}' produces duplicate command property '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor RelayCommandInvalidCanExecuteMethod = new(
        "HKWMVVM0017",
        "Invalid relay command CanExecute method signature",
        "Method '{0}' referenced by CanExecute on '{1}' must return 'bool' and accept either no parameters or a single parameter assignable from the command argument",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor RelayCommandAsyncOptionOnSyncMethod = new(
        "HKWMVVM0018",
        "Async relay command option is not valid on synchronous method",
        "Async relay command option '{0}' cannot be used on synchronous method '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor RelayCommandCancelWithoutToken = new(
        "HKWMVVM0019",
        "IncludeCancelCommand requires a CancellationToken parameter",
        "Async method '{0}' specifies IncludeCancelCommand = true, so it must accept a CancellationToken parameter",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor StaticPropertyNotSupported = new(
        "HKWMVVM0020",
        "Static property is not supported by MVVM attribute",
        "Attribute '{0}' cannot be applied to static property '{1}'; observable and notification properties must be instance properties",
        Category,
        DiagnosticSeverity.Error,
        true
    );
}
