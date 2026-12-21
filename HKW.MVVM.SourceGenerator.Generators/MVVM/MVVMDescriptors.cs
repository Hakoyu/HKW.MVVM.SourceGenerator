using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal static class MVVMDescriptors
{
    public const string Category = "HKW.MVVM.SourceGenerator";

    public static readonly DiagnosticDescriptor NotPartialClass = new(
        id: "MVVM0001",
        title: "Not partial class",
        messageFormat: "This class inherits from ObservableObject and must be declared as a partial class (including any containing types). Please add the 'partial' keyword.",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    public static readonly DiagnosticDescriptor AttributePropertyNotHaveSetMethod = new(
        id: "MVVM0002",
        title: "Property not have SetMethod",
        messageFormat: "Attribute '{0}' is not valid for property without SetMethod",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    public static readonly DiagnosticDescriptor AttributePropertyHasSetMethod = new(
        id: "MVVM0003",
        title: "Property has SetMethod",
        messageFormat: "Attribute '{0}' is not valid for property with SetMethod",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    public static readonly DiagnosticDescriptor RelayCommandParametersGreaterThan1 = new(
        id: "MVVM0004",
        title: "Command parameters greater than 1",
        messageFormat: "Relay command parameters greater than 1",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    public static readonly DiagnosticDescriptor RelayCommandCanExecutePropertyNotExist = new(
        id: "MVVM0005",
        title: "Command can execute property not exist",
        messageFormat: "Relay command can execute property '{0}' not exist",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    public static readonly DiagnosticDescriptor NotifyPropertyChangeFromDuplicateProperty = new(
        id: "MVVM0006",
        title: "Duplicate notify property change source property",
        messageFormat: "Notify property change source property '{0}' is duplicated",
        category: Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );
    public static readonly DiagnosticDescriptor NotifyPropertyChangeFromPropertyNotExist = new(
        id: "MVVM0007",
        title: "Notify property change source property not exist",
        messageFormat: "Notify property change source property '{0}' does not exist",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotifyPropertyChangeForTargetHasSetMethod = new(
        id: "MVVM0008",
        title: "Property has SetMethod",
        messageFormat: "Attribute 'NotifyPropertyChangeFor' is not valid for target property '{0}' with SetMethod",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor RelayCommandCanExecutePropertyNotObservable = new(
        id: "MVVM0009",
        title: "Command can execute property is not observable",
        messageFormat: "Command can execute property '{0}' is not observable property, add 'ObservableProperty' or 'NotifyProperty..' attribute to it",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotifyCanExecuteChangedForWarning = new(
        id: "MVVM0010",
        title: "Notify can execute changed for warning",
        messageFormat: "The NotifyCanExecuteChangedForAttribute no longer takes effect; if the current property is observable, NotifyCanExecuteChanged is triggered automatically after the property changes",
        category: Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ObservableAsPropertyStructuralError = new(
        id: "MVVM0011",
        title: "ObservableAsProperty getter structural error",
        messageFormat: "ObservableAsProperty getter structural error: expression must follow the pattern 'this.WhenAnyValue(...).ToProperty(...).Value'",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotifyPropertyChangeFromCircularDependency = new(
        id: "MVVM0012",
        title: "Circular property change notification",
        messageFormat: "Circular property change notification detected: {0}",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ObservablePropertyNotAutoProperty = new(
        id: "MVVM0013",
        title: "ObservableProperty must be auto-implemented",
        messageFormat: "Property '{0}' marked with [ObservableProperty] must be an auto-implemented property with both getter and setter",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ManualPropertyChangeOverrideConflict = new(
        id: "MVVM0014",
        title: "Manual property change override conflicts with generated base property observer",
        messageFormat: "Class '{0}' already overrides '{1}', which conflicts with generated base property change forwarding",
        category: Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
