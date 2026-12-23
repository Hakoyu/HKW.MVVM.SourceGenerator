using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal static class DIDescriptors
{
    private const string Category = "HKW.DIGenerator";

    public static readonly DiagnosticDescriptor AmbiguousConstructor = new(
        "HKWDI0001",
        "Dependency injection constructor is ambiguous",
        "Type '{0}' has multiple constructors; mark exactly one with [DIConstructor]",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidInjectedProperty = new(
        "HKWDI0002",
        "Dependency injection property is not writable",
        "Property '{0}' on type '{1}' must be an accessible instance property with an internal or public setter (and not a hidden init-only base property)",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InaccessibleConstructor = new(
        "HKWDI0003",
        "Dependency injection constructor is inaccessible",
        "The selected constructor on type '{0}' must be internal or public",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidImplementationType = new(
        "HKWDI0004",
        "Dependency injection implementation is invalid",
        "Type '{0}' must be a non-abstract, closed class",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor IncompatibleServiceType = new(
        "HKWDI0005",
        "Dependency injection service and implementation are incompatible",
        "Implementation type '{0}' is not assignable to service type '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidConfigurationType = new(
        "HKWDI0006",
        "Dependency injection configuration type is invalid",
        "Type '{0}' must be a top-level, non-generic, non-abstract partial class inheriting DIConfigurationBase with an accessible parameterless constructor",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidCustomServiceRegistrarGenericName = new(
        "HKWDI0007",
        "Dependency injection custom service registrar generic name is invalid",
        "Generic name '{0}' must be a type parameter of method '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor CustomServiceRegistrarRegistrationCountMismatch =
        new(
            "HKWDI0008",
            "Dependency injection custom service registrar registration count is invalid",
            "Custom service registrar method '{0}' specifies {1} generic names but {2} registration modes",
            Category,
            DiagnosticSeverity.Error,
            true
        );

    public static readonly DiagnosticDescriptor DuplicateRegistration = new(
        "HKWDI0009",
        "Dependency injection registration is duplicated",
        "Service type '{0}' with implementation type '{1}' is registered more than once using '{2}'",
        Category,
        DiagnosticSeverity.Warning,
        true
    );

    public static readonly DiagnosticDescriptor CircularDependency = new(
        "HKWDI0010",
        "Dependency injection graph contains a cycle",
        "A circular dependency was detected: {0}",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor CaptiveScopedDependency = new(
        "HKWDI0011",
        "Singleton captures a scoped service",
        "Singleton service '{0}' cannot consume scoped service '{1}' through dependency path: {2}",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidInjectedMethod = new(
        "HKWDI0012",
        "Dependency injection method is invalid",
        "Method '{0}' on type '{1}' must be an accessible (internal or public), non-static, non-generic void method without ref, out, or in parameters",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor UnregisteredDependency = new(
        "HKWDI0013",
        "Unregistered dependency in strict DI configuration",
        "Service '{0}' depends on '{1}', which has not been registered in strict configuration '{2}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
}
